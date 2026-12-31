using System.ComponentModel;
using ModelContextProtocol;

namespace EtabsMcp;

public record StudyChange(
    [property: Description("set_section: give frames another size. add_wall: add a wall between two columns. set_wall_thickness: change existing walls")]
    string Action,
    [property: Description("Labels as shown in ETABS. set_section: columns or beams, such as C21. add_wall: exactly two columns. set_wall_thickness: walls, such as W3, or leave out for every wall with the given section")]
    string[]? Labels = null,
    [property: Description("Stories to change. Leave out for every story the labels exist on")]
    string[]? Stories = null,
    [property: Description("set_section: an existing frame section to assign, instead of depth and width. add_wall: the wall section to use; may be left out if the model has only one. set_wall_thickness: change the walls that have this section")]
    string? Section = null,
    [property: Description("set_section: new depth of a rectangular section, in the model's length unit. Material, modifiers and reinforcement settings are copied from the present section")]
    double? Depth = null,
    [property: Description("set_section: new width, in the model's length unit")]
    double? Width = null,
    [property: Description("add_wall and set_wall_thickness: thickness in the model's length unit. add_wall uses the section's own if left out")]
    double? Thickness = null);

public record StudyOption(
    [property: Description("Short name for the comparison")] string Name,
    [property: Description("Changes made together in this option. Every option starts from the model as it is now")] StudyChange[] Changes);

/// <summary>Checks a request before ETABS is touched. No ETABS dependency.</summary>
public static class StudyRules
{
    public const int MostOptions = 6;

    /// <param name="millimetre">One millimetre in the model's length unit.</param>
    public static void Check(IReadOnlyList<StudyOption> options, double millimetre)
    {
        if (options.Count is 0 or > MostOptions) throw new McpException($"Give 1 to {MostOptions} options.");
        if (options.Any(o => string.IsNullOrWhiteSpace(o.Name))) throw new McpException("Every option needs a name.");
        if (options.GroupBy(o => o.Name.Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } same)
            throw new McpException($"Two options are called '{same.Key}'.");
        foreach (var option in options)
        {
            if (option.Changes is not { Length: > 0 }) throw new McpException($"Option '{option.Name}' has no changes. The present model is always included.");
            foreach (var change in option.Changes)
                if (Problem(change, millimetre) is { } problem) throw new McpException($"Option '{option.Name}', {change.Action}: {problem}");
        }
    }

    private static string? Problem(StudyChange c, double mm)
    {
        var labels = c.Labels?.Length ?? 0;
        return c.Action switch
        {
            "set_section" when labels == 0 => "name the columns or beams in labels.",
            "set_section" when c.Thickness is not null => "thickness is for walls. Use depth and width.",
            "set_section" when c.Section is null == (c.Depth is null && c.Width is null) => "give either section, or depth and width.",
            "set_section" when c.Section is null && (c.Depth is null || c.Width is null) => "give both depth and width.",
            "set_section" => Size(c.Depth, "depth", 100, 5000) ?? Size(c.Width, "width", 100, 5000),
            "add_wall" when labels != 2 => "labels must be the two columns the wall runs between.",
            "add_wall" when c.Depth is not null || c.Width is not null => "use thickness, not depth or width.",
            "add_wall" => Size(c.Thickness, "thickness", 75, 2000),
            "set_wall_thickness" when c.Thickness is null => "give the new thickness.",
            "set_wall_thickness" when c.Depth is not null || c.Width is not null => "use thickness, not depth or width.",
            "set_wall_thickness" when labels == 0 && c.Section is null => "name the walls in labels, or their present section.",
            "set_wall_thickness" => Size(c.Thickness, "thickness", 75, 2000),
            _ => "unknown action. Use set_section, add_wall or set_wall_thickness.",
        };

        // Catches a size given in the wrong unit.
        string? Size(double? value, string name, double least, double most) =>
            value is { } v && !(v >= least * mm && v <= most * mm)
                ? $"{name} {v} is outside {least * mm:0.###} to {most * mm:0.###}, in the model's length unit. Check the unit." : null;
    }

    /// <summary>
    /// True when two ETABS text files describe the same model. Lines starting with $ are the file name and headings, and
    /// the log at the end records saves, so these are ignored. Running a design adds an empty heading, for example.
    /// </summary>
    public static bool SameModel(string textFile, string otherTextFile)
    {
        return Model(textFile).SequenceEqual(Model(otherTextFile));
        static IEnumerable<string> Model(string file) =>
            File.ReadLines(file).TakeWhile(l => !l.StartsWith("$ LOG")).Where(l => !l.StartsWith('$') && !string.IsNullOrWhiteSpace(l));
    }

    /// <summary>The mode that moves most in a direction, among the first few.</summary>
    public static SwayMode? MainMode(string direction, IReadOnlyList<ModeCoupling> modes) =>
        modes.MaxBy(m => direction == "X" ? m.X : m.Y) is { } m
            ? new SwayMode(direction, m.Mode, m.Period, direction == "X" ? m.X : m.Y, m.Twist) : null;
}
