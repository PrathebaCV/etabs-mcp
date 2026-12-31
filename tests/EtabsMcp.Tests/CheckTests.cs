using ModelContextProtocol;

namespace EtabsMcp.Tests;

public class GroupingAndUnitTests
{
    private static readonly TableData Beams = new("m.EDB", "Beams",
        ["Story", "Label", "V", "M", "As"], ["", "", "N", "N-mm", "mm2"],
        [["1", "B1", "1500", "2000000", "623"], ["1", "B2", "-2500", "1000000", "808"], ["2", "B1", null, "500000", "452"]],
        [], null);

    [Fact]
    public void Grouping_counts_and_gives_min_and_max()
    {
        var page = TableQuery.Apply(Beams, groupBy: ["story"], summarize: ["V"], sortBy: "Count", descending: true);
        Assert.Equal(["Story", "Count", "Min V", "Max V"], page.Columns);
        Assert.Equal(new[] { "1", "2", "-2500", "1500" }, page.Rows[0]);
        Assert.Equal(new[] { "2", "1", null, null }, page.Rows[1]);
        Assert.Equal((3, 2), (page.TotalRows, page.MatchingRows));
        Assert.Equal("N", page.Units["Max V"]);
    }

    [Fact]
    public void Filters_apply_before_grouping() =>
        Assert.Equal("1", Assert.Single(TableQuery.Apply(Beams, groupBy: ["Story"], filters: [new("As", "gt", "700")]).Rows)[1]);

    [Fact]
    public void In_matches_any_value()
    {
        Assert.Equal(2, TableQuery.Apply(Beams, filters: [new("Label", "in", Values: ["b1", "B9"])]).MatchingRows);
        Assert.Equal(1, TableQuery.Apply(Beams, filters: [new("As", "in", Values: ["808.0"])]).MatchingRows);
    }

    [Fact]
    public void Bad_grouping_requests_are_explained()
    {
        Assert.Throws<McpException>(() => TableQuery.Apply(Beams, fields: ["V"], groupBy: ["Story"]));
        Assert.Throws<McpException>(() => TableQuery.Apply(Beams, summarize: ["V"]));
        Assert.Throws<McpException>(() => TableQuery.Apply(Beams, filters: [new("Label", "in")]));
        Assert.Throws<McpException>(() => TableQuery.Apply(Beams, filters: [new("Label", "eq")]));
    }

    [Fact]
    public void Only_touched_columns_are_requested()
    {
        Assert.Null(TableQuery.ColumnsNeeded(null, [new("V", "gt", "1")], "M", null, null));
        Assert.Equal(["Label", "V", "M"], TableQuery.ColumnsNeeded(["Label"], [new("V", "gt", "1")], "M", null, null));
        Assert.Equal(["Story", "V"], TableQuery.ColumnsNeeded(null, null, "Count", ["Story"], ["V"]));
    }

    [Fact]
    public void Kilonewtons_change_forces_and_moments_only()
    {
        var data = TableQuery.InKilonewtons(Beams);
        Assert.Equal(["", "", "kN", "kN-m", "mm2"], data.Units);
        Assert.Equal(new[] { "1", "B2", "-2.5", "1", "808" }, data.Rows[1]);
        Assert.Null(data.Rows[2][2]);
    }

    [Theory]
    [InlineData("N/mm", "kN/m", 1)]
    [InlineData("kN-m", "kN-m", 1)]
    [InlineData("N-m", "kN-m", 0.001)]
    public void Kilonewton_factors(string from, string to, double factor)
    {
        var result = TableQuery.Kilonewtons(from)!.Value;
        Assert.Equal(to, result.Units);
        Assert.Equal(factor, result.Factor, 12);
    }

    [Theory]
    [InlineData("mm2/mm")]
    [InlineData("N/mm2")]
    [InlineData("kip-ft")]
    [InlineData("mm")]
    [InlineData("")]
    public void Other_units_are_left_alone(string unit) => Assert.Null(TableQuery.Kilonewtons(unit));
}

public class MemberGeometryTests
{
    private static readonly FrameLine Girder = new("g", "S", new(0, 0, 3000), new(6000, 0, 3000));

    [Theory]
    [InlineData(0, 0, 3000, "I")]
    [InlineData(6000, 0, 3000, "J")]
    [InlineData(2500, 0.5, 3000, "along")]
    [InlineData(2500, 50, 3000, null)]
    [InlineData(6100, 0, 3000, null)]
    public void A_frame_is_found_at_its_ends_and_along_its_length(double x, double y, double z, string? expected) =>
        Assert.Equal(expected, MemberGeometry.MeetsAt(Girder, new(x, y, z), 1));

    [Theory]
    [InlineData(1000, 0, 2900, true)]
    [InlineData(1000, 0, 1500, true)]
    [InlineData(1000, 200, 2900, false)]
    [InlineData(1000, 0, 3200, false)]
    public void Walls_are_found_anywhere_on_their_face(double x, double y, double z, bool expected) =>
        Assert.Equal(expected, MemberGeometry.Touches(
            new("w", [new(0, 0, 0), new(2000, 0, 0), new(2000, 0, 2900), new(0, 0, 2900)]), new(x, y, z), 1));

    private static ConnectedFrame Frame(string type, string at, bool released) => new("f", "F", "1", type, "S", at, released);

    [Fact]
    public void Support_names_what_holds_the_end()
    {
        Assert.Equal("restraint", MemberGeometry.Support(true, false, []));
        Assert.Equal("column", MemberGeometry.Support(false, true, [Frame("Beam", "I", true), Frame("Column", "J", false)]));
        Assert.Equal("wall", MemberGeometry.Support(false, true, []));
        Assert.Equal("beam", MemberGeometry.Support(false, false, [Frame("Beam", "along", false)]));
        Assert.Equal("pinned members only", MemberGeometry.Support(false, false, [Frame("Beam", "I", true), Frame("Beam", "J", true)]));
        Assert.Equal("none", MemberGeometry.Support(false, false, []));
    }

    [Theory]
    [InlineData("Beam", "column", false, "pinned members only", false, true)]
    [InlineData("Beam", "none", false, "wall", false, true)]
    [InlineData("Beam", "column", false, "column", false, false)]
    [InlineData("Beam", "column", false, "beam", false, false)]
    [InlineData("Beam", "column", true, "none", false, false)]
    [InlineData("Column", "restraint", false, "none", false, false)]
    public void Cantilevers_have_one_fixed_end_and_one_unsupported(string type, string i, bool ri, string j, bool rj, bool expected) =>
        Assert.Equal(expected, MemberGeometry.LikelyCantilever(type, i, ri, j, rj, false));

    [Fact]
    public void A_beam_running_over_a_column_is_not_a_cantilever()
    {
        Assert.False(MemberGeometry.LikelyCantilever("Beam", "pinned members only", false, "column", false, heldBetween: true));
        Assert.Equal(683, MemberGeometry.Station(Girder, new(683, 0, 3000), 1));
        Assert.Null(MemberGeometry.Station(Girder, new(0, 0, 3000), 1));
        Assert.Null(MemberGeometry.Station(Girder, new(683, 0, 100), 1));
    }
}

public class ModelCheckTests
{
    private static TableData Table(string[] columns, params string?[][] rows) =>
        new("m.EDB", "T", columns, columns.Select(c => c is "FX" or "FY" ? "N" : "").ToList(), rows, [], null);

    [Fact]
    public void Design_groups_errors_by_member_and_finds_governing_values()
    {
        const string error = "Shear too high";
        var result = ModelChecks.Design(Table(
            ["Story", "Label", "UniqueName", "DesignSect", "Station", "AsTopCombo", "AsTop", "VCombo", "VRebar", "WarnMsg", "ErrMsg"],
            ["1", "B2", "10", "S1", "0", "C1", "808", "C2", null, "No Message", error],
            ["1", "B2", "10", "S1", "267", "C1", "808", "C2", null, "No Message", error],
            ["2", "B2", "20", "S1", "0", "C1", "808", "C2", null, "No Message", error],
            ["1", "B9", "30", "S2", "0", "C3", "928", "C4", "3.01", "No Message", "No Message"]));

        Assert.Equal((3, 2), (result.Members, result.MembersWithErrors));
        var group = Assert.Single(result.Errors);
        Assert.Equal((2, "S1", error), (group.Members, group.Section, group.Message));
        Assert.Equal(["B2"], group.LabelsByStory["1"]);
        Assert.Empty(result.Warnings);
        Assert.Equal(["AsTop", "VRebar"], result.Governing.Select(g => g.Quantity));
        Assert.Equal((928, "B9", "C3"), (result.Governing[0].Value, result.Governing[0].Label, result.Governing[0].Combination));
    }

    private static readonly IReadOnlyList<BaseShear> Shears = ModelChecks.BaseShears(Table(["OutputCase", "FX", "FY"],
        ["EX", "-1283000", "0"], ["EY", "0.002", "-1283000"], ["specx", "58500", "2900"], ["specy", "2900", "65300"]));

    [Fact]
    public void Spectrum_is_compared_with_the_static_case_in_the_same_direction()
    {
        var checks = ModelChecks.CompareSpectrum(Shears, ["EX", "EY"], new Dictionary<string, double?> { ["specx"] = 981, ["specy"] = 981 });
        Assert.Equal(["EX", "EY"], checks.Select(c => c.StaticCase));
        Assert.Equal(0.0456, checks[0].SpectrumToStatic);
        Assert.Equal(21.9316, checks[0].MultiplierToMatchStatic);
        Assert.Equal(981, checks[0].CurrentScaleFactor);
    }

    [Fact]
    public void Torsion_ignores_the_direction_across_the_load()
    {
        var data = Table(["Story", "OutputCase", "Direction", "Ratio"],
            ["G", "specy", "X", "1.94"], ["G", "specy", "Y", "1.28"], ["1", "specy", "Y", "1.27"]);
        var result = Assert.Single(ModelChecks.Torsion(data, Shears, 1.2));
        Assert.Equal((1.28, "G", (bool?)false), (result.MaxOverAverage, result.Story, result.WithinLimit));
    }

    [Theory]
    [InlineData("1.2", 1.5, true)]    // The IS 1893 trigger of 1.5 on maximum over minimum is only 1.2 in ETABS terms.
    [InlineData("1.21", 1.53, false)]
    [InlineData("1.501", 3.01, false)]
    [InlineData("2.4", null, false)]
    public void Maximum_over_minimum_follows_from_the_ETABS_ratio(string ratio, double? expected, bool within)
    {
        var data = Table(["Story", "OutputCase", "Direction", "Ratio"], ["1", "EY", "Y", ratio]);
        var result = Assert.Single(ModelChecks.Torsion(data, Shears, null, 1.5));
        Assert.Equal((expected, (bool?)within), (result.MaxOverMin, result.WithinLimit));
        Assert.Null(ModelChecks.Torsion(data, Shears, null)[0].WithinLimit);
    }

    [Fact]
    public void Drift_limit_is_optional()
    {
        var data = Table(["Story", "OutputCase", "Direction", "Drift"], ["1", "EX", "X", "0.001"], ["2", "EX", "X", "-0.005"]);
        Assert.Equal((0.005, null), (ModelChecks.Drifts(data, null)[0].Drift, ModelChecks.Drifts(data, null)[0].WithinLimit));
        Assert.False(ModelChecks.Drifts(data, 0.004)[0].WithinLimit);
    }

    [Fact]
    public void Only_changed_framing_types_are_listed()
    {
        var data = Table(["UniqueName", "FrameType"], ["1", "Ordinary"], ["2", "Program Determined"], ["3", "Ordinary"]);
        var group = Assert.Single(ModelChecks.FramingOverwrites(data, new Dictionary<string, string> { ["1"] = "S", ["3"] = "S" }));
        Assert.Equal(("Ordinary", "S", 2), (group.FrameType, group.Section, group.Members));
    }
}
