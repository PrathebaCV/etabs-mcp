using System.Globalization;

namespace EtabsMcp;

public record MessageGroup(string Section, string Message, int Members, IReadOnlyDictionary<string, IReadOnlyList<string>> LabelsByStory);
public record GoverningValue(
    string Quantity, double Value, string Units, string Story, string Label, string UniqueName, string? Station, string? Combination);
public record DesignGroup(
    string Table, int Members, int MembersWithErrors, IReadOnlyList<MessageGroup> Errors,
    IReadOnlyList<MessageGroup> Warnings, IReadOnlyList<GoverningValue> Governing);
public record OverwriteGroup(string Table, string FrameType, string Section, int Members);
public record DesignSummary(
    string ModelFile, bool ResultsAvailable, IReadOnlyList<DesignGroup> Results,
    IReadOnlyList<OverwriteGroup> FramingTypeOverwrites, string? Note);

public record BaseShear(string Case, string Direction, double Shear, string Units);
public record SpectrumCheck(
    string Direction, string SpectrumCase, double SpectrumShear, string StaticCase, double StaticShear, string Units,
    double SpectrumToStatic, double? CurrentScaleFactor, double MultiplierToMatchStatic);
public record DriftResult(string Case, string Story, string Direction, double Drift, bool? WithinLimit);
/// <param name="MaxOverMin">Null when one side of the floor does not move, or moves the other way.</param>
public record TorsionResult(string Case, string Direction, string Story, double MaxOverAverage, double? MaxOverMin, bool? WithinLimit);
public record ModeInfo(string Mode, double Period, double UX, double UY, double RZ);
public record ModalInfo(string Case, int Modes, double SumUX, double SumUY, IReadOnlyList<ModeInfo> FirstModes);
public record SeismicCheck(
    string ModelFile, IReadOnlyList<BaseShear> BaseShears, IReadOnlyList<SpectrumCheck> SpectrumAgainstStatic,
    IReadOnlyList<DriftResult> LargestDrifts, IReadOnlyList<TorsionResult> LargestTorsionRatios,
    IReadOnlyList<ModalInfo> Modal, IReadOnlyList<string> Notes);

/// <summary>Condenses design and seismic result tables. No ETABS dependency and no code limits built in.</summary>
public static class ModelChecks
{
    // Value column, then the column naming its combination. Codes without a column simply skip it.
    private static readonly (string Value, string Combo)[] Quantities =
    [
        ("AsTop", "AsTopCombo"), ("AsBot", "AsBotCombo"), ("VRebar", "VCombo"), ("TLngRebar", "TLngCombo"), ("TTrnRebar", "TTrnCombo"),
        ("PMMRatio", "PMMCombo"), ("As", "PMMCombo"), ("VMajRebar", "VMajCombo"), ("VMinRebar", "VMinCombo"),
        ("BCMajRatio", "BCMajCombo"), ("BCMinRatio", "BCMinCombo"), ("JSMajRatio", "JSMajCombo"), ("JSMinRatio", "JSMinCombo"),
    ];

    public static DesignGroup Design(TableData data)
    {
        var t = new Reader(data);
        var errors = Messages(t, "ErrMsg");
        var governing = new List<GoverningValue>();
        foreach (var (value, combo) in Quantities)
        {
            var row = data.Rows.Where(r => t.Number(r, value) is not null).MaxBy(r => t.Number(r, value));
            if (row is not null)
                governing.Add(new GoverningValue(value, t.Number(row, value)!.Value, t.Units(value), t.Text(row, "Story"),
                    t.Text(row, "Label"), t.Text(row, "UniqueName"), t.Optional(row, "Station"), t.Optional(row, combo)));
        }
        return new DesignGroup(data.Table, data.Rows.Select(r => t.Text(r, "UniqueName")).Distinct().Count(),
            data.Rows.Where(r => IsMessage(t.Text(r, "ErrMsg"))).Select(r => t.Text(r, "UniqueName")).Distinct().Count(),
            errors, Messages(t, "WarnMsg"), governing);
    }

    public static IReadOnlyList<OverwriteGroup> FramingOverwrites(TableData data, IReadOnlyDictionary<string, string> sections)
    {
        var t = new Reader(data);
        return data.Rows
            .Where(r => t.Text(r, "FrameType") is not ("" or "Program Determined"))
            .GroupBy(r => (Type: t.Text(r, "FrameType"), Section: sections.GetValueOrDefault(t.Text(r, "UniqueName"), "")))
            .Select(g => new OverwriteGroup(data.Table, g.Key.Type, g.Key.Section, g.Count())).ToList();
    }

    /// <summary>The larger horizontal base reaction of each case, and the direction it acts in.</summary>
    public static IReadOnlyList<BaseShear> BaseShears(TableData reactions)
    {
        var t = new Reader(reactions);
        return reactions.Rows.GroupBy(r => t.Text(r, "OutputCase")).Select(g =>
        {
            double x = g.Max(r => Math.Abs(t.Number(r, "FX") ?? 0)), y = g.Max(r => Math.Abs(t.Number(r, "FY") ?? 0));
            return new BaseShear(g.Key, x >= y ? "X" : "Y", Math.Max(x, y), t.Units("FX"));
        }).ToList();
    }

    public static IReadOnlyList<SpectrumCheck> CompareSpectrum(
        IReadOnlyList<BaseShear> shears, IReadOnlyCollection<string> staticCases, IReadOnlyDictionary<string, double?> spectrumFactors) =>
        shears.Where(s => spectrumFactors.ContainsKey(s.Case) && s.Shear > 0).Select(s =>
        {
            var match = shears.Where(e => staticCases.Contains(e.Case) && e.Direction == s.Direction).MaxBy(e => e.Shear);
            return match is null ? null : new SpectrumCheck(s.Direction, s.Case, s.Shear, match.Case, match.Shear, s.Units,
                Math.Round(s.Shear / match.Shear, 4), spectrumFactors[s.Case], Math.Round(match.Shear / s.Shear, 4));
        }).OfType<SpectrumCheck>().ToList();

    public static IReadOnlyList<DriftResult> Drifts(TableData data, double? limit)
    {
        var t = new Reader(data);
        return data.Rows.Where(r => t.Number(r, "Drift") is not null)
            .GroupBy(r => t.Text(r, "OutputCase")).Select(g => g.MaxBy(r => Math.Abs(t.Number(r, "Drift")!.Value))!)
            .Select(r =>
            {
                var drift = Math.Abs(t.Number(r, "Drift")!.Value);
                return new DriftResult(t.Text(r, "OutputCase"), t.Text(r, "Story"), t.Text(r, "Direction"), drift,
                    limit is null ? null : drift <= limit);
            }).ToList();
    }

    /// <summary>
    /// Largest maximum/average ratio per case, only in the direction the case loads. The ratio across the load
    /// is a large number divided into a tiny one and says nothing useful. ETABS takes the average as the middle of the
    /// largest and smallest displacement, so the maximum/minimum ratio used by some codes follows from it.
    /// </summary>
    public static IReadOnlyList<TorsionResult> Torsion(TableData data, IReadOnlyList<BaseShear> shears, double? limit, double? maxOverMinLimit = null)
    {
        var t = new Reader(data);
        var direction = shears.ToDictionary(s => s.Case, s => s.Direction);
        return data.Rows
            .Where(r => t.Number(r, "Ratio") is not null && direction.GetValueOrDefault(t.Text(r, "OutputCase")) == t.Text(r, "Direction"))
            .GroupBy(r => t.Text(r, "OutputCase")).Select(g => g.MaxBy(r => t.Number(r, "Ratio"))!)
            .Select(r =>
            {
                var ratio = t.Number(r, "Ratio")!.Value;
                double? maxOverMin = ratio < 2 ? Math.Round(ratio / (2 - ratio), 2) : null;
                bool? within = limit is null && maxOverMinLimit is null ? null
                    : (limit is null || ratio <= limit) && (maxOverMinLimit is null || maxOverMin <= maxOverMinLimit);
                return new TorsionResult(t.Text(r, "OutputCase"), t.Text(r, "Direction"), t.Text(r, "Story"), ratio, maxOverMin, within);
            }).ToList();
    }

    public static IReadOnlyList<ModalInfo> Modal(TableData data, int first)
    {
        var t = new Reader(data);
        return data.Rows.GroupBy(r => t.Text(r, "Case")).Select(g => new ModalInfo(
            g.Key, g.Count(), g.Max(r => t.Number(r, "SumUX") ?? 0), g.Max(r => t.Number(r, "SumUY") ?? 0),
            g.Take(first).Select(r => new ModeInfo(t.Text(r, "Mode"), t.Number(r, "Period") ?? 0,
                t.Number(r, "UX") ?? 0, t.Number(r, "UY") ?? 0, t.Number(r, "RZ") ?? 0)).ToList())).ToList();
    }

    private static bool IsMessage(string text) => text is not ("" or "No Message");

    private static IReadOnlyList<MessageGroup> Messages(Reader t, string column) =>
        t.Data.Rows.Where(r => IsMessage(t.Text(r, column)))
            .GroupBy(r => (Section: t.Text(r, "DesignSect"), Message: t.Text(r, column)))
            .Select(g => new MessageGroup(g.Key.Section, g.Key.Message, g.Select(r => t.Text(r, "UniqueName")).Distinct().Count(),
                g.GroupBy(r => t.Text(r, "Story")).ToDictionary(s => s.Key,
                    s => (IReadOnlyList<string>)s.Select(r => t.Text(r, "Label")).Distinct().ToList())))
            .OrderByDescending(m => m.Members).ToList();

    private sealed class Reader(TableData data)
    {
        private readonly Dictionary<string, int> _columns = data.Columns.Select((c, i) => (c, i))
            .ToDictionary(x => x.c, x => x.i, StringComparer.OrdinalIgnoreCase);

        public TableData Data => data;
        public string? Optional(string?[] row, string column) => _columns.TryGetValue(column, out var i) ? row[i] : null;
        public string Text(string?[] row, string column) => Optional(row, column) ?? "";
        public string Units(string column) => _columns.TryGetValue(column, out var i) ? data.Units[i] : "";
        public double? Number(string?[] row, string column) =>
            double.TryParse(Optional(row, column), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;
    }
}
