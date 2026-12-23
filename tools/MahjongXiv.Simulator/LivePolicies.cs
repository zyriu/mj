using MahjongXiv.Engine;

namespace MahjongXiv.Simulator;

/// <summary>Policies backed by the live <c>MahjongXiv.Engine</c>.</summary>
internal static class LivePolicies
{
    /// <summary>Live <see cref="TurnPolicy.Decide"/> with <paramref name="options"/>; live <see cref="CallPolicy"/> for calls and kans.</summary>
    /// <param name="name">Policy name.</param>
    /// <param name="options">Engine options.</param>
    /// <param name="calledRedFiveIsDora">
    /// False to never tell the engine that the offered tile is a red five, as the frozen baseline did (Step 7 Part A has no flag).
    /// </param>
    public static SimPolicy Create(string name, EvalOptions options, bool calledRedFiveIsDora = true) => new(
        name,
        input => ToSimTurn(TurnPolicy.Decide(input with { Options = options })),
        q =>
        {
            PonSuggestion s = CallPolicy.EvaluatePon(q.Counts13, q.Melds, q.Tile, q.Context, q.OpponentRiichi, q.Seen, Extras(q, options, calledRedFiveIsDora));
            return new SimCall(s.Take, -1, -1, s.BestDiscard);
        },
        q =>
        {
            ChiSuggestion s = CallPolicy.EvaluateChi(q.Counts13, q.Melds, q.Tile, q.Context, q.OpponentRiichi, q.Seen, Extras(q, options, calledRedFiveIsDora));
            return new SimCall(s.Take, s.ConsumeA, s.ConsumeB, s.BestDiscard);
        },
        q =>
        {
            KanSuggestion s = CallPolicy.EvaluateSelfKan(
                q.Counts14, q.Melds, q.Context, q.OpponentRiichi, q.OwnRiichi, q.Seen, q.DrawnTile, q.AnyHardOpenThreat);
            return new SimKan(s.Take, s.Tile, s.IsAnkan);
        });

    /// <summary>The current default engine.</summary>
    public static readonly SimPolicy Shipped = Create("Shipped", EvalOptions.Default);

    /// <summary>
    /// The default options with every flag accepted since the frozen baseline turned back off.
    /// Must play identically to <see cref="BaselinePolicies.V4Baseline"/>: when a step turns a flag on by default, add it here.
    /// <see cref="BaselineEquivalent"/> also hides called red fives (Step 7 Part A, which has no flag).
    /// </summary>
    public static readonly EvalOptions BaselineEquivalentOptions = EvalOptions.Default with
    {
        PlacementEv = false,
        OneShantenPushEv = false,
        CallKeiten = false,
        WaitQuality = false,
        DamaAwareness = false,
        ChiitoiRegularTiebreak = false,
    };

    /// <summary>The live engine configured to play exactly like the frozen baseline.</summary>
    public static readonly SimPolicy BaselineEquivalent = Create("BaselineEquivalent", BaselineEquivalentOptions, calledRedFiveIsDora: false);

    private static CallExtras Extras(CallQuery q, EvalOptions options, bool calledRedFiveIsDora)
        => new() { OfferedIsAka = calledRedFiveIsDora && q.TileIsAka, Threats = q.Threats, Options = options };

    private static SimTurn ToSimTurn(TurnDecision d)
    {
        int[] fallbacks = d.Alternatives is { } alts ? alts.Select(static o => o.Scored.Option.Tile).ToArray() : [];
        return new SimTurn(d.Discard, d.DeclareRiichi, fallbacks);
    }
}
