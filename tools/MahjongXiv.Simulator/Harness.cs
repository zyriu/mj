using System.Diagnostics;
using System.Globalization;

namespace MahjongXiv.Simulator;

/// <summary>Outcome of a gate run.</summary>
internal enum GateVerdict
{
    Reject,
    Accept,
    AcceptNoRegression,
}

/// <summary>Result of a seat-rotated run: one subject seat against three opponents, every wall played four times.</summary>
internal sealed record SeatRotatedResult
{
    public required string Label { get; init; }
    public required bool Full { get; init; }
    public required int Matches { get; init; }
    public required int Seed { get; init; }
    public required double Seconds { get; init; }

    /// <summary>Per match: the subject's placement averaged over the four seats.</summary>
    public required double[] Places { get; init; }

    /// <summary>Per match: the subject's final score minus the table average, averaged over the four seats.</summary>
    public required double[] ScoreDeltas { get; init; }

    /// <summary>Subject-seat statistics in index 0; hand and draw counts over every played match.</summary>
    public required SimStats Stats { get; init; }

    public (double Mean, double Error) Place => Harness.MeanAndError(Places);

    /// <summary><c>(2.5 − mean) / SE</c>, or 0 when SE is 0.</summary>
    public double Z => Harness.ZBetterThanHalf(Places);
}

/// <summary>Seat-rotated measurement runs, output formatting and the gate rule.</summary>
internal static class Harness
{
    /// <summary>
    /// Play <paramref name="matches"/> walls; each wall is played four times with <paramref name="subject"/>
    /// in each seat and <paramref name="opponents"/> filling the others in order.
    /// </summary>
    public static SeatRotatedResult RunSeatRotated(
        string label, int matches, int seed, SimPolicy subject, SimPolicy[] opponents, bool full)
    {
        var deltas = new double[matches];
        var places = new double[matches];
        var agg = new SimStats();
        var gate = new object();

        var sw = Stopwatch.StartNew();
        Parallel.For(0, matches, i =>
        {
            double delta = 0, place = 0;
            var local = new SimStats();
            for (int seat = 0; seat < 4; seat++)
            {
                var policies = new SimPolicy[4];
                int oppIdx = 0;
                for (int s = 0; s < 4; s++)
                    policies[s] = s == seat ? subject : opponents[oppIdx++];

                var match = new SimStats();
                MatchResult result = MatchSimulator.Play(policies, MatchRng(seed, i), match, full);
                delta += result.Scores[seat] - result.Scores.Average();
                place += result.Places[seat];

                local.Hands += match.Hands;
                local.Draws += match.Draws;
                local.Matches++;
                local.Wins[0] += match.Wins[seat];
                local.DealIns[0] += match.DealIns[seat];
                local.DealInLossTotal[0] += match.DealInLossTotal[seat];
                local.Riichis[0] += match.Riichis[seat];
                local.Calls[0] += match.Calls[seat];
                switch (result.Places[seat])
                {
                    case 1: local.Firsts[0]++; break;
                    case 2: local.Seconds[0]++; break;
                    case 3: local.Thirds[0]++; break;
                    default: local.Fourths[0]++; break;
                }
            }

            deltas[i] = delta / 4;
            places[i] = place / 4;
            lock (gate)
                agg.Add(local);
        });
        sw.Stop();

        return new SeatRotatedResult
        {
            Label = label,
            Full = full,
            Matches = matches,
            Seed = seed,
            Seconds = sw.Elapsed.TotalSeconds,
            Places = places,
            ScoreDeltas = deltas,
            Stats = agg,
        };
    }

    /// <summary>Print the standard result block for a seat-rotated run.</summary>
    public static void Print(SeatRotatedResult r, TextWriter? output = null)
    {
        TextWriter o = output ?? Console.Out;
        SimStats st = r.Stats;
        (double meanPlace, double sePlace) = r.Place;
        (double meanDelta, double seDelta) = MeanAndError(r.ScoreDeltas);
        double hands = Math.Max(st.Hands, 1);
        double games = Math.Max(st.Matches, 1);
        long avgDi = st.DealIns[0] > 0 ? st.DealInLossTotal[0] / st.DealIns[0] : 0;

        o.WriteLine(Inv($"{r.Label} ({(r.Full ? "hanchan" : "quick-east")}): {r.Matches} matches x 4 seats, seed {r.Seed}, {st.Hands} hands, {r.Seconds:F1}s"));
        o.WriteLine(Inv($"  avg place:     {meanPlace:F4} ± {sePlace:F4}   z = {Signed(r.Z, 2)}"));
        o.WriteLine(Inv($"  places:        1st {100.0 * st.Firsts[0] / games:F1}%  2nd {100.0 * st.Seconds[0] / games:F1}%  3rd {100.0 * st.Thirds[0] / games:F1}%  4th {100.0 * st.Fourths[0] / games:F1}%"));
        o.WriteLine(Inv($"  rating/game:   {Signed(20 * (2.5 - meanPlace), 2)}   (= 20 x (2.5 - avg place))"));
        o.WriteLine(Inv($"  score vs table: {Signed(meanDelta, 0)} ± {seDelta:F0}"));
        o.WriteLine(Inv($"  win {100.0 * st.Wins[0] / hands:F1}%  deal-in {100.0 * st.DealIns[0] / hands:F1}% (avg {avgDi})  riichi {100.0 * st.Riichis[0] / hands:F1}%  call {100.0 * st.Calls[0] / hands:F1}%  draws {100.0 * st.Draws / hands:F1}%"));
    }

    /// <summary>
    /// Paired difference of seat-averaged placement, <paramref name="a"/> minus <paramref name="b"/>, over the same
    /// match indices. <c>Z</c> is positive when <paramref name="a"/> places better (lower).
    /// </summary>
    public static (double Mean, double Error, double Z) Paired(SeatRotatedResult a, SeatRotatedResult b)
    {
        if (a.Matches != b.Matches || a.Seed != b.Seed || a.Full != b.Full)
            throw new ArgumentException("paired runs must share matches, seed and format");
        var diff = new double[a.Matches];
        for (int i = 0; i < diff.Length; i++)
            diff[i] = a.Places[i] - b.Places[i];
        (double mean, double se) = MeanAndError(diff);
        return (mean, se, se > 0 ? -mean / se : 0);
    }

    /// <summary>
    /// Gate rule. Normal: ACCEPT iff <c>(zq + zf)/√2 ≥ 2</c>, <c>min(zq, zf) &gt; −1</c> and <c>zc &gt; 0</c>.
    /// Prior-based: ACCEPT (no regression) iff <c>(zq + zf)/√2 &gt; −1</c> and <c>zc &gt; −1</c>.
    /// </summary>
    public static GateVerdict Verdict(double zq, double zf, double zc, bool prior)
    {
        double combined = Combined(zq, zf);
        if (prior)
            return combined > -1 && zc > -1 ? GateVerdict.AcceptNoRegression : GateVerdict.Reject;
        return combined >= 2 && Math.Min(zq, zf) > -1 && zc > 0 ? GateVerdict.Accept : GateVerdict.Reject;
    }

    /// <summary><c>(zq + zf) / √2</c>.</summary>
    public static double Combined(double zq, double zf) => (zq + zf) / Math.Sqrt(2);

    /// <summary>Deterministic per-match RNG derived from the run seed and match index.</summary>
    public static Random MatchRng(int seed, int match)
    {
        ulong z = (ulong)(uint)seed * 0x9E3779B97F4A7C15UL + (ulong)match + 1;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return new Random((int)(z ^ (z >> 31)));
    }

    /// <summary>Mean and standard error of the mean.</summary>
    public static (double Mean, double Error) MeanAndError(double[] values)
    {
        double mean = values.Average();
        if (values.Length < 2)
            return (mean, 0);
        double variance = values.Sum(v => (v - mean) * (v - mean)) / (values.Length - 1);
        return (mean, Math.Sqrt(variance / values.Length));
    }

    /// <summary><c>(2.5 − mean) / SE</c> of per-match placements, 0 when SE is 0.</summary>
    public static double ZBetterThanHalf(double[] places)
    {
        (double mean, double se) = MeanAndError(places);
        return se > 0 ? (2.5 - mean) / se : 0;
    }

    /// <summary>Format with an explicit sign; values that round to zero print as <c>+0</c>.</summary>
    public static string Signed(double value, int decimals)
    {
        double r = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
        if (r == 0)
            r = 0;
        string text = r.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return r >= 0 ? "+" + text : text;
    }

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
