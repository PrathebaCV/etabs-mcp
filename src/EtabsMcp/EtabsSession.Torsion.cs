using System.Globalization;
using ETABSv1;
using ModelContextProtocol;

namespace EtabsMcp;

public record ModeCoupling(string Mode, double Period, double X, double Y, double Twist, string Description);
public record MassParticipation(string Direction, double Total, string? ModeReaching90Percent);
public record TorsionCause(string Cause, string Evidence);
public record TorsionReport(
    string ModelFile, string LengthUnit, IReadOnlyList<ModeCoupling> Modes, IReadOnlyList<MassParticipation> MassParticipation,
    IReadOnlyList<DirectionTorsion> Directions, IReadOnlyList<TorsionCause> LikelyCauses, IReadOnlyList<string> Notes);

/// <summary>Gathers what TorsionAnalysis needs and puts the likely causes into words.</summary>
public sealed partial class EtabsSession
{
    public TorsionReport GetTorsionDiagnosis()
    {
        var status = CaseStatus();
        var types = CaseNames().Where(c => status.GetValueOrDefault(c) == 4).ToDictionary(c => c, CaseType);
        var modal = types.Where(t => t.Value == eLoadCaseType.Modal).Select(t => t.Key).ToArray();
        if (modal.Length == 0) throw new McpException("There are no modal results. Run the analysis in ETABS, including the modal case.");
        var notes = new List<string>();

        var (modes, participation) = Modes(modal[0]);

        var tables = GetTables().Select(t => t.Name).ToList();
        var directions = new List<DirectionTorsion>();
        if (!tables.Contains("Mass Summary by Diaphragm")) notes.Add("The model has no diaphragms, so only the modes could be checked.");
        else
        {
            var eccentricities = AccidentalEccentricities(tables);
            var points = Rows(ReadTable("Point Object Connectivity", null, ["UniqueName", "X", "Y", "Z"]))
                .ToDictionary(r => r["UniqueName"], r => new Xyz(Num(r["X"]), Num(r["Y"]), Num(r["Z"])));
            var onDiaphragm = Rows(ReadTable("Joint Assignments - Diaphragms", null, ["UniqueName", "Diaphragm"]))
                .Where(r => r["Diaphragm"] is not ("" or "None" or "Disconnected")).Select(r => r["UniqueName"]).ToHashSet();
            var masses = Rows(ReadTable("Mass Summary by Diaphragm", null));
            if (masses.GroupBy(m => m["Story"]).Any(g => g.Count() > 1))
                notes.Add("Some stories have several diaphragms. Only the heaviest on each story was used.");
            masses = masses.GroupBy(m => m["Story"]).Select(g => g.MaxBy(m => Num(m["MassX"]))!).ToList();

            foreach (var loadCase in types.Where(t => t.Value == eLoadCaseType.LinearStatic && IsEarthquake(t.Key)).Select(t => t.Key))
            {
                if (EccentricityOf(loadCase, eccentricities) is not { } found || directions.Any(d => d.Direction == found.Direction)) continue;
                var result = Direction(loadCase, found.Direction, found.Ratio, points, onDiaphragm, masses);
                if (result is null) continue;
                directions.Add(result);
                if (result.Floors.Any(f => f.FitError > 0.1))
                    notes.Add($"{result.Direction}: some floors do not move as rigid plates, so their values are approximate.");
            }
            if (directions.Count == 0)
                notes.Add("The causes need a static earthquake case whose load pattern includes no eccentricity, plus eccentricity and minus " +
                    "eccentricity together. None was found with results, so only the modes could be checked.");
        }
        notes.Add("The causes use rules of thumb, not a design code. Use them to choose what to try, then check by re-running the analysis.");
        notes.Add("Coupling values come from a simple one-floor model. Compare options with them; do not use them as results.");
        return new TorsionReport(ModelFile, Units().Length, modes, participation, directions, TorsionCauses.Find(directions, modes), notes);
    }

    /// <summary>The first six modes, and how quickly the modal mass builds up.</summary>
    private (List<ModeCoupling> First, List<MassParticipation> Participation) Modes(string modalCase)
    {
        var factors = Rows(ReadTable("Modal Direction Factors", [modalCase]));
        var modes = factors.Take(6).Select(r => Mode(r["Mode"], Num(r["Period"]), Num(r["UX"]), Num(r["UY"]), Num(r["RZ"]))).ToList();
        var ratios = Rows(ReadTable("Modal Participating Mass Ratios", [modalCase]));
        var participation = new[] { ("X", "SumUX"), ("Y", "SumUY"), ("twist", "SumRZ") }.Select(p => new MassParticipation(
            p.Item1, ratios.Max(r => Num(r[p.Item2])), ratios.FirstOrDefault(r => Num(r[p.Item2]) >= 0.9)?["Mode"])).ToList();
        return (modes, participation);

        static ModeCoupling Mode(string mode, double period, double x, double y, double twist) =>
            new(mode, period, x, y, twist, TorsionCauses.Describe(x, y, twist));
    }

    private DirectionTorsion? Direction(string loadCase, string direction, double ratio, IReadOnlyDictionary<string, Xyz> points,
        HashSet<string> onDiaphragm, IReadOnlyList<Dictionary<string, string>> masses)
    {
        var alongX = direction == "X";
        double Across(Xyz p) => alongX ? p.Y : p.X;
        double Along(Xyz p) => alongX ? p.X : p.Y;

        var moved = Steps(Rows(ReadTable("Joint Displacements", [loadCase], ["Story", "UniqueName", "StepNumber", "Ux", "Uy"])));
        var reactions = Steps(Rows(ReadTable("Joint Reactions", [loadCase], ["UniqueName", "StepNumber", "FX", "FY"])));
        if (moved.Count == 0 || reactions.Count == 0) return null;

        var column = alongX ? "Ux" : "Uy";
        var joints = moved.Where(m => onDiaphragm.Contains(m.Key) && points.ContainsKey(m.Key)).Select(m => new FloorJoint(
            m.Value[0]["Story"], Across(points[m.Key]), Num(m.Value[0][column]), Num(m.Value[1][column]), Num(m.Value[2][column]))).ToList();

        var walls = Walls();
        var tolerance = OneMillimetre();
        string force = alongX ? "FX" : "FY", side = alongX ? "FY" : "FX";
        var bases = reactions.Where(b => points.ContainsKey(b.Key)).Select(b => new BaseJoint(
            Along(points[b.Key]), Across(points[b.Key]), walls.Any(w => MemberGeometry.Touches(w, points[b.Key], tolerance)),
            b.Value.Select(r => Num(r[force])).ToArray(), b.Value.Select(r => Num(r[side])).ToArray())).ToList();

        var floors = masses.Where(m => Num(m["MassX"]) > 0 && Num(m["MMI"]) > 0).Select(m => new FloorMass(
            m["Story"], Num(m["MassX"]), Math.Sqrt(Num(m["MMI"]) / Num(m["MassX"])), Num(m[alongX ? "YM" : "XM"]))).ToList();
        var result = TorsionAnalysis.Analyse(direction, loadCase, ratio, joints, floors, bases, 100 * tolerance);
        return result.Floors.Count == 0 ? null : result;

        // Only joints that have all three steps, in order.
        static Dictionary<string, Dictionary<string, string>[]> Steps(IEnumerable<Dictionary<string, string>> rows) =>
            rows.GroupBy(r => r["UniqueName"]).Select(g => (g.Key, Rows: g.OrderBy(r => Num(r["StepNumber"])).ToArray()))
                .Where(g => g.Rows.Select(r => r["StepNumber"]).SequenceEqual(["1", "2", "3"])).ToDictionary(g => g.Key, g => g.Rows);
    }

    /// <summary>Patterns that apply the load without, with plus and with minus eccentricity in one direction, and the ratio used.</summary>
    private Dictionary<string, (string Direction, double Ratio)> AccidentalEccentricities(IEnumerable<string> tables)
    {
        var result = new Dictionary<string, (string, double)>();
        foreach (var table in tables.Where(t => t.StartsWith("Load Pattern Definitions - Auto Seismic - ")))
            foreach (var row in Rows(ReadTable(table, null)))
            {
                bool Yes(string column) => row.GetValueOrDefault(column) == "Yes";
                bool x = Yes("XDir") && Yes("XDirPlusE") && Yes("XDirMinusE"), y = Yes("YDir") && Yes("YDirPlusE") && Yes("YDirMinusE");
                // Loading both directions gives six steps, which this does not separate.
                if (x == y || (x ? Yes("YDir") : Yes("XDir"))) continue;
                if (Num(row.GetValueOrDefault("EccRatio", "")) is > 0 and var ratio) result[row["Name"]] = (x ? "X" : "Y", ratio);
            }
        return result;
    }

    private (string Direction, double Ratio)? EccentricityOf(string loadCase, IReadOnlyDictionary<string, (string, double)> patterns)
    {
        int n = 0;
        string[] kinds = [], names = [];
        double[] factors = [];
        Check(_model.LoadCases.StaticLinear.GetLoads(loadCase, ref n, ref kinds, ref names, ref factors), $"read the loads of '{loadCase}'");
        return n == 1 && patterns.TryGetValue(names[0], out var found) ? found : null;
    }

    private static List<Dictionary<string, string>> Rows(TableData data) =>
        data.Rows.Select(r => data.Columns.Select((c, i) => (c, v: r[i] ?? "")).ToDictionary(x => x.c, x => x.v)).ToList();

    private static double Num(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
}

/// <summary>Turns the numbers into likely causes, worst first. Thresholds are rules of thumb. No ETABS dependency.</summary>
public static class TorsionCauses
{
    /// <summary>Frequency ratio above which sway and twist are well apart. A rule of thumb.</summary>
    private const double Separated = 1.3;

    /// <summary>Gap, as a share of the width, reported whatever the modes look like. A rule of thumb.</summary>
    private const double LargeGap = 0.1;

    public static string Describe(double x, double y, double twist)
    {
        var sway = x >= y ? "X" : "Y";
        var most = Math.Max(x, y);
        if (twist < 0.1) return Math.Min(x, y) < 0.1 ? $"{sway} sway" : "sway in X and Y together";
        if (most < 0.1) return "twist";
        return twist > most ? $"twist coupled with {sway} sway" : $"{sway} sway coupled with twist";
    }

    public static IReadOnlyList<TorsionCause> Find(IReadOnlyList<DirectionTorsion> directions, IReadOnlyList<ModeCoupling> modes)
    {
        var causes = new List<(double Weight, TorsionCause Cause)>();
        foreach (var d in directions)
        {
            var now = d.Coupling.Count == 0 ? 0 : d.Coupling[0].TwistInSwayMode;
            var frequency = d.AverageFrequencyRatio;
            if (d.Coupling.Count == 0) continue;
            // A large gap, or a building that twists more easily than it sways, is a problem even when the modes barely mix.
            var mixed = now >= 0.1;
            double gapHelps = now - d.Coupling[1].TwistInSwayMode;
            var gap = Math.Abs(d.AverageShareOfWidth);
            var top = d.Lines.MaxBy(l => l.SwayShare)!;
            if (gap > LargeGap || (mixed && gapHelps >= 0.02)) causes.Add((gapHelps, new TorsionCause(
                $"{d.Direction} loads: the centre of mass and centre of stiffness are apart",
                $"The gap averages {gap:P1} of the width. The {top.Kind} at {top.At:0} carry {top.SwayShare:P0} of the sway. " +
                $"Halving the gap changes the twist in the sway mode from {now:P0} to {d.Coupling[1].TwistInSwayMode:P0}.")));
            if (frequency < 1 || (mixed && frequency < Separated))
            {
                // A small increase can bring the frequencies together and make mixing worse, so state the amount that separates them.
                var increase = Math.Pow(Separated / frequency, 2) - 1;
                var gapOverRadius = d.Floors.Average(f => Math.Abs(f.MassToStiffness) / f.MassRadius);
                var then = TorsionAnalysis.TwistInSwayMode(gapOverRadius, Separated);
                causes.Add((frequency < 1 ? 1 + now - then : now - then, new TorsionCause(
                    $"{d.Direction} loads: " + (frequency < 1
                        ? "the building twists more easily than it sways" : "the building twists almost as easily as it sways"),
                    $"The twisting to sway frequency ratio is {frequency:0.00}. Reaching {Separated:0.0} needs about {increase:P0} more twisting " +
                    $"stiffness for the same sway stiffness, and changes the twist in the sway mode from {now:P0} to {then:P0}. " +
                    $"Members at right angles to the load give {d.TwistResistedAcrossLoad:P0} of the twisting resistance now.")));
            }
        }
        return causes.OrderByDescending(c => c.Weight).Select(c => c.Cause).ToList();
    }
}
