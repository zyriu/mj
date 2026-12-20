using MahjongXiv.Engine;
using Xunit;

namespace MahjongXiv.Engine.Tests;

/// <summary>Step 8 Part B: <see cref="EvalOptions.OpenCallability"/> and <c>DiscardEvaluator.CallabilityWeight</c>.</summary>
public class OpenCallabilityTests
{
    private static int I(string tile) => Tiles.Index(tile);

    // WaitQuality is pinned off so the 1-shanten lookahead tie in the pairs-vs-penchan test isolates this flag.
    private static readonly EvalOptions On = EvalOptions.Default with { OpenCallability = true, WaitQuality = false };
    private static readonly EvalOptions Off = EvalOptions.Default with { OpenCallability = false, WaitQuality = false };

    private static readonly EvalContext Open = new() { Closed = false, SeatWind = 1, RoundWind = 0, RemainingDraws = 40 };
    private static readonly EvalContext Closed = new() { Closed = true, SeatWind = 1, RoundWind = 0, RemainingDraws = 40 };

    private static readonly Meld[] PonRed = [new Meld(MeldKind.Pon, [Tiles.Index("7z"), Tiles.Index("7z"), Tiles.Index("7z")])];

    private static double W(string hand13, string tile, EvalContext ctx, EvalOptions? opts = null)
        => DiscardEvaluator.CallabilityWeight(Tiles.ParseCounts(hand13), I(tile), ctx, opts ?? On);

    // ---- B.3.1 weight function ----

    [Fact]
    public void Weight_ClosedHand_IsOne()
    {
        Assert.Equal(1.0, W("55p", "5p", Closed));
        Assert.Equal(1.0, W("45m", "3m", Closed));
    }

    [Fact]
    public void Weight_FlagOff_IsOne() => Assert.Equal(1.0, W("55p", "5p", Open, Off));

    [Fact]
    public void Weight_OpenWithPair_IsPonWeight()
    {
        Assert.Equal(DiscardEvaluator.PonCallWeight, W("55p", "5p", Open));
        Assert.Equal(DiscardEvaluator.PonCallWeight, W("11z", "1z", Open));
    }

    [Fact]
    public void Weight_OpenRunShapes_AreChiWeight()
    {
        Assert.Equal(DiscardEvaluator.ChiCallWeight, W("45m", "3m", Open));
        Assert.Equal(DiscardEvaluator.ChiCallWeight, W("45m", "6m", Open));
        Assert.Equal(DiscardEvaluator.ChiCallWeight, W("13m", "2m", Open)); // kanchan
        Assert.Equal(DiscardEvaluator.ChiCallWeight, W("12s", "3s", Open)); // penchan
    }

    [Fact]
    public void Weight_NoRunAcrossSuitBoundary()
    {
        Assert.Equal(1.0, W("89m", "1p", Open));
        Assert.Equal(1.0, W("12p", "9m", Open));
        Assert.Equal(1.0, W("89p", "7s", Open)); // 7s is another suit; 89p only connects to 7p
        Assert.Equal(DiscardEvaluator.ChiCallWeight, W("89p", "7p", Open));
    }

    [Fact]
    public void Weight_IsolatedOrHonorWithoutPair_IsOne()
    {
        Assert.Equal(1.0, W("5p", "5p", Open));
        Assert.Equal(1.0, W("5m9p", "7m", Open));
        Assert.Equal(1.0, W("12z", "3z", Open));
    }

    // ---- B.3.2 open hand: pairs vs single-sided shape ----

    // Pon of red dragon + 555z 22p 88p 46s 12m. Cutting from 12m keeps two pairs (2p, 8p ponnable) and 46s;
    // cutting 2p keeps the 12m penchan and 46s. Both leave 8 tiles of ukeire and tie without the flag.
    private const string PairsOrPenchan = "12m2288p46s555z";

    [Fact]
    public void OpenHand_KeepsPonnablePairs_WithFlag()
    {
        int[] hand14 = Tiles.ParseCounts(PairsOrPenchan);
        List<ScoredDiscard> on = DiscardEvaluator.Rank(hand14, PonRed, null, Open, On);
        List<ScoredDiscard> off = DiscardEvaluator.Rank(hand14, PonRed, null, Open, Off);

        ScoredDiscard keepPairs = on.First(r => r.Option.Tile == I("1m"));
        ScoredDiscard keepPenchan = on.First(r => r.Option.Tile == I("2p"));
        Assert.Equal(1, keepPairs.Option.Shanten);
        Assert.Equal(1, keepPenchan.Option.Shanten);
        Assert.Equal(keepPairs.Option.UkeireCount, keepPenchan.Option.UkeireCount);

        Assert.True(keepPairs.Value > keepPenchan.Value);
        Assert.Contains(on[0].Option.Tile, new[] { I("1m"), I("2m"), I("4s"), I("6s") }); // every cut that keeps both pairs

        // Without the flag the two cuts tie (old order).
        Assert.Equal(off.First(r => r.Option.Tile == I("2p")).Value, off.First(r => r.Option.Tile == I("1m")).Value);
    }

    // ---- B.3.3 closed hand ----

    [Fact]
    public void ClosedHand_RankingIdentical()
    {
        foreach (string hand in new[] { "12m2288p469s555z77z", "1356m2479p358s127z", "23455m234p2346s11z" })
        {
            int[] hand14 = Tiles.ParseCounts(hand);
            List<ScoredDiscard> on = DiscardEvaluator.Rank(hand14, null, null, Closed, On);
            List<ScoredDiscard> off = DiscardEvaluator.Rank(hand14, null, null, Closed, Off);
            Assert.Equal(off.Select(r => (r.Option.Tile, r.Value)), on.Select(r => (r.Option.Tile, r.Value)));
        }
    }

    // ---- B.3.4 tenpai ----

    [Fact]
    public void TenpaiHand_ValuesIdentical()
    {
        // Pon of red dragon + 123m 2288p 46s 5z: cutting 5z gives tenpai; several tenpai cuts are possible.
        int[] hand14 = Tiles.ParseCounts("123m2288p456s5z");
        List<ScoredDiscard> on = DiscardEvaluator.Rank(hand14, PonRed, null, Open, On);
        List<ScoredDiscard> off = DiscardEvaluator.Rank(hand14, PonRed, null, Open, Off);

        Assert.Equal(0, on[0].Option.Shanten);
        Assert.Equal(
            off.Where(r => r.Option.Shanten == 0).Select(r => (r.Option.Tile, r.Value)),
            on.Where(r => r.Option.Shanten == 0).Select(r => (r.Option.Tile, r.Value)));
    }
}
