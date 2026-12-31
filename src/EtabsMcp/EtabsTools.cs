using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace EtabsMcp;

public record TableList(int Total, IReadOnlyList<TableInfo> Tables, string? Note);
public record TableDescription(string Table, IReadOnlyList<FieldInfo> Fields);
public record FrameForcePage(
    string ModelFile, string ForceUnit, string LengthUnit, string MomentUnit,
    int TotalRows, int Offset, int? NextOffset, IReadOnlyList<FrameForceRow> Rows, string? Warning);

[McpServerToolType]
public sealed class EtabsTools(EtabsGateway etabs)
{
    private const string CasesHelp =
        "Load case or combination names. Leave out to use whatever is currently selected for tables in ETABS. " +
        "Ignored by tables that do not depend on load cases";
    private const string KnHelp =
        "Return forces in kN, moments in kN-m and line loads in kN/m. Other units stay as in the model. Filter values are then in these units too";

    public static readonly IReadOnlyDictionary<string, string> ResultTables = new Dictionary<string, string>
    {
        ["base_reactions"] = "Base Reactions",
        ["story_drifts"] = "Story Drifts",
        ["story_forces"] = "Story Forces",
        ["modal_periods"] = "Modal Periods And Frequencies",
        ["modal_mass"] = "Modal Participating Mass Ratios",
        ["story_torsion"] = "Story Max Over Avg Displacements",
        ["story_stiffness"] = "Story Stiffness",
    };

    [McpServerTool(Name = "etabs_status", ReadOnly = true, OpenWorld = false)]
    [Description("Check the connection to ETABS: version, open model file, API units, lock state, analysis progress, when the analysis last ran, and whether design results exist.")]
    public Task<StatusInfo> Status(CancellationToken ct) => etabs.RunAsync(s => s.GetStatus(), ct);

    [McpServerTool(Name = "model_summary", ReadOnly = true, OpenWorld = false)]
    [Description("Stories with elevations and heights, object counts, and the materials and sections defined.")]
    public Task<ModelSummary> Summary(CancellationToken ct) => etabs.RunAsync(s => s.GetSummary(), ct);

    [McpServerTool(Name = "list_loads", ReadOnly = true, OpenWorld = false)]
    [Description("Load patterns, load cases with analysis status, and load combinations with their factors.")]
    public Task<LoadsInfo> Loads(CancellationToken ct) => etabs.RunAsync(s => s.GetLoads(), ct);

    [McpServerTool(Name = "list_tables", ReadOnly = true, OpenWorld = false)]
    [Description("List the ETABS database tables available for the open model, covering model data, results and design.")]
    public async Task<TableList> Tables(
        [Description("Only tables whose name contains every one of these words")] string? search = null,
        CancellationToken ct = default)
    {
        var words = (search ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var tables = (await etabs.RunAsync(s => s.GetTables(), ct))
            .Where(t => words.All(w => t.Name.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        return new TableList(tables.Count, tables, tables.Count == 0
            ? "No table matches. Results tables only appear after an analysis, and design tables only after that design has been run."
            : null);
    }

    [McpServerTool(Name = "describe_table", ReadOnly = true, OpenWorld = false)]
    [Description("Columns of a table, with description and units.")]
    public async Task<TableDescription> Describe(
        [Description("Exact table name from list_tables")] string table, CancellationToken ct = default) =>
        new(table, await etabs.RunAsync(s => s.GetFields(table), ct));

    [McpServerTool(Name = "read_table", ReadOnly = true, OpenWorld = false)]
    [Description("Read rows from any table, with filters, grouping, sorting and paging. Units are given per column. " +
        "Name only the fields you need. To count or summarise many similar rows, use groupBy instead of paging through them.")]
    public async Task<TablePage> ReadTable(
        [Description("Exact table name from list_tables")] string table,
        [Description("Columns to return. Leave out for all")] string[]? fields = null,
        [Description("Row filters. A row must match all of them")] RowFilter[]? filters = null,
        [Description(CasesHelp)] string[]? cases = null,
        [Description("Column to sort by")] string? sortBy = null,
        [Description("Sort largest first")] bool descending = false,
        [Description("Sort by size, ignoring sign. Use with descending to find the governing value")] bool sortByAbsolute = false,
        [Description("Rows to skip. Use nextOffset from the previous page")] int offset = 0,
        [Description("Rows to return, 1 to 1000")] int limit = TableQuery.DefaultLimit,
        [Description("Return one row per distinct combination of these columns, with a Count column. Not with fields")] string[]? groupBy = null,
        [Description("With groupBy: numeric columns to give Min and Max of. Sort by them as 'Max Drift'")] string[]? summarize = null,
        [Description("Only objects in this ETABS group. Tables that are not about objects ignore it")] string? group = null,
        [Description(KnHelp)] bool kilonewtons = false,
        CancellationToken ct = default)
    {
        TableQuery.CheckPaging(offset, limit);
        var needed = TableQuery.ColumnsNeeded(fields, filters, sortBy, groupBy, summarize);
        var data = await etabs.RunAsync(s => s.ReadTable(table, cases, needed, group), ct);
        if (kilonewtons) data = TableQuery.InKilonewtons(data);
        return TableQuery.Apply(data, fields, filters, sortBy, descending, sortByAbsolute, offset, limit, groupBy, summarize);
    }

    [McpServerTool(Name = "get_results", ReadOnly = true, OpenWorld = false)]
    [Description("Read a common analysis result. Same options as read_table. Needs a completed analysis.")]
    public Task<TablePage> Results(
        [Description("One of: base_reactions, story_drifts, story_forces, modal_periods, modal_mass, story_torsion, story_stiffness")] string result,
        [Description(CasesHelp)] string[]? cases = null,
        [Description("Row filters. A row must match all of them")] RowFilter[]? filters = null,
        [Description("Column to sort by, for example Drift")] string? sortBy = null,
        [Description("Sort largest first")] bool descending = false,
        [Description("Sort by size, ignoring sign. Use with descending to find the governing value")] bool sortByAbsolute = false,
        [Description("Rows to skip. Use nextOffset from the previous page")] int offset = 0,
        [Description("Rows to return, 1 to 1000")] int limit = TableQuery.DefaultLimit,
        [Description(KnHelp)] bool kilonewtons = false,
        CancellationToken ct = default) =>
        ResultTables.TryGetValue(result, out var table)
            ? ReadTable(table, null, filters, cases, sortBy, descending, sortByAbsolute, offset, limit, null, null, null, kilonewtons, ct)
            : throw new McpException($"Unknown result '{result}'. Use one of: {string.Join(", ", ResultTables.Keys)}.");

    [McpServerTool(Name = "get_frame_forces", ReadOnly = true, OpenWorld = false)]
    [Description("P, V2, V3, T, M2 and M3 along beams, columns or braces, for chosen load cases or combinations. " +
        "Identify frames by unique name, or one frame by label and story.")]
    public async Task<FrameForcePage> Forces(
        [Description("Load case or combination names")] string[] cases,
        [Description("Unique names of up to 50 frames")] string[]? frames = null,
        [Description("Frame label as shown in ETABS, for example B12. Needs story")] string? label = null,
        [Description("Story of the labelled frame")] string? story = null,
        [Description("Rows to skip. Use nextOffset from the previous page")] int offset = 0,
        [Description("Rows to return, 1 to 1000")] int limit = TableQuery.DefaultLimit,
        [Description(KnHelp)] bool kilonewtons = false,
        CancellationToken ct = default)
    {
        TableQuery.CheckPaging(offset, limit);
        if (cases.Length == 0) throw new McpException("Give at least one load case or combination.");
        frames = CheckFrames(frames, label, story);

        var forces = await etabs.RunAsync(
            s => s.GetFrameForces(frames, string.IsNullOrEmpty(label) ? null : label, story, cases), ct);
        if (kilonewtons) forces = InKilonewtons(forces);
        var page = forces.Rows.Skip(offset).Take(limit).ToList();
        return new FrameForcePage(
            forces.ModelFile, forces.ForceUnit, forces.LengthUnit, forces.MomentUnit, forces.Rows.Count, offset,
            TableQuery.Next(offset, page.Count, forces.Rows.Count), page, forces.Warning);
    }

    [McpServerTool(Name = "get_member_info", ReadOnly = true, OpenWorld = false)]
    [Description("What a beam, column or brace is and what holds it up: section, clear length, releases, stiffness modifiers, " +
        "design framing type, groups, every frame and wall meeting each end, and columns or walls it passes over. Flags likely cantilevers. " +
        "Use this before explaining why a member fails or suggesting a fix. Slabs are not counted as support.")]
    public Task<MemberReport> Members(
        [Description("Unique names of up to 50 frames")] string[]? frames = null,
        [Description("Frame label as shown in ETABS, for example B12. Needs story")] string? label = null,
        [Description("Story of the labelled frame")] string? story = null,
        CancellationToken ct = default)
    {
        var names = CheckFrames(frames, label, story);
        return etabs.RunAsync(s => s.GetMembers(names, string.IsNullOrEmpty(label) ? null : label, story), ct);
    }

    [McpServerTool(Name = "design_summary", ReadOnly = true, OpenWorld = false)]
    [Description("Concrete frame design at a glance: failed members grouped by section, message and story, the governing " +
        "reinforcement and joint ratios with their combinations, and any framing type overwrites. " +
        "Says so when the design has not been run. Does not cover slabs, shear walls or steel.")]
    public Task<DesignSummary> Design(CancellationToken ct) => etabs.RunAsync(s => s.GetDesignSummary(), ct);

    [McpServerTool(Name = "seismic_check", ReadOnly = true, OpenWorld = false)]
    [Description("Earthquake results at a glance: spectrum against static base shear with scale factors, largest story drift and " +
        "largest torsion ratio per case in the loaded direction, as maximum over average and as maximum over minimum displacement, and modal mass. " +
        "Reports values only. It knows no design code, so take limits from the code and pass them in.")]
    public Task<SeismicCheck> Seismic(
        [Description("Static earthquake cases. Leave out to use every linear static case that applies a Quake load pattern")] string[]? staticCases = null,
        [Description("Response spectrum cases. Leave out to use all of them")] string[]? spectrumCases = null,
        [Description("Drift ratio limit, for example 0.004")] double? driftLimit = null,
        [Description("Limit on maximum over AVERAGE displacement")] double? torsionLimit = null,
        [Description("Limit on maximum over MINIMUM displacement. This is the ratio in IS 1893 Part 1:2016 Table 5")] double? torsionMaxOverMinLimit = null,
        CancellationToken ct = default) =>
        etabs.RunAsync(s => s.GetSeismicCheck(new SeismicRequest(staticCases ?? [], spectrumCases ?? [], driftLimit, torsionLimit, torsionMaxOverMinLimit)), ct);

    [McpServerTool(Name = "torsion_diagnosis", ReadOnly = true, OpenWorld = false)]
    [Description("Why a building twists, or why modal mass participation is slow to build up. Gives which modes mix sway and twist, " +
        "the mode reaching 90% mass, and for each direction: the gap between centre of mass and centre of stiffness on every floor, " +
        "how easily the building twists compared with swaying, which wall and column lines carry the load and resist twisting, " +
        "and likely causes with the most effective remedy first. Needs a completed analysis.")]
    public Task<TorsionReport> Torsion(CancellationToken ct) => etabs.RunAsync(s => s.GetTorsionDiagnosis(), ct);

    private static string[] CheckFrames(string[]? frames, string? label, string? story)
    {
        if (string.IsNullOrEmpty(label) != string.IsNullOrEmpty(story)) throw new McpException("label and story go together.");
        frames ??= [];
        if (frames.Length == 0 && string.IsNullOrEmpty(label)) throw new McpException("Give frames, or label and story.");
        if (frames.Length > 50) throw new McpException("Ask for at most 50 frames at a time.");
        return frames;
    }

    private static FrameForces InKilonewtons(FrameForces f)
    {
        if (TableQuery.Kilonewtons(f.ForceUnit) is not { } force || TableQuery.Kilonewtons(f.MomentUnit) is not { } moment) return f;
        return f with
        {
            ForceUnit = force.Units,
            MomentUnit = moment.Units,
            Rows = f.Rows.Select(r => r with
            {
                P = r.P * force.Factor, V2 = r.V2 * force.Factor, V3 = r.V3 * force.Factor,
                T = r.T * moment.Factor, M2 = r.M2 * moment.Factor, M3 = r.M3 * moment.Factor,
            }).ToList(),
        };
    }
}
