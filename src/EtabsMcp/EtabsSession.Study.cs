using System.Diagnostics;
using System.Runtime.InteropServices;
using ETABSv1;
using ModelContextProtocol;

namespace EtabsMcp;

/// <param name="Sway">Share of the mode that moves in the direction.</param>
/// <param name="Twist">Share of the mode that twists. Lower is better.</param>
public record SwayMode(string Direction, string Mode, double Period, double Sway, double Twist);

/// <param name="Torsion">Worst story of each earthquake case, in the direction of the load.</param>
/// <param name="Error">Why this option has no results. Null when it worked.</param>
public record StudyResult(
    string Option, IReadOnlyList<string> Changes, string File, double Seconds,
    IReadOnlyList<SwayMode> SwayModes, IReadOnlyList<ModeCoupling> FirstModes, IReadOnlyList<MassParticipation> MassParticipation,
    IReadOnlyList<TorsionResult> Torsion, IReadOnlyList<DriftResult> Drifts, IReadOnlyList<BaseShear> BaseShears, string? Error);

public record StudyReport(
    string ModelFile, string LengthUnit, IReadOnlyList<string> CasesRun, IReadOnlyList<StudyResult> Results, string Folder, IReadOnlyList<string> Notes);

/// <summary>Tries changes on separate files and compares them. The user's own file is only read, and is reopened at the end.</summary>
public sealed partial class EtabsSession
{
    private sealed record Step(string Description, Action Apply);

    public StudyReport RunStudy(string modelFile, IReadOnlyList<StudyOption> options, Action<string> progress)
    {
        CheckMay(ServerLevel.Study, modelFile);
        StudyRules.Check(options, OneMillimetre());
        // Names are resolved on the open model, so a mistake is found before anything is saved or closed.
        var plans = options.Select(o => (o.Name, Steps: o.Changes.SelectMany(PlanChange).ToList())).ToList();
        var types = CaseNames().ToDictionary(c => c, CaseType);
        var modal = types.Where(t => t.Value == eLoadCaseType.Modal).Select(t => t.Key).ToList();
        if (modal.Count == 0) throw new McpException("The model has no modal case, so options cannot be compared.");
        var seismic = types.Where(t => t.Value == eLoadCaseType.ResponseSpectrum ||
            (t.Value == eLoadCaseType.LinearStatic && IsEarthquake(t.Key))).Select(t => t.Key).ToList();
        string[] cases = [.. modal, .. seismic];

        var original = ModelFile;
        CheckSaved(original);
        var display = DisplaySelection();
        var finished = CaseStatus().Values.Count(s => s == 4);
        var designed = _model.DesignConcrete.GetResultsAvailable();
        var folder = Directory.CreateDirectory(Path.Combine(_options.DataFolder, "studies",
            $"{Path.GetFileNameWithoutExtension(original)}-{DateTime.Now:yyyyMMdd-HHmmss-fff}")).FullName;
        var start = Path.Combine(folder, "now.EDB");
        var results = new List<StudyResult>();
        var notes = new List<string>
        {
            "Your own model file was not changed. Every option started from it as last saved, in a separate file in the folder given.",
            "This compares stiffness only. Member design, foundations, openings and cost are not checked.",
            "Loads defined by hand stay as they are, including a user-given earthquake period. Check that they still fit the option chosen.",
        };
        if (seismic.Count == 0) notes.Add("The model has no earthquake cases, so only the modes are compared.");
        if (options.Any(o => o.Changes.Any(c => c.Action == "add_wall")))
            notes.Add("New walls are solid, without openings or pier labels. Add pier labels before designing them.");
        try
        {
            progress("the present model");
            Check(_model.File.Save(start), "save the study file");
            results.Add(Try("now", start, []));
            if (results[0].Error is { } error) throw new McpException($"The present model could not be analysed, so there is nothing to compare with. {error}");
            for (var i = 0; i < plans.Count; i++)
            {
                progress($"option {i + 1} of {plans.Count}: {plans[i].Name}");
                Check(_model.File.OpenFile(start), "open the study file");
                var file = Path.Combine(folder, $"option-{i + 1}.EDB");
                Check(_model.File.Save(file), "save the study file");
                results.Add(Try(plans[i].Name, file, plans[i].Steps));
            }
        }
        finally
        {
            progress("reopening your model");
            Reopen();
        }
        if (CaseStatus().Values.Count(s => s == 4) < finished)
            notes.Add("Your model was reopened, but some of its analysis results are gone. Run the analysis again if you need them.");
        if (designed && !_model.DesignConcrete.GetResultsAvailable())
            notes.Add("Your model was reopened without its concrete design results. Run Design > Concrete Frame Design again if you need them.");
        return new StudyReport(ModelFile, Units().Length, cases, results, folder, notes);

        StudyResult Try(string name, string file, IReadOnlyList<Step> steps)
        {
            var watch = Stopwatch.StartNew();
            var changes = steps.Select(s => s.Description).ToList();
            try
            {
                // The one check that protects the user's file: never change or run anything but the study file.
                if (!string.Equals(ModelFile, file, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Stopped: ETABS has '{ModelFile}' open instead of the study file.");
                foreach (var step in steps) step.Apply();
                var result = RunOnly(cases);
                var status = CaseStatus();
                var failed = cases.Where(c => status.GetValueOrDefault(c) != 4).ToList();
                if (result != 0 || failed.Count > 0)
                    throw new McpException($"The analysis did not finish (return code {result}). No results for: {string.Join(", ", failed)}.");

                var (modes, participation) = Modes(modal[0]);
                var check = seismic.Count == 0 ? null : GetSeismicCheck(new SeismicRequest([], [], null, null));
                return new StudyResult(name, changes, file, Math.Round(watch.Elapsed.TotalSeconds, 1),
                    new[] { "X", "Y" }.Select(d => StudyRules.MainMode(d, modes)).OfType<SwayMode>().ToList(), modes.Take(3).ToList(), participation,
                    check?.LargestTorsionRatios ?? [], check?.LargestDrifts ?? [], check?.BaseShears ?? [], null);
            }
            catch (McpException e)
            {
                return new StudyResult(name, changes, file, Math.Round(watch.Elapsed.TotalSeconds, 1), [], [], [], [], [], [], e.Message);
            }
        }

        void Reopen()
        {
            int code;
            try { code = _model.File.OpenFile(original); }
            catch (COMException) { code = -1; }
            if (code != 0 || !string.Equals(ModelFile, original, StringComparison.OrdinalIgnoreCase))
                throw new McpException($"Your model could not be reopened. It is unchanged on disk: open {original} in ETABS. The study files are in {folder}");
            if (!RestoreDisplay(display)) notes.Add(DisplayWarning);
        }
    }

    /// <summary>
    /// Reopening the file would lose unsaved changes, and ETABS has no way to ask whether there are any. Its text export
    /// does show them, compared with the text file ETABS writes on every save.
    /// </summary>
    private void CheckSaved(string file)
    {
        const string afterExport = " ETABS may ask for a file name at the next save: choose the same file.";
        var saved = Path.ChangeExtension(file, ".$et");
        if (!File.Exists(saved))
            throw new McpException($"Refused: '{Path.GetFileName(saved)}' is missing, so unsaved changes cannot be ruled out. Save the model in ETABS, then try again.");
        var export = Path.Combine(Directory.CreateDirectory(_options.DataFolder).FullName, $"check-{Guid.NewGuid():N}.e2k");
        try
        {
            Check(_model.File.ExportFile(export, eFileTypeIO.TextFile), "check for unsaved changes");
            if (!StudyRules.SameModel(saved, export))
                throw new McpException("Refused: the model has unsaved changes, which a study would lose. Save it in ETABS, then try again." + afterExport);
        }
        finally { File.Delete(export); }
    }

    private IEnumerable<Step> PlanChange(StudyChange change) => change.Action switch
    {
        "set_section" => PlanSection(change),
        "add_wall" => PlanWall(change),
        _ => PlanThickness(change),
    };

    private List<Step> PlanSection(StudyChange change)
    {
        var frames = FramesByLabel(change.Labels!, change.Stories);
        var what = $"{string.Join(", ", change.Labels!)} on {Stories(frames.Select(f => f.Story))}";
        var sections = Names((ref int c, ref string[] s) => _model.PropFrame.GetNameList(ref c, ref s), "frame sections");
        if (change.Section is { } wanted)
        {
            var section = Known(sections, wanted, "frame section");
            return [new Step($"{what}: section {section}", () =>
            {
                foreach (var f in frames) Check(_model.FrameObj.SetSection(f.Name, section), $"assign '{section}' to {f.Label} on {f.Story}");
            })];
        }

        double depth = change.Depth!.Value, width = change.Width!.Value;
        var steps = new List<Step>();
        // The present section may be shared with other members, so it is copied and never edited.
        foreach (var group in frames.GroupBy(f => SectionOf(f.Name)))
        {
            string file = "", material = "", notes = "", guid = "";
            double oldDepth = 0, oldWidth = 0;
            int color = 0;
            if (_model.PropFrame.GetRectangle(group.Key, ref file, ref material, ref oldDepth, ref oldWidth, ref color, ref notes, ref guid) != 0)
                throw new McpException($"Section '{group.Key}' is not rectangular. Name an existing section instead of depth and width.");
            var name = $"{group.Key}_{width:0.###}x{depth:0.###}";
            if (sections.Contains(name, StringComparer.OrdinalIgnoreCase))
                throw new McpException($"The model already has a section called '{name}'. Name it in section to use it.");
            var members = group.ToList();
            steps.Add(new Step($"{string.Join(", ", members.Select(m => m.Label).Distinct())} on {Stories(members.Select(m => m.Story))}: " +
                $"width x depth {oldWidth:0.###} x {oldDepth:0.###} to {width:0.###} x {depth:0.###}", () =>
            {
                CopyRectangle(group.Key, name, material, depth, width);
                foreach (var f in members) Check(_model.FrameObj.SetSection(f.Name, name), $"assign '{name}' to {f.Label} on {f.Story}");
            }));
        }
        return steps;

        string SectionOf(string frame)
        {
            string section = "", auto = "";
            Check(_model.FrameObj.GetSection(frame, ref section, ref auto), $"read the section of frame '{frame}'");
            return section;
        }
    }

    private void CopyRectangle(string from, string to, string material, double depth, double width)
    {
        var p = _model.PropFrame;
        Check(p.SetRectangle(to, material, depth, width), $"create section '{to}'");
        double[] modifiers = [];
        Check(p.GetModifiers(from, ref modifiers), $"read the modifiers of '{from}'");
        Check(p.SetModifiers(to, ref modifiers), $"set the modifiers of '{to}'");

        // Otherwise a new section is treated as a column when it is designed, even for beams.
        int kind = 0;
        if (p.GetTypeRebar(from, ref kind) != 0) return;
        string bars = "", ties = "";
        if (kind == 1)
        {
            int pattern = 0, confine = 0, corner = 0, r3 = 0, r2 = 0, ties2 = 0, ties3 = 0;
            double cover = 0, spacing = 0;
            string barSize = "", tieSize = "";
            var design = false;
            Check(p.GetRebarColumn(from, ref bars, ref ties, ref pattern, ref confine, ref cover, ref corner, ref r3, ref r2,
                ref barSize, ref tieSize, ref spacing, ref ties2, ref ties3, ref design), $"read the reinforcement of '{from}'");
            Check(p.SetRebarColumn(to, bars, ties, pattern, confine, cover, corner, r3, r2, barSize, tieSize, spacing, ties2, ties3, design),
                $"set the reinforcement of '{to}'");
        }
        else if (kind == 2)
        {
            double top = 0, bottom = 0, topLeft = 0, topRight = 0, bottomLeft = 0, bottomRight = 0;
            Check(p.GetRebarBeam(from, ref bars, ref ties, ref top, ref bottom, ref topLeft, ref topRight, ref bottomLeft, ref bottomRight),
                $"read the reinforcement of '{from}'");
            Check(p.SetRebarBeam(to, bars, ties, top, bottom, topLeft, topRight, bottomLeft, bottomRight), $"set the reinforcement of '{to}'");
        }
    }

    private List<Step> PlanWall(StudyChange change)
    {
        string first = change.Labels![0], second = change.Labels[1];
        var walls = Walls();
        var sections = WallSections();
        if (sections.Length == 0) throw new McpException("The model has no wall section to use. Define one in ETABS first.");
        var source = change.Section is { } wanted ? Known(sections, wanted, "wall section")
            : sections.Length == 1 ? sections[0]
            : throw new McpException($"Name the wall section to use: {string.Join(", ", sections)}.");
        var (section, create) = WallSection(source, change.Thickness, sections);

        var columns = FramesByLabel([first, second], change.Stories);
        if (columns.FirstOrDefault(c => TypeOf(c.Name) != "Column") is { Label: not null } other)
            throw new McpException($"{other.Label} is not a column.");
        var tolerance = OneMillimetre();
        var panels = new List<(string Story, Xyz[] Corners)>();
        foreach (var story in columns.GroupBy(c => c.Story).Where(s => s.Count() == 2))
        {
            var (a, b) = (Ends(story.First().Name), Ends(story.Last().Name));
            if (Math.Abs(a.Bottom.Z - b.Bottom.Z) > tolerance || Math.Abs(a.Top.Z - b.Top.Z) > tolerance)
                throw new McpException($"{first} and {second} do not start and end at the same levels on story {story.Key}.");
            var middle = new Xyz((a.Bottom.X + b.Bottom.X) / 2, (a.Bottom.Y + b.Bottom.Y) / 2, (a.Bottom.Z + a.Top.Z) / 2);
            if (walls.Any(w => MemberGeometry.Touches(w, middle, tolerance)))
                throw new McpException($"There is already a wall between {first} and {second} on story {story.Key}.");
            panels.Add((story.Key, [a.Bottom, b.Bottom, b.Top, a.Top]));
        }
        if (panels.Count == 0) throw new McpException($"{first} and {second} are not both present on any of the chosen stories.");

        return [new Step($"new wall {first} to {second}, section {section}, on {Stories(panels.Select(p => p.Story))}", () =>
        {
            create();
            foreach (var (story, corners) in panels)
            {
                double[] x = [.. corners.Select(c => c.X)], y = [.. corners.Select(c => c.Y)], z = [.. corners.Select(c => c.Z)];
                var name = "";
                Check(_model.AreaObj.AddByCoord(4, ref x, ref y, ref z, ref name, section), $"add the wall on story {story}");
            }
        })];

        (Xyz Bottom, Xyz Top) Ends(string frame)
        {
            string i = "", j = "";
            Check(_model.FrameObj.GetPoints(frame, ref i, ref j), $"read the ends of frame '{frame}'");
            var (a, b) = (At(i), At(j));
            return a.Z <= b.Z ? (a, b) : (b, a);
        }

        Xyz At(string point)
        {
            double x = 0, y = 0, z = 0;
            Check(_model.PointObj.GetCoordCartesian(point, ref x, ref y, ref z), $"read point '{point}'");
            return new Xyz(x, y, z);
        }
    }

    private List<Step> PlanThickness(StudyChange change)
    {
        var sections = WallSections();
        var only = change.Section is { } wanted ? Known(sections, wanted, "wall section") : null;
        var stories = KnownStories(change.Stories);
        var walls = Walls().Select(w =>
        {
            string label = "", story = "", section = "";
            Check(_model.AreaObj.GetLabelFromName(w.Name, ref label, ref story), $"read the label of wall '{w.Name}'");
            Check(_model.AreaObj.GetProperty(w.Name, ref section), $"read the section of wall '{w.Name}'");
            return (w.Name, Label: label, Story: story, Section: section);
        }).ToList();
        foreach (var label in change.Labels ?? [])
            if (!walls.Any(w => w.Label.Equals(label, StringComparison.OrdinalIgnoreCase)))
                throw new McpException($"No wall has label '{label}'. Walls: {string.Join(", ", walls.Select(w => w.Label).Distinct())}.");
        var chosen = walls.Where(w => (only is null || w.Section == only) && (stories is null || stories.Contains(w.Story)) &&
            (change.Labels is not { Length: > 0 } || change.Labels.Contains(w.Label, StringComparer.OrdinalIgnoreCase)) && sections.Contains(w.Section)).ToList();
        if (chosen.Count == 0) throw new McpException("No wall with a wall section matches those labels, stories and section.");

        return chosen.GroupBy(w => w.Section).Select(group =>
        {
            var (section, create) = WallSection(group.Key, change.Thickness, sections);
            var members = group.ToList();
            return new Step($"walls {string.Join(", ", members.Select(m => m.Label).Distinct())} on {Stories(members.Select(m => m.Story))}: {group.Key} to {section}", () =>
            {
                create();
                foreach (var w in members) Check(_model.AreaObj.SetProperty(w.Name, section), $"assign '{section}' to {w.Label} on {w.Story}");
            });
        }).ToList();
    }

    /// <summary>The section to use for a thickness, and how to create it as a copy when it is new.</summary>
    private (string Name, Action Create) WallSection(string source, double? thickness, string[] sections)
    {
        eWallPropType type = default;
        eShellType shell = default;
        string material = "", notes = "", guid = "";
        double present = 0;
        int color = 0;
        Check(_model.PropArea.GetWall(source, ref type, ref shell, ref material, ref present, ref color, ref notes, ref guid), $"read wall section '{source}'");
        if (thickness is not { } wanted || Math.Abs(wanted - present) < 0.01 * OneMillimetre()) return (source, () => { });
        var name = $"{source}_{wanted:0.###}";
        if (sections.Contains(name, StringComparer.OrdinalIgnoreCase))
            throw new McpException($"The model already has a wall section called '{name}'. Name it in section to use it.");
        return (name, () =>
        {
            Check(_model.PropArea.SetWall(name, type, shell, material, wanted), $"create wall section '{name}'");
            double[] modifiers = [];
            Check(_model.PropArea.GetModifiers(source, ref modifiers), $"read the modifiers of '{source}'");
            Check(_model.PropArea.SetModifiers(name, ref modifiers), $"set the modifiers of '{name}'");
        });
    }

    private string[] WallSections() => Names((ref int c, ref string[] s) => _model.PropArea.GetNameList(ref c, ref s), "area sections").Where(s =>
    {
        eWallPropType type = default;
        eShellType shell = default;
        string material = "", notes = "", guid = "";
        double thickness = 0;
        int color = 0;
        return _model.PropArea.GetWall(s, ref type, ref shell, ref material, ref thickness, ref color, ref notes, ref guid) == 0 && thickness > 0;
    }).ToArray();

    private List<(string Name, string Label, string Story)> FramesByLabel(IReadOnlyList<string> wanted, IReadOnlyList<string>? onStories)
    {
        int n = 0;
        string[] names = [], labels = [], stories = [];
        Check(_model.FrameObj.GetLabelNameList(ref n, ref names, ref labels, ref stories), "list the frame labels");
        var chosen = KnownStories(onStories);
        var order = Names(_model.Story.GetNameList, "stories");
        var result = new List<(string, string, string)>();
        foreach (var label in wanted.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var found = Enumerable.Range(0, n).Where(i => labels[i].Equals(label, StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count == 0) throw new McpException($"No column or beam has label '{label}'.");
            found = found.Where(i => chosen is null || chosen.Contains(stories[i])).ToList();
            if (found.Count == 0) throw new McpException($"{label} is not on any of the chosen stories.");
            result.AddRange(found.OrderBy(i => Array.IndexOf(order, stories[i])).Select(i => (names[i], labels[i], stories[i])));
        }
        return result;
    }

    private HashSet<string>? KnownStories(IReadOnlyList<string>? wanted) => wanted is not { Count: > 0 } ? null
        : wanted.Select(s => Known(Names(_model.Story.GetNameList, "stories"), s, "story")).ToHashSet();

    private static string Known(IReadOnlyList<string> all, string wanted, string what) =>
        all.FirstOrDefault(a => a.Equals(wanted, StringComparison.OrdinalIgnoreCase))
            ?? throw new McpException($"No {what} is called '{wanted}'. The model has: {string.Join(", ", all)}.");

    private static string Stories(IEnumerable<string> stories) => string.Join(", ", stories.Distinct()) is var s && s.Contains(',') ? $"stories {s}" : $"story {s}";
}
