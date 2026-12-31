namespace EtabsMcp;

/// <summary>Operations on the open model. Only called on the gateway's ETABS thread.</summary>
public interface IEtabsSession
{
    StatusInfo GetStatus();
    ModelSummary GetSummary();
    LoadsInfo GetLoads();
    IReadOnlyList<TableInfo> GetTables();
    IReadOnlyList<FieldInfo> GetFields(string table);
    TableData ReadTable(string table, IReadOnlyList<string>? cases, IReadOnlyList<string>? columns = null, string? group = null);
    FrameForces GetFrameForces(IReadOnlyList<string> frames, string? label, string? story, IReadOnlyList<string> cases);
    MemberReport GetMembers(IReadOnlyList<string> frames, string? label, string? story);
    DesignSummary GetDesignSummary();
    SeismicCheck GetSeismicCheck(SeismicRequest request);
    TorsionReport GetTorsionDiagnosis();

    // Study mode and above.
    StudyReport RunStudy(string modelFile, IReadOnlyList<StudyOption> options, Action<string> progress);

    // Operate mode only.
    AnalysisResult RunAnalysis(string modelFile, IReadOnlyList<string> cases);
    SaveResult SaveModelAs(string modelFile, string newFile);
}

public record StatusInfo(
    string EtabsVersion, string ModelFile, bool ModelLocked, string ApiUnits,
    int CasesFinished, int CasesTotal, string? LastAnalysis, bool ConcreteDesignAvailable, bool SteelDesignAvailable,
    string ServerMode, string? Warning);

public record StoryInfo(string Name, double Elevation, double Height);

public record ModelSummary(
    string ModelFile, string LengthUnit, double BaseElevation, IReadOnlyList<StoryInfo> Stories,
    int Points, int Frames, int Areas,
    IReadOnlyList<string> MaterialsDefined, IReadOnlyList<string> FrameSectionsDefined,
    IReadOnlyList<string> AreaSectionsDefined);

public record LoadPatternInfo(string Name, string Type, double SelfWeightMultiplier);
public record LoadCaseInfo(string Name, string Type, string Status);
public record ComboItem(string Name, string Kind, double ScaleFactor);
public record ComboInfo(string Name, string Type, IReadOnlyList<ComboItem> Items);

public record LoadsInfo(
    string ModelFile, IReadOnlyList<LoadPatternInfo> Patterns,
    IReadOnlyList<LoadCaseInfo> Cases, IReadOnlyList<ComboInfo> Combinations);

public record TableInfo(string Name, bool Importable);
public record FieldInfo(string Name, string Description, string Units, bool Importable);

/// <param name="Cases">Cases and combinations the rows are for. Empty when the table does not depend on them.</param>
public record TableData(
    string ModelFile, string Table, IReadOnlyList<string> Columns, IReadOnlyList<string> Units,
    IReadOnlyList<string?[]> Rows, IReadOnlyList<string> Cases, string? Warning);

public record FrameForceRow(
    string Frame, string Label, string Story, string Case, string StepType, double StepNumber, double Station,
    double P, double V2, double V3, double T, double M2, double M3);

public record FrameForces(
    string ModelFile, string ForceUnit, string LengthUnit, string MomentUnit,
    IReadOnlyList<FrameForceRow> Rows, string? Warning);

/// <param name="Support">restraint, column, wall, beam, pinned members only, or none.</param>
/// <param name="Released">Moment components of the member itself that are released at this end.</param>
public record MemberEnd(
    string Point, double X, double Y, double Z, string Support, IReadOnlyList<string> Released,
    IReadOnlyList<ConnectedFrame> Frames, IReadOnlyList<string> Walls);

/// <param name="SupportsBetweenEnds">Columns and walls the member passes over, with the distance from end I.</param>
/// <param name="Modifiers">Stiffness modifiers other than 1, section and object multiplied together.</param>
public record MemberInfo(
    string UniqueName, string Label, string Story, string Type, string Section, string? Material,
    double? Depth, double? Width, double Length, double ClearLength, bool LikelyCantilever,
    IReadOnlyList<MidSupport> SupportsBetweenEnds, string? DesignFrameType,
    IReadOnlyDictionary<string, double> Modifiers, IReadOnlyList<string> Groups, MemberEnd EndI, MemberEnd EndJ);

public record MidSupport(string Kind, string UniqueName, string? Label, double DistanceFromI);

public record MemberReport(string ModelFile, string LengthUnit, IReadOnlyList<MemberInfo> Members);

public record SeismicRequest(
    IReadOnlyList<string> StaticCases, IReadOnlyList<string> SpectrumCases, double? DriftLimit, double? TorsionLimit,
    double? TorsionMaxOverMinLimit = null);

/// <param name="Backup">Copy of the model file as it was before the run. Null when nothing was run.</param>
public record AnalysisResult(
    string ModelFile, bool Ran, double Seconds, IReadOnlyDictionary<string, string> Cases, string? Backup, IReadOnlyList<string> Notes);

public record SaveResult(string OriginalFile, string NewFile, IReadOnlyList<string> Notes);
