using MahjongXiv.Engine;
using Xunit;

namespace MahjongXiv.Engine.Tests;

/// <summary>Step 8 Part A: <see cref="EvalOptions.WaitQuality"/> and <c>DiscardEvaluator.WaitRonFactor</c>.</summary>
public class WaitQualityTests
{
    private static int I(string tile) => Tiles.Index(tile);

    private static readonly EvalOptions On = EvalOptions.Default with { WaitQuality = true };
    private static readonly EvalOptions Off = EvalOptions.Default with { WaitQuality = false };

    // Seat South, round East: dragons and East are table yakuhai; South (our seat), West and North are guest winds.
    private static readonly EvalContext SouthSeat = new() { SeatWind = 1, RoundWind = 0, RemainingDraws = 40 };

    private static double F(string tile, string[]? river = null, string[]? dora = null, EvalContext? ctx = null)
        => DiscardEvaluator.WaitRonFactor(
            I(tile),
            river?.Select(I).ToArray(),
            dora?.Select(I).ToArray(),
            ctx ?? SouthSeat);

    // ---- A.3.1 factor table ----

    [Fact]
    public void Factor_GuestWindHonor() => Assert.Equal(1.30, F("4z"), 6);

    [Fact]
    public void Factor_OwnSeatWindIsAGuestWind() => Assert.Equal(1.30, F("2z"), 6);

    [Fact]
    public void Factor_Dragon() => Assert.Equal(1.15, F("6z"), 6);

    [Fact]
    public void Factor_RoundWind() => Assert.Equal(1.15, F("1z"), 6);

    [Fact]
    public void Factor_SeatWindEqualToRoundWind_IsYakuhai()
        => Assert.Equal(1.15, F("1z", ctx: new EvalContext { SeatWind = 0, RoundWind = 0 }), 6);

    [Fact]
    public void Factor_Terminal() => Assert.Equal(1.20, F("1m"), 6);

    [Fact]
    public void Factor_TerminalWithInwardSujiInRiver()
    {
        Assert.Equal(1.35, F("1m", ["4m"]), 6);
        Assert.Equal(1.35, F("9p", ["6p"]), 6);
        Assert.Equal(1.20, F("9p", ["6m"]), 6); // other suit does not count
    }

    [Fact]
    public void Factor_TwoOrEight() => Assert.Equal(1.08, F("2s"), 6);

    [Fact]
    public void Factor_TwoOrEightWithFiveInRiver()
    {
        Assert.Equal(1.18, F("2s", ["5s"]), 6);
        Assert.Equal(1.18, F("8m", ["5m"]), 6);
    }

    [Fact]
    public void Factor_ThreeOrSeven() => Assert.Equal(1.00, F("3m"), 6);

    [Fact]
    public void Factor_ThreeOrSevenWithSujiInRiver()
    {
        Assert.Equal(1.10, F("3m", ["6m"]), 6);
        Assert.Equal(1.10, F("7p", ["4p"]), 6);
        Assert.Equal(1.00, F("7p", ["6p"]), 6);
    }

    [Fact]
    public void Factor_MiddleTile() => Assert.Equal(0.90, F("5s"), 6);

    [Fact]
    public void Factor_MiddleTileWithBothSujiPartnersInRiver()
    {
        Assert.Equal(0.90, F("5s", ["2s"]), 6);
        Assert.Equal(1.00, F("5s", ["2s", "8s"]), 6);
        Assert.Equal(1.00, F("4m", ["1m", "7m"]), 6);
        Assert.Equal(0.90, F("6p", ["9p"]), 6);
    }

    [Fact]
    public void Factor_DoraMultiplier()
    {
        Assert.Equal(0.90 * 0.80, F("5m", dora: ["4m"]), 6);
        Assert.Equal(1.30 * 0.80, F("4z", dora: ["3z"]), 6);
        Assert.Equal(1.35 * 0.80, F("1m", ["4m"], dora: ["9m"]), 6);
        Assert.Equal(1.20, F("1m", dora: ["1m"]), 6); // indicator itself is not the dora
    }

    // ---- A.3.2 guest-wind tanki vs middle-tile wait ----

    // Cut 5s -> 4z tanki; cut 4z -> 4556s waiting on 5s. Both: riichi 1 han 40 fu ron, 2 live tiles (one 4z seen).
    private const string TankiOrMiddle = "123789m234p4556s4z";

    private static List<ScoredDiscard> RankTankiOrMiddle(EvalOptions opts)
    {
        int[] seen = Tiles.ParseCounts(TankiOrMiddle); // seen counts include our own hand
        seen[I("4z")]++;
        return DiscardEvaluator.Rank(Tiles.ParseCounts(TankiOrMiddle), null, seen, SouthSeat, opts, ownRiver: []);
    }

    [Fact]
    public void GuestWindTanki_RanksAboveMiddleWait_OnlyWithFlag()
    {
        List<ScoredDiscard> off = RankTankiOrMiddle(Off);
        ScoredDiscard offTanki = off.First(r => r.Option.Tile == I("5s"));
        ScoredDiscard offMiddle = off.First(r => r.Option.Tile == I("4z"));
        Assert.Equal(2, offTanki.LiveWinTiles);
        Assert.Equal(2, offMiddle.LiveWinTiles);
        Assert.Equal(offTanki.AvgWinPoints, offMiddle.AvgWinPoints);
        Assert.Equal(offTanki.Value, offMiddle.Value); // old order: a tie

        List<ScoredDiscard> on = RankTankiOrMiddle(On);
        Assert.Equal(I("5s"), on[0].Option.Tile);
        Assert.True(on[0].Value > on.First(r => r.Option.Tile == I("4z")).Value);
    }

    // ---- A.3.3 suji trap ----

    private static TenpaiSummary Tanki1m(EvalOptions opts, string[] river, bool furiten = false)
    {
        int[] hand13 = Tiles.ParseCounts("1m456789p234567s");
        Acceptance waits = UkeireCalculator.Accept(hand13);
        return DiscardEvaluator.AnalyzeTenpai(
            hand13, [], waits.Tiles, 0, SouthSeat, isFuriten: furiten, ownRiver: river.Select(I).ToArray(), opts: opts);
    }

    [Fact]
    public void SujiTrap_OneManWaitWithFourManInRiver_IsWorthMore()
    {
        TenpaiSummary withSuji = Tanki1m(On, ["4m"]);
        TenpaiSummary without = Tanki1m(On, ["2z"]);
        Assert.True(withSuji.RiichiValue > without.RiichiValue);
        Assert.True(withSuji.DamaValue >= without.DamaValue);
    }

    // ---- A.3.4 furiten ----

    [Fact]
    public void Furiten_ValueIdenticalWithFlagOnAndOff()
    {
        Assert.Equal(Tanki1m(Off, ["1m"], furiten: true), Tanki1m(On, ["1m"], furiten: true), SummaryEq.Instance);

        // Through Rank: cutting 9m leaves a 1m tanki that our river makes furiten.
        int[] hand14 = Tiles.ParseCounts("19m456789p234567s");
        int[] river = [I("1m")];
        ScoredDiscard off = DiscardEvaluator.Rank(hand14, null, null, SouthSeat, Off, river).First(r => r.Option.Tile == I("9m"));
        ScoredDiscard on = DiscardEvaluator.Rank(hand14, null, null, SouthSeat, On, river).First(r => r.Option.Tile == I("9m"));
        Assert.Equal(0, off.Option.Shanten);
        Assert.Equal(off.Value, on.Value);
    }

    // ---- A.3.5 reported integers ----

    [Fact]
    public void ReportedIntegers_UnchangedByFlag()
    {
        int[] hand13 = Tiles.ParseCounts("123789m234p4556s");
        Acceptance waits = UkeireCalculator.Accept(hand13);
        TenpaiSummary off = DiscardEvaluator.AnalyzeTenpai(hand13, [], waits.Tiles, 0, SouthSeat, ownRiver: [], opts: Off);
        TenpaiSummary on = DiscardEvaluator.AnalyzeTenpai(hand13, [], waits.Tiles, 0, SouthSeat, ownRiver: [], opts: On);

        Assert.Equal(off.LiveWinTiles, on.LiveWinTiles);
        Assert.Equal(off.DamaLiveWinTiles, on.DamaLiveWinTiles);
        Assert.Equal(off.AvgPoints, on.AvgPoints);
        Assert.Equal(off.DamaAvgPoints, on.DamaAvgPoints);
        Assert.Equal(off.DamaTsumoAvgPoints, on.DamaTsumoAvgPoints);
        Assert.Equal(off.Waits, on.Waits);
        Assert.NotEqual(off.RiichiValue, on.RiichiValue); // the 5s middle wait is worth less with the flag
    }

    private sealed class SummaryEq : IEqualityComparer<TenpaiSummary>
    {
        public static readonly SummaryEq Instance = new();

        public bool Equals(TenpaiSummary a, TenpaiSummary b)
            => a.RiichiValue == b.RiichiValue && a.DamaValue == b.DamaValue && a.LiveWinTiles == b.LiveWinTiles
               && a.DamaLiveWinTiles == b.DamaLiveWinTiles && a.AvgPoints == b.AvgPoints && a.DamaAvgPoints == b.DamaAvgPoints
               && a.Waits.SequenceEqual(b.Waits);

        public int GetHashCode(TenpaiSummary s) => s.RiichiValue.GetHashCode();
    }
}
