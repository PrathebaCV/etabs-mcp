using System.Security.Cryptography;
using System.Text.Json;
using ETABSv1;
using ModelContextProtocol.Client;
using Xunit.Abstractions;

namespace EtabsMcp.Tests;

/// <summary>
/// Runs the analysis and saves files, so it only touches the model named in ETABS_MCP_TEST_MODEL.
/// Use a copy, never a live project.
/// </summary>
[Trait("Category", "Operate")]
public sealed class OperateLiveTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly string _file = Environment.GetEnvironmentVariable("ETABS_MCP_TEST_MODEL")
        ?? throw new InvalidOperationException("Set ETABS_MCP_TEST_MODEL to the full path of a test copy that is open in ETABS.");
    private readonly string _data = Directory.CreateTempSubdirectory("etabs-mcp-data").FullName;
    private cSapModel _model = null!;
    private McpClient _client = null!;

    public async Task InitializeAsync()
    {
        _model = TestEtabs.Attach();
        Assert.Equal(_file, ModelFiles.Normalise(_model.GetModelFilename(true)), ignoreCase: true);
        _client = await TestEtabs.StartServer("--mode", "operate", "--data", _data);
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        Directory.Delete(_data, true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Runs_in_the_background_after_a_backup(bool oneCase)
    {
        const string loadCase = "Dead";
        var cases = oneCase ? new[] { loadCase } : null;
        // Unlocking clears the results. DeleteResults reports success but leaves them in place.
        Assert.Equal(0, _model.SetModelIsLocked(false));
        Assert.NotEqual(4, Status(loadCase));
        var flags = Flags();
        var before = Hash(_file);

        var progress = await Call("run_analysis", new() { ["modelFile"] = _file, ["cases"] = cases });
        output.WriteLine(progress.GetRawText());
        if (progress.GetProperty("state").GetString() == "running")
        {
            var (failed, text) = await TestEtabs.CallTool(_client, "etabs_status");
            Assert.True(failed);
            Assert.Contains("still running", text);
        }
        for (var i = 0; i < 10 && progress.GetProperty("state").GetString() == "running"; i++)
            progress = await Call("analysis_status", new() { ["waitSeconds"] = 30 });

        output.WriteLine(progress.GetRawText());
        Assert.Equal("finished", progress.GetProperty("state").GetString());
        var result = progress.GetProperty("result");
        Assert.True(result.GetProperty("ran").GetBoolean());
        Assert.Equal(4, Status(loadCase));
        Assert.Equal(before, Hash(result.GetProperty("backup").GetString()!));
        var after = Flags();
        Assert.All(flags.Where(f => after.ContainsKey(f.Key)), f => Assert.Equal(f.Value, after[f.Key]));
        Assert.Contains("run_analysis", File.ReadAllText(Path.Combine(_data, "audit.log")));

        // The case now has results, so asking again must not run or save anything.
        var saved = File.GetLastWriteTimeUtc(_file);
        var again = await Call("run_analysis", new() { ["modelFile"] = _file, ["cases"] = cases });
        Assert.False(again.GetProperty("result").GetProperty("ran").GetBoolean());
        Assert.Equal(saved, File.GetLastWriteTimeUtc(_file));
    }

    [Fact]
    public async Task Saves_a_new_file_and_leaves_the_original_alone()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(_file)!, "save-test-" + Guid.NewGuid().ToString("N"))).FullName;
        var target = Path.Combine(folder, "option 2.EDB");
        var before = Hash(_file);
        try
        {
            var result = await Call("save_model_as", new() { ["modelFile"] = _file, ["newFile"] = target });
            output.WriteLine(result.GetRawText());
            Assert.True(File.Exists(target));
            Assert.Equal(before, Hash(_file));
            var status = await Call("etabs_status");
            Assert.Equal(target, status.GetProperty("modelFile").GetString());
            Assert.Equal("operate", status.GetProperty("serverMode").GetString());

            var (failed, text) = await TestEtabs.CallTool(_client, "save_model_as", new() { ["modelFile"] = target, ["newFile"] = _file });
            Assert.True(failed);
            Assert.Contains("already exists", text);
        }
        finally
        {
            Assert.Equal(0, _model.File.OpenFile(_file));
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task Refuses_the_wrong_model_combinations_and_unknown_cases()
    {
        var before = Hash(_file);
        int n = 0;
        string[] combos = [];
        _model.RespCombo.GetNameList(ref n, ref combos);
        foreach (var (args, expected) in new (Dictionary<string, object?>, string)[]
        {
            (new() { ["modelFile"] = @"D:\other\model.EDB" }, "Refused"),
            (new() { ["modelFile"] = _file, ["cases"] = new[] { combos[0] } }, "combinations are not run"),
            (new() { ["modelFile"] = _file, ["cases"] = new[] { "no such case" } }, "Unknown load case"),
        })
        {
            var (failed, text) = await TestEtabs.CallTool(_client, "run_analysis", args);
            Assert.True(failed);
            Assert.Contains(expected, text);
        }
        Assert.Equal(before, Hash(_file));
        Assert.False(Directory.Exists(Path.Combine(_data, "backups")));
    }

    private async Task<JsonElement> Call(string tool, Dictionary<string, object?>? args = null)
    {
        var (failed, text) = await TestEtabs.CallTool(_client, tool, args);
        Assert.False(failed, text);
        return JsonDocument.Parse(text).RootElement;
    }

    private static string Hash(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private int Status(string loadCase)
    {
        int n = 0;
        string[] names = [];
        int[] status = [];
        _model.Analyze.GetCaseStatus(ref n, ref names, ref status);
        return status[Array.IndexOf(names, loadCase)];
    }

    private Dictionary<string, bool> Flags()
    {
        int n = 0;
        string[] names = [];
        bool[] run = [];
        _model.Analyze.GetRunCaseFlag(ref n, ref names, ref run);
        return names.Zip(run).ToDictionary(x => x.First, x => x.Second);
    }
}
