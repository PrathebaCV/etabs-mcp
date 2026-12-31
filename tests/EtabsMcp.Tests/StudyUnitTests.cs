using ModelContextProtocol;

namespace EtabsMcp.Tests;

public class StudyRulesTests
{
    private static void Check(double millimetre, params StudyChange[] changes) => StudyRules.Check([new("a", changes)], millimetre);

    [Fact]
    public void Good_requests_pass()
    {
        Check(1, new StudyChange("set_section", ["C1"], Depth: 1200, Width: 380), new StudyChange("set_section", ["C1"], Section: "COL"),
            new StudyChange("add_wall", ["C1", "C2"]), new StudyChange("add_wall", ["C1", "C2"], Thickness: 200),
            new StudyChange("set_wall_thickness", Section: "W200", Thickness: 250), new StudyChange("set_wall_thickness", ["W1"], Thickness: 250));
        Check(0.001, new StudyChange("set_section", ["C1"], Depth: 1.2, Width: 0.38));
    }

    public static TheoryData<StudyChange, string> Mistakes => new()
    {
        { new("delete_wall", ["W1"]), "unknown action" },
        { new("set_section", Depth: 1200, Width: 380), "labels" },
        { new("set_section", ["C1"]), "either section" },
        { new("set_section", ["C1"], Section: "COL", Depth: 1200, Width: 380), "either section" },
        { new("set_section", ["C1"], Depth: 1200), "both" },
        { new("set_section", ["C1"], Depth: 1.2, Width: 0.38), "Check the unit" },
        { new("set_section", ["C1"], Depth: double.NaN, Width: 380), "Check the unit" },
        { new("set_section", ["C1"], Thickness: 200), "for walls" },
        { new("add_wall", ["C1"]), "two columns" },
        { new("add_wall", ["C1", "C2"], Thickness: -200), "Check the unit" },
        { new("set_wall_thickness", ["W1"]), "new thickness" },
        { new("set_wall_thickness", Thickness: 250), "name the walls" },
    };

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void Mistakes_are_explained(StudyChange change, string expected) =>
        Assert.Contains(expected, Assert.Throws<McpException>(() => Check(1, change)).Message);

    [Fact]
    public void Options_need_a_number_and_different_names()
    {
        StudyChange[] change = [new("add_wall", ["C1", "C2"])];
        Assert.Throws<McpException>(() => StudyRules.Check([], 1));
        Assert.Throws<McpException>(() => StudyRules.Check([new("a", change), new("A ", change)], 1));
        Assert.Throws<McpException>(() => StudyRules.Check([new("a", [])], 1));
        Assert.Throws<McpException>(() => StudyRules.Check([new(" ", change)], 1));
        Assert.Throws<McpException>(() => StudyRules.Check(Enumerable.Range(0, 7).Select(i => new StudyOption($"{i}", change)).ToList(), 1));
    }

    [Fact]
    public void Only_real_model_differences_count_as_unsaved()
    {
        var folder = Directory.CreateTempSubdirectory("etabs-mcp-test").FullName;
        try
        {
            string Text(string name, string section, string log)
            {
                var file = Path.Combine(folder, name);
                File.WriteAllLines(file, [$"$ File {file} saved today", "$ FRAME SECTIONS", section, "$ LOG", log]);
                return file;
            }
            var saved = Text("a.$et", "D 760 B 380", "saved once");
            Assert.True(StudyRules.SameModel(saved, Text("b.e2k", "D 760 B 380", "saved twice")));
            var designed = Path.Combine(folder, "d.e2k");
            File.WriteAllLines(designed, ["$ File d", "$ FRAME SECTIONS", "D 760 B 380", "", "$ SECTION DESIGNER SECTIONS", "$ LOG"]);
            Assert.True(StudyRules.SameModel(saved, designed));
            Assert.False(StudyRules.SameModel(saved, Text("c.e2k", "D 1200 B 380", "saved once")));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void The_main_mode_is_the_one_that_moves_most()
    {
        ModeCoupling[] modes = [new("1", 1.0, 0.99, 0, 0.01, ""), new("2", 0.8, 0, 0.42, 0.58, ""), new("3", 0.7, 0, 0.58, 0.42, "")];
        Assert.Equal(new SwayMode("Y", "3", 0.7, 0.58, 0.42), StudyRules.MainMode("Y", modes));
        Assert.Equal("1", StudyRules.MainMode("X", modes)!.Mode);
        Assert.Null(StudyRules.MainMode("X", []));
    }
}
