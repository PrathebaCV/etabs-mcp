using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace EtabsMcp;

public record AnalysisProgress(string State, DateTime Started, double Seconds, AnalysisResult? Result, string? Error);

/// <summary>Tools that run or save. Only registered when the server is started with --mode operate.</summary>
[McpServerToolType]
public sealed class OperateTools(EtabsGateway etabs, ServerOptions options)
{
    private const string FileHelp = "Full path of the open model, exactly as etabs_status gives it. The call is refused if another model is open";

    [McpServerTool(Name = "run_analysis", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("Run the analysis in ETABS. This also saves the open model file, after a backup. It never unlocks the model. " +
        "Returns at once if the run takes long: then call analysis_status until it has finished. " +
        "Tell the user which model and cases will run before calling this.")]
    public async Task<AnalysisProgress> Run(
        [Description(FileHelp)] string modelFile,
        [Description("Load cases to run. Leave out to run the cases set to run in ETABS")] string[]? cases = null)
    {
        etabs.StartJob("analysis", s =>
        {
            object arguments = new { modelFile, cases };
            try
            {
                var result = s.RunAnalysis(modelFile, cases ?? []);
                ModelFiles.Audit(options.DataFolder, "run_analysis", arguments, result.Ran ? $"finished, backup {result.Backup}" : "nothing to run");
                return result;
            }
            catch (Exception e)
            {
                ModelFiles.Audit(options.DataFolder, "run_analysis", arguments, $"failed: {e.Message}");
                throw;
            }
        });
        var progress = await Status(20);
        // A refusal or quick failure should look like one, not like a finished call.
        return progress.Error is { } error ? throw new McpException(error) : progress;
    }

    [McpServerTool(Name = "analysis_status", ReadOnly = true, OpenWorld = false)]
    [Description("Progress of the analysis started by run_analysis: running, finished or failed. Waits for it to end, up to waitSeconds.")]
    public async Task<AnalysisProgress> Status(
        [Description("Longest time to wait, 0 to 50 seconds")] int waitSeconds = 30, CancellationToken ct = default)
    {
        if (waitSeconds is < 0 or > 50) throw new McpException("waitSeconds must be between 0 and 50.");
        var job = etabs.LastJob ?? throw new McpException("No analysis has been started from this session.");
        await Task.WhenAny(job.Work, Task.Delay(TimeSpan.FromSeconds(waitSeconds), ct));
        ct.ThrowIfCancellationRequested();
        var seconds = Math.Round(((job.Finished ?? DateTime.Now) - job.Started).TotalSeconds, 1);
        if (!job.Work.IsCompleted) return new AnalysisProgress("running", job.Started, seconds, null, null);
        return job.Work.IsFaulted
            ? new AnalysisProgress("failed", job.Started, seconds, null, job.Work.Exception!.GetBaseException().Message)
            : new AnalysisProgress("finished", job.Started, seconds, (AnalysisResult)job.Work.Result!, null);
    }

    [McpServerTool(Name = "save_model_as", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Save the open model to a new file. Never overwrites. Afterwards ETABS has the new file open, without analysis results. " +
        "Tell the user this before calling it.")]
    public Task<SaveResult> SaveAs(
        [Description(FileHelp)] string modelFile,
        [Description("Full path of the new file, ending in .EDB. The folder must exist and the name must be unused")] string newFile,
        CancellationToken ct = default) =>
        etabs.RunAsync(s =>
        {
            object arguments = new { modelFile, newFile };
            try
            {
                var result = s.SaveModelAs(modelFile, newFile);
                ModelFiles.Audit(options.DataFolder, "save_model_as", arguments, "saved");
                return result;
            }
            catch (Exception e)
            {
                ModelFiles.Audit(options.DataFolder, "save_model_as", arguments, $"failed: {e.Message}");
                throw;
            }
        }, ct);
}
