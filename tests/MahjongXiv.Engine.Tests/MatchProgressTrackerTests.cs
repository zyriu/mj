using MahjongXiv.Engine;
using Xunit;

namespace MahjongXiv.Engine.Tests;

public class MatchProgressTrackerTests
{
    private const int East = 0, South = 1, West = 2, North = 3;

    private static readonly int?[] Fresh = [25000, 25000, 25000, 25000];
    private static readonly int?[] MidMatch = [31000, 22000, 24000, 23000];

    [Fact]
    public void FreshMatch_StartsAtEast1_Honba0()
    {
        var t = new MatchProgressTracker();
        t.OnHandStart(South, Fresh, isQuickMatch: false);

        Assert.True(t.HasHand);
        Assert.Equal(0, t.DealershipIndex);
        Assert.Equal(0, t.Honba);
        Assert.Equal(0, t.CarriedSticks);
    }

    [Fact]
    public void JoinedMidMatch_IndexStaysUnknown_HonbaStillTracks()
    {
        var t = new MatchProgressTracker();
        t.OnHandStart(West, MidMatch, isQuickMatch: false);
        Assert.Equal(-1, t.DealershipIndex);

        // Dealership passes after a draw: honba carries.
        t.OnHandEnd(exhaustiveDraw: true, riichiDeclaredThisHand: 0);
        t.OnHandStart(South, MidMatch, isQuickMatch: false);
        Assert.Equal(-1, t.DealershipIndex);
        Assert.Equal(1, t.Honba);

        // Dealer repeats.
        t.OnHandEnd(exhaustiveDraw: false, riichiDeclaredThisHand: 0);
        t.OnHandStart(South, MidMatch, isQuickMatch: false);
        Assert.Equal(-1, t.DealershipIndex);
        Assert.Equal(2, t.Honba);
    }

    [Fact]
    public void DealerWinsAndRepeats_HonbaCountsUp_IndexUnchanged()
    {
        var t = new MatchProgressTracker();
        t.OnHandStart(South, Fresh, isQuickMatch: false);

        t.OnHandEnd(exhaustiveDraw: false, riichiDeclaredThisHand: 0);
        t.OnHandStart(South, MidMatch, isQuickMatch: false);
        Assert.Equal(0, t.DealershipIndex);
        Assert.Equal(1, t.Honba);

        t.OnHandEnd(exhaustiveDraw: false, riichiDeclaredThisHand: 0);
        t.OnHandStart(South, MidMatch, isQuickMatch: false);
        Assert.Equal(0, t.DealershipIndex);
        Assert.Equal(2, t.Honba);
    }

    [Fact]
    public void DealershipPassesAfterWin_IndexUp_HonbaReset()
    {
        var t = new MatchProgressTracker();
        t.OnHandStart(South, Fresh, isQuickMatch: false);
        t.OnHandEnd(exhaustiveDraw: false, riichiDeclaredThisHand: 0);
        t.OnHandStart(South, MidMatch, isQuickMatch: false); // repeat -> honba 1
        Assert.Equal(1, t.Honba);

        t.OnHandEnd(exhaustiveDraw: false, riichiDeclaredThisHand: 0);
        t.OnHandStart(East, MidMatch, isQuickMatch: false);
        Assert.Equal(1, t.DealershipIndex);
        Assert.Equal(0, t.Honba);
    }

    [Fact]
    public void DealershipPassesAfterExhaustiveDraw_HonbaCarries()
    {
        var t = new MatchProgressTracker();
        t.OnHandStart(South, Fresh, isQuickMatch: false);
        t.OnHandEnd(exhaustiveDraw: true, riichiDeclaredThisHand: 0);
        t.OnHandStart(East, Fresh, isQuickMatch: false);

        Assert.Equal(1, t.DealershipIndex);
        Assert.Equal(1, t.Honba);
    }

    [Fact]
    public void Sticks_CarryAcrossDraw_ClearedByWin()
    {
        var t = new MatchProgressTracker();
        t.OnHandStart(South, Fresh, isQuickMatch: false);
        t.OnHandEnd(exhaustiveDraw: true, riichiDeclaredThisHand: 2);
        Assert.Equal(2, t.CarriedSticks);

        t.OnHandStart(East, MidMatch, isQuickMatch: false);
        Assert.Equal(2, t.CarriedSticks);
        t.OnHandEnd(exhaustiveDraw: false, riichiDeclaredThisHand: 1);
        Assert.Equal(0, t.CarriedSticks);
    }

    [Fact]
    public void QuickMatchScript_ReachesEast4_NeverExceeds3()
    {
        var t = new MatchProgressTracker();
        // Self starts South: E1 (S), E1 repeat (S), E2 (E), E3 (N), E4 (W), then one more pass that must clamp.
        int[] winds = [South, South, East, North, West, South];
        int[] expected = [0, 0, 1, 2, 3, 3];

        for (int h = 0; h < winds.Length; h++)
        {
            if (h > 0)
                t.OnHandEnd(exhaustiveDraw: false, riichiDeclaredThisHand: 0);
            t.OnHandStart(winds[h], h == 0 ? Fresh : MidMatch, isQuickMatch: true);
            Assert.Equal(expected[h], t.DealershipIndex);
            Assert.True(t.DealershipIndex <= 3);
        }

        Assert.Equal(3, t.DealershipIndex);
    }

    [Fact]
    public void FullMatch_ReachesSouth4_AndClampsAt7()
    {
        var t = new MatchProgressTracker();
        int wind = East; // self is dealer at East 1
        t.OnHandStart(wind, Fresh, isQuickMatch: false);
        Assert.Equal(0, t.DealershipIndex);

        for (int pass = 1; pass <= 9; pass++)
        {
            wind = (wind + 3) % 4; // one step backwards
            t.OnHandEnd(exhaustiveDraw: false, riichiDeclaredThisHand: 0);
            t.OnHandStart(wind, MidMatch, isQuickMatch: false);
            Assert.Equal(Math.Min(pass, 7), t.DealershipIndex);
        }

        Assert.Equal(7, t.DealershipIndex);
    }

    [Fact]
    public void LabelOverride_WinsOverInferredIndex_HonbaUntouched()
    {
        var t = new MatchProgressTracker();
        t.OnHandStart(South, Fresh, isQuickMatch: false);
        t.OnHandEnd(exhaustiveDraw: true, riichiDeclaredThisHand: 0);
        t.OnHandStart(East, MidMatch, isQuickMatch: false); // inferred index 1, honba 1
        Assert.Equal(1, t.DealershipIndex);

        t.OnHandEnd(exhaustiveDraw: true, riichiDeclaredThisHand: 0);
        t.OnHandStart(North, MidMatch, isQuickMatch: false, labelRoundWind: South, labelKyoku: 2);
        Assert.Equal(5, t.DealershipIndex);
        Assert.Equal(2, t.Honba);
    }

    [Fact]
    public void DoubleHandStartAndDoubleHandEnd_AreIdempotent()
    {
        var t = new MatchProgressTracker();
        t.OnHandStart(South, Fresh, isQuickMatch: false);
        t.OnHandStart(South, Fresh, isQuickMatch: false);
        Assert.Equal(0, t.DealershipIndex);
        Assert.Equal(0, t.Honba);

        t.OnHandEnd(exhaustiveDraw: true, riichiDeclaredThisHand: 1);
        t.OnHandEnd(exhaustiveDraw: true, riichiDeclaredThisHand: 1);
        Assert.Equal(1, t.CarriedSticks);

        t.OnHandStart(East, MidMatch, isQuickMatch: false);
        t.OnHandStart(North, MidMatch, isQuickMatch: false); // second start in the same hand: no change
        Assert.Equal(1, t.DealershipIndex);
        Assert.Equal(1, t.Honba);
        Assert.Equal(1, t.CarriedSticks);

        // The label still applies on a duplicate start.
        t.OnHandStart(East, MidMatch, isQuickMatch: false, labelRoundWind: East, labelKyoku: 3);
        Assert.Equal(2, t.DealershipIndex);
        Assert.Equal(1, t.Honba);
    }

    [Fact]
    public void InvalidSeatWind_IsIgnored()
    {
        var t = new MatchProgressTracker();
        t.OnHandStart(-1, Fresh, isQuickMatch: false);
        Assert.False(t.HasHand);
        Assert.Equal(-1, t.DealershipIndex);

        t.OnHandStart(South, Fresh, isQuickMatch: false);
        t.OnHandEnd(exhaustiveDraw: false, riichiDeclaredThisHand: 0);
        t.OnHandStart(-1, MidMatch, isQuickMatch: false);
        Assert.Equal(0, t.DealershipIndex);
        Assert.Equal(0, t.Honba);

        // The ignored start did not consume the hand transition.
        t.OnHandStart(East, MidMatch, isQuickMatch: false);
        Assert.Equal(1, t.DealershipIndex);
    }

    [Fact]
    public void Reset_ForgetsEverything()
    {
        var t = new MatchProgressTracker();
        t.OnHandStart(South, Fresh, isQuickMatch: false);
        t.OnHandEnd(exhaustiveDraw: true, riichiDeclaredThisHand: 2);
        t.Reset();

        Assert.False(t.HasHand);
        Assert.Equal(-1, t.DealershipIndex);
        Assert.Equal(0, t.Honba);
        Assert.Equal(0, t.CarriedSticks);

        t.OnHandStart(South, MidMatch, isQuickMatch: false);
        Assert.Equal(-1, t.DealershipIndex);
        Assert.Equal(0, t.Honba);
    }
}
