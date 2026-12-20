using System.Diagnostics;
using System.Globalization;
using MahjongXiv.Engine;
using MahjongXiv.Simulator;

// Usage (the word 'full' anywhere selects East+South matches; otherwise Quick, East only):
//   self   [n] [seed]                      4x Shipped: sanity and speed
//   ab     [n] [seed] [key=value ...]      Candidate vs 3x Shipped
//   vsbase [n] [seed] [key=value ...]      Candidate vs 3x V4Baseline (frozen engine)
//   lobby  [n] [seed] [key=value ...]      Candidate, then V4Baseline, vs FastCaller + AggroRiichi + Legacy; paired difference
//   gate   key=value ... [prior] [scale=F] three ab runs and an ACCEPT/REJECT verdict
//   calibrate       [n] [seed]             4x V4Baseline: one-hand outcome statistics for a PlacementKernel
//   placement-check [n] [seed]             4x V4Baseline: PlacementModel calibration (reliability, ECE, log-loss)
// Defaults: n = 100, seed = 42, mode = self. key = any EvalOptions property (case-insensitive), or legacy=on.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

string[] modes = ["self", "ab", "vsbase", "lobby", "gate", "calibrate", "placement-check"];
var tokens = args.ToList();
string mode = tokens.Count > 0 && modes.Contains(tokens[0].ToLowerInvariant()) ? tokens[0].ToLowerInvariant() : "self";
if (tokens.Count > 0 && tokens[0].Equals(mode, StringComparison.OrdinalIgnoreCase))
    tokens.RemoveAt(0);

bool full = false;
bool prior = false;
double scale = 1;
bool redFiveDora = true;
var optionTokens = new List<string>();
var numbers = new List<int>();
foreach (string token in tokens)
{
    if (token.Equals("full", StringComparison.OrdinalIgnoreCase))
        full = true;
    else if (token.Equals("prior", StringComparison.OrdinalIgnoreCase))
        prior = true;
    else if (token.StartsWith("scale=", StringComparison.OrdinalIgnoreCase))
    {
        if (!double.TryParse(token["scale=".Length..], NumberStyles.Float, CultureInfo.InvariantCulture, out scale) || scale <= 0)
            return Fail($"bad scale '{token}'");
    }
    else if (token.StartsWith("redfivedora=", StringComparison.OrdinalIgnoreCase))
    {
        // Simulator-only: redfivedora=off makes the candidate ignore a called red five (Step 7 Part A has no engine flag),
        // so the fidelity check against the frozen baseline can still be exact.
        string v = token["redfivedora=".Length..].ToLowerInvariant();
        if (v is not ("on" or "off"))
            return Fail($"bad value '{token}' (on/off)");
        redFiveDora = v == "on";
        optionTokens.Add(token);
    }
    else if (token.Contains('='))
        optionTokens.Add(token);
    else if (int.TryParse(token, out int n))
        numbers.Add(n);
    else
        return Fail($"unrecognised argument '{token}'");
}

EvalOptions options;
try
{
    options = Policies.ParseOptions(optionTokens.Where(static t => !t.StartsWith("redfivedora=", StringComparison.OrdinalIgnoreCase)));
}
catch (ArgumentException ex)
{
    return Fail(ex.Message);
}

int matches = numbers.Count > 0 ? numbers[0] : 100;
int seed = numbers.Count > 1 ? numbers[1] : 42;
SimPolicy candidate = Policies.Candidate(options, redFiveDora);
SimPolicy shipped = LivePolicies.Shipped;
SimPolicy v4 = BaselinePolicies.V4Baseline;
SimPolicy[] lobbyOpponents = [BaselinePolicies.FastCaller, BaselinePolicies.AggroRiichi, BaselinePolicies.Legacy];
const string lobbyNames = "FastCaller, AggroRiichi, Legacy";

if (optionTokens.Count > 0)
    Console.WriteLine($"candidate: {string.Join(' ', optionTokens)}");

switch (mode)
{
    case "ab":
        Harness.Print(Harness.RunSeatRotated("Candidate vs 3x Shipped", matches, seed, candidate, [shipped, shipped, shipped], full));
        return 0;

    case "vsbase":
        Harness.Print(Harness.RunSeatRotated("Candidate vs 3x V4Baseline", matches, seed, candidate, [v4, v4, v4], full));
        return 0;

    case "lobby":
    {
        SeatRotatedResult cand = Harness.RunSeatRotated($"Candidate vs Lobby ({lobbyNames})", matches, seed, candidate, lobbyOpponents, full);
        Harness.Print(cand);
        SeatRotatedResult baseRun = Harness.RunSeatRotated($"V4Baseline vs Lobby ({lobbyNames})", matches, seed, v4, lobbyOpponents, full);
        Harness.Print(baseRun);
        (double mean, double se, double z) = Harness.Paired(cand, baseRun);
        Console.WriteLine($"  paired (Candidate - V4Baseline): avg place {Harness.Signed(mean, 4)} ± {se:F4}   z = {Harness.Signed(z, 2)}");
        return 0;
    }

    case "gate":
    {
        int quickN = (int)Math.Round(2000 * scale);
        int fullN = (int)Math.Round(1000 * scale);
        SimPolicy[] opp = [shipped, shipped, shipped];
        SeatRotatedResult q = Harness.RunSeatRotated("gate zq: Candidate vs 3x Shipped", quickN, 42, candidate, opp, full: false);
        Harness.Print(q);
        string gateLabel = optionTokens.Count > 0 ? string.Join(' ', optionTokens) : "(default options)";
        if (prior)
            gateLabel += " prior";
        string invalid = scale != 1 ? $" [NOT A VALID GATE: scale={scale.ToString(CultureInfo.InvariantCulture)}]" : "";

        // Early exits: stop as soon as no later run can change the verdict from REJECT.
        if (!prior && q.Z <= -1)
        {
            Console.WriteLine($"GATE {gateLabel}: zq={Harness.Signed(q.Z, 2)} zf=skipped zc=skipped  => REJECT (early: zq <= -1){invalid}");
            return 1;
        }

        SeatRotatedResult f = Harness.RunSeatRotated("gate zf: Candidate vs 3x Shipped", fullN, 42, candidate, opp, full: true);
        Harness.Print(f);
        if (Harness.Verdict(q.Z, f.Z, double.PositiveInfinity, prior) == GateVerdict.Reject)
        {
            Console.WriteLine(
                $"GATE {gateLabel}: zq={Harness.Signed(q.Z, 2)} zf={Harness.Signed(f.Z, 2)} zc=skipped combined={Harness.Signed(Harness.Combined(q.Z, f.Z), 2)}  => REJECT (early: zq and zf already fail){invalid}");
            return 1;
        }

        SeatRotatedResult c = Harness.RunSeatRotated("gate zc: Candidate vs 3x Shipped", quickN, 7, candidate, opp, full: false);
        Harness.Print(c);

        GateVerdict verdict = Harness.Verdict(q.Z, f.Z, c.Z, prior);
        string verdictText = verdict switch
        {
            GateVerdict.Accept => "ACCEPT",
            GateVerdict.AcceptNoRegression => "ACCEPT (no regression)",
            _ => "REJECT",
        };
        if (scale != 1)
            verdictText += $" [NOT A VALID GATE: scale={scale.ToString(CultureInfo.InvariantCulture)}]";
        string label = optionTokens.Count > 0 ? string.Join(' ', optionTokens) : "(default options)";
        if (prior)
            label += " prior";
        Console.WriteLine(
            $"GATE {label}: zq={Harness.Signed(q.Z, 2)} zf={Harness.Signed(f.Z, 2)} zc={Harness.Signed(c.Z, 2)} combined={Harness.Signed(Harness.Combined(q.Z, f.Z), 2)}  => {verdictText}");
        return verdict == GateVerdict.Reject ? 1 : 0;
    }

    case "calibrate":
        PlacementTools.Calibrate(matches, seed, full);
        return 0;

    case "placement-check":
        PlacementTools.PlacementCheck(matches, seed, full);
        return 0;

    default:
        RunSelfPlay(matches, seed, full);
        return 0;
}

static int Fail(string message)
{
    Console.Error.WriteLine($"error: {message}");
    return 2;
}

static void RunSelfPlay(int matches, int seed, bool fullHanchan)
{
    var policies = new[] { LivePolicies.Shipped, LivePolicies.Shipped, LivePolicies.Shipped, LivePolicies.Shipped };
    var stats = new SimStats();
    var gate = new object();

    var sw = Stopwatch.StartNew();
    Parallel.For(0, matches, i =>
    {
        var local = new SimStats();
        MatchSimulator.Play(policies, Harness.MatchRng(seed, i), local, fullHanchan);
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
