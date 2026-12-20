using MahjongXiv.Engine;
using Xunit;

namespace MahjongXiv.Engine.Tests;

/// <summary>Step 9 Part B: <see cref="EvalOptions.DangerRefine"/> (the <c>refine</c> argument of <see cref="DangerCalculator.Assess"/>).</summary>
public class DangerRefineTests
{
    private static int I(string tile) => Tiles.Index(tile);

    // Retune 1 of the DangerRefine gate (spec value 0.80).
    private const double InnerFactor = 0.72;

    // A riichi with an unrelated river: the tiles tested below are all live (no suji, no kabe).
    private static readonly ThreatInfo[] Riichi = [new ThreatInfo { River = [I("1z"), I("9m"), I("1p")] }];

    private static (DangerAssessment Off, DangerAssessment On) Both(string tile, int[] seen, IReadOnlyList<ThreatInfo>? threats = null, int roundWind = -1)
    {
        threats ??= Riichi;
        DangerAssessment off = DangerCalculator.Assess(I(tile), threats, seen, roundWind);
        DangerAssessment on = DangerCalculator.Assess(I(tile), threats, seen, roundWind, refine: true);
        return (off, on);
    }

    private static int[] Seen(params (string Tile, int Count)[] entries)
    {
        var seen = new int[Tiles.TypeCount];
        foreach ((string tile, int count) in entries)
            seen[I(tile)] = count;
        return seen;
    }

    [Fact]
    public void Rank3_WithThreeVisibleFours_IsOneChanceAt080()
    {
        (DangerAssessment off, DangerAssessment on) = Both("3m", Seen(("4m", 3)));
        Assert.Equal("Live 3/7", off.Tag);
        Assert.Equal("One-chance", on.Tag);
        Assert.Equal(off.DealInProbability * InnerFactor, on.DealInProbability, 10);
    }

    [Fact]
    public void Rank7_WithThreeVisibleFives_IsOneChanceAt080()
    {
        (DangerAssessment off, DangerAssessment on) = Both("7s", Seen(("5s", 3)));
        Assert.Equal(off.DealInProbability * InnerFactor, on.DealInProbability, 10);
    }

    [Fact]
    public void Rank5_OneSideWeakened_Unchanged()
    {
        (DangerAssessment off, DangerAssessment on) = Both("5p", Seen(("6p", 3)));
        Assert.Equal(off, on);
    }

    [Fact]
    public void Rank5_BothSidesWeakened_IsOneChanceAt080()
    {
        (DangerAssessment off, DangerAssessment on) = Both("5p", Seen(("6p", 3), ("3p", 3)));
        Assert.Equal("Live mid", off.Tag);
        Assert.Equal("One-chance", on.Tag);
        Assert.Equal(off.DealInProbability * InnerFactor, on.DealInProbability, 10);
    }

    [Fact]
    public void Rank2_OneChance_IdenticalWithAndWithoutRefine()
    {
        (DangerAssessment off, DangerAssessment on) = Both("2s", Seen(("3s", 3)));
        Assert.Equal("One-chance", off.Tag);
        Assert.Equal(off, on);
    }

    [Fact]
    public void DoubleWind_EastIntoEastSeatRiichiInEastRound_Is125xLoss()
    {
        ThreatInfo[] eastRiichi = [new ThreatInfo { River = [I("9m")], SeatWind = 0, IsDealer = true }];
        (DangerAssessment off, DangerAssessment on) = Both("1z", Seen(("1z", 1)), eastRiichi, roundWind: 0);
        Assert.Equal(off.DealInProbability, on.DealInProbability, 10);
        Assert.Equal(off.ExpectedLoss * 1.25, on.ExpectedLoss, 6);
        Assert.EndsWith(" (double wind)", on.Tag);
    }

    [Fact]
    public void DoubleWind_EastIntoSouthSeatRiichi_Unchanged()
    {
        ThreatInfo[] southRiichi = [new ThreatInfo { River = [I("9m")], SeatWind = 1 }];
        (DangerAssessment off, DangerAssessment on) = Both("1z", Seen(("1z", 1)), southRiichi, roundWind: 0);
        Assert.Equal(off, on);
    }

    [Fact]
    public void RefineFalse_IsTheDefault()
    {
        int[] seen = Seen(("4m", 3));
        Assert.Equal(
            DangerCalculator.Assess(I("3m"), Riichi, seen),
            DangerCalculator.Assess(I("3m"), Riichi, seen, refine: false));
    }
}
