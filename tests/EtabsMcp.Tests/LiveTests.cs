using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using ETABSv1;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit.Abstractions;

namespace EtabsMcp.Tests;

/// <summary>
/// Starts the real server and talks MCP to it. Needs ETABS open with an analysed model.
/// Expected values come from a separate, direct API connection.
/// </summary>
[Trait("Category", "Live")]
public sealed class LiveTests(ITestOutputHelper output) : IAsyncLifetime
{
    private static readonly string[] ToolNames =
    [
        "describe_table", "etabs_status", "get_frame_forces", "get_results",
        "list_loads", "list_tables", "model_summary", "read_table",
    ];

    private readonly cSapModel _model = ((cHelper)new Helper()).GetObject("CSI.ETABS.API.ETABSObject").SapModel;
    private McpClient _client = null!;

    public async Task InitializeAsync() => _client = await McpClient.CreateAsync(new StdioClientTransport(new()
    {
        Name = "etabs",
        Command = Path.Combine(AppContext.BaseDirectory, "etabs-mcp.exe"),
    }));

    public async Task DisposeAsync() => await _client.DisposeAsync();

    [Fact]
    public async Task Exposes_only_the_read_only_tools()
    {
        var tools = await _client.ListToolsAsync();
        Assert.Equal(ToolNames, tools.Select(t => t.Name).Order());
        Assert.All(tools, t => Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint));
    }

    [Fact]
    public async Task Status_and_summary_match_the_api()
    {
        var status = await Call("etabs_status");
        Assert.Equal(_model.GetModelFilename(true), status.GetProperty("modelFile").GetString());
        Assert.Equal(_model.GetModelIsLocked(), status.GetProperty("modelLocked").GetBoolean());

        var summary = await Call("model_summary");
        int n = 0;
        string[] names = [];
        _model.FrameObj.GetNameList(ref n, ref names);
        Assert.Equal(n, summary.GetProperty("frames").GetInt32());
        foreach (var story in summary.GetProperty("stories").EnumerateArray())
        {
            double elevation = 0;
            _model.Story.GetElevation(story.GetProperty("name").GetString()!, ref elevation);
            Assert.Equal(elevation, story.GetProperty("elevation").GetDouble(), 6);
        }
    }

    [Fact]
    public async Task Loads_match_the_api()
    {
        var loads = await Call("list_loads");
        int n = 0;
        string[] names = [];
        _model.RespCombo.GetNameList(ref n, ref names);
        Assert.Equal(names, loads.GetProperty("combinations").EnumerateArray().Select(c => c.GetProperty("name").GetString()));
        Assert.Equal(FinishedCases().Count, loads.GetProperty("cases").EnumerateArray()
            .Count(c => c.GetProperty("status").GetString() == "finished"));
    }

    [Fact]
    public async Task Modal_periods_match_the_results_api()
    {
        var setup = _model.Results.Setup;
        var page = await Call("get_results", new() { ["result"] = "modal_periods" });
        var rows = Rows(page);
        Assert.NotEmpty(rows);

        var before = OutputSelection();
        var (displayCases, displayCombos) = DisplaySelection();
        try
        {
            setup.DeselectAllCasesAndCombosForOutput();
            foreach (var c in rows.Select(r => r["Case"]).Distinct()) setup.SetCaseSelectedForOutput(c, true);
            int n = 0;
            string[] cases = [], steps = [];
            double[] num = [], period = [], f = [], cf = [], ev = [];
            Assert.Equal(0, _model.Results.ModalPeriod(ref n, ref cases, ref steps, ref num, ref period, ref f, ref cf, ref ev));
            Assert.Equal(n, rows.Count);
            for (var i = 0; i < n; i++) Close(period[i], Num(rows[i]["Period"]), 0, 0.00051); // tables show 3 decimals
        }
        finally
        {
            RestoreOutput(before);
            _model.DatabaseTables.SetLoadCasesSelectedForDisplay(ref displayCases);
            _model.DatabaseTables.SetLoadCombinationsSelectedForDisplay(ref displayCombos);
        }
    }

    [Fact]
    public async Task Frame_forces_match_the_element_force_table_and_selections_are_restored()
    {
        var loadCase = FinishedCases().First(c => IsStatic(c));
        var (frame, label, story) = FirstFrameWithForces(loadCase, out var table);
        var before = (OutputSelection(), DisplaySelection());

        var forces = await Call("get_frame_forces", new() { ["cases"] = new[] { loadCase }, ["frames"] = new[] { frame } });
        AssertUnchanged();
        var page = await Call("read_table", new()
        {
            ["table"] = table, ["cases"] = new[] { loadCase }, ["limit"] = 1000,
            ["filters"] = new[] { new { field = "UniqueName", op = "eq", value = frame } },
        });
        output.WriteLine($"table={table} units={page.GetProperty("units").GetRawText()} api={forces.GetProperty("momentUnit")}");

        AssertUnchanged();
        void AssertUnchanged()
        {
            var after = (OutputSelection(), DisplaySelection());
            Assert.Equal(before.Item1, after.Item1);
            Assert.Equal(before.Item2.Cases, after.Item2.Cases);
            Assert.Equal(before.Item2.Combos, after.Item2.Combos);
        }

        var expected = Rows(page);
        var actual = forces.GetProperty("rows").EnumerateArray().ToList();
        Assert.NotEmpty(actual);
        Assert.Equal(expected.Count, actual.Count);
        var units = page.GetProperty("units");
        for (var i = 0; i < actual.Count; i++)
        {
            Assert.Equal(loadCase, expected[i]["OutputCase"]);
            foreach (var (api, column) in new[] { ("p", "P"), ("v2", "V2"), ("v3", "V3"), ("t", "T"), ("m2", "M2"), ("m3", "M3") })
                Close(actual[i].GetProperty(api).GetDouble() * Si(forces.GetProperty(api[0] is 'p' or 'v' ? "forceUnit" : "momentUnit").GetString()!),
                    Num(expected[i][column]) * Si(units.GetProperty(column).GetString()!), 1e-3, 1.0);
        }

        var byLabel = await Call("get_frame_forces",
            new() { ["cases"] = new[] { loadCase }, ["label"] = label, ["story"] = story });
        Assert.Equal(forces.GetProperty("rows").GetRawText(), byLabel.GetProperty("rows").GetRawText());
    }

    [Fact]
    public async Task Choosing_a_combination_limits_results_to_it()
    {
        int n = 0;
        string[] names = [];
        _model.RespCombo.GetNameList(ref n, ref names);
        var before = DisplaySelection();
        var page = await Call("get_results", new()
        {
            ["result"] = "story_drifts", ["cases"] = new[] { names[0].ToLowerInvariant() },
            ["sortBy"] = "Drift", ["descending"] = true, ["sortByAbsolute"] = true, ["limit"] = 1000,
        });
        var rows = Rows(page);
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Equal(names[0], r["OutputCase"]));
        Assert.Equal(rows.Max(r => Math.Abs(Num(r["Drift"]))), Math.Abs(Num(rows[0]["Drift"])));
        var after = DisplaySelection();
        Assert.Equal(before.Cases, after.Cases);
        Assert.Equal(before.Combos, after.Combos);
    }

    [Theory]
    [InlineData("base_reactions")]
    [InlineData("story_drifts")]
    [InlineData("story_forces")]
    [InlineData("modal_periods")]
    [InlineData("modal_mass")]
    public async Task Every_result_shortcut_returns_rows(string result)
    {
        var watch = Stopwatch.StartNew();
        var page = await Call("get_results", new() { ["result"] = result, ["limit"] = 2 });
        output.WriteLine($"{watch.ElapsedMilliseconds} ms {page.GetRawText()}");
        Assert.NotEmpty(Rows(page));
    }

    [Fact]
    public async Task Tables_can_be_searched_and_described()
    {
        var list = await Call("list_tables", new() { ["search"] = "story def" });
        Assert.Contains(list.GetProperty("tables").EnumerateArray(), t => t.GetProperty("name").GetString() == "Story Definitions");
        var fields = await Call("describe_table", new() { ["table"] = "Story Definitions" });
        output.WriteLine(fields.GetRawText());
        Assert.Contains(fields.GetProperty("fields").EnumerateArray(),
            f => f.GetProperty("name").GetString() == "Height" && f.GetProperty("units").GetString() != "");
    }

    [Fact]
    public async Task Mistakes_give_useful_errors()
    {
        Assert.Contains("Story Drifts", await Error("read_table", new() { ["table"] = "Story Drift Values" }));
        Assert.Contains("Unknown load case", await Error("read_table",
            new() { ["table"] = "Story Drifts", ["cases"] = new[] { "no such case" } }));
        Assert.Contains("unique name", await Error("get_frame_forces",
            new() { ["cases"] = new[] { FinishedCases()[0] }, ["frames"] = new[] { "no-such-frame" } }));
        Assert.Contains("base_reactions", await Error("get_results", new() { ["result"] = "nope" }));
    }

    private async Task<JsonElement> Call(string tool, Dictionary<string, object?>? args = null)
    {
        var result = await _client.CallToolAsync(tool, args);
        var text = string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
        Assert.False(result.IsError ?? false, text);
        return JsonDocument.Parse(text).RootElement;
    }

    private async Task<string> Error(string tool, Dictionary<string, object?> args)
    {
        var result = await _client.CallToolAsync(tool, args);
        Assert.True(result.IsError);
        var text = string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
        output.WriteLine(text);
        return text;
    }

    private static List<Dictionary<string, string>> Rows(JsonElement page)
    {
        var columns = page.GetProperty("columns").EnumerateArray().Select(c => c.GetString()!).ToList();
        return page.GetProperty("rows").EnumerateArray()
            .Select(r => columns.Zip(r.EnumerateArray(), (c, v) => (c, v: v.GetString() ?? "")).ToDictionary(x => x.c, x => x.v))
            .ToList();
    }

    private static double Num(string text) => double.Parse(text, CultureInfo.InvariantCulture);

    private static void Close(double expected, double actual, double relative, double absolute = 1e-9) =>
        Assert.True(Math.Abs(expected - actual) <= Math.Max(absolute, Math.Abs(expected) * relative), $"{expected} vs {actual}");

    /// <summary>Factor from units such as kN-m to newtons and metres.</summary>
    private static double Si(string unit) => unit.Split('-', '·', '*').Aggregate(1.0, (f, u) => f * u.Trim() switch
    {
        "N" or "m" => 1,
        "kN" => 1000,
        "mm" => 0.001,
        "cm" => 0.01,
        _ => throw new NotSupportedException($"Unit '{unit}'"),
    });

    private List<string> FinishedCases()
    {
        int n = 0;
        string[] names = [];
        int[] status = [];
        _model.Analyze.GetCaseStatus(ref n, ref names, ref status);
        return names.Where((_, i) => status[i] == 4).ToList();
    }

    private bool IsStatic(string name)
    {
        eLoadCaseType type = default;
        int sub = 0;
        _model.LoadCases.GetTypeOAPI(name, ref type, ref sub);
        return type == eLoadCaseType.LinearStatic && !name.StartsWith('~');
    }

    private (string Frame, string Label, string Story) FirstFrameWithForces(string loadCase, out string table)
    {
        int n = 0;
        string[] names = [];
        _model.FrameObj.GetNameList(ref n, ref names);
        foreach (var name in names)
        {
            eFrameDesignOrientation orientation = default;
            _model.FrameObj.GetDesignOrientation(name, ref orientation);
            if (orientation is not (eFrameDesignOrientation.Beam or eFrameDesignOrientation.Column)) continue;
            string label = "", story = "";
            _model.FrameObj.GetLabelFromName(name, ref label, ref story);
            table = orientation == eFrameDesignOrientation.Beam ? "Element Forces - Beams" : "Element Forces - Columns";
            return (name, label, story);
        }
        throw new InvalidOperationException("The model has no beams or columns.");
    }

    private List<string> OutputSelection()
    {
        int n = 0;
        string[] cases = [], combos = [];
        _model.LoadCases.GetNameList(ref n, ref cases);
        _model.RespCombo.GetNameList(ref n, ref combos);
        var on = false;
        return cases.Where(c => { _model.Results.Setup.GetCaseSelectedForOutput(c, ref on); return on; }).Select(c => "case:" + c)
            .Concat(combos.Where(c => { _model.Results.Setup.GetComboSelectedForOutput(c, ref on); return on; }).Select(c => "combo:" + c))
            .ToList();
    }

    private void RestoreOutput(List<string> selection)
    {
        _model.Results.Setup.DeselectAllCasesAndCombosForOutput();
        foreach (var s in selection)
            if (s.StartsWith("case:")) _model.Results.Setup.SetCaseSelectedForOutput(s[5..], true);
            else _model.Results.Setup.SetComboSelectedForOutput(s[6..], true);
    }

    private (string[] Cases, string[] Combos) DisplaySelection()
    {
        int a = 0, b = 0;
        string[] cases = [], combos = [];
        _model.DatabaseTables.GetLoadCasesSelectedForDisplay(ref a, ref cases);
        _model.DatabaseTables.GetLoadCombinationsSelectedForDisplay(ref b, ref combos);
        output.WriteLine($"display selection: {a} cases, {b} combos");
        return (a == 0 ? [] : cases, b == 0 ? [] : combos);
    }
}
