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
}
