using MahjongXiv.Engine;
using MahjongXiv.Simulator;
using Xunit;

namespace MahjongXiv.Simulator.Tests;

public class HarnessTests
{
    [Fact]
    public void ParseOptions_SetsPropertyCaseInsensitively()
    {
        EvalOptions opts = Policies.ParseOptions(["shapelookahead=off"]);
        Assert.False(opts.ShapeLookahead);
        Assert.Equal(EvalOptions.Default with { ShapeLookahead = false }, opts);
    }

    [Fact]
    public void ParseOptions_ParsesIntAndBoolSpellings()
    {
        EvalOptions opts = Policies.ParseOptions(["ShapeReference=9", "smartdama=0", "sakigiri=false"]);
        Assert.Equal(9, opts.ShapeReference);
        Assert.False(opts.SmartDama);
        Assert.False(opts.Sakigiri);
        Assert.True(Policies.ParseOptions(["smartdama=on"]).SmartDama);
    }

    [Fact]
    public void ParseOptions_NoKeysIsDefault()
        => Assert.Equal(EvalOptions.Default, Policies.ParseOptions([]));

    [Fact]
    public void ParseOptions_LegacyKey()
        => Assert.Equal(EvalOptions.Legacy, Policies.ParseOptions(["legacy=on"]));

    [Fact]
    public void ParseOptions_DoesNotMutateDefault()
    {
        Policies.ParseOptions(["shapelookahead=off"]);
        Assert.True(EvalOptions.Default.ShapeLookahead);
    }

    [Theory]
    [InlineData("nosuchflag=on")]
    [InlineData("shapelookahead=maybe")]
    [InlineData("shapereference=abc")]
    public void ParseOptions_RejectsBadInput(string token)
        => Assert.Throws<ArgumentException>(() => Policies.ParseOptions([token]));

    [Fact]
    public void ParseOptions_UnknownKeyListsValidKeys()
    {
        var ex = Assert.Throws<ArgumentException>(() => Policies.ParseOptions(["nosuchflag=on"]));
        Assert.Contains("ShapeLookahead", ex.Message);
    }

    // combined = (zq + zf) / sqrt(2); s2 = sqrt(2) puts combined exactly at 2.
    private static readonly double S2 = Math.Sqrt(2);

    public static TheoryData<double, double, double, bool, string> GateCases() => new()
    {
        // Normal rule: combined >= 2, min(zq, zf) > -1, zc > 0.
        { 2, 2, 1, false, "Accept" },
        { S2, S2, 0.01, false, "Accept" },          // combined exactly 2
        { S2, S2 - 0.01, 1, false, "Reject" },      // combined just below 2
        { 4, -0.99, 1, false, "Accept" },           // min just above -1
        { 4, -1, 1, false, "Reject" },              // min exactly -1
        { -1, 4, 1, false, "Reject" },              // min exactly -1, other side
        { 2, 2, 0, false, "Reject" },               // zc exactly 0
        { 2, 2, 0.001, false, "Accept" },           // zc just above 0
        { 2, 2, -3, false, "Reject" },

        // Prior rule: combined > -1, zc > -1.
        { 0, 0, 0, true, "AcceptNoRegression" },
        { -S2 / 2, -S2 / 2, 0, true, "Reject" },    // combined exactly -1
        { -0.7, -0.7, 0, true, "AcceptNoRegression" }, // combined ~ -0.99
        { 0, 0, -1, true, "Reject" },               // zc exactly -1
        { 0, 0, -0.99, true, "AcceptNoRegression" },
        { -3, 2, 0, true, "AcceptNoRegression" },   // prior ignores min(zq, zf)
    };

    [Theory]
    [MemberData(nameof(GateCases))]
    public void GateVerdict_Boundaries(double zq, double zf, double zc, bool prior, string expected)
        => Assert.Equal(expected, Harness.Verdict(zq, zf, zc, prior).ToString());

    [Fact]
    public void Combined_IsExactlyTwoAtBoundary()
        => Assert.Equal(2.0, Harness.Combined(S2, S2), 12);

    [Theory]
    [InlineData(0.0, 2, "+0.00")]
    [InlineData(-0.001, 2, "+0.00")]
    [InlineData(1.375, 2, "+1.38")]
    [InlineData(-4.0, 2, "-4.00")]
    [InlineData(-0.2, 0, "+0")]
    [InlineData(412.4, 0, "+412")]
    public void Signed_Formats(double value, int decimals, string expected)
        => Assert.Equal(expected, Harness.Signed(value, decimals));

    [Fact]
    public void VsBase_IdenticalEnginesPlaceExactlyHalfEveryMatch()
    {
        SimPolicy v4 = BaselinePolicies.V4Baseline;
        SeatRotatedResult r = Harness.RunSeatRotated("test", 20, 42, LivePolicies.BaselineEquivalent, [v4, v4, v4], full: false);
        Assert.Equal(20, r.Places.Length);
        foreach (double place in r.Places)
            Assert.Equal(2.5, place);
        foreach (double delta in r.ScoreDeltas)
            Assert.Equal(0.0, delta);
    }
}
