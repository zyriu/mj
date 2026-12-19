using MahjongXiv.Simulator;
using Xunit;

namespace MahjongXiv.Simulator.Tests;

public class MatchSimulatorTests
{
    private const int SeedBase = 20261219;

    private static (int[] Scores, int Hands)[] PlaySelf(int matches, bool full)
    {
        var policies = new[] { LivePolicies.Shipped, LivePolicies.Shipped, LivePolicies.Shipped, LivePolicies.Shipped };
        var results = new (int[] Scores, int Hands)[matches];
        Parallel.For(0, matches, i =>
        {
            var stats = new SimStats();
            MatchResult r = MatchSimulator.Play(policies, new Random(SeedBase + i * 7919 + (full ? 1 : 0)), stats, full);
            results[i] = (r.Scores, stats.Hands);
        });
        return results;
    }

    [Theory]
    [InlineData(false, 200, 4)]
    [InlineData(true, 100, 8)]
    public void SelfPlay_ConservesPointsAndTerminates(bool full, int matches, int minHands)
    {
        foreach ((int[] scores, int hands) in PlaySelf(matches, full))
        {
            Assert.Equal(100_000, scores.Sum());
            Assert.InRange(hands, 1, MatchSimulator.SafetyHandCap);
            bool bust = scores.Any(static s => s < 0);
            if (!bust)
                Assert.InRange(hands, minHands, MatchSimulator.SafetyHandCap);
        }
    }

    [Fact]
    public void AllLast_DealerStrictlyFirst_Ends()
        => Assert.True(MatchSimulator.EndsAfterAllLastRepeat([20000, 25000, 30000, 25000], dealer: 2));

    [Fact]
    public void AllLast_DealerTiedWithLowerSeat_Continues()
        => Assert.False(MatchSimulator.EndsAfterAllLastRepeat([20000, 30000, 30000, 20000], dealer: 2));

    [Fact]
    public void AllLast_DealerTiedWithHigherSeat_Ends()
        => Assert.True(MatchSimulator.EndsAfterAllLastRepeat([20000, 30000, 30000, 20000], dealer: 1));

    [Fact]
    public void AllLast_DealerSecond_Continues()
        => Assert.False(MatchSimulator.EndsAfterAllLastRepeat([35000, 30000, 20000, 15000], dealer: 1));
}
