using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace EtabsMcp;

public record TableList(int Total, IReadOnlyList<TableInfo> Tables);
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

    public static readonly IReadOnlyDictionary<string, string> ResultTables = new Dictionary<string, string>
    {
        ["base_reactions"] = "Base Reactions",
        ["story_drifts"] = "Story Drifts",
        ["story_forces"] = "Story Forces",
        ["modal_periods"] = "Modal Periods And Frequencies",
        ["modal_mass"] = "Modal Participating Mass Ratios",
    };

    [McpServerTool(Name = "etabs_status", ReadOnly = true, OpenWorld = false)]
    [Description("Check the connection to ETABS: version, open model file, API units, lock state and analysis progress.")]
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
        return new TableList(tables.Count, tables);
    }

    [McpServerTool(Name = "describe_table", ReadOnly = true, OpenWorld = false)]
    [Description("Columns of a table, with description and units.")]
    public async Task<TableDescription> Describe(
        [Description("Exact table name from list_tables")] string table, CancellationToken ct = default) =>
        new(table, await etabs.RunAsync(s => s.GetFields(table), ct));

    [McpServerTool(Name = "read_table", ReadOnly = true, OpenWorld = false)]
    [Description("Read rows from any table, with filters, sorting and paging. Units are given per column.")]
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
        CancellationToken ct = default)
    {
        TableQuery.CheckPaging(offset, limit);
        var data = await etabs.RunAsync(s => s.ReadTable(table, cases), ct);
        return TableQuery.Apply(data, fields, filters, sortBy, descending, sortByAbsolute, offset, limit);
    }

    [McpServerTool(Name = "get_results", ReadOnly = true, OpenWorld = false)]
    [Description("Read a common analysis result. Same options as read_table. Needs a completed analysis.")]
    public Task<TablePage> Results(
        [Description("One of: base_reactions, story_drifts, story_forces, modal_periods, modal_mass")] string result,
        [Description(CasesHelp)] string[]? cases = null,
        [Description("Row filters. A row must match all of them")] RowFilter[]? filters = null,
        [Description("Column to sort by, for example Drift")] string? sortBy = null,
        [Description("Sort largest first")] bool descending = false,
        [Description("Sort by size, ignoring sign. Use with descending to find the governing value")] bool sortByAbsolute = false,
        [Description("Rows to skip. Use nextOffset from the previous page")] int offset = 0,
        [Description("Rows to return, 1 to 1000")] int limit = TableQuery.DefaultLimit,
        CancellationToken ct = default) =>
        ResultTables.TryGetValue(result, out var table)
            ? ReadTable(table, null, filters, cases, sortBy, descending, sortByAbsolute, offset, limit, ct)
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
        CancellationToken ct = default)
    {
        TableQuery.CheckPaging(offset, limit);
        if (cases.Length == 0) throw new McpException("Give at least one load case or combination.");
        if (string.IsNullOrEmpty(label) != string.IsNullOrEmpty(story)) throw new McpException("label and story go together.");
        frames ??= [];
        if (frames.Length == 0 && string.IsNullOrEmpty(label)) throw new McpException("Give frames, or label and story.");
        if (frames.Length > 50) throw new McpException("Ask for at most 50 frames at a time.");

        var forces = await etabs.RunAsync(
            s => s.GetFrameForces(frames, string.IsNullOrEmpty(label) ? null : label, story, cases), ct);
        var page = forces.Rows.Skip(offset).Take(limit).ToList();
        return new FrameForcePage(
            forces.ModelFile, forces.ForceUnit, forces.LengthUnit, forces.MomentUnit, forces.Rows.Count, offset,
            TableQuery.Next(offset, page.Count, forces.Rows.Count), page, forces.Warning);
    }
}
