using MahjongXiv.Engine;
using MahjongXiv.Simulator;
using Xunit;

namespace MahjongXiv.Simulator.Tests;

public class SettlementTests
{
    [Fact]
    public void Tsumo_NonDealerWinner_PaysSharesHonbaAndPot()
    {
        TsumoSplit split = DomanScoring.TsumoPayments(3, 30, dealer: false);
        Assert.Equal(1000, split.NonDealerPay);
        Assert.Equal(2000, split.DealerPay);

        // Winner seat 2, dealer seat 0, honba 2, pot 1.
        int[] d = Settlement.Tsumo(winner: 2, dealer: 0, honba: 2, pot: 1, split);

        Assert.Equal(-2200, d[0]);
        Assert.Equal(-1200, d[1]);
        Assert.Equal(-1200, d[3]);
        Assert.Equal(5600, d[2]);
        Assert.Equal(1000, d.Sum());
    }

    [Fact]
    public void Tsumo_DealerWinner_ThreeEqualPayments()
    {
        TsumoSplit split = DomanScoring.TsumoPayments(3, 30, dealer: true);
        int[] d = Settlement.Tsumo(winner: 1, dealer: 1, honba: 1, pot: 0, split);

        Assert.Equal(d[0], d[2]);
        Assert.Equal(d[0], d[3]);
        Assert.Equal(-(split.NonDealerPay + 100), d[0]);
        Assert.Equal(3 * (split.NonDealerPay + 100), d[1]);
        Assert.Equal(0, d.Sum());
    }

    [Fact]
    public void Ron_SingleWinner_GetsHonbaAndPot()
    {
        const int points = 3900;
        int[] d = Settlement.Ron([(2, points)], discarder: 0, honba: 1, pot: 2);

        Assert.Equal(-(points + 300), d[0]);
        Assert.Equal(points + 300 + 2000, d[2]);
        Assert.Equal(0, d[1]);
        Assert.Equal(0, d[3]);
        Assert.Equal(2000, d.Sum());
    }

    [Fact]
    public void Ron_TwoWinners_HonbaAndPotOnlyToFirst()
    {
        // Discarder seat 1; winners in turn order from seat 2: seat 3 first, then seat 0.
        int[] d = Settlement.Ron([(3, 2000), (0, 5800)], discarder: 1, honba: 2, pot: 1);

        Assert.Equal(-(2000 + 5800 + 600), d[1]);
        Assert.Equal(2000 + 600 + 1000, d[3]);
        Assert.Equal(5800, d[0]);
        Assert.Equal(0, d[2]);
        Assert.Equal(1000, d.Sum());
    }

    [Theory]
    [InlineData(new[] { false, false, false, false }, new[] { 0, 0, 0, 0 })]
    [InlineData(new[] { true, false, false, false }, new[] { 3000, -1000, -1000, -1000 })]
    [InlineData(new[] { true, false, true, false }, new[] { 1500, -1500, 1500, -1500 })]
    [InlineData(new[] { true, true, false, true }, new[] { 1000, 1000, -3000, 1000 })]
    [InlineData(new[] { true, true, true, true }, new[] { 0, 0, 0, 0 })]
    public void ExhaustiveDraw_TenpaiPayments(bool[] tenpai, int[] expected)
    {
        int[] d = Settlement.ExhaustiveDraw(tenpai);
        Assert.Equal(expected, d);
        Assert.Equal(0, d.Sum());
    }

    [Fact]
    public void Settlement_DoesNotMutateInputs()
    {
        bool[] tenpai = [true, false, false, true];
        (int Seat, int Points)[] winners = [(1, 1000)];
        Settlement.ExhaustiveDraw(tenpai);
        Settlement.Ron(winners, 0, 3, 3);
        Assert.Equal([true, false, false, true], tenpai);
        Assert.Equal((1, 1000), winners[0]);
    }
}
