using System.Diagnostics;
using ETABSv1;
using ModelContextProtocol;

namespace EtabsMcp;

/// <summary>
/// Reads the model through the ETABS API. Nothing in this file edits, unlocks, analyses or saves the model.
/// The only state changed is which load cases ETABS outputs results for, and that is always put back.
/// Running and saving are in EtabsSession.Operate.cs.
/// </summary>
public sealed partial class EtabsSession : IEtabsSession
{
    private readonly cSapModel _model;
    private readonly int _instances;
    private readonly ServerOptions _options;

    private EtabsSession(cSapModel model, int instances, ServerOptions options)
    {
        _options = options;
        _model = model;
        _instances = instances;
    }

    public static IEtabsSession Connect(ServerOptions options)
    {
        // Checked first so that a read can never cause ETABS to be started.
        var processes = Process.GetProcessesByName("ETABS");
        var count = processes.Length;
        var found = options.ProcessId is null || processes.Any(p => p.Id == options.ProcessId);
        // ETABS only offers the first window opened to callers who name none, and nothing once that one is closed.
        var target = options.ProcessId ?? (count == 1 ? processes[0].Id : null);
        foreach (var p in processes) p.Dispose();
        if (count == 0)
            throw new McpException("ETABS is not running. Open ETABS and a model, then try again.");

        if (!found)
            throw new McpException($"ETABS process {options.ProcessId} is not running. This server was started for that process only.");

        const string api = "CSI.ETABS.API.ETABSObject";
        cHelper helper = new Helper();
        var model = (target is { } pid ? helper.GetObjectProcess(api, pid) : helper.GetObject(api))?.SapModel
            ?? throw new McpException(
                (count > 1 ? "Several ETABS windows are open and none could be chosen. Close all but one. " : "") +
                "ETABS is running but could not be reached. Wait for it to finish loading. If it was started " +
                "as administrator, restart it normally: ETABS and this server must run at the same level.");
        return new EtabsSession(model, count, options);
    }

    private string ModelFile => ModelFiles.Normalise(_model.GetModelFilename(true));

    public StatusInfo GetStatus()
    {
        string version = "";
        double number = 0;
        Check(_model.GetVersion(ref version, ref number), "read the ETABS version");
        var status = CaseStatus();
        var locked = _model.GetModelIsLocked();
        return new StatusInfo(
            version, ModelFile, locked, _model.GetPresentUnits().ToString(),
            status.Values.Count(s => s == 4), status.Count, locked ? LastAnalysis() : null,
            _model.DesignConcrete.GetResultsAvailable(), _model.DesignSteel.GetResultsAvailable(), _options.Mode,
            _instances > 1 && _options.ProcessId is null
                ? $"{_instances} ETABS windows are open. Check modelFile is the one you want, or close the others."
                : null);
    }

    /// <summary>When the last analysis run finished, as ETABS writes it. Null when ETABS has no record.</summary>
    private string? LastAnalysis()
    {
        const string table = "Analysis Messages";
        if (GetTables().All(t => t.Name != table)) return null;
        var data = ReadTable(table, null, ["DateTime"]);
        return data.Rows.Count == 0 ? null : data.Rows[^1][0];
    }

    public ModelSummary GetSummary()
    {
        double baseElevation = 0;
        int n = 0;
        string[] names = [], similar = [];
        double[] elevations = [], heights = [], spliceHeights = [];
        bool[] master = [], splice = [];
        int[] color = [];
        Check(_model.Story.GetStories_2(ref baseElevation, ref n, ref names, ref elevations, ref heights,
            ref master, ref similar, ref splice, ref spliceHeights, ref color), "read stories");

        return new ModelSummary(
            ModelFile, Units().Length, baseElevation,
            Enumerable.Range(0, n).Select(i => new StoryInfo(names[i], elevations[i], heights[i])).ToList(),
            Names(_model.PointObj.GetNameList, "points").Length,
            Names(_model.FrameObj.GetNameList, "frames").Length,
            Names(_model.AreaObj.GetNameList, "areas").Length,
            Names((ref int c, ref string[] s) => _model.PropMaterial.GetNameList(ref c, ref s), "materials"),
            Names((ref int c, ref string[] s) => _model.PropFrame.GetNameList(ref c, ref s), "frame sections"),
            Names((ref int c, ref string[] s) => _model.PropArea.GetNameList(ref c, ref s), "area sections"));
    }

    public LoadsInfo GetLoads()
    {
        var patterns = new List<LoadPatternInfo>();
        foreach (var name in Names(_model.LoadPatterns.GetNameList, "load patterns"))
        {
            eLoadPatternType type = default;
            double selfWeight = 0;
            Check(_model.LoadPatterns.GetLoadType(name, ref type), $"read load pattern '{name}'");
            Check(_model.LoadPatterns.GetSelfWTMultiplier(name, ref selfWeight), $"read load pattern '{name}'");
            patterns.Add(new LoadPatternInfo(name, type.ToString(), selfWeight));
        }

        var status = CaseStatus();
        var cases = new List<LoadCaseInfo>();
        foreach (var name in CaseNames())
        {
            eLoadCaseType type = default;
            int subType = 0;
            Check(_model.LoadCases.GetTypeOAPI(name, ref type, ref subType), $"read load case '{name}'");
            cases.Add(new LoadCaseInfo(name, type.ToString(), StatusName(status.GetValueOrDefault(name))));
        }

        var combos = new List<ComboInfo>();
        foreach (var name in ComboNames())
        {
            int type = 0, n = 0;
            eCNameType[] kinds = [];
            string[] items = [];
            double[] factors = [];
            Check(_model.RespCombo.GetTypeCombo(name, ref type), $"read combination '{name}'");
            Check(_model.RespCombo.GetCaseList(name, ref n, ref kinds, ref items, ref factors), $"read combination '{name}'");
            combos.Add(new ComboInfo(name, type switch
            {
                0 => "linear add",
                1 => "envelope",
                2 => "absolute add",
                3 => "SRSS",
                4 => "range add",
                _ => $"type {type}",
            }, Enumerable.Range(0, n).Select(i => new ComboItem(
                items[i], kinds[i] == eCNameType.LoadCombo ? "combination" : "case", factors[i])).ToList()));
        }

        return new LoadsInfo(ModelFile, patterns, cases, combos);
    }

    public IReadOnlyList<TableInfo> GetTables()
    {
        int n = 0;
        string[] keys = [], names = [];
        int[] import = [];
        Check(_model.DatabaseTables.GetAvailableTables(ref n, ref keys, ref names, ref import), "list tables");
        return Enumerable.Range(0, n).Select(i => new TableInfo(keys[i], import[i] != 0)).ToList();
    }

    public IReadOnlyList<FieldInfo> GetFields(string table)
    {
        int version = 0, n = 0;
        string[] keys = [], names = [], descriptions = [], units = [];
        bool[] importable = [];
        if (_model.DatabaseTables.GetAllFieldsInTable(table, ref version, ref n, ref keys, ref names,
                ref descriptions, ref units, ref importable) != 0)
            throw UnknownTable(table);
        return Enumerable.Range(0, n).Select(i => new FieldInfo(
            keys[i], descriptions[i] ?? "", units[i] ?? "", importable[i])).ToList();
    }

    public TableData ReadTable(
        string table, IReadOnlyList<string>? cases, IReadOnlyList<string>? columns = null, string? group = null)
    {
        var fields = GetFields(table);
        var fieldUnits = fields.ToDictionary(f => f.Name, f => f.Units);
        var wantedColumns = Wanted();
        // ETABS ignores a group it does not know and returns every row, so the name has to be checked here.
        if (!string.IsNullOrEmpty(group)) group = GroupName(group);
        var db = _model.DatabaseTables;

        var display = DisplaySelection();
        if (cases is not { Count: > 0 })
        {
            var dependsOnCases = fields.Any(f => f.Name is "OutputCase" or "Case");
            var current = Read(dependsOnCases ? [.. display.Cases, .. display.Combos] : [], null);
            return current.Rows.Count == 0 && display.Cases.Length + display.Combos.Length == 0
                ? current with { Warning = "No load cases are selected for tables in ETABS. Name the cases you want." }
                : current;
        }

        var (newCases, newCombos) = Resolve(cases);
        TableData? data = null;
        string? warning = null;
        try
        {
            Check(db.SetLoadCasesSelectedForDisplay(ref newCases), "select load cases");
            Check(db.SetLoadCombinationsSelectedForDisplay(ref newCombos), "select combinations");
            data = Read([.. newCases, .. newCombos], null);
        }
        finally
        {
            if (!RestoreDisplay(display)) warning = DisplayWarning;
        }
        return data with { Warning = warning };

        TableData Read(IReadOnlyList<string> used, string? note)
        {
            int version = 0, n = 0;
            string[] wanted = [.. wantedColumns], returned = [], cells = [];
            Check(db.GetTableForDisplayArray(table, ref wanted, group ?? "", ref version, ref returned, ref n, ref cells),
                $"read table '{table}' (if it is a results table, check the analysis has been run)");
            returned ??= [];
            cells ??= [];
            var width = returned.Length;
            if (n > 0 && cells.Length != n * width)
                throw new McpException($"ETABS returned {cells.Length} cells for {n} rows of {width} columns in '{table}'.");
            var rows = new List<string?[]>(n);
            for (var i = 0; i < n; i++) rows.Add(cells[(i * width)..((i + 1) * width)]);
            return new TableData(ModelFile, table, returned,
                returned.Select(c => fieldUnits.GetValueOrDefault(c, "")).ToList(), rows, used, note);
        }

        // ETABS drops a column it does not know. Reading everything instead lets the caller list the real ones.
        string[] Wanted()
        {
            if (columns is not { Count: > 0 }) return [""];
            var known = columns.Select(c => fields.FirstOrDefault(f => f.Name.Equals(c, StringComparison.OrdinalIgnoreCase))?.Name).ToList();
            return known.Contains(null) ? [""] : known.OfType<string>().ToArray();
        }
    }

    public FrameForces GetFrameForces(
        IReadOnlyList<string> frames, string? label, string? story, IReadOnlyList<string> cases)
    {
        // Validate everything before touching the output selection.
        var labels = ResolveFrames(frames, label, story);
        var (newCases, newCombos) = Resolve(cases);

        // A results call makes ETABS copy the API output selection over the table display selection,
        // so both have to be saved and put back.
        var display = DisplaySelection();
        var setup = _model.Results.Setup;
        var oldCases = CaseNames().Where(c =>
        {
            var on = false;
            Check(setup.GetCaseSelectedForOutput(c, ref on), "read the output selection");
            return on;
        }).ToList();
        var oldCombos = ComboNames().Where(c =>
        {
            var on = false;
            Check(setup.GetComboSelectedForOutput(c, ref on), "read the output selection");
            return on;
        }).ToList();

        var rows = new List<FrameForceRow>();
        string? warning = null;
        try
        {
            Check(Select(newCases, newCombos), "select load cases");
            foreach (var frame in labels.Keys) AddForces(frame);
        }
        finally
        {
            if (Select(oldCases, oldCombos) != 0)
                warning = "The API output selection in ETABS could not be put back. No model data changed.";
            // Display goes last, because restoring the output selection can alter it.
            if (!RestoreDisplay(display)) warning = DisplayWarning;
        }

        var units = Units();
        return new FrameForces(ModelFile, units.Force, units.Length, $"{units.Force}-{units.Length}", rows, warning);

        int Select(IEnumerable<string> loadCases, IEnumerable<string> combos)
        {
            var result = setup.DeselectAllCasesAndCombosForOutput();
            foreach (var c in loadCases) result |= setup.SetCaseSelectedForOutput(c, true);
            foreach (var c in combos) result |= setup.SetComboSelectedForOutput(c, true);
            return result;
        }

        void AddForces(string frame)
        {
            int n = 0;
            string[] obj = [], elm = [], loadCase = [], stepType = [];
            double[] objSta = [], elmSta = [], stepNum = [], p = [], v2 = [], v3 = [], t = [], m2 = [], m3 = [];
            Check(_model.Results.FrameForce(frame, eItemTypeElm.ObjectElm, ref n, ref obj, ref objSta, ref elm,
                    ref elmSta, ref loadCase, ref stepType, ref stepNum, ref p, ref v2, ref v3, ref t, ref m2, ref m3),
                $"read forces for frame '{frame}' (check the analysis has been run)");
            for (var i = 0; i < n; i++)
                rows.Add(new FrameForceRow(frame, labels[frame].Label, labels[frame].Story, loadCase[i],
                    stepType[i] ?? "", stepNum[i], objSta[i], p[i], v2[i], v3[i], t[i], m2[i], m3[i]));
        }
    }

    private const string DisplayWarning =
        "The load case selection for tables in ETABS could not be put back. No model data changed.";

    private (string[] Cases, string[] Combos) DisplaySelection()
    {
        var db = _model.DatabaseTables;
        return (Selected(db.GetLoadCasesSelectedForDisplay, "load cases"),
            Selected(db.GetLoadCombinationsSelectedForDisplay, "combinations"));

        static string[] Selected(NameList read, string what)
        {
            int n = 0;
            string[] names = [];
            var result = read(ref n, ref names);
            // ETABS returns 1 with a count of zero when nothing is selected. That is not an error.
            if (n == 0 && result is (0 or 1)) return [];
            Check(result, $"read the selected {what}");
            return names;
        }
    }

    private bool RestoreDisplay((string[] Cases, string[] Combos) selection)
    {
        var (cases, combos) = selection;
        _model.DatabaseTables.SetLoadCasesSelectedForDisplay(ref cases);
        _model.DatabaseTables.SetLoadCombinationsSelectedForDisplay(ref combos);
        var now = DisplaySelection();
        return now.Cases.ToHashSet().SetEquals(selection.Cases) && now.Combos.ToHashSet().SetEquals(selection.Combos);
    }

    private delegate int NameList(ref int count, ref string[] names);

    private static string[] Names(NameList read, string what)
    {
        int n = 0;
        string[] names = [];
        Check(read(ref n, ref names), $"list {what}");
        return n == 0 ? [] : names;
    }

    private string[] CaseNames() =>
        Names((ref int c, ref string[] s) => _model.LoadCases.GetNameList(ref c, ref s), "load cases");

    private string[] ComboNames() => Names(_model.RespCombo.GetNameList, "combinations");

    private static string StatusName(int status) => status switch
    {
        1 => "not run",
        2 => "could not start",
        3 => "not finished",
        4 => "finished",
        _ => "unknown",
    };

    private Dictionary<string, int> CaseStatus()
    {
        int n = 0;
        string[] names = [];
        int[] status = [];
        Check(_model.Analyze.GetCaseStatus(ref n, ref names, ref status), "read the analysis status");
        return Enumerable.Range(0, n).ToDictionary(i => names[i], i => status[i]);
    }

    private (string Force, string Length) Units()
    {
        eForce force = default;
        eLength length = default;
        eTemperature temperature = default;
        Check(_model.GetPresentUnits_2(ref force, ref length, ref temperature), "read units");
        return (force.ToString(), length.ToString());
    }

    /// <summary>Splits requested names into load cases and combinations, using ETABS's own spelling.</summary>
    private (string[] Cases, string[] Combos) Resolve(IReadOnlyList<string> requested)
    {
        string[] allCases = CaseNames(), allCombos = ComboNames();
        List<string> cases = [], combos = [], unknown = [];
        foreach (var name in requested.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Find(allCases, name) is { } c) cases.Add(c);
            else if (Find(allCombos, name) is { } combo) combos.Add(combo);
            else unknown.Add(name);
        }
        if (unknown.Count > 0)
            throw new McpException(
                $"Unknown load case or combination: {string.Join(", ", unknown)}. " +
                $"Cases: {string.Join(", ", allCases)}. Combinations: {string.Join(", ", allCombos)}.");
        return ([.. cases], [.. combos]);

        static string? Find(string[] all, string name) =>
            all.FirstOrDefault(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private string GroupName(string group)
    {
        var groups = Names(_model.GroupDef.GetNameList, "groups");
        return groups.FirstOrDefault(g => g.Equals(group, StringComparison.OrdinalIgnoreCase))
            ?? throw new McpException($"No group is called '{group}'. Groups: {string.Join(", ", groups)}.");
    }

    private McpException UnknownTable(string table)
    {
        var words = table.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var similar = GetTables().Select(t => t.Name)
            .Where(t => words.Any(w => w.Length > 3 && t.Contains(w, StringComparison.OrdinalIgnoreCase))).Take(10);
        return new McpException(
            $"Table '{table}' was not found. Similar available tables: {string.Join("; ", similar)}. Use list_tables to search.");
    }

    private static void Check(int result, string action)
    {
        if (result != 0) throw new McpException($"ETABS could not {action} (return code {result}).");
    }
}
