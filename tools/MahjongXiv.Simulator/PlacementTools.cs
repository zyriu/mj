using System.Diagnostics;
using MahjongXiv.Engine;

namespace MahjongXiv.Simulator;

/// <summary>
/// <see cref="PlacementKernel"/> fitted to 4x V4Baseline self-play, from <c>calibrate 2000 42</c> (quick)
/// and <c>calibrate full 1000 42</c> (full). Level probabilities are the six ron-equivalent buckets.
/// </summary>
internal static class SimKernels
{
    private static readonly int[] LevelPoints = [1300, 2600, 5200, 8000, 12000, 16000];

    /// <summary>Quick (East-only) self-play kernel: <c>calibrate 2000 42</c>.</summary>
    public static readonly PlacementKernel V4Quick = new()
    {
        DrawProbability = 0.312,
        TenpaiAtDrawProbability = 0.316,
        TsumoShare = 0.490,
        DealerWinWeight = 1.145,
        Levels = FromCounts([1220, 1896, 1595, 2143, 600, 77]),
    };

    /// <summary>Full (East+South) self-play kernel: <c>calibrate full 1000 42</c>.</summary>
    public static readonly PlacementKernel V4Full = new()
    {
        DrawProbability = 0.305,
        TenpaiAtDrawProbability = 0.319,
        TsumoShare = 0.499,
        DealerWinWeight = 1.135,
        Levels = FromCounts([1201, 1858, 1575, 2210, 543, 83]),
    };

    /// <summary>Six level-bucket counts as probabilities on the <see cref="PlacementKernel.Levels"/> point values.</summary>
    private static (int Points, double Probability)[] FromCounts(int[] counts)
    {
        double total = counts.Sum();
        var levels = new (int, double)[counts.Length];
        for (int i = 0; i < counts.Length; i++)
            levels[i] = (LevelPoints[i], counts[i] / total);
        return levels;
    }
}

/// <summary>The <c>calibrate</c> and <c>placement-check</c> simulator modes (4x V4Baseline self-play).</summary>
internal static class PlacementTools
{
    private static readonly int[] LevelUpper = [1999, 3899, 6399, 9999, 13999];
    private static readonly string[] LevelNames = ["<=1999", "2000-3899", "3900-6399", "6400-9999", "10000-13999", "14000+"];

    private static SimPolicy[] SelfPlay => [BaselinePolicies.V4Baseline, BaselinePolicies.V4Baseline, BaselinePolicies.V4Baseline, BaselinePolicies.V4Baseline];

    /// <summary>Prints one-hand outcome statistics of self-play in the shape of <see cref="PlacementKernel"/>.</summary>
    public static void Calibrate(int matches, int seed, bool full)
    {
        var perMatch = new CalibrationStats[matches];
        SimPolicy[] policies = SelfPlay;
        Parallel.For(0, matches, i =>
        {
            var observer = new CalibrationStats();
            MatchSimulator.Play(policies, Harness.MatchRng(seed, i), new SimStats(), full, observer);
            perMatch[i] = observer;
        });

        var total = new CalibrationStats();
        foreach (CalibrationStats m in perMatch)
            total.Add(m);

        double drawShare = (double)total.Draws / Math.Max(total.Draws + total.WinningHands, 1);
        double tsumoShare = (double)total.TsumoWins / Math.Max(total.Wins, 1);
        double dealerShare = (double)total.DealerWins / Math.Max(total.Wins, 1);
        double tenpaiShare = (double)total.TenpaiSeats / Math.Max(4 * total.Draws, 1);

        string fmt = full ? "hanchan" : "quick-east";
        Console.WriteLine($"calibrate ({fmt}): {matches} matches, {total.Hands} hands");
        Console.WriteLine($"  draw {Pct(drawShare)}   tsumo share of wins {Pct(tsumoShare)}   dealer share of wins {Pct(dealerShare)}   tenpai at draw {Pct(tenpaiShare)}");
        var levels = new System.Text.StringBuilder("  non-dealer ron-equivalent levels:");
        for (int b = 0; b < LevelNames.Length; b++)
            levels.Append($"  {LevelNames[b]} {Pct((double)total.Levels[b] / Math.Max(total.Wins, 1))}");
        Console.WriteLine(levels.ToString());
        Console.WriteLine($"  counted: {total.WinningHands} winning hands ({total.Wins} winners), {total.Draws} exhaustive draws, {total.Abortive} abortive draws (excluded from the draw share)");
        double dealerWeight = 3 * dealerShare / Math.Max(1 - dealerShare, 1e-9);
        Console.WriteLine($"  kernel: DrawProbability {drawShare:F3}  TenpaiAtDrawProbability {tenpaiShare:F3}  TsumoShare {tsumoShare:F3}  DealerWinWeight {dealerWeight:F3}");
        Console.WriteLine($"  level counts: [{string.Join(", ", total.Levels)}]");
    }

    /// <summary>Scores the model's start-of-hand placement predictions against the actual final places.</summary>
    public static void PlacementCheck(int matches, int seed, bool full)
    {
        PlacementKernel kernel = full ? SimKernels.V4Full : SimKernels.V4Quick;
        var perMatch = new List<double[]>[matches];
        SimPolicy[] policies = SelfPlay;
        var sw = Stopwatch.StartNew();
        Parallel.For(0, matches, i =>
        {
            var observer = new PredictionRecorder(kernel);
            MatchResult result = MatchSimulator.Play(policies, Harness.MatchRng(seed, i), new SimStats(), full, observer);
            foreach (double[] row in observer.Rows)
                row[5] = result.Places[(int)row[4]];
            perMatch[i] = observer.Rows;
        });
        sw.Stop();

        var p1 = new Reliability();
        var p4 = new Reliability();
        double logLoss = 0;
        int predictions = 0;
        int clamped = 0;
        foreach (List<double[]> rows in perMatch)
        {
            foreach (double[] row in rows)
            {
                int actual = (int)row[5];
                p1.Add(row[0], actual == 1);
                p4.Add(row[3], actual == 4);
                double p = row[actual - 1];
                if (p < 1e-6)
                {
                    p = 1e-6;
                    clamped++;
                }

                logLoss -= Math.Log(p);
                predictions++;
            }
        }

        string fmt = full ? "hanchan" : "quick-east";
        Console.WriteLine($"placement-check ({fmt}): {matches} matches, {predictions} predictions (4 seats x every hand start), seed {seed}, {sw.Elapsed.TotalSeconds:F1}s");
        p1.Print("P(1st)");
        p4.Print("P(4th)");
        Console.WriteLine($"  log-loss {logLoss / Math.Max(predictions, 1):F4}   (ln 4 = {Math.Log(4):F3})   predictions clamped at 1e-6: {clamped}");
        Benchmark(kernel);
    }

    private static void Benchmark(PlacementKernel kernel)
    {
        const int sets = 1024;
        const int calls = 400_000;
        var rng = new Random(1);
        var scores = new int[sets * 4];
        for (int i = 0; i < scores.Length; i++)
            scores[i] = 5000 + rng.Next(0, 400) * 100;

        Span<double> probs = stackalloc double[4];
        double sink = 0;
        for (int i = 0; i < 10_000; i++)
        {
            PlacementModel.PlaceProbabilities(scores.AsSpan(i % sets * 4, 4), i & 3, (i >> 2) & 3, 4, probs, kernel);
            sink += probs[0];
        }

        var sw = Stopwatch.StartNew();
        for (int i = 0; i < calls; i++)
        {
            PlacementModel.PlaceProbabilities(scores.AsSpan(i % sets * 4, 4), i & 3, (i >> 2) & 3, 4, probs, kernel);
            sink += probs[0];
        }

        sw.Stop();
        double us = sw.Elapsed.TotalMilliseconds * 1000 / calls;
        Console.WriteLine($"  benchmark: PlaceProbabilities(handsToPlay = 4) {us:F2} us/call over {calls} calls (checksum {sink:F1})");
    }

    private static string Pct(double share) => $"{100 * share:F1}%";

    private static int LevelBucket(int ronEquivalent)
    {
        for (int b = 0; b < LevelUpper.Length; b++)
            if (ronEquivalent <= LevelUpper[b])
                return b;
        return LevelUpper.Length;
    }

    private sealed class CalibrationStats : IHandObserver
    {
        public int Hands;
        public int Draws;
        public int Abortive;
        public int WinningHands;
        public int Wins;
        public int TsumoWins;
        public int DealerWins;
        public int TenpaiSeats;
        public readonly int[] Levels = new int[6];

        public void OnHandStart(int[] scores, int dealer, int dealershipsLeft)
        {
        }

        public void OnHandEnd(HandOutcome outcome, int dealer, int honba)
        {
            Hands++;
            if (outcome.AbortiveDraw)
            {
                Abortive++;
                return;
            }

            if (outcome.ExhaustiveDraw)
            {
                Draws++;
                if (outcome.TenpaiAtDraw is { } tenpai)
                    TenpaiSeats += tenpai.Count(static t => t);
                return;
            }

            WinningHands++;
            bool tsumo = outcome.DealIn < 0;
            AddWin(outcome.Winner, outcome.WinPoints - honba * 300, tsumo, dealer);
            if (outcome.SecondWinner >= 0)
                AddWin(outcome.SecondWinner, outcome.SecondWinPoints, tsumo: false, dealer);
        }

        private void AddWin(int winner, int points, bool tsumo, int dealer)
        {
            Wins++;
            if (tsumo)
                TsumoWins++;
            int ronEquivalent = points;
            if (winner == dealer)
            {
                DealerWins++;
                ronEquivalent = (int)Math.Round(points / 1.5);
            }

            Levels[LevelBucket(ronEquivalent)]++;
        }

        public void Add(CalibrationStats o)
        {
            Hands += o.Hands;
            Draws += o.Draws;
            Abortive += o.Abortive;
            WinningHands += o.WinningHands;
            Wins += o.Wins;
            TsumoWins += o.TsumoWins;
            DealerWins += o.DealerWins;
            TenpaiSeats += o.TenpaiSeats;
            for (int b = 0; b < Levels.Length; b++)
                Levels[b] += o.Levels[b];
        }
    }

    /// <summary>Rows of [p1, p2, p3, p4, seat, actual place] recorded at each hand start.</summary>
    private sealed class PredictionRecorder(PlacementKernel kernel) : IHandObserver
    {
        public List<double[]> Rows { get; } = [];

        public void OnHandStart(int[] scores, int dealer, int dealershipsLeft)
        {
            Span<double> probs = stackalloc double[4];
            for (int seat = 0; seat < 4; seat++)
            {
                PlacementModel.PlaceProbabilities(scores, seat, dealer, dealershipsLeft, probs, kernel);
                Rows.Add([probs[0], probs[1], probs[2], probs[3], seat, 0]);
            }
        }

        public void OnHandEnd(HandOutcome outcome, int dealer, int honba)
        {
        }
    }

    private sealed class Reliability
    {
        private readonly int[] count = new int[10];
        private readonly double[] predicted = new double[10];
        private readonly int[] observed = new int[10];

        public void Add(double p, bool happened)
        {
            int bin = Math.Clamp((int)(p * 10), 0, 9);
            count[bin]++;
            predicted[bin] += p;
            if (happened)
                observed[bin]++;
        }

        public void Print(string name)
        {
            int total = count.Sum();
            double ece = 0;
            Console.WriteLine($"  {name} reliability:   bin         count   mean pred   observed");
            for (int b = 0; b < 10; b++)
            {
                string range = $"[{b / 10.0:F1},{(b + 1) / 10.0:F1}{(b == 9 ? "]" : ")")}";
                if (count[b] == 0)
                {
                    Console.WriteLine($"                         {range,-10} {0,7}         -          -");
                    continue;
                }

                double mean = predicted[b] / count[b];
                double freq = (double)observed[b] / count[b];
                ece += (double)count[b] / total * Math.Abs(mean - freq);
                Console.WriteLine($"                         {range,-10} {count[b],7}   {mean,9:F4}  {freq,9:F4}");
            }

            Console.WriteLine($"  {name} ECE {ece:F4}");
        }
    }
}
