using ModelContextProtocol;

namespace EtabsMcp.Tests;

public class ServerOptionsTests
{
    [Fact]
    public void Read_only_unless_asked()
    {
        Assert.Equal(ServerLevel.ReadOnly, ServerOptions.Parse([]).Level);
        Assert.Equal(ServerLevel.ReadOnly, ServerOptions.Parse(["--mode", "read-only"]).Level);
        Assert.Equal((ServerLevel.Study, "study"), (ServerOptions.Parse(["--mode", "study"]).Level, ServerOptions.Parse(["--mode", "study"]).Mode));
        var options = ServerOptions.Parse(["--mode", "operate", "--pid", "42"]);
        Assert.Equal((ServerLevel.Operate, "operate", 42), (options.Level, options.Mode, options.ProcessId));
    }

    [Theory]
    [InlineData("--mode", "edit")]
    [InlineData("--mode")]
    [InlineData("--pid", "x")]
    [InlineData("--unlock", "yes")]
    public void Mistakes_stop_the_server(params string[] args) =>
        Assert.Throws<ArgumentException>(() => ServerOptions.Parse(args));
}

public sealed class ModelFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("etabs-mcp-test").FullName;
    private readonly string _model;

    public ModelFileTests() => File.WriteAllText(_model = Path.Combine(_folder, "tower.EDB"), "v1");
    public void Dispose() => Directory.Delete(_folder, true);

    [Theory]
    [InlineData(@"D:\a\tower.$et", @"D:\a\tower.EDB")]
    [InlineData(@"D:\a\tower.EDB", @"D:\a\tower.EDB")]
    [InlineData(@"D:\a\tower.e2k", @"D:\a\tower.EDB")]
    [InlineData(null, "")]
    public void The_text_backup_name_becomes_the_model_name(string? reported, string expected) =>
        Assert.Equal(expected, ModelFiles.Normalise(reported));

    [Fact]
    public void The_caller_must_name_the_open_model()
    {
        ModelFiles.CheckIsOpen(_model, _model.ToUpperInvariant());
        Assert.Throws<McpException>(() => ModelFiles.CheckIsOpen(_model, @"D:\elsewhere\tower.EDB"));
        Assert.Throws<McpException>(() => ModelFiles.CheckIsOpen(_model, "tower.EDB"));
        Assert.Throws<McpException>(() => ModelFiles.CheckIsOpen(Path.Combine(_folder, "unsaved.EDB"), Path.Combine(_folder, "unsaved.EDB")));
    }

    [Fact]
    public void A_new_file_never_replaces_anything()
    {
        var fresh = Path.Combine(_folder, "option 2.EDB");
        Assert.Equal(fresh, ModelFiles.CheckNew(fresh));
        Assert.Throws<McpException>(() => ModelFiles.CheckNew(_model));
        Assert.Throws<McpException>(() => ModelFiles.CheckNew(Path.Combine(_folder, "x", "..", "TOWER.edb")));
        Assert.Throws<McpException>(() => ModelFiles.CheckNew(Path.Combine(_folder, "missing", "a.EDB")));
        Assert.Throws<McpException>(() => ModelFiles.CheckNew(Path.Combine(_folder, "a.txt")));
        Assert.Throws<McpException>(() => ModelFiles.CheckNew("a.EDB"));
        File.WriteAllText(Path.Combine(_folder, "old.Y05"), "results");
        Assert.Throws<McpException>(() => ModelFiles.CheckNew(Path.Combine(_folder, "old.EDB")));
    }

    [Fact]
    public void Backups_are_separate_copies()
    {
        var data = Path.Combine(_folder, "data");
        var first = ModelFiles.BackUp(_model, data);
        File.WriteAllText(_model, "v2");
        Assert.Equal("v1", File.ReadAllText(first));
        ModelFiles.Audit(data, "run_analysis", new { modelFile = _model }, "finished");
        Assert.Contains("run_analysis", File.ReadAllText(Path.Combine(data, "audit.log")));
    }
}

public class JobTests
{
    [Fact]
    public async Task A_job_outlasts_the_timeout_and_other_calls_say_so()
    {
        using var gateway = new EtabsGateway(() => null!, TimeSpan.FromSeconds(0.2), Guid.NewGuid().ToString());
        using var release = new ManualResetEventSlim();
        var job = gateway.StartJob("analysis", _ => { release.Wait(); return 5; });
        await Task.Delay(400);
        Assert.False(job.Work.IsCompleted);
        Assert.Contains("still running", (await Assert.ThrowsAsync<McpException>(() => gateway.RunAsync(_ => 1))).Message);
        Assert.Throws<McpException>(() => gateway.StartJob("analysis", _ => 1));
        release.Set();
        Assert.Equal(5, await job.Work);
        Assert.NotNull(job.Finished);
        Assert.Equal(1, await gateway.RunAsync(_ => 1));
    }

    [Fact]
    public async Task A_failed_job_does_not_block_the_next_call()
    {
        using var gateway = new EtabsGateway(() => null!, TimeSpan.FromSeconds(5), Guid.NewGuid().ToString());
        var job = gateway.StartJob<int>("analysis", _ => throw new McpException("no"));
        await Assert.ThrowsAsync<McpException>(() => job.Work);
        Assert.Equal(1, await gateway.RunAsync(_ => 1));
    }
}
