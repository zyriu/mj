using MahjongXiv.Engine;
using Xunit;

namespace MahjongXiv.Engine.Tests;

/// <summary>Step 9 Part C: <see cref="EvalOptions.DamaAwareness"/> late defensive cut.</summary>
public class DamaAwarenessTests
{
    private static int I(string tile) => Tiles.Index(tile);

    // Retune 1 narrowed the window to 12 draws (spec: 20, test hand at 16).
    private const int LateDraws = 10;

    // 3-shanten: 123m + 68m + 23s + 11z pair, floating 5p, 9s, 2z, 3z, 4z. By value the guest wind 2z goes first.
    private const string ThreeShanten = "12368m5p239s11234z";

    // 1-shanten: 123m 678m 234s + 11z pair, floating 5p, 9s, 4z.
    private const string OneShanten = "123678m5p234s9s114z";

    // 9s is in two opponents' rivers; 5p and the honors are in nobody's river.
    private static readonly IReadOnlyList<int>[] Rivers = [[I("9s"), I("1p")], [I("9s")], [I("1p")]];

    private static TurnDecision Decide(string hand, int remainingDraws, bool damaAwareness)
        => TurnPolicy.Decide(new TurnInput
        {
            Counts14 = Tiles.ParseCounts(hand),
            Context = new EvalContext { Closed = true, SeatWind = 1, RoundWind = 0, RemainingDraws = remainingDraws },
            AllOpponentRivers = Rivers,
            Options = EvalOptions.Default with { DamaAwareness = damaAwareness },
        });

    [Fact]
    public void LateHopelessHand_CutsTheTileSafeAgainstMostOpponents()
    {
        TurnDecision dec = Decide(ThreeShanten, remainingDraws: LateDraws, damaAwareness: true);
        Assert.Equal(I("9s"), dec.Discard);
        Assert.Equal("late defensive cut", dec.Reason);
        Assert.False(dec.IsFold);
    }

    [Fact]
    public void ThirtyDrawsLeft_NormalValueDiscard()
    {
        TurnDecision dec = Decide(ThreeShanten, remainingDraws: 30, damaAwareness: true);
        TurnDecision off = Decide(ThreeShanten, remainingDraws: 30, damaAwareness: false);
        Assert.Equal(off.Discard, dec.Discard);
        Assert.Equal(I("2z"), dec.Discard);
        Assert.Equal("best value", dec.Reason);
    }

    [Fact]
    public void OneShanten_NormalValueDiscard()
    {
        TurnDecision dec = Decide(OneShanten, remainingDraws: LateDraws, damaAwareness: true);
        TurnDecision off = Decide(OneShanten, remainingDraws: LateDraws, damaAwareness: false);
        Assert.Equal(off.Discard, dec.Discard);
        Assert.Equal(off.Reason, dec.Reason);
        Assert.NotEqual("late defensive cut", dec.Reason);
    }

    [Fact]
    public void FlagOff_NormalValueDiscard()
    {
        TurnDecision dec = Decide(ThreeShanten, remainingDraws: LateDraws, damaAwareness: false);
        Assert.Equal(I("2z"), dec.Discard);
        Assert.Equal("best value", dec.Reason);
    }
}
