using MahjongXiv.Engine;
using Xunit;

namespace MahjongXiv.Engine.Tests;

public class DangerTests
{
    private static IReadOnlyList<IReadOnlyList<int>> Rivers(params string[] notations)
        => notations.Select(IReadOnlyList<int> (n) => CountsToList(Tiles.ParseCounts(n))).ToList();

    private static List<int> CountsToList(int[] counts)
    {
        var list = new List<int>();
        for (int t = 0; t < Tiles.TypeCount; t++)
            for (int n = 0; n < counts[t]; n++)
                list.Add(t);
        return list;
    }

    private static int Danger(string tile, IReadOnlyList<IReadOnlyList<int>> threats, int[]? seen = null)
        => DangerCalculator.Danger(Tiles.Index(tile), threats, seen ?? new int[Tiles.TypeCount]);

    [Fact]
    public void Genbutsu_IsZero()
    {
        var threats = Rivers("159m12z");
        Assert.Equal(0, Danger("5m", threats));
        Assert.Equal(0, Danger("1z", threats));
    }

    [Fact]
    public void Genbutsu_MustHoldAgainstEveryThreat()
    {
        var threats = Rivers("5m", "1z");
        Assert.NotEqual(0, Danger("5m", threats));
    }

    [Fact]
    public void PassThroughDiscardsAfterRiichi_AreGenbutsuAndCreateSuji()
    {
        var threats = new[]
        {
            new ThreatInfo
            {
                River = CountsToList(Tiles.ParseCounts("9s")),
                PassThroughSafe = CountsToList(Tiles.ParseCounts("4m")),
            },
        };
        var seen = new int[Tiles.TypeCount];

        // 4m passed after riichi -> 4m is genbutsu, and 1m becomes suji.
        Assert.Equal(0, DangerCalculator.Assess(Tiles.Index("4m"), threats, seen).Score);
        int suji1m = DangerCalculator.Assess(Tiles.Index("1m"), threats, seen).Score;
        int live1p = DangerCalculator.Assess(Tiles.Index("1p"), threats, seen).Score;
        Assert.True(suji1m < live1p);
    }

    [Fact]
    public void Honors_GetSaferAsCopiesAreSeen_AndFourVisibleIsSafest()
    {
        var threats = Rivers("123m");
        var seen = new int[Tiles.TypeCount];

        int live = Danger("7z", threats, seen);
        seen[Tiles.Index("7z")] = 2;
        int twoSeen = Danger("7z", threats, seen);
        seen[Tiles.Index("7z")] = 3;
        int threeSeen = Danger("7z", threats, seen);
        seen[Tiles.Index("7z")] = 4;
        int fourSeen = Danger("7z", threats, seen);

        Assert.True(fourSeen < threeSeen);
        Assert.True(threeSeen < twoSeen);
        Assert.True(twoSeen < live);
    }

    [Fact]
    public void SujiTerminal_SaferThanLiveTerminal_AndMiddleIsWorst()
    {
        var sujiThreat = Rivers("4m");
        var bare = Rivers("9s");

        int suji1m = Danger("1m", sujiThreat);
        int live1m = Danger("1m", bare);
        int live5m = Danger("5m", bare);

        Assert.True(suji1m < live1m);
        Assert.True(live1m < live5m);
    }

    [Fact]
    public void MiddleTile_FullSujiSaferThanHalfSuji_SaferThanLive()
    {
        int live = Danger("5m", Rivers("9s"));
        int halfSuji = Danger("5m", Rivers("2m"));
        int fullSuji = Danger("5m", Rivers("28m"));

        Assert.True(fullSuji < halfSuji);
        Assert.True(halfSuji < live);
    }

    [Fact]
    public void KabeNoChance_MakesOuterTilesVerySafe()
    {
        var threats = Rivers("9s");
        var seen = new int[Tiles.TypeCount];
        int live2m = Danger("2m", threats, seen);

        // 3 visible 3m -> one-chance discount.
        seen[Tiles.Index("3m")] = 3;
        int oneChance2m = Danger("2m", threats, seen);

        // 4 visible 3m -> complete no-chance wall for 2m (blocks 34m and 13m).
        seen[Tiles.Index("3m")] = 4;
        int noChance2m = Danger("2m", threats, seen);

        Assert.True(noChance2m < oneChance2m);
        Assert.True(oneChance2m < live2m);
        Assert.True(noChance2m <= 20);
    }

    [Fact]
    public void DealerThreat_HasHigherExpectedLossThanNonDealer()
    {
        var seen = new int[Tiles.TypeCount];
        var nonDealer = new[] { new ThreatInfo { River = CountsToList(Tiles.ParseCounts("9s")), IsDealer = false } };
        var dealer = new[] { new ThreatInfo { River = CountsToList(Tiles.ParseCounts("9s")), IsDealer = true } };

        DangerAssessment nd = DangerCalculator.Assess(Tiles.Index("5m"), nonDealer, seen);
        DangerAssessment dl = DangerCalculator.Assess(Tiles.Index("5m"), dealer, seen);

        Assert.True(dl.ExpectedLoss > nd.ExpectedLoss);
    }

    [Fact]
    public void FullSujiMiddle_IsSaferThanSuji37_AndSaferThanTwoLiveYakuhai()
    {
        var seen = new int[Tiles.TypeCount];
        seen[Tiles.Index("5z")] = 2; // 2 unseen white dragons -> 2-live yakuhai
        var threat = new[] { new ThreatInfo { River = CountsToList(Tiles.ParseCounts("28m6p")), SeatWind = 0 } };

        DangerAssessment fullSuji5m = DangerCalculator.Assess(Tiles.Index("5m"), threat, seen);
        DangerAssessment suji3p = DangerCalculator.Assess(Tiles.Index("3p"), threat, seen);
        DangerAssessment twoLiveYakuhai = DangerCalculator.Assess(Tiles.Index("5z"), threat, seen);

        Assert.True(fullSuji5m.DealInProbability < suji3p.DealInProbability);
        Assert.True(fullSuji5m.Score < twoLiveYakuhai.Score);
    }

    [Fact]
    public void RemainingSuji_LateGameConcentratesLiveTileDanger()
    {
        var seen = new int[Tiles.TypeCount];
        var early = new[] { new ThreatInfo { River = CountsToList(Tiles.ParseCounts("9s")) } };
        // Many suji already passed: 147m, 258m, 369m, 147p, 258p, 147s, 258s (only a few suji left!)
        var late = new[] { new ThreatInfo { River = CountsToList(Tiles.ParseCounts("456m45p45s")) } };

        DangerAssessment early6s = DangerCalculator.Assess(Tiles.Index("6s"), early, seen);
        DangerAssessment late6s = DangerCalculator.Assess(Tiles.Index("6s"), late, seen);

        Assert.True(late6s.DealInProbability > early6s.DealInProbability * 1.4);
    }

    [Fact]
    public void DoraAndIppatsu_IncreaseExpectedLoss()
    {
        var seen = new int[Tiles.TypeCount];
        var normal = new[] { new ThreatInfo { River = CountsToList(Tiles.ParseCounts("9s")), IsIppatsuTurn = false } };
        var ippatsu = new[] { new ThreatInfo { River = CountsToList(Tiles.ParseCounts("9s")), IsIppatsuTurn = true } };

        DangerAssessment plain = DangerCalculator.Assess(Tiles.Index("5m"), normal, seen);
        DangerAssessment dora = DangerCalculator.Assess(Tiles.Index("5m"), normal, seen, doraIndicators: [Tiles.Index("4m")]);
        DangerAssessment ippatsuDora = DangerCalculator.Assess(Tiles.Index("5m"), ippatsu, seen, doraIndicators: [Tiles.Index("4m")]);

        Assert.True(dora.ExpectedLoss > plain.ExpectedLoss * 1.5);
        Assert.True(ippatsuDora.ExpectedLoss > dora.ExpectedLoss * 1.2);
    }

    [Fact]
    public void PassThroughGenbutsu_TaggedSeparatelyFromRiverGenbutsu()
    {
        var threats = new[]
        {
            new ThreatInfo
            {
                River = [Tiles.Index("9s")],
                PassThroughSafe = [Tiles.Index("4m")],
            },
        };
        var seen = new int[Tiles.TypeCount];

        DangerAssessment river = DangerCalculator.Assess(Tiles.Index("9s"), threats, seen);
        DangerAssessment passThrough = DangerCalculator.Assess(Tiles.Index("4m"), threats, seen);

        Assert.Equal(0, river.Score);
        Assert.Equal("Genbutsu", river.Tag);
        Assert.Equal(0, passThrough.Score);
        Assert.Equal("Pass-through", passThrough.Tag);
    }

    [Fact]
    public void OpenHandFlushThreat_FlagsFlushSuitHighAndOffSuitLow()
    {
        var seen = new int[Tiles.TypeCount];
        // Opponent opened 2 pinzu melds (234p, 678p) and discarded only manzu/souzu -> obvious pinzu flush.
        var flushThreat = new[]
        {
            new ThreatInfo
            {
                IsRiichi = false,
                OpenMeldCount = 2,
                MeldTiles = [Tiles.Index("2p"), Tiles.Index("3p"), Tiles.Index("4p"), Tiles.Index("6p"), Tiles.Index("7p"), Tiles.Index("8p")],
                River = CountsToList(Tiles.ParseCounts("1358m2479s")),
            },
        };

        DangerAssessment onSuit = DangerCalculator.Assess(Tiles.Index("5p"), flushThreat, seen, remainingDraws: 26);
        DangerAssessment offSuit = DangerCalculator.Assess(Tiles.Index("5m"), flushThreat, seen, remainingDraws: 26);

        Assert.True(flushThreat[0].IsHardThreat);
        Assert.True(onSuit.ExpectedLoss > offSuit.ExpectedLoss * 5.0);
        Assert.Contains("Flush", onSuit.Tag);
    }
}
