using MahjongXiv.Engine;

namespace MahjongXiv.Simulator;

internal sealed record SimPolicy(
    string Name,
    Func<TurnInput, TurnDecision> Turn,
    Func<int[], IReadOnlyList<Meld>, int, EvalContext, bool, int[], PonSuggestion> Pon,
    Func<int[], IReadOnlyList<Meld>, int, EvalContext, bool, int[], ChiSuggestion> Chi,
    Func<int[], IReadOnlyList<Meld>, EvalContext, bool, bool, int[], int, bool, KanSuggestion> SelfKan);

/// <summary>
/// Policies and opponent archetypes for simulation:
/// - Shipped: the current MahjongXiv.Engine TurnPolicy + CallPolicy.
/// - Legacy: EvalOptions.Legacy (no lookahead, naive push/fold, always riichi).
/// - FastCaller: realistic FFXIV open-hand opponent that aggressively calls yakuhai/kuitan/flush
///   for speed (~40%+ call rate) and pushes tenpai, exposing open-hand defense weaknesses.
/// </summary>
internal static class Policies
{
    public static readonly SimPolicy Shipped = new(
        "Shipped",
        TurnPolicy.Decide,
        (c, m, t, ctx, oppR, seen) => CallPolicy.EvaluatePon(c, m, t, ctx, oppR, seen),
        (c, m, t, ctx, oppR, seen) => CallPolicy.EvaluateChi(c, m, t, ctx, oppR, seen),
        (c, m, ctx, oppR, ownR, seen, drawn, hardOpen) => CallPolicy.EvaluateSelfKan(c, m, ctx, oppR, ownR, seen, drawn, hardOpen));

    public static readonly SimPolicy Legacy = new(
        "Legacy",
        input => TurnPolicy.Decide(input with { Options = EvalOptions.Legacy }),
        (c, m, t, ctx, oppR, seen) => CallPolicy.EvaluatePon(c, m, t, ctx, oppR, seen),
        (c, m, t, ctx, oppR, seen) => CallPolicy.EvaluateChi(c, m, t, ctx, oppR, seen),
        (c, m, ctx, oppR, ownR, seen, drawn, _) => CallPolicy.EvaluateSelfKan(c, m, ctx, oppR, ownR, seen, drawn));

    /// <summary>
    /// Fast open-hand opponent mimicking typical live FFXIV players: calls yakuhai, 0-dora kuitan
    /// (<= 2 shanten), and flushes aggressively, rarely folds tenpai, and stays closed only when
    /// no open path exists.
    /// </summary>
    public static readonly SimPolicy FastCaller = new(
        "FastCaller",
        input => TurnPolicy.Decide(input with
        {
            Options = EvalOptions.Default with
            {
                SmartPushFold = false,
                SmartDama = false,
                OpenHandDefense = false,
                Sakigiri = false,
                ScoreAwareness = false,
            },
        }),
        FastCallerPon,
        FastCallerChi,
        (_, _, _, _, _, _, _, _) => new KanSuggestion(false, -1, false, "fast-caller skips kan"));

    public static SimPolicy Candidate { get; set; } = Shipped;

    public static void Configure(IEnumerable<string> overrides)
    {
        EvalOptions opts = EvalOptions.Default;
        bool any = false;
        foreach (string pair in overrides)
        {
            string[] kv = pair.Split('=', 2);
            if (kv.Length != 2)
                continue;
            any = true;
            opts = kv[0].ToLowerInvariant() switch
            {
                "legacy" => kv[1] is "1" or "true" or "on" ? EvalOptions.Legacy : opts,
                "shape" => opts with { ShapeLookahead = kv[1] is "1" or "true" or "on" },
                "shaperef" => opts with { ShapeReference = int.Parse(kv[1]) },
                "tenpai" => opts with { TenpaiLookahead = kv[1] is "1" or "true" or "on" },
                "pushfold" => opts with { SmartPushFold = kv[1] is "1" or "true" or "on" },
                "dama" => opts with { SmartDama = kv[1] is "1" or "true" or "on" },
                "open" => opts with { OpenHandDefense = kv[1] is "1" or "true" or "on" },
                "shantenback" => opts with { ShantenBack = kv[1] is "1" or "true" or "on" },
                "sakigiri" => opts with { Sakigiri = kv[1] is "1" or "true" or "on" },
                "score" => opts with { ScoreAwareness = kv[1] is "1" or "true" or "on" },
                _ => throw new ArgumentException($"unknown candidate option '{kv[0]}'"),
            };
        }

        if (any)
        {
            EvalOptions chosen = opts;
            Candidate = Shipped with
            {
                Name = "Candidate",
                Turn = input => TurnPolicy.Decide(input with { Options = chosen }),
            };
            Console.WriteLine($"candidate: {chosen}");
        }
    }

    private static PonSuggestion FastCallerPon(
        int[] counts13, IReadOnlyList<Meld> melds, int tile, EvalContext ctx, bool oppRiichi, int[] seen)
    {
        PonSuggestion normal = CallPolicy.EvaluatePon(counts13, melds, tile, ctx, oppRiichi, seen);
        if (normal.Take)
            return normal;
        if (oppRiichi || counts13[tile] < 2 || !ctx.Kuitan || !Tiles.IsNumber(tile) || Tiles.IsTerminal(tile))
            return normal;

        // Aggressive 0-dora kuitan pon at <= 2 shanten.
        foreach (Meld m in melds)
            foreach (int mt in m.Tiles)
                if (Tiles.IsTerminalOrHonor(mt))
                    return normal;

        int current = ShantenCalculator.Calculate(counts13, melds.Count);
        if (current > 2)
            return normal;

        var after = (int[])counts13.Clone();
        after[tile] -= 2;
        var newMelds = new List<Meld>(melds) { new(MeldKind.Pon, [tile, tile, tile]) };
        List<ScoredDiscard> ranked = DiscardEvaluator.Rank(after, newMelds, seen, ctx with { Closed = false });
        foreach (ScoredDiscard sd in ranked)
        {
            if (sd.Option.Shanten >= current || sd.Option.Tile == tile)
                continue;
            if (sd.Option.Shanten == 0 && sd.Value <= 0)
                continue;
            after[sd.Option.Tile]--;
            int offPlan = 0;
            for (int t = 0; t < Tiles.TypeCount; t++)
                if (Tiles.IsTerminalOrHonor(t))
                    offPlan += after[t];
            after[sd.Option.Tile]++;
            if (offPlan <= sd.Option.Shanten)
                return new PonSuggestion(true, sd.Option.Tile, sd.Option.Shanten, "fast kuitan pon", sd.Value);
        }

        return normal;
    }

    private static ChiSuggestion FastCallerChi(
        int[] counts13, IReadOnlyList<Meld> melds, int tile, EvalContext ctx, bool oppRiichi, int[] seen)
    {
        ChiSuggestion normal = CallPolicy.EvaluateChi(counts13, melds, tile, ctx, oppRiichi, seen);
        if (normal.Take)
            return normal;
        if (oppRiichi || !ctx.Kuitan || !Tiles.IsNumber(tile) || Tiles.IsTerminal(tile))
            return normal;

        foreach (Meld m in melds)
            foreach (int mt in m.Tiles)
                if (Tiles.IsTerminalOrHonor(mt))
                    return normal;

        int current = ShantenCalculator.Calculate(counts13, melds.Count);
        if (current > 2)
            return normal;

        int rank = Tiles.Rank(tile);
        var combos = new List<(int A, int B)>(3);
        if (rank >= 4 && counts13[tile - 2] > 0 && counts13[tile - 1] > 0)
            combos.Add((tile - 2, tile - 1));
        if (rank is >= 3 and <= 7 && counts13[tile - 1] > 0 && counts13[tile + 1] > 0)
            combos.Add((tile - 1, tile + 1));
        if (rank <= 6 && counts13[tile + 1] > 0 && counts13[tile + 2] > 0)
            combos.Add((tile + 1, tile + 2));

        foreach ((int a, int b) in combos)
        {
            var after = (int[])counts13.Clone();
            after[a]--;
            after[b]--;
            int[] meldTiles = [tile, a, b];
            Array.Sort(meldTiles);
            var newMelds = new List<Meld>(melds) { new(MeldKind.Chii, meldTiles) };
            List<ScoredDiscard> ranked = DiscardEvaluator.Rank(after, newMelds, seen, ctx with { Closed = false });
            int kuikaeOther = a == tile - 2 ? tile - 3 : a == tile + 1 ? tile + 3 : -1;
            foreach (ScoredDiscard sd in ranked)
            {
                if (sd.Option.Shanten >= current || sd.Option.Tile == tile || sd.Option.Tile == kuikaeOther)
                    continue;
                if (sd.Option.Shanten == 0 && sd.Value <= 0)
                    continue;
                after[sd.Option.Tile]--;
                int offPlan = 0;
                for (int t = 0; t < Tiles.TypeCount; t++)
                    if (Tiles.IsTerminalOrHonor(t))
                        offPlan += after[t];
                after[sd.Option.Tile]++;
                if (offPlan <= sd.Option.Shanten)
                    return new ChiSuggestion(true, a, b, sd.Option.Tile, sd.Option.Shanten, "fast kuitan chi", sd.Value);
            }
        }

        return normal;
    }
}
