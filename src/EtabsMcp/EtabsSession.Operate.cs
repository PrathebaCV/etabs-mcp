using System.Diagnostics;
using ETABSv1;
using ModelContextProtocol;

namespace EtabsMcp;

/// <summary>Running the analysis and saving to a new file. Only reachable in operate mode.</summary>
public sealed partial class EtabsSession
{
    public AnalysisResult RunAnalysis(string modelFile, IReadOnlyList<string> cases)
    {
        CheckMay(ServerLevel.Operate, modelFile);
        var before = RunFlags();
        string[] requested;
        if (cases.Count == 0) requested = before.Where(f => f.Value).Select(f => f.Key).ToArray();
        else
        {
            var (loadCases, combos) = Resolve(cases);
            if (combos.Length > 0)
                throw new McpException($"{string.Join(", ", combos)}: combinations are not run. Name the load cases they use.");
            requested = loadCases;
        }
        if (requested.Length == 0) throw new McpException("No load case is set to run in ETABS. Name the cases to run.");

        // A spectrum case cannot finish without its modal case.
        var toRun = requested.Concat(requested.Where(c => CaseType(c) == eLoadCaseType.ResponseSpectrum).Select(ModalCaseOf)).Distinct().ToArray();
        var status = CaseStatus();
        if (toRun.All(c => status.GetValueOrDefault(c) == 4))
            return new AnalysisResult(ModelFile, false, 0, toRun.ToDictionary(c => c, _ => "finished"), null,
                ["Every requested case already has results, so nothing was run."]);

        // ETABS saves the model file as part of a run, so keep what was on disk.
        var backup = ModelFiles.BackUp(ModelFile, _options.DataFolder);
        var notes = new List<string> { "Running an analysis also saves the model file. The backup is the file as it was before." };
        var watch = Stopwatch.StartNew();
        int result;
        try
        {
            result = RunOnly(toRun);
        }
        finally
        {
            // ETABS adds and removes its own cases (named ~) during a run, so only restore those still there.
            var now = RunFlags();
            var failed = before.Where(f => now.TryGetValue(f.Key, out var run) && run != f.Value)
                .Count(f => _model.Analyze.SetRunCaseFlag(f.Key, f.Value, false) != 0);
            if (failed > 0) notes.Add("Some cases could not be put back to their earlier run or do-not-run setting. Check Set Load Cases To Run in ETABS.");
        }

        status = CaseStatus();
        var outcome = toRun.ToDictionary(c => c, c => StatusName(status.GetValueOrDefault(c)));
        if (result != 0 || outcome.Values.Any(s => s != "finished"))
            throw new McpException(
                $"The analysis did not finish (return code {result}). " +
                $"{string.Join(", ", outcome.Select(o => $"{o.Key}: {o.Value}"))}. Look at the analysis messages in ETABS. " +
                $"The model as it was before is at {backup}");
        return new AnalysisResult(ModelFile, true, Math.Round(watch.Elapsed.TotalSeconds, 1), outcome, backup, notes);
    }

    public SaveResult SaveModelAs(string modelFile, string newFile)
    {
        CheckMay(ServerLevel.Operate, modelFile);
        var original = ModelFile;
        var target = ModelFiles.CheckNew(newFile);
        Check(_model.File.Save(target), $"save to '{target}'");
        if (!File.Exists(target)) throw new McpException($"ETABS reported success but '{target}' was not created.");
        return new SaveResult(original, target,
        [
            "ETABS now has the new file open. The original stays on disk as last saved.",
            "Changes that were not saved before are only in the new file.",
            "The new file has no analysis results. Run the analysis if you need them.",
        ]);
    }

    private void CheckMay(ServerLevel needed, string modelFile)
    {
        if (_options.Level < needed) throw new McpException($"The server is in {_options.Mode} mode, which does not allow this.");
        if (_instances > 1 && _options.ProcessId is null)
            throw new McpException($"Refused: {_instances} ETABS windows are open. Close all but the one to work on.");
        ModelFiles.CheckIsOpen(ModelFile, modelFile);
    }

    /// <summary>Sets just these cases to run, and runs them. Returns the ETABS code, 0 for success.</summary>
    private int RunOnly(IEnumerable<string> cases)
    {
        Check(_model.Analyze.SetRunCaseFlag("", false, true), "choose the load cases to run");
        foreach (var c in cases) Check(_model.Analyze.SetRunCaseFlag(c, true, false), $"set '{c}' to run");
        return _model.Analyze.RunAnalysis();
    }

    private Dictionary<string, bool> RunFlags()
    {
        int n = 0;
        string[] names = [];
        bool[] run = [];
        Check(_model.Analyze.GetRunCaseFlag(ref n, ref names, ref run), "read which load cases are set to run");
        return Enumerable.Range(0, n).ToDictionary(i => names[i], i => run[i]);
    }

    private string ModalCaseOf(string spectrumCase)
    {
        string modal = "";
        Check(_model.LoadCases.ResponseSpectrum.GetModalCase(spectrumCase, ref modal), $"read the modal case of '{spectrumCase}'");
        return modal;
    }
}
