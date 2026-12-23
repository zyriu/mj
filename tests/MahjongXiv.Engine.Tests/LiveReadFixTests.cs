using MahjongXiv.Engine;
using Xunit;

namespace MahjongXiv.Engine.Tests;

/// <summary>Regressions from the first live test of v0.4.0.0 (2026-12-21).</summary>
public class LiveReadFixTests
{
    private const int East = 0, South = 1, North = 3;

    private static readonly int?[] Fresh = [25000, 25000, 25000, 25000];
    private static readonly int?[] AfterHand1 = [26300, 23700, 25000, 25000];
    private static readonly int?[] AfterHand2 = [20300, 35700, 22000, 22000];

    [Fact]
    public void StaleWindAtHandStart_IsCorrectedWhenTheRealWindShows()
    {
        // Seen live: self South on East 1, wins; the next hand opened while the panel still read South.
        var t = new MatchProgressTracker();
        t.OnHandStart(South, Fresh, isQuickMatch: true);
        t.OnHandEnd(exhaustiveDraw: false, riichiDeclaredThisHand: 0);

        t.OnHandStart(South, AfterHand1, isQuickMatch: true);
        Assert.Equal(0, t.DealershipIndex);
        Assert.Equal(1, t.Honba);

        Assert.True(t.ObserveSelfWind(East));
        Assert.Equal(1, t.DealershipIndex);
        Assert.Equal(0, t.Honba);
        Assert.False(t.ObserveSelfWind(East));

        t.OnHandEnd(exhaustiveDraw: false, riichiDeclaredThisHand: 0);
        t.OnHandStart(North, AfterHand2, isQuickMatch: true);
        Assert.Equal(2, t.DealershipIndex);
        Assert.Equal(0, t.Honba);
    }

    [Fact]
    public void StaleWind_AfterDraw_KeepsHonbaAndSticks()
    {
        var t = new MatchProgressTracker();
        t.OnHandStart(South, Fresh, isQuickMatch: false);
        t.OnHandEnd(exhaustiveDraw: true, riichiDeclaredThisHand: 2);

        t.OnHandStart(South, Fresh, isQuickMatch: false);
        Assert.True(t.ObserveSelfWind(East));
        Assert.Equal(1, t.DealershipIndex);
        Assert.Equal(1, t.Honba);
        Assert.Equal(2, t.CarriedSticks);
    }

    [Fact]
    public void ObserveSelfWind_SameWindOrNoHand_ChangesNothing()
    {
        var t = new MatchProgressTracker();
        Assert.False(t.ObserveSelfWind(East));

        t.OnHandStart(South, Fresh, isQuickMatch: true);
        Assert.False(t.ObserveSelfWind(South));
        Assert.False(t.ObserveSelfWind(-1));
        Assert.Equal(0, t.DealershipIndex);
        Assert.Equal(0, t.Honba);
    }

    [Fact]
    public void FirstHand_StaleWind_StillEast1_AndNextHandCountsFromTheRealWind()
    {
        var t = new MatchProgressTracker();
        t.OnHandStart(East, Fresh, isQuickMatch: true);
        Assert.True(t.ObserveSelfWind(South));
        Assert.Equal(0, t.DealershipIndex);

        t.OnHandEnd(exhaustiveDraw: false, riichiDeclaredThisHand: 0);
        t.OnHandStart(East, AfterHand1, isQuickMatch: true);
        Assert.Equal(1, t.DealershipIndex);
    }

    [Theory]
    [InlineData("1z1z1z1z1z1z1z1z1z", "1z1z1z")]           // pon read three times
    [InlineData("9p9p9p8p8p8p7p7p7p", "9p8p7p")]           // chi read three times
    [InlineData("5z5z5z5z5z5z5z5z5z5z5z5z", "5z5z5z5z")]   // open kan read three times
    [InlineData("5z5z5z5z5z5z", "5z5z")]                   // concealed kan (2 face-up) read three times
    [InlineData("1z1z1z", "1z1z1z")]                       // normal pon
    [InlineData("7p8p9p", "7p8p9p")]                       // normal chi
    [InlineData("5z5z5z5z", "5z5z5z5z")]                   // normal kan
    [InlineData("1m1m1m2m2m2m3m", "1m1m1m2m2m2m3m")]       // not a tripled read
    public void CollapseTripledRead(string input, string expected)
    {
        List<int> tiles = Split(input);
        int factor = Meld.CollapseTripledRead(tiles);

        Assert.Equal(Split(expected), tiles);
        Assert.Equal(input == expected ? 1 : 3, factor);
    }

    [Fact]
    public void CollapsedReads_ClassifyAsTheRealMelds()
    {
        List<int> chi = Split("9p9p9p8p8p8p7p7p7p");
        Meld.CollapseTripledRead(chi);
        Assert.True(Meld.TryClassify(chi, out Meld m));
        Assert.Equal(MeldKind.Chii, m.Kind);

        List<int> pon = Split("5s5s5s5s5s5s5s5s5s");
        Meld.CollapseTripledRead(pon);
        Assert.True(Meld.TryClassify(pon, out m));
        Assert.Equal(MeldKind.Pon, m.Kind);
    }

    private static List<int> Split(string s)
    {
        var tiles = new List<int>();
        for (int i = 0; i + 1 < s.Length; i += 2)
            tiles.Add(Tiles.Index(s.Substring(i, 2)));
        return tiles;
    }
}

public class ChiitoiRegularTiebreakTests
{
    [Fact]
    public void SevenPairsOnlyHand_ShedsTheIsolatedTerminalBeforeARunShape()
    {
        // Seen live (East 2 repeat, third hand): four pairs make seven pairs 2-shanten while the regular hand
        // is 3-shanten. Every loose tile ties on seven-pairs acceptance; the lone 9m costs the regular hand
        // nothing, the 8s breaks its 78s run shape.
        var opts = EvalOptions.Default with { ChiitoiRegularTiebreak = true };
        var ranked = DiscardEvaluator.Rank(Tiles.ParseCounts("9m2233568p5578s33z"), null, seen: null, new EvalContext(), opts);

        // The lone 9m (and the 8p, free while 56p stays) must outrank either half of the 78s run shape.
        long cut9m = ranked.First(r => r.Option.Tile == Tiles.Index("9m")).Value;
        long cut8s = ranked.First(r => r.Option.Tile == Tiles.Index("8s")).Value;
        long cut7s = ranked.First(r => r.Option.Tile == Tiles.Index("7s")).Value;
        Assert.True(cut9m > cut8s);
        Assert.True(cut9m > cut7s);
    }
}

/// <summary>Fourth live test: a dealer's double-East pon was priced like any cheap open hand.</summary>
public class OpenThreatYakuTests
{
    private static ThreatInfo OpenThreat(string meldTiles, bool dealer, int seatWind) => new()
    {
        River = Array.Empty<int>(),
        IsRiichi = false,
        IsDealer = dealer,
        SeatWind = seatWind,
        OpenMeldCount = meldTiles.Count(char.IsDigit) / 3,
        MeldTiles = Tiles.ParseCounts(meldTiles).SelectMany((c, t) => Enumerable.Repeat(t, c)).ToArray(),
        AllMeldsTriplets = true,
    };

    [Fact]
    public void SecuredYakuHan_CountsDragonsSeatWindAndRoundWind()
    {
        Assert.Equal(2, OpenThreat("111z", dealer: true, seatWind: 0).SecuredYakuHan(roundWind: 0));
        Assert.Equal(1, OpenThreat("111z", dealer: false, seatWind: 2).SecuredYakuHan(roundWind: 0));
        Assert.Equal(0, OpenThreat("222z", dealer: false, seatWind: 2).SecuredYakuHan(roundWind: 0));
        Assert.Equal(2, OpenThreat("555z777z", dealer: false, seatWind: 1).SecuredYakuHan(roundWind: 0));
        Assert.Equal(0, OpenThreat("222m", dealer: true, seatWind: 0).SecuredYakuHan(roundWind: 0));
    }

    [Fact]
    public void OpenLoss_RisesOnlyFromTheSecondSecuredHan()
    {
        ThreatInfo doubleEast = OpenThreat("111z", dealer: true, seatWind: 0);
        ThreatInfo singleDragon = OpenThreat("555z", dealer: true, seatWind: 0);

        Assert.Equal(doubleEast.EstimatedLoss + 2600, doubleEast.OpenLossWithSecuredYaku(roundWind: 0));
        Assert.Equal(singleDragon.EstimatedLoss, singleDragon.OpenLossWithSecuredYaku(roundWind: 0));
    }

    [Fact]
    public void Assess_ChargesMoreAgainstADoubleWindPonOnlyWithTheFlag()
    {
        ThreatInfo[] threats = [OpenThreat("111z", dealer: true, seatWind: 0)];
        int[] seen = new int[Tiles.TypeCount];
        int tile = Tiles.Index("6p");

        double off = DangerCalculator.Assess(tile, threats, seen, roundWind: 0, remainingDraws: 37).ExpectedLoss;
        double on = DangerCalculator.Assess(tile, threats, seen, roundWind: 0, remainingDraws: 37, openYaku: true).ExpectedLoss;

        Assert.True(off > 0, $"off={off}");
        Assert.True(on > off * 1.5, $"off={off} on={on}");
    }
}
