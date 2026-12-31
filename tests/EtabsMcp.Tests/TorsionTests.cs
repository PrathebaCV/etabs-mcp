namespace EtabsMcp.Tests;

public class TorsionTests
{
    /// <summary>
    /// A one-storey building with a rigid floor on known springs, solved exactly. Lines along Y at (x, stiffness),
    /// lines along X at (y, stiffness). The load acts in Y at the centre of mass.
    /// </summary>
    private static DirectionTorsion Solve((double X, double K)[] y, (double Y, double K)[] x, double massAt, double radius, double load = 1000)
    {
        const double ratio = 0.05, low = -10, high = 10;
        double ky = y.Sum(l => l.K), centre = y.Sum(l => l.X * l.K) / ky, kx = x.Sum(l => l.K), centreY = x.Sum(l => l.Y * l.K) / kx;
        var twisting = y.Sum(l => l.K * Math.Pow(l.X - centre, 2)) + x.Sum(l => l.K * Math.Pow(l.Y - centreY, 2));
        double[] shifts = [0, ratio * (high - low), -ratio * (high - low)];
        var rotation = shifts.Select(s => load * (massAt + s - centre) / twisting).ToArray();
        double Move(double at, int step) => load / ky + rotation[step] * (at - centre);

        var joints = new[] { low, -3, 4, high }.Select(at => new FloorJoint("1", at, Move(at, 0), Move(at, 1), Move(at, 2))).ToList();
        var bases = y.Select(l => new BaseJoint(centreY, l.X, true, [.. shifts.Select((_, s) => -l.K * Move(l.X, s))], [0, 0, 0]))
            .Concat(x.Select(l => new BaseJoint(l.Y, centre, false, [0, 0, 0], [.. rotation.Select(q => l.K * q * (l.Y - centreY))]))).ToList();
        return TorsionAnalysis.Analyse("Y", "EY", ratio, joints, [new("1", 100, radius, massAt)], bases, 0.1);
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(-1000)]
    public void Recovers_a_known_centre_of_stiffness_and_twisting_stiffness(double load)
    {
        // Centre of stiffness at (-8*300 + 2*600 + 8*100) / 1000 = -0.4.
        var result = Solve([(-8, 300), (2, 600), (8, 100)], [(-5, 200), (5, 200)], massAt: 1, radius: 6, load);
        var floor = Assert.Single(result.Floors);
        Assert.Equal(-0.4, floor.CentreOfStiffness, 6);
        Assert.Equal(1.4, floor.MassToStiffness, 6);
        Assert.Equal(-0.4, result.CentreOfStiffnessAtBase, 6);

        var twisting = 300 * 7.6 * 7.6 + 600 * 2.4 * 2.4 + 100 * 8.4 * 8.4 + 2 * 200 * 25;
        Assert.Equal(Math.Sqrt(twisting / 1000) / 6, floor.FrequencyRatio, 6);
        Assert.Equal(0, floor.FitError, 9);

        Assert.Equal([0.3, 0.6, 0.1], result.Lines.Where(l => l.Kind != "columns").Select(l => Math.Round(l.SwayShare, 6)));
        Assert.Equal(2 * 200 * 25 / twisting, result.TwistResistedAcrossLoad, 6);
        Assert.Equal(1, result.Lines.Sum(l => l.TwistShare) + result.TwistResistedAcrossLoad, 6);
    }

    [Fact]
    public void A_symmetric_building_has_no_gap_and_no_cause()
    {
        var result = Solve([(-8, 500), (8, 500)], [(-5, 200), (5, 200)], massAt: 0, radius: 6);
        Assert.Equal(0, result.Floors[0].MassToStiffness, 9);
        Assert.Equal(0, result.Coupling[0].TwistInSwayMode, 9);
        Assert.Empty(TorsionCauses.Find([result], []));
    }

    [Theory]
    [InlineData(0, 1.2, 0)]
    [InlineData(0.01, 3, 0)]
    [InlineData(0.3, 0.9539392, 0.5)]   // f*f + g*g = 1: the two frequencies coincide and sway and twist mix equally.
    public void Coupling_is_worst_when_frequencies_coincide(double gap, double frequency, double expected) =>
        Assert.Equal(expected, TorsionAnalysis.TwistInSwayMode(gap, frequency), 3);

    [Fact]
    public void A_weak_building_is_flagged_even_when_sway_and_twist_barely_mix()
    {
        // Stiff core in the middle and little else.
        var result = Solve([(-8, 60), (0, 1000), (8, 60)], [(-5, 60), (5, 60)], massAt: 1, radius: 6);
        Assert.True(result.AverageFrequencyRatio < 1);
        Assert.True(result.Coupling[0].TwistInSwayMode < 0.1);
        Assert.Contains("twists more easily", TorsionCauses.Find([result], [])[0].Cause);
    }

    [Fact]
    public void A_gap_is_the_only_cause_when_twisting_stiffness_is_ample()
    {
        // Stiff lines at both edges, one much stiffer, and a large gap.
        var result = Solve([(-10, 900), (10, 300)], [(-9, 600), (9, 600)], massAt: 2, radius: 6);
        Assert.True(result.AverageFrequencyRatio > 1.3);
        Assert.Contains("apart", Assert.Single(TorsionCauses.Find([result], [])).Cause);
    }

    [Theory]
    [InlineData(0.997, 0, 0.003, "X sway")]
    [InlineData(0.002, 0.422, 0.576, "twist coupled with Y sway")]
    [InlineData(0.001, 0.58, 0.419, "Y sway coupled with twist")]
    [InlineData(0.02, 0.03, 0.95, "twist")]
    [InlineData(0.6, 0.38, 0.02, "sway in X and Y together")]
    public void Modes_are_described(double x, double y, double twist, string expected) =>
        Assert.Equal(expected, TorsionCauses.Describe(x, y, twist));
}
