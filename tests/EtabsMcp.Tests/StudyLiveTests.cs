using System.Security.Cryptography;
using System.Text.Json;
using ETABSv1;
using ModelContextProtocol.Client;
using Xunit.Abstractions;

namespace EtabsMcp.Tests;

/// <summary>
/// Studies options on separate files. ETABS closes and reopens the model, so this only runs on the test copy named in
/// ETABS_MCP_TEST_MODEL. Labels default to the model it was written with; set ETABS_MCP_TEST_COLUMNS to four others.
/// </summary>
[Trait("Category", "Study")]
public sealed class StudyLiveTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly string _file = Environment.GetEnvironmentVariable("ETABS_MCP_TEST_MODEL")
        ?? throw new InvalidOperationException("Set ETABS_MCP_TEST_MODEL to the full path of a test copy that is open in ETABS.");
    // Two columns on one outer line, then two on the opposite one.
    private readonly string[] _columns = (Environment.GetEnvironmentVariable("ETABS_MCP_TEST_COLUMNS") ?? "C25,C26,C21,C20").Split(',');
    private readonly string _data = Directory.CreateTempSubdirectory("etabs-mcp-data").FullName;
    private cSapModel _model = null!;
    private McpClient _client = null!;

    public async Task InitializeAsync()
    {
        _model = TestEtabs.Attach();
        Assert.Equal(_file, ModelFiles.Normalise(_model.GetModelFilename(true)), ignoreCase: true);
        _client = await TestEtabs.StartServer("--mode", "study", "--data", _data);
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        Directory.Delete(_data, true);
    }

    [Fact]
    public async Task Compares_options_and_leaves_the_model_alone()
    {
        // Analysed and designed, as a model in use would be.
        _model.Analyze.SetRunCaseFlag("", true, true);
        Assert.Equal(0, _model.Analyze.RunAnalysis());
        Assert.Equal(0, _model.DesignConcrete.StartDesign());
        var (hash, state) = (Hash(), State());
        var progress = await Call("study_options", new()
        {
            ["modelFile"] = _file,
            ["studyOptions"] = new StudyOption[]
            {
                new("deeper columns", [new("set_section", [_columns[2], _columns[3]], Depth: 1200, Width: 380)]),
                new("outer walls", [new("add_wall", [_columns[0], _columns[1]]), new("add_wall", [_columns[2], _columns[3]], Thickness: 250)]),
            },
        });
        for (var i = 0; i < 12 && progress.GetProperty("state").GetString() == "running"; i++)
            progress = await Call("study_status", new() { ["waitSeconds"] = 30 });
        output.WriteLine(progress.GetRawText());
        Assert.Equal("finished", progress.GetProperty("state").GetString());

        Assert.Equal(hash, Hash());
        Assert.Equal(state, State());
        var notes = progress.GetProperty("result").GetProperty("notes").GetRawText();
        Assert.Equal(!_model.DesignConcrete.GetResultsAvailable(), notes.Contains("without its concrete design results"));
        var results = progress.GetProperty("result").GetProperty("results").EnumerateArray().ToList();
        Assert.Equal(["now", "deeper columns", "outer walls"], results.Select(r => r.GetProperty("option").GetString()));
        Assert.All(results, r => Assert.Equal(JsonValueKind.Null, r.GetProperty("error").ValueKind));
        Assert.All(results, r => Assert.True(File.Exists(r.GetProperty("file").GetString())));
        // A new section keeps the reinforcement settings of the one it was copied from.
        var text = File.ReadAllLines(Path.ChangeExtension(results[1].GetProperty("file").GetString()!, ".$et"));
        var copied = Assert.Single(text, l => l.TrimStart().StartsWith("CONCRETESECTION") && l.Contains("_380x1200\""));
        Assert.Contains(text, l => l == copied.Replace("_380x1200\"", "\""));
        // Walls on both outer lines must cut the twist much more than deeper columns do.
        double Twist(int i) => results[i].GetProperty("swayModes").EnumerateArray().Single(m => m.GetProperty("direction").GetString() == "Y").GetProperty("twist").GetDouble();
        Assert.True(Twist(2) < Twist(0) / 2 && Twist(2) < Twist(1) / 2, $"{Twist(0)} {Twist(1)} {Twist(2)}");
        Assert.Contains("study_options", File.ReadAllText(Path.Combine(_data, "audit.log")));
    }

    [Fact]
    public async Task Resizes_beams_and_existing_walls()
    {
        var hash = Hash();
        // Any rectangular beam, and the section of any wall.
        int n = 0;
        string[] names = [], labels = [], stories = [];
        _model.FrameObj.GetLabelNameList(ref n, ref names, ref labels, ref stories);
        string beam = "", story = "", section = "", wall = "";
        double depth = 0, width = 0;
        for (var i = 0; i < n && beam == ""; i++)
        {
            string auto = "", file = "", material = "", notes = "", guid = "";
            int color = 0;
            eFrameDesignOrientation kind = default;
            _model.FrameObj.GetDesignOrientation(names[i], ref kind);
            _model.FrameObj.GetSection(names[i], ref section, ref auto);
            if (kind == eFrameDesignOrientation.Beam && _model.PropFrame.GetRectangle(section, ref file, ref material, ref depth, ref width, ref color, ref notes, ref guid) == 0)
                (beam, story) = (labels[i], stories[i]);
        }
        _model.AreaObj.GetNameList(ref n, ref names);
        foreach (var area in names)
        {
            eAreaDesignOrientation kind = default;
            _model.AreaObj.GetDesignOrientation(area, ref kind);
            if (kind == eAreaDesignOrientation.Wall && wall == "") _model.AreaObj.GetProperty(area, ref wall);
        }
        Assert.True(beam != "" && wall != "");

        var progress = await Call("study_options", new()
        {
            ["modelFile"] = _file,
            ["studyOptions"] = new StudyOption[]
            {
                new("resized", [new("set_section", [beam], [story], Depth: depth + 150, Width: width), new("set_wall_thickness", Section: wall, Thickness: 325)]),
            },
        });
        for (var i = 0; i < 12 && progress.GetProperty("state").GetString() == "running"; i++)
            progress = await Call("study_status", new() { ["waitSeconds"] = 30 });
        var results = progress.GetProperty("result").GetProperty("results").EnumerateArray().ToList();
        output.WriteLine(results[1].GetProperty("changes").GetRawText());
        Assert.All(results, r => Assert.Equal(JsonValueKind.Null, r.GetProperty("error").ValueKind));
        Assert.Equal(hash, Hash());

        string[] Text(int i) => File.ReadAllLines(Path.ChangeExtension(results[i].GetProperty("file").GetString()!, ".$et"));
        var (before, after) = (Text(0), Text(1));
        var suffix = $"_{width:0.###}x{depth + 150:0.###}\"";
        var copied = Assert.Single(after, l => l.TrimStart().StartsWith("CONCRETESECTION") && l.Contains(section + suffix));
        Assert.Contains(before, l => l == copied.Replace(suffix, "\""));
        // One beam moved to the new section, and every wall that had the old one.
        static int Assigned(string[] text, string kind, string name) => text.Count(l => l.TrimStart().StartsWith(kind) && l.Contains($"\"{name}\""));
        Assert.Equal(1, Assigned(after, "LINEASSIGN", section + suffix.TrimEnd('"')));
        Assert.True(Assigned(before, "AREAASSIGN", wall) > 0);
        Assert.Equal(Assigned(before, "AREAASSIGN", wall), Assigned(after, "AREAASSIGN", wall + "_325"));
        Assert.Equal(0, Assigned(after, "AREAASSIGN", wall));
        double Period(int i) => results[i].GetProperty("swayModes")[1].GetProperty("period").GetDouble();
        Assert.True(Period(1) < Period(0), $"{Period(0)} {Period(1)}");
    }

    [Fact]
    public async Task Refuses_mistakes_and_unsaved_changes_without_closing_the_model()
    {
        var hash = Hash();
        StudyOption[] good = [new("a", [new("add_wall", [_columns[0], _columns[1]])])];
        await Refused("Refused", @"D:\other\model.EDB", good);
        await Refused("No column or beam", _file, [new("a", [new("set_section", ["C9999"], Depth: 1200, Width: 380)])]);
        await Refused("No story", _file, [new("a", [new("set_section", [_columns[0]], ["No such story"], Depth: 1200, Width: 380)])]);
        await Refused("No frame section", _file, [new("a", [new("set_section", [_columns[0]], Section: "no such section")])]);
        await Refused("Check the unit", _file, [new("a", [new("set_section", [_columns[0]], Depth: 1.2, Width: 0.38)])]);
        try
        {
            Assert.Equal(0, _model.SetModelIsLocked(false));
            Assert.Equal(0, _model.PropFrame.SetRectangle("UNSAVED", "M40", 500, 300));
            await Refused("unsaved changes", _file, good);
            // Still open, with the change in it.
            string file = "", material = "", notes = "", guid = "";
            double depth = 0, width = 0;
            int color = 0;
            Assert.Equal(0, _model.PropFrame.GetRectangle("UNSAVED", ref file, ref material, ref depth, ref width, ref color, ref notes, ref guid));
        }
        finally { Assert.Equal(0, _model.File.OpenFile(_file)); }
        Assert.Equal(hash, Hash());
        Assert.False(Directory.Exists(Path.Combine(_data, "studies")));

        async Task Refused(string expected, string model, StudyOption[] options)
        {
            var (failed, text) = await TestEtabs.CallTool(_client, "study_options", new() { ["modelFile"] = model, ["studyOptions"] = options });
            Assert.True(failed, text);
            Assert.Contains(expected, text);
        }
    }

    [Fact]
    public async Task Study_mode_cannot_run_or_save_the_users_model()
    {
        var tools = (await _client.ListToolsAsync()).Select(t => t.Name).ToList();
        Assert.Contains("study_options", tools);
        Assert.DoesNotContain("run_analysis", tools);
        Assert.DoesNotContain("save_model_as", tools);
    }

    private async Task<JsonElement> Call(string tool, Dictionary<string, object?> args)
    {
        var (failed, text) = await TestEtabs.CallTool(_client, tool, args);
        Assert.False(failed, text);
        return JsonDocument.Parse(text).RootElement;
    }

    private string Hash()
    {
        using var stream = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>Open file, lock, finished cases and the display selection.</summary>
    private string State()
    {
        int n = 0, cases = 0, combos = 0;
        string[] names = [], shownCases = [], shownCombos = [];
        int[] status = [];
        _model.Analyze.GetCaseStatus(ref n, ref names, ref status);
        _model.DatabaseTables.GetLoadCasesSelectedForDisplay(ref cases, ref shownCases);
        _model.DatabaseTables.GetLoadCombinationsSelectedForDisplay(ref combos, ref shownCombos);
        return $"{ModelFiles.Normalise(_model.GetModelFilename(true))} {_model.GetModelIsLocked()} {status.Count(s => s == 4)} " +
            $"{string.Join(",", cases == 0 ? [] : shownCases)} {string.Join(",", combos == 0 ? [] : shownCombos)}";
    }
}
