using ETABSv1;
using ModelContextProtocol;

namespace EtabsMcp;

/// <summary>Member details, design summary and seismic check, built from the basic reads.</summary>
public sealed partial class EtabsSession
{
    private static readonly string[] ModifierNames = ["Area", "Shear2", "Shear3", "Torsion", "I22", "I33", "Mass", "Weight"];
    private static readonly string[] ReleaseNames = ["P", "V2", "V3", "T", "M2", "M3"];

    public MemberReport GetMembers(IReadOnlyList<string> frames, string? label, string? story)
    {
        var targets = ResolveFrames(frames, label, story);

        int n = 0;
        string[] names = [], sections = [], stories = [], pointI = [], pointJ = [];
        double[] xi = [], yi = [], zi = [], xj = [], yj = [], zj = [], angle = [];
        double[] o1x = [], o2x = [], o1y = [], o2y = [], o1z = [], o2z = [];
        int[] cardinal = [];
        Check(_model.FrameObj.GetAllFrames(ref n, ref names, ref sections, ref stories, ref pointI, ref pointJ,
            ref xi, ref yi, ref zi, ref xj, ref yj, ref zj, ref angle,
            ref o1x, ref o2x, ref o1y, ref o2y, ref o1z, ref o2z, ref cardinal, "Global"), "read the frames");
        var lines = Enumerable.Range(0, n).Select(i => new FrameLine(
            names[i], sections[i], new Xyz(xi[i], yi[i], zi[i]), new Xyz(xj[i], yj[i], zj[i]))).ToList();
        var index = Enumerable.Range(0, n).ToDictionary(i => names[i]);
        var walls = Walls();
        var frameTypes = DesignFrameTypes();
        var tolerance = OneMillimetre();

        return new MemberReport(ModelFile, Units().Length, targets.Select(Describe).ToList());

        MemberInfo Describe(KeyValuePair<string, (string Label, string Story)> target)
        {
            var i = index[target.Key];
            var line = lines[i];
            var (releasedI, releasedJ) = Releases(line.Name);
            var endI = End(line, pointI[i], line.I, releasedI);
            var endJ = End(line, pointJ[i], line.J, releasedJ);

            var auto = false;
            double offsetI = 0, offsetJ = 0, rigid = 0;
            Check(_model.FrameObj.GetEndLengthOffset(line.Name, ref auto, ref offsetI, ref offsetJ, ref rigid),
                $"read the end offsets of frame '{line.Name}'");

            // Only rectangular sections answer this. Others leave the size and material empty.
            string file = "", material = "", notes = "", guid = "";
            double depth = 0, width = 0;
            int color = 0;
            var rectangular = _model.PropFrame.GetRectangle(
                line.Section, ref file, ref material, ref depth, ref width, ref color, ref notes, ref guid) == 0;

            double[] own = [], section = [];
            Check(_model.FrameObj.GetModifiers(line.Name, ref own), $"read the modifiers of frame '{line.Name}'");
            Check(_model.PropFrame.GetModifiers(line.Section, ref section), $"read the modifiers of section '{line.Section}'");
            var modifiers = ModifierNames.Select((name, k) => (name, value: own[k] * section[k]))
                .Where(m => Math.Abs(m.value - 1) > 1e-9).ToDictionary(m => m.name, m => m.value);

            int groupCount = 0;
            string[] groups = [];
            Check(_model.FrameObj.GetGroupAssign(line.Name, ref groupCount, ref groups), $"read the groups of frame '{line.Name}'");

            var type = TypeOf(line.Name);
            var between = Between(line);
            var length = (line.J - line.I).Length;
            return new MemberInfo(line.Name, target.Value.Label, target.Value.Story, type, line.Section,
                rectangular ? material : null, rectangular ? depth : null, rectangular ? width : null,
                Math.Round(length, 4), Math.Round(length - offsetI - offsetJ, 4),
                MemberGeometry.LikelyCantilever(type, endI.Support, releasedI.Contains("M3"), endJ.Support, releasedJ.Contains("M3"), between.Count > 0),
                between, frameTypes.GetValueOrDefault(line.Name), modifiers,
                groupCount == 0 ? [] : groups.Where(g => g != "All").ToList(), endI, endJ);
        }

        List<MidSupport> Between(FrameLine member)
        {
            var found = new List<MidSupport>();
            foreach (var other in lines)
            {
                var at = MemberGeometry.Station(member, other.I, tolerance) ?? MemberGeometry.Station(member, other.J, tolerance);
                if (at is { } station && TypeOf(other.Name) == "Column")
                    found.Add(new MidSupport("column", other.Name, LabelOf(other.Name).Label, Math.Round(station, 4)));
            }
            foreach (var wall in walls)
            {
                // The nearest edge is enough to show that the member runs onto a wall.
                var at = wall.Corners.Select(c => MemberGeometry.Station(member, c, tolerance)).Where(d => d is not null).Min();
                if (at is { } station) found.Add(new MidSupport("wall", wall.Name, null, Math.Round(station, 4)));
            }
            return found.OrderBy(s => s.DistanceFromI).ToList();
        }

        MemberEnd End(FrameLine member, string point, Xyz at, IReadOnlyList<string> released)
        {
            var connected = new List<ConnectedFrame>();
            foreach (var other in lines)
            {
                if (other.Name == member.Name || MemberGeometry.MeetsAt(other, at, tolerance) is not { } where) continue;
                var (otherLabel, otherStory) = LabelOf(other.Name);
                var (i, j) = where == "along" ? ([], []) : Releases(other.Name);
                connected.Add(new ConnectedFrame(other.Name, otherLabel, otherStory, TypeOf(other.Name), other.Section,
                    where, (where == "I" ? i : j).Contains("M3")));
            }
            var touching = walls.Where(w => MemberGeometry.Touches(w, at, tolerance)).Select(w => w.Name).ToList();
            bool[] fixity = [];
            Check(_model.PointObj.GetRestraint(point, ref fixity), $"read the restraints of point '{point}'");
            return new MemberEnd(point, at.X, at.Y, at.Z,
                MemberGeometry.Support(fixity.Length > 2 && fixity[2], touching.Count > 0, connected), released, connected, touching);
        }
    }

    public DesignSummary GetDesignSummary()
    {
        var concrete = _model.DesignConcrete.GetResultsAvailable();
        var tables = GetTables().Select(t => t.Name).ToList();

        var results = new List<DesignGroup>();
        if (concrete)
            foreach (var part in new[] { "Beam", "Column", "Joint" })
                results.AddRange(tables.Where(t => t.StartsWith($"Concrete {part} Design Summary - "))
                    .Select(t => ModelChecks.Design(ReadTable(t, null))));

        var sections = new Dictionary<string, string>();
        var overwrites = new List<OverwriteGroup>();
        foreach (var table in OverwriteTables(tables))
        {
            if (sections.Count == 0) sections = FrameSections();
            overwrites.AddRange(ModelChecks.FramingOverwrites(ReadTable(table, null), sections));
        }

        return new DesignSummary(ModelFile, concrete, results, overwrites,
            !concrete ? "No concrete design results. Run Design > Concrete Frame Design in ETABS. " +
                        "Running or unlocking the analysis clears earlier design results."
            : results.Any(r => r.MembersWithErrors > 0)
                ? "ETABS leaves a quantity blank where a member fails, so governing values may not include failed members."
                : null);
    }

    public SeismicCheck GetSeismicCheck(SeismicRequest request)
    {
        var notes = new List<string>();
        var types = CaseNames().ToDictionary(c => c, CaseType);
        var spectrum = request.SpectrumCases.Count > 0
            ? Resolve(request.SpectrumCases).Cases
            : types.Where(t => t.Value == eLoadCaseType.ResponseSpectrum).Select(t => t.Key).ToArray();
        var statics = request.StaticCases.Count > 0
            ? Resolve(request.StaticCases).Cases
            : types.Where(t => t.Value == eLoadCaseType.LinearStatic && IsEarthquake(t.Key)).Select(t => t.Key).ToArray();
        string[] seismic = [.. statics, .. spectrum];
        if (seismic.Length == 0)
            throw new McpException("No earthquake load cases were found. Name them with staticCases and spectrumCases.");

        var status = CaseStatus();
        var modalCases = types.Where(t => t.Value == eLoadCaseType.Modal && status.GetValueOrDefault(t.Key) == 4).Select(t => t.Key).ToArray();
        if (seismic.Where(c => status.GetValueOrDefault(c) != 4).ToList() is { Count: > 0 } unfinished)
            throw new McpException($"These cases have no results: {string.Join(", ", unfinished)}. Run the analysis in ETABS.");

        var shears = ModelChecks.BaseShears(Read("Base Reactions", seismic));
        var comparison = ModelChecks.CompareSpectrum(shears, statics, spectrum.ToDictionary(c => c, ScaleFactor));
        if (spectrum.Length == 0) notes.Add("No response spectrum case was found.");
        else if (statics.Length == 0) notes.Add("No static earthquake case was found to compare the spectrum with.");
        notes.Add("Drifts are as ETABS reports them, with no code amplification. Limits are only applied when given.");

        IReadOnlyList<TorsionResult> torsion = [];
        if (GetTables().Any(t => t.Name == "Story Max Over Avg Displacements"))
            torsion = ModelChecks.Torsion(Read("Story Max Over Avg Displacements", seismic), shears, request.TorsionLimit, request.TorsionMaxOverMinLimit);
        if (torsion.Count > 0)
            notes.Add("Codes define torsion differently. IS 1893 Part 1:2016 Table 5 uses maximum over minimum, not the ETABS maximum over average.");
        else notes.Add("ETABS has no maximum over average displacements, usually because there are no diaphragms.");

        return new SeismicCheck(ModelFile, shears, comparison,
            ModelChecks.Drifts(Read("Story Drifts", seismic), request.DriftLimit), torsion,
            modalCases.Length == 0 ? [] : ModelChecks.Modal(Read("Modal Participating Mass Ratios", modalCases), 3), notes);

        TableData Read(string table, string[] cases)
        {
            var data = ReadTable(table, cases);
            if (data.Warning is { } w && !notes.Contains(w)) notes.Add(w);
            return data;
        }
    }

    /// <summary>Turns unique names, or a label and story, into frames. Unknown names are an error.</summary>
    private Dictionary<string, (string Label, string Story)> ResolveFrames(IReadOnlyList<string> frames, string? label, string? story)
    {
        var targets = new List<string>(frames);
        if (label is not null)
        {
            string found = "";
            if (_model.FrameObj.GetNameFromLabel(label, story ?? "", ref found) != 0 || string.IsNullOrEmpty(found))
                throw new McpException($"No frame has label '{label}' on story '{story}'.");
            targets.Add(found);
        }
        var result = new Dictionary<string, (string Label, string Story)>();
        foreach (var frame in targets)
        {
            string l = "", s = "";
            if (_model.FrameObj.GetLabelFromName(frame, ref l, ref s) != 0)
                throw new McpException(
                    $"No frame has unique name '{frame}'. For a label such as B12, use the label and story parameters.");
            result[frame] = (l, s);
        }
        return result;
    }

    private (string Label, string Story) LabelOf(string frame)
    {
        string label = "", story = "";
        Check(_model.FrameObj.GetLabelFromName(frame, ref label, ref story), $"read the label of frame '{frame}'");
        return (label, story);
    }

    private string TypeOf(string frame)
    {
        eFrameDesignOrientation orientation = default;
        Check(_model.FrameObj.GetDesignOrientation(frame, ref orientation), $"read the type of frame '{frame}'");
        return orientation.ToString();
    }

    private (IReadOnlyList<string> I, IReadOnlyList<string> J) Releases(string frame)
    {
        bool[] i = [], j = [];
        double[] startFixity = [], endFixity = [];
        Check(_model.FrameObj.GetReleases(frame, ref i, ref j, ref startFixity, ref endFixity), $"read the releases of frame '{frame}'");
        return (Released(i), Released(j));
        static IReadOnlyList<string> Released(bool[] flags) => ReleaseNames.Where((_, k) => flags[k]).ToList();
    }

    private List<WallPanel> Walls()
    {
        int n = 0, points = 0;
        string[] names = [], pointNames = [];
        eAreaDesignOrientation[] kinds = [];
        int[] last = [];
        double[] x = [], y = [], z = [];
        if (Names(_model.AreaObj.GetNameList, "areas").Length == 0) return [];
        Check(_model.AreaObj.GetAllAreas(ref n, ref names, ref kinds, ref points, ref last, ref pointNames, ref x, ref y, ref z), "read the areas");
        // last[i] is the index of the final corner of area i.
        return Enumerable.Range(0, n).Where(i => kinds[i] == eAreaDesignOrientation.Wall).Select(i =>
        {
            var first = i == 0 ? 0 : last[i - 1] + 1;
            return new WallPanel(names[i], Enumerable.Range(first, last[i] - first + 1).Select(k => new Xyz(x[k], y[k], z[k])).ToList());
        }).ToList();
    }

    private static IEnumerable<string> OverwriteTables(IEnumerable<string> tables) =>
        tables.Where(t => t.StartsWith("Concrete Beam Overwrites - ") || t.StartsWith("Concrete Column Overwrites - "));

    /// <summary>The framing type overwrite of every concrete frame, for example Ordinary or Program Determined.</summary>
    private Dictionary<string, string> DesignFrameTypes()
    {
        var result = new Dictionary<string, string>();
        foreach (var table in OverwriteTables(GetTables().Select(t => t.Name)))
        {
            var data = ReadTable(table, null, ["UniqueName", "FrameType"]);
            int name = data.Columns.ToList().IndexOf("UniqueName"), type = data.Columns.ToList().IndexOf("FrameType");
            if (name < 0 || type < 0) continue;
            foreach (var row in data.Rows) result[row[name] ?? ""] = row[type] ?? "";
        }
        return result;
    }

    private Dictionary<string, string> FrameSections()
    {
        var result = new Dictionary<string, string>();
        foreach (var frame in Names(_model.FrameObj.GetNameList, "frames"))
        {
            string section = "", auto = "";
            Check(_model.FrameObj.GetSection(frame, ref section, ref auto), $"read the section of frame '{frame}'");
            result[frame] = section;
        }
        return result;
    }

    private eLoadCaseType CaseType(string name)
    {
        eLoadCaseType type = default;
        int subType = 0;
        Check(_model.LoadCases.GetTypeOAPI(name, ref type, ref subType), $"read load case '{name}'");
        return type;
    }

    /// <summary>True when a static case applies a load pattern of type Quake.</summary>
    private bool IsEarthquake(string loadCase)
    {
        int n = 0;
        string[] kinds = [], names = [];
        double[] factors = [];
        Check(_model.LoadCases.StaticLinear.GetLoads(loadCase, ref n, ref kinds, ref names, ref factors), $"read the loads of '{loadCase}'");
        for (var i = 0; i < n; i++)
        {
            if (kinds[i] != "Load") continue;
            eLoadPatternType type = default;
            Check(_model.LoadPatterns.GetLoadType(names[i], ref type), $"read load pattern '{names[i]}'");
            if (type == eLoadPatternType.Quake) return true;
        }
        return false;
    }

    /// <summary>The scale factor of a spectrum case that acts in one direction. Null when it has several.</summary>
    private double? ScaleFactor(string loadCase)
    {
        int n = 0;
        string[] names = [], functions = [], systems = [];
        double[] factors = [], angles = [];
        Check(_model.LoadCases.ResponseSpectrum.GetLoads(loadCase, ref n, ref names, ref functions, ref factors, ref systems, ref angles),
            $"read the loads of '{loadCase}' (check it is a response spectrum case)");
        return n == 1 ? factors[0] : null;
    }

    private double OneMillimetre()
    {
        eForce force = default;
        eLength length = default;
        eTemperature temperature = default;
        Check(_model.GetPresentUnits_2(ref force, ref length, ref temperature), "read units");
        return length switch
        {
            eLength.inch => 1 / 25.4,
            eLength.ft => 1 / 304.8,
            eLength.micron => 1000,
            eLength.cm => 0.1,
            eLength.m => 0.001,
            _ => 1,
        };
    }
}
