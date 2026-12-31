namespace EtabsMcp;

/// <summary>Read operations on the open model. Only called on the gateway's ETABS thread.</summary>
public interface IEtabsSession
{
    StatusInfo GetStatus();
    ModelSummary GetSummary();
    LoadsInfo GetLoads();
    IReadOnlyList<TableInfo> GetTables();
    IReadOnlyList<FieldInfo> GetFields(string table);
    TableData ReadTable(string table, IReadOnlyList<string>? cases);
    FrameForces GetFrameForces(IReadOnlyList<string> frames, string? label, string? story, IReadOnlyList<string> cases);
}

public record StatusInfo(
    string EtabsVersion, string ModelFile, bool ModelLocked, string ApiUnits,
    int CasesFinished, int CasesTotal, string ServerMode, string? Warning);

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

/// <param name="Cases">Cases and combinations asked for. Empty when the selection in ETABS was used.</param>
public record TableData(
    string ModelFile, string Table, IReadOnlyList<string> Columns, IReadOnlyList<string> Units,
    IReadOnlyList<string?[]> Rows, IReadOnlyList<string> Cases, string? Warning);

public record FrameForceRow(
    string Frame, string Label, string Story, string Case, string StepType, double StepNumber, double Station,
    double P, double V2, double V3, double T, double M2, double M3);

public record FrameForces(
    string ModelFile, string ForceUnit, string LengthUnit, string MomentUnit,
    IReadOnlyList<FrameForceRow> Rows, string? Warning);
