namespace MahjongXiv.Engine;

/// <summary>
/// One-hand outcome kernel for <see cref="PlacementModel"/>: what can happen to the four scores in a single hand,
/// with probabilities. Outcome lists (one per dealer seat) and the sampled multi-hand tables are built lazily,
/// once per instance.
/// </summary>
public sealed record PlacementKernel
{
    /// <summary>Number of entries in each sampled multi-hand table.</summary>
    public const int SampleCount = 512;

    /// <summary>Largest number of hands with its own sampled table; longer horizons use this one.</summary>
    public const int MaxSampledHands = 8;

    /// <summary>Outcomes per dealer seat: 16 draw patterns + 4 winners x levels x (3 ron payers + 1 tsumo).</summary>
    private const int DrawPatterns = 16;

    private readonly Lazy<OutcomeList[]> outcomes;
    private readonly Lazy<int[][]> samples;

    /// <summary>Creates a kernel with the default (human-table) parameters.</summary>
    public PlacementKernel()
    {
        outcomes = new Lazy<OutcomeList[]>(BuildOutcomes, LazyThreadSafetyMode.ExecutionAndPublication);
        samples = new Lazy<int[][]>(BuildSamples, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>Copy constructor used by <c>with</c>: the copy builds its own tables from its own parameters.</summary>
    private PlacementKernel(PlacementKernel original)
    {
        outcomes = new Lazy<OutcomeList[]>(BuildOutcomes, LazyThreadSafetyMode.ExecutionAndPublication);
        samples = new Lazy<int[][]>(BuildSamples, LazyThreadSafetyMode.ExecutionAndPublication);
        DrawProbability = original.DrawProbability;
        TenpaiAtDrawProbability = original.TenpaiAtDrawProbability;
        TsumoShare = original.TsumoShare;
        DealerWinWeight = original.DealerWinWeight;
        Levels = original.Levels;
    }

    /// <summary>Probability that a hand ends in an exhaustive draw.</summary>
    public double DrawProbability { get; init; } = 0.15;

    /// <summary>Probability that a seat is tenpai at an exhaustive draw (each seat independently).</summary>
    public double TenpaiAtDrawProbability { get; init; } = 0.42;

    /// <summary>Share of wins that are tsumo.</summary>
    public double TsumoShare { get; init; } = 0.38;

    /// <summary>Relative chance the dealer is the winner; non-dealers have weight 1.0.</summary>
    public double DealerWinWeight { get; init; } = 1.15;

    /// <summary>Ron value for a non-dealer winner and its probability. Dealer winners score 1.5x (rounded up to 100).</summary>
    public IReadOnlyList<(int Points, double Probability)> Levels { get; init; } =
        [(1300, 0.17), (2600, 0.26), (5200, 0.24), (8000, 0.22), (12000, 0.08), (16000, 0.03)];

    /// <summary>Kernel fitted to human play; the default for <see cref="PlacementModel"/>.</summary>
    public static readonly PlacementKernel Human = new();

    /// <summary>Number of one-hand outcomes in each dealer's list.</summary>
    public int OutcomeCount => DrawPatterns + 4 * Levels.Count * 4;

    /// <summary>Probabilities of the one-hand outcomes when <paramref name="dealerSeat"/> deals (sums to 1).</summary>
    public ReadOnlySpan<double> OutcomeProbabilities(int dealerSeat) => outcomes.Value[dealerSeat].Probabilities;

    /// <summary>Four-seat point changes of the one-hand outcomes, 4 entries per outcome, aligned with <see cref="OutcomeProbabilities"/>.</summary>
    public ReadOnlySpan<int> OutcomeChanges(int dealerSeat) => outcomes.Value[dealerSeat].Changes;

    /// <summary>
    /// Sampled cumulative four-seat changes over <paramref name="hands"/> hands (2..<see cref="MaxSampledHands"/>)
    /// starting with dealer <paramref name="firstDealer"/>: <see cref="SampleCount"/> entries of 4 ints each.
    /// </summary>
    public ReadOnlySpan<int> SampleTable(int hands, int firstDealer)
    {
        if (hands is < 2 or > MaxSampledHands)
            throw new ArgumentOutOfRangeException(nameof(hands));
        return samples.Value[(hands - 2) * 4 + firstDealer];
    }

    private sealed class OutcomeList(double[] probabilities, int[] changes, double[] cumulative)
    {
        public double[] Probabilities { get; } = probabilities;
        public int[] Changes { get; } = changes;
        public double[] Cumulative { get; } = cumulative;
    }

    private OutcomeList[] BuildOutcomes()
    {
        var lists = new OutcomeList[4];
        for (int d = 0; d < 4; d++)
            lists[d] = BuildOutcomes(d);
        return lists;
    }

    private OutcomeList BuildOutcomes(int dealer)
    {
        int count = OutcomeCount;
        var probs = new double[count];
        var changes = new int[count * 4];
        int n = 0;

        // Exhaustive draw: every tenpai/noten pattern.
        double t = TenpaiAtDrawProbability;
        for (int mask = 0; mask < DrawPatterns; mask++)
        {
            double p = DrawProbability;
            int tenpai = 0;
            for (int s = 0; s < 4; s++)
            {
                bool isTenpai = (mask & (1 << s)) != 0;
                p *= isTenpai ? t : 1 - t;
                if (isTenpai)
                    tenpai++;
            }

            if (tenpai is > 0 and < 4)
            {
                int gain = 3000 / tenpai;
                int loss = 3000 / (4 - tenpai);
                for (int s = 0; s < 4; s++)
                    changes[n * 4 + s] = (mask & (1 << s)) != 0 ? gain : -loss;
            }

            probs[n++] = p;
        }

        // Wins.
        double weightSum = DealerWinWeight + 3.0;
        for (int w = 0; w < 4; w++)
        {
            bool dealerWins = w == dealer;
            double pWinner = (1 - DrawProbability) * (dealerWins ? DealerWinWeight : 1.0) / weightSum;
            foreach ((int basePoints, double pLevel) in Levels)
            {
                int points = dealerWins ? RoundUp100Ratio(basePoints * 3, 2) : basePoints;
                double pRon = pWinner * pLevel * (1 - TsumoShare) / 3.0;
                for (int payer = 0; payer < 4; payer++)
                {
                    if (payer == w)
                        continue;
                    changes[n * 4 + w] = points;
                    changes[n * 4 + payer] = -points;
                    probs[n++] = pRon;
                }

                int received = 0;
                for (int s = 0; s < 4; s++)
                {
                    if (s == w)
                        continue;
                    int pay = TsumoPayment(points, winnerIsDealer: dealerWins, payerIsDealer: s == dealer);
                    changes[n * 4 + s] = -pay;
                    received += pay;
                }

                changes[n * 4 + w] = received;
                probs[n++] = pWinner * pLevel * TsumoShare;
            }
        }

        var cumulative = new double[count];
        double sum = 0;
        for (int i = 0; i < count; i++)
        {
            sum += probs[i];
            cumulative[i] = sum;
        }

        return new OutcomeList(probs, changes, cumulative);
    }

    private int[][] BuildSamples()
    {
        OutcomeList[] lists = outcomes.Value;
        var tables = new int[(MaxSampledHands - 1) * 4][];
        for (int n = 2; n <= MaxSampledHands; n++)
        {
            for (int d0 = 0; d0 < 4; d0++)
            {
                var rng = new Random(20260101 + n * 4 + d0);
                var table = new int[SampleCount * 4];
                for (int e = 0; e < SampleCount; e++)
                {
                    for (int h = 0; h < n; h++)
                    {
                        OutcomeList list = lists[(d0 + h) % 4];
                        int k = Pick(list.Cumulative, rng.NextDouble());
                        for (int s = 0; s < 4; s++)
                            table[e * 4 + s] += list.Changes[k * 4 + s];
                    }
                }

                tables[(n - 2) * 4 + d0] = table;
            }
        }

        return tables;
    }

    /// <summary>First index whose cumulative probability exceeds <paramref name="u"/> (the last one on rounding overflow).</summary>
    private static int Pick(double[] cumulative, double u)
    {
        int lo = 0;
        int hi = cumulative.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (cumulative[mid] > u)
                hi = mid;
            else
                lo = mid + 1;
        }

        return lo;
    }

    /// <summary>
    /// What one payer pays on a tsumo worth <paramref name="points"/> in total: a dealer winner takes
    /// <c>RoundUp100(points / 3)</c> from each seat; a non-dealer winner takes <c>RoundUp100(points / 2)</c>
    /// from the dealer and <c>RoundUp100(points / 4)</c> from each other seat.
    /// </summary>
    public static int TsumoPayment(int points, bool winnerIsDealer, bool payerIsDealer)
        => winnerIsDealer ? RoundUp100Ratio(points, 3)
            : payerIsDealer ? RoundUp100Ratio(points, 2)
            : RoundUp100Ratio(points, 4);

    /// <summary><c>numerator / denominator</c> rounded up to the next multiple of 100 (non-negative inputs).</summary>
    private static int RoundUp100Ratio(int numerator, int denominator)
        => (numerator + 100 * denominator - 1) / (100 * denominator) * 100;
}
