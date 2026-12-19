using MahjongXiv.Engine;
using Xunit;

namespace MahjongXiv.Engine.Tests;

public class PlacementModelTests
{
    private const int East = 0, South = 1, West = 2, North = 3;

    private static double[] Probs(int[] scores, int self, int dealer, int hands, PlacementKernel? kernel = null)
    {
        var p = new double[4];
        PlacementModel.PlaceProbabilities(scores, self, dealer, hands, p, kernel);
        return p;
    }

    /// <summary>Quick-match context; scores and winds are self first.</summary>
    private static EvalContext Ctx(int roundNumber, int[] scores, int[] winds) => new()
    {
        SeatWind = winds[0],
        Dealer = winds[0] == East,
        OwnScore = scores[0],
        AllScores = scores,
        AllSeatWinds = winds,
        RoundNumber = roundNumber,
        IsQuickMatch = true,
    };

    // ---- Kernel and model -------------------------------------------------------------------

    [Fact]
    public void Kernel_OutcomeProbabilitiesSumToOne_AndChangesSumToZero()
    {
        foreach (PlacementKernel kernel in new[] { PlacementKernel.Human, PlacementKernel.Human with { DrawProbability = 0.3, TsumoShare = 0.5 } })
        {
            for (int d = 0; d < 4; d++)
            {
                ReadOnlySpan<double> p = kernel.OutcomeProbabilities(d);
                ReadOnlySpan<int> c = kernel.OutcomeChanges(d);
                Assert.Equal(112, p.Length);
                Assert.Equal(112 * 4, c.Length);

                double sum = 0;
                for (int i = 0; i < p.Length; i++)
                {
                    sum += p[i];
                    Assert.True(p[i] >= 0);
                    Assert.Equal(0, c[i * 4] + c[i * 4 + 1] + c[i * 4 + 2] + c[i * 4 + 3]);
                }

                Assert.Equal(1.0, sum, 1e-9);
            }
        }
    }

    [Fact]
    public void Kernel_DealerTsumoAndNonDealerTsumoSplits()
    {
        // Non-dealer 1300 tsumo with dealer 0: dealer pays 700, others 400 each, winner +1500.
        ReadOnlySpan<int> c = PlacementKernel.Human.OutcomeChanges(0);
        bool foundNonDealer = false, foundDealer = false;
        for (int i = 16; i < c.Length / 4; i++)
        {
            if (c[i * 4 + 1] == 1500 && c[i * 4] == -700 && c[i * 4 + 2] == -400 && c[i * 4 + 3] == -400)
                foundNonDealer = true;
            // Dealer 1300 -> 2000; tsumo: 700 from each seat (2000 / 3 rounded up).
            if (c[i * 4] == 2100 && c[i * 4 + 1] == -700 && c[i * 4 + 2] == -700 && c[i * 4 + 3] == -700)
                foundDealer = true;
        }

        Assert.True(foundNonDealer);
        Assert.True(foundDealer);
    }

    [Fact]
    public void Place_TiesGoToLowerSeat()
    {
        int[] scores = [30000, 30000, 20000, 20000];
        Assert.Equal(1, PlacementModel.Place(scores, 0));
        Assert.Equal(2, PlacementModel.Place(scores, 1));
        Assert.Equal(3, PlacementModel.Place(scores, 2));
        Assert.Equal(4, PlacementModel.Place(scores, 3));
    }

    [Fact]
    public void Terminal_NoHandsLeft_IsCurrentPlace()
    {
        int[] scores = [22000, 31000, 25000, 22000];
        double[] p = Probs(scores, 0, 2, 0);
        Assert.Equal([0.0, 0.0, 1.0, 0.0], p);
    }

    [Fact]
    public void Terminal_NegativeScore_EndsMatch()
    {
        int[] scores = [-100, 41000, 30000, 29100];
        Assert.Equal([0.0, 0.0, 0.0, 1.0], Probs(scores, 0, 1, 5));
        Assert.Equal([1.0, 0.0, 0.0, 0.0], Probs(scores, 1, 1, 5));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(12)]
    public void Probabilities_SumToOne(int hands)
    {
        int[][] tables = [[25000, 25000, 25000, 25000], [38000, 12000, 27000, 23000], [1000, 50000, 30000, 19000]];
        foreach (int[] scores in tables)
            for (int self = 0; self < 4; self++)
                for (int dealer = 0; dealer < 4; dealer++)
                    Assert.Equal(1.0, Probs(scores, self, dealer, hands).Sum(), 1e-9);
    }

    [Fact]
    public void Deterministic_AcrossCallsAndKernelCopies()
    {
        int[] scores = [28000, 24000, 26000, 22000];
        Assert.Equal(Probs(scores, 2, 1, 4), Probs(scores, 2, 1, 4));
        Assert.Equal(Probs(scores, 2, 1, 1), Probs(scores, 2, 1, 1));

        // A copy with identical parameters builds identical tables.
        PlacementKernel copy = PlacementKernel.Human with { };
        Assert.Equal(Probs(scores, 2, 1, 4), Probs(scores, 2, 1, 4, copy));
    }

    [Fact]
    public void EqualScores_FourHands_AllPlacesPlausible()
    {
        int[] scores = [25000, 25000, 25000, 25000];
        for (int self = 0; self < 4; self++)
        {
            double[] p = Probs(scores, self, 0, 4);
            foreach (double x in p)
                Assert.InRange(x, 0.15, 0.35);
        }
    }

    [Fact]
    public void BigLead_LastHand_AlmostSurelyFirst()
    {
        int[] scores = [55000, 15000, 15000, 15000];
        Assert.True(Probs(scores, 0, 1, 1)[0] > 0.97);
        Assert.True(Probs(scores, 0, 0, 1)[0] > 0.97);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Value_MonotonicInOwnScore(int hands)
    {
        int[][] tables = [[25000, 25000, 25000, 25000], [36000, 24000, 22000, 18000], [21000, 33000, 26000, 20000]];
        foreach (int[] scores in tables)
        {
            for (int self = 0; self < 4; self++)
            {
                int leader = Enumerable.Range(0, 4).Where(s => s != self).OrderByDescending(s => scores[s]).First();
                int[] richer = (int[])scores.Clone();
                richer[self] += 4000;
                richer[leader] -= 4000;
                for (int dealer = 0; dealer < 4; dealer++)
                {
                    double before = PlacementModel.Value(scores, self, dealer, hands, PlacementModel.RatingWeights);
                    double after = PlacementModel.Value(richer, self, dealer, hands, PlacementModel.RatingWeights);
                    Assert.True(after >= before, $"self {self} dealer {dealer}: {after} < {before}");
                }
            }
        }
    }

    // ---- PlacementEval ----------------------------------------------------------------------

    [Fact]
    public void Eval_LastHand_SecondPlace_WinGainIsExactPlaceStep()
    {
        // Self South 27000 (2nd); West 32000 (1st); East (dealer) 22000 (3rd); North 19000.
        PlacementEval e = PlacementEval.Create(Ctx(3, [27000, 22000, 32000, 19000], [South, East, West, North]));
        Assert.True(e.IsStateKnown);
        Assert.Equal(1, e.HandsToPlay);
        Assert.False(e.SelfIsDealer);
        Assert.Equal(10.0, e.Neutral);
        Assert.Equal(20.0, e.WinGain(8000, tsumo: false, payerWind: West));
        Assert.Equal(0.0, e.WinGain(1000, tsumo: false, payerWind: East));
    }

    [Fact]
    public void Eval_LastHand_FourthPlace_NonDealerDealInCostsNothing()
    {
        PlacementEval e = PlacementEval.Create(Ctx(3, [15000, 25000, 30000, 30000], [South, East, West, North]));
        Assert.Equal(0.0, e.DealInLoss(8000, West));
    }

    [Fact]
    public void Eval_LastHand_DealerInFourth_WinKeepsMatchGoing()
    {
        // Self East (dealer) 20000, 3000 behind 3rd.
        PlacementEval e = PlacementEval.Create(Ctx(3, [20000, 23000, 27000, 30000], [East, South, West, North]));
        Assert.True(e.SelfIsDealer);
        Assert.Equal(-30.0, e.Neutral);
        Assert.True(e.WinGain(2000, tsumo: false, payerWind: -1) > 0);
    }

    [Fact]
    public void Eval_LastHand_DealerInFirst_WinEndsMatch()
    {
        PlacementEval e = PlacementEval.Create(Ctx(3, [35000, 25000, 22000, 18000], [East, South, West, North]));
        double gain = e.WinGain(1500, tsumo: false, payerWind: -1);
        Assert.True(gain >= 0);
        Assert.Equal(30.0 - 30.0, gain);
    }

    [Fact]
    public void Eval_FirstHand_EqualScores_HelpersOrdered()
    {
        PlacementEval e = PlacementEval.Create(Ctx(0, [25000, 25000, 25000, 25000], [South, East, West, North]));
        Assert.Equal(4, e.HandsToPlay);
        double win8 = e.WinGain(8000, tsumo: false), win2 = e.WinGain(2000, tsumo: false);
        Assert.True(win8 > win2 && win2 > 0, $"{win8} {win2}");
        double tsumo8 = e.WinGain(8000, tsumo: true), tsumo2 = e.WinGain(2000, tsumo: true);
        Assert.True(tsumo8 > tsumo2 && tsumo2 > 0, $"{tsumo8} {tsumo2}");
        double di8 = e.DealInLoss(8000, -1), di2 = e.DealInLoss(2000, -1);
        Assert.True(di8 > di2 && di2 > 0, $"{di8} {di2}");
        Assert.True(e.TsumoLoss(8000, -1) > 0);
        Assert.True(e.PointLoss(1000) > 0);
        Assert.True(e.KeitenSwing() > 0);
    }

    [Fact]
    public void Eval_UnknownState_DefaultsAndFinite()
    {
        PlacementEval e = PlacementEval.Create(new EvalContext { RoundNumber = -1 });
        Assert.False(e.IsStateKnown);
        Assert.Equal(4, e.HandsToPlay);
        double[] values =
        [
            e.Neutral, e.WinGain(3900, false), e.WinGain(3900, true), e.WinGain(3900, false, East),
            e.DealInLoss(3900, -1), e.DealInLoss(3900, East), e.TsumoLoss(3900, -1), e.PointLoss(1000), e.KeitenSwing(),
        ];
        Assert.All(values, v => Assert.True(double.IsFinite(v)));

        PlacementEval quick = PlacementEval.Create(new EvalContext { RoundNumber = -1, IsQuickMatch = true, AllScores = [25000, 25000, 25000, 25000] });
        Assert.False(quick.IsStateKnown);
        Assert.Equal(2, quick.HandsToPlay);
    }

    [Fact]
    public void Eval_WindMapping_WindZeroIsDealer()
    {
        int[] scores = [26000, 25000, 24000, 25000];
        Assert.True(PlacementEval.Create(Ctx(2, scores, [East, South, West, North])).SelfIsDealer);
        Assert.False(PlacementEval.Create(Ctx(2, scores, [West, North, East, South])).SelfIsDealer);

        // Last hand, self far ahead: a non-dealer win ends the match (no loss); a dealer win that
        // leaves the dealer below 1st keeps it going, so it costs something.
        PlacementEval e = PlacementEval.Create(Ctx(3, [40000, 25000, 25000, 10000], [South, East, West, North]));
        Assert.Equal(0.0, e.DealInLoss(3000, West));
        Assert.True(e.DealInLoss(3000, East) > 0);
    }

    [Fact]
    public void Eval_InvalidSeatWinds_FallBackToAscendingOrder()
    {
        int[] scores = [26000, 30000, 24000, 20000];
        PlacementEval good = PlacementEval.Create(Ctx(1, scores, [South, East, West, North]));
        PlacementEval bad = PlacementEval.Create(Ctx(1, scores, [South, East, East, North]));
        PlacementEval none = PlacementEval.Create(Ctx(1, scores, [South, East, West, North]) with { AllSeatWinds = null });
        Assert.Equal(good.Neutral, bad.Neutral);
        Assert.Equal(good.DealInLoss(5200, East), none.DealInLoss(5200, East));
    }
}
