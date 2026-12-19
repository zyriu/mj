using System.Diagnostics;
using MahjongXiv.Simulator;

// Usage:
//   [matches] [seed]                  self-play: every seat on Shipped
//   lobby [matches] [seed]            Shipped vs [FastCaller, FastCaller, Legacy] across all 4 seats
//   ab [matches] [seed] [key=val ...] Candidate vs Shipped across all 4 seats
//   full ...                          prefix or flag 'full' for East+South hanchan instead of Quick East-only
string[] rawArgs = args;
bool fullHanchan = rawArgs.Any(a => a.Equals("full", StringComparison.OrdinalIgnoreCase));
string[] filtered = rawArgs.Where(a => !a.Equals("full", StringComparison.OrdinalIgnoreCase)).ToArray();

string mode = filtered.Length > 0 && filtered[0] is "ab" or "lobby" ? filtered[0] : "self";
string[] rest = mode != "self" ? filtered[1..] : filtered;
if (mode is "ab" or "lobby")
    Policies.Configure(rest.Where(a => a.Contains('=')));
rest = rest.Where(a => !a.Contains('=')).ToArray();
int matches = rest.Length > 0 && int.TryParse(rest[0], out int m) ? m : 100;
int seed = rest.Length > 1 && int.TryParse(rest[1], out int s) ? s : 42;

if (mode == "ab")
    RunSeatRotated(matches, seed, Policies.Candidate, [Policies.Shipped, Policies.Shipped, Policies.Shipped], "ab vs Shipped", fullHanchan);
else if (mode == "lobby")
    RunSeatRotated(matches, seed, Policies.Candidate, [Policies.FastCaller, Policies.FastCaller, Policies.Legacy], "Candidate vs Mixed Lobby (2x FastCaller + Legacy)", fullHanchan);
else
    RunSelfPlay(matches, seed, fullHanchan);

static void RunSelfPlay(int matches, int seed, bool fullHanchan)
{
    var policies = new[] { Policies.Shipped, Policies.Shipped, Policies.Shipped, Policies.Shipped };
    var stats = new SimStats();
    var gate = new object();

    var sw = Stopwatch.StartNew();
    Parallel.For(0, matches, i =>
    {
        var local = new SimStats();
        MatchSimulator.Play(policies, MatchRng(seed, i), local, fullHanchan);
        lock (gate)
            stats.Add(local);
    });
    sw.Stop();

    int wins = stats.Tsumos + stats.Rons;
    string fmt = fullHanchan ? "hanchan" : "quick-east";

    Console.WriteLine($"self-play ({fmt}): {stats.Matches} matches, {stats.Hands} hands, seed {seed}, {sw.Elapsed.TotalSeconds:F1}s ({stats.Hands / Math.Max(sw.Elapsed.TotalSeconds, 0.001):F1} hands/s)");
    Console.WriteLine($"  outcomes: {wins} wins ({stats.Tsumos} tsumo / {stats.Rons} ron), {stats.Draws} exhaustive draws ({100.0 * stats.Draws / Math.Max(stats.Hands, 1):F1}%), {stats.Abortive} abortive draws ({100.0 * stats.Abortive / Math.Max(stats.Hands, 1):F1}%)");
    if (stats.WinCount > 0)
        Console.WriteLine($"  avg win: {stats.WinPointsTotal / stats.WinCount} points, {(double)stats.WinHanTotal / stats.WinCount:F2} han");
    Console.WriteLine();
    Console.WriteLine("  seat  win%   deal%  avgDI  riichi%  call%  1st%   4th%   avgPlace  avgScore");
    for (int seat = 0; seat < 4; seat++)
    {
        double winPct = 100.0 * stats.Wins[seat] / Math.Max(stats.Hands, 1);
        double dealPct = 100.0 * stats.DealIns[seat] / Math.Max(stats.Hands, 1);
        long avgDi = stats.DealIns[seat] > 0 ? stats.DealInLossTotal[seat] / stats.DealIns[seat] : 0;
        double riichiPct = 100.0 * stats.Riichis[seat] / Math.Max(stats.Hands, 1);
        double callPct = 100.0 * stats.Calls[seat] / Math.Max(stats.Hands, 1);
        double p1 = 100.0 * stats.Firsts[seat] / Math.Max(stats.Matches, 1);
        double p4 = 100.0 * stats.Fourths[seat] / Math.Max(stats.Matches, 1);
        double avgPlace = (double)stats.PlacementSum[seat] / Math.Max(stats.Matches, 1);
        long avgScore = stats.ScoreSum[seat] / Math.Max(stats.Matches, 1);
        Console.WriteLine($"  {seat,4}  {winPct,4:F1}%  {dealPct,4:F1}%  {avgDi,5}  {riichiPct,6:F1}%  {callPct,4:F1}%  {p1,4:F1}%  {p4,4:F1}%  {avgPlace,8:F2}  {avgScore,8}");
    }
}

static void RunSeatRotated(int matches, int seed, SimPolicy subject, SimPolicy[] opponents, string label, bool fullHanchan)
{
    var deltas = new double[matches];
    var places = new double[matches];
    var ratings = new double[matches];
    var agg = new SimStats();
    var gate = new object();

    var sw = Stopwatch.StartNew();
    Parallel.For(0, matches, i =>
    {
        double delta = 0, place = 0, rating = 0;
        var local = new SimStats();
        for (int seat = 0; seat < 4; seat++)
        {
            var policies = new SimPolicy[4];
            int oppIdx = 0;
            for (int s = 0; s < 4; s++)
                policies[s] = s == seat ? subject : opponents[oppIdx++];

            var match = new SimStats();
            MatchResult result = MatchSimulator.Play(policies, MatchRng(seed, i), match, fullHanchan);
            delta += result.Scores[seat] - result.Scores.Average();
            place += result.Places[seat];
            rating += SimStats.AdvancedRatingDelta(result.Places[seat]);

            local.Hands += match.Hands;
            local.Matches++;
            local.Wins[0] += match.Wins[seat];
            local.DealIns[0] += match.DealIns[seat];
            local.DealInLossTotal[0] += match.DealInLossTotal[seat];
            local.Riichis[0] += match.Riichis[seat];
            local.Calls[0] += match.Calls[seat];
            if (result.Places[seat] == 1) local.Firsts[0]++;
            if (result.Places[seat] == 4) local.Fourths[0]++;
        }

        deltas[i] = delta / 4;
        places[i] = place / 4;
        ratings[i] = rating / 4;
        lock (gate)
            agg.Add(local);
    });
    sw.Stop();

    (double meanDelta, double seDelta) = MeanAndError(deltas);
    (double meanPlace, double sePlace) = MeanAndError(places);
    (double meanRating, double seRating) = MeanAndError(ratings);
    int hands = Math.Max(agg.Hands, 1);
    int totalGames = Math.Max(agg.Matches, 1);
    long avgDi = agg.DealIns[0] > 0 ? agg.DealInLossTotal[0] / agg.DealIns[0] : 0;

    Console.WriteLine($"{label} ({(fullHanchan ? "hanchan" : "quick-east")}): {matches} matches x 4 seats, seed {seed}, {agg.Hands} hands, {sw.Elapsed.TotalSeconds:F1}s");
    Console.WriteLine($"  score vs table:  {meanDelta,8:+0;-0;0} ± {seDelta:F0} per match");
    Console.WriteLine($"  avg place:       {meanPlace,8:F3} ± {sePlace:F3}  (1st {100.0 * agg.Firsts[0] / totalGames:F1}% / 4th {100.0 * agg.Fourths[0] / totalGames:F1}%)");
    Console.WriteLine($"  adv rating/game: {meanRating,8:+0.0;-0.0;0.0} ± {seRating:F1}  (lobby avg = +11.25)");
    Console.WriteLine($"  win {100.0 * agg.Wins[0] / hands:F1}%  deal-in {100.0 * agg.DealIns[0] / hands:F1}% (avg {avgDi})  riichi {100.0 * agg.Riichis[0] / hands:F1}%  call {100.0 * agg.Calls[0] / hands:F1}%");
}

static Random MatchRng(int seed, int match)
{
    ulong z = (ulong)(uint)seed * 0x9E3779B97F4A7C15UL + (ulong)match + 1;
    z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
    z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
    return new Random((int)(z ^ (z >> 31)));
}

static (double Mean, double Error) MeanAndError(double[] values)
{
    double mean = values.Average();
    if (values.Length < 2)
        return (mean, 0);
    double variance = values.Sum(v => (v - mean) * (v - mean)) / (values.Length - 1);
    return (mean, Math.Sqrt(variance / values.Length));
}
