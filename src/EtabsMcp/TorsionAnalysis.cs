namespace EtabsMcp;

/// <summary>Movement of a floor joint in the loaded direction, for load steps without, with plus and with minus eccentricity.</summary>
/// <param name="Across">Plan coordinate at right angles to the load.</param>
public record FloorJoint(string Story, double Across, double None, double Plus, double Minus);

/// <summary>Base reaction in the loaded direction and at right angles to it, for the same three steps.</summary>
public record BaseJoint(double Along, double Across, bool OnWall, double[] InLoad, double[] AcrossLoad);

public record FloorMass(string Story, double Mass, double Radius, double Centre);

/// <param name="MassToStiffness">Centre of mass minus centre of stiffness, across the load. Positive means the mass is on the larger-coordinate side.</param>
/// <param name="FrequencyRatio">Twisting over sway frequency if they were not coupled. Below 1 the building twists more easily than it sways.</param>
/// <param name="FitError">Largest departure from a rigid floor, as a share of the average movement.</param>
public record FloorTorsion(
    string Story, double Width, double CentreOfMass, double CentreOfStiffness, double MassToStiffness,
    double ShareOfWidth, double FrequencyRatio, double FitError, double MassRadius);

/// <param name="SwayShare">Share of the load carried when the building sways without twisting: its share of stiffness.</param>
/// <param name="TwistShare">Share of the resistance to twisting.</param>
public record ResistingLine(double At, string Kind, double SwayShare, double TwistShare);

/// <param name="TwistInSwayMode">Share of twist in the mode that is mostly sway, from 0 to 0.5.</param>
public record CouplingEstimate(string Case, double TwistInSwayMode);

public record DirectionTorsion(
    string Direction, string LoadCase, double EccentricityRatio, IReadOnlyList<FloorTorsion> Floors,
    double AverageShareOfWidth, double AverageFrequencyRatio, IReadOnlyList<ResistingLine> Lines,
    double TwistResistedAcrossLoad, double CentreOfStiffnessAtBase, IReadOnlyList<CouplingEstimate> Coupling);

/// <summary>
/// Finds where stiffness sits and how well a building resists twisting, from one static earthquake load applied
/// three times: at the centre of mass and shifted to either side. The two shifted steps differ only by a known
/// twisting moment, which gives the twisting stiffness. No ETABS dependency.
/// </summary>
public static class TorsionAnalysis
{
    public static DirectionTorsion Analyse(
        string direction, string loadCase, double eccentricity, IReadOnlyList<FloorJoint> joints,
        IReadOnlyList<FloorMass> masses, IReadOnlyList<BaseJoint> bases, double lineTolerance)
    {
        var floors = new List<FloorTorsion>();
        var ratios = new List<double>();
        foreach (var mass in masses)
        {
            var floor = joints.Where(j => j.Story == mass.Story).ToList();
            if (floor.Count < 3) continue;
            double low = floor.Min(j => j.Across), high = floor.Max(j => j.Across), width = high - low;
            if (width <= 0) continue;

            var none = Fit(floor, j => j.None);
            var twist = (Fit(floor, j => j.Plus).Slope - Fit(floor, j => j.Minus).Slope) / 2;
            var atMass = none.At(mass.Centre);
            if (Math.Abs(twist) < 1e-15 || atMass == 0) continue;

            // Rotation is proportional to the distance between load and centre of stiffness.
            var shift = eccentricity * width;
            var gap = none.Slope * Math.Sign(atMass) / Math.Abs(twist) * shift;
            var centre = mass.Centre - gap;
            // Twisting over sway stiffness has units of length squared.
            var stiffnessRadius = Math.Sqrt(shift * Math.Abs(none.At(centre)) / Math.Abs(twist));
            var error = floor.Max(j => Math.Abs(j.None - none.At(j.Across))) / Math.Abs(atMass);
            floors.Add(new FloorTorsion(mass.Story, width, mass.Centre, centre, gap, gap / width, stiffnessRadius / mass.Radius, error, mass.Radius));
            ratios.Add(none.Slope / twist);
        }
        if (floors.Count == 0) return new DirectionTorsion(direction, loadCase, eccentricity, [], 0, 0, [], 0, 0, []);

        var weights = floors.Select(f => masses.First(m => m.Story == f.Story).Mass).ToList();
        double Average(Func<FloorTorsion, double> value) => floors.Zip(weights, (f, w) => value(f) * w).Sum() / weights.Sum();

        // Base forces are governed by the lowest floor. Removing its twist leaves pure sway.
        var lowest = ratios[^1];
        var sway = bases.Select(b => b.InLoad[0] - lowest * Half(b.InLoad)).ToList();
        var total = sway.Sum();
        var stiffnessAtBase = total == 0 ? 0 : bases.Zip(sway, (b, f) => b.Across * f).Sum() / total;
        var middle = bases.Count == 0 ? 0 : bases.Average(b => b.Along);

        // Twisting moment carried by each base joint, from its force in both directions.
        var own = bases.Select(b => Half(b.InLoad) * (b.Across - stiffnessAtBase)).ToList();
        var other = bases.Select(b => -Half(b.AcrossLoad) * (b.Along - middle)).ToList();
        var moment = own.Sum() + other.Sum();

        var lines = new List<ResistingLine>();
        foreach (var line in Cluster(bases, lineTolerance))
        {
            var kinds = line.Select(i => bases[i].OnWall).Distinct().ToList();
            lines.Add(new ResistingLine(line.Average(i => bases[i].Across),
                kinds.Count == 2 ? "walls and columns" : kinds[0] ? "walls" : "columns",
                total == 0 ? 0 : line.Sum(i => sway[i]) / total, moment == 0 ? 0 : line.Sum(i => own[i]) / moment));
        }

        double share = Average(f => f.ShareOfWidth), frequency = Average(f => f.FrequencyRatio);
        var gapOverRadius = floors.Zip(weights, (f, w) => Math.Abs(f.MassToStiffness) / masses.First(m => m.Story == f.Story).Radius * w).Sum() / weights.Sum();
        return new DirectionTorsion(direction, loadCase, eccentricity, floors, share, frequency, lines,
            moment == 0 ? 0 : other.Sum() / moment, stiffnessAtBase,
            [
                new("now", TwistInSwayMode(gapOverRadius, frequency)),
                new("mass to stiffness gap halved", TwistInSwayMode(gapOverRadius / 2, frequency)),
                new("twisting stiffness raised by half", TwistInSwayMode(gapOverRadius, frequency * Math.Sqrt(1.5))),
                new("both", TwistInSwayMode(gapOverRadius / 2, frequency * Math.Sqrt(1.5))),
            ]);
    }

    /// <summary>
    /// Share of twist in the sway mode of a floor with one sway and one twisting movement. A simple model
    /// of the whole building, for comparing options rather than predicting results.
    /// </summary>
    public static double TwistInSwayMode(double gapOverRadius, double frequencyRatio)
    {
        // Stiffness matrix [1, g; g, f*f + g*g] over unit masses. Rotating by half this angle uncouples it.
        double g = gapOverRadius, difference = frequencyRatio * frequencyRatio + g * g - 1;
        var angle = 0.5 * Math.Atan2(2 * Math.Abs(g), Math.Abs(difference));
        return Math.Pow(Math.Sin(angle), 2);
    }

    private static double Half(double[] steps) => (steps[1] - steps[2]) / 2;

    private static (double Slope, Func<double, double> At) Fit(IReadOnlyList<FloorJoint> joints, Func<FloorJoint, double> value)
    {
        double x = joints.Average(j => j.Across), y = joints.Average(value);
        var spread = joints.Sum(j => (j.Across - x) * (j.Across - x));
        var slope = joints.Sum(j => (j.Across - x) * (value(j) - y)) / spread;
        return (slope, at => y + slope * (at - x));
    }

    /// <summary>Groups joints whose coordinate is within the tolerance of the previous one.</summary>
    private static List<List<int>> Cluster(IReadOnlyList<BaseJoint> bases, double tolerance)
    {
        var groups = new List<List<int>>();
        foreach (var i in Enumerable.Range(0, bases.Count).OrderBy(i => bases[i].Across))
        {
            if (groups.Count > 0 && bases[i].Across - bases[groups[^1][^1]].Across <= tolerance) groups[^1].Add(i);
            else groups.Add([i]);
        }
        return groups;
    }
}
