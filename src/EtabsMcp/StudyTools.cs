using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace EtabsMcp;

/// <summary>Tools that try changes on separate files. Registered with --mode study or operate.</summary>
[McpServerToolType]
public sealed class StudyTools(EtabsGateway etabs, ServerOptions options)
{
    [McpServerTool(Name = "study_options", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Try structural changes on separate copies of the model, run the analysis for each and compare: periods, twist, modal mass, " +
        "torsion ratios, drifts and base shear. The present model is always included, as 'now'. The user's file is not changed, but ETABS closes " +
        "it during the study and reopens it after. Refused if the model has unsaved changes. Concrete design results may have to be run again afterwards. Takes about as long as one analysis per option. " +
        "Tell the user the options and this before calling. Returns at once if it takes long: then call study_status until it has finished.")]
    public async Task<JobProgress<StudyReport>> Study(
        [Description("Full path of the open model, exactly as etabs_status gives it. The call is refused if another model is open")] string modelFile,
        [Description("One to six options to compare")] StudyOption[] studyOptions)
    {
        etabs.StartJob("study", s =>
        {
            object arguments = new { modelFile, studyOptions };
            try
            {
                var report = s.RunStudy(modelFile, studyOptions, step => etabs.Report(step));
                ModelFiles.Audit(options.DataFolder, "study_options", arguments, $"finished, files in {report.Folder}");
                return report;
            }
            catch (Exception e)
            {
                ModelFiles.Audit(options.DataFolder, "study_options", arguments, $"failed: {e.Message}");
                throw;
            }
        });
        var progress = await Status(20);
        return progress.Error is { } error ? throw new McpException(error) : progress;
    }

    [McpServerTool(Name = "study_status", ReadOnly = true, OpenWorld = false)]
    [Description("Progress of the study started by study_options: running, finished or failed. Waits for it to end, up to waitSeconds.")]
    public Task<JobProgress<StudyReport>> Status(
        [Description("Longest time to wait, 0 to 50 seconds")] int waitSeconds = 30, CancellationToken ct = default) =>
        etabs.WaitForJob<StudyReport>("study", waitSeconds, ct);
}
