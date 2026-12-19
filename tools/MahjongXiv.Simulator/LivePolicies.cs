using MahjongXiv.Engine;

namespace MahjongXiv.Simulator;

/// <summary>Policies backed by the live <c>MahjongXiv.Engine</c>.</summary>
internal static class LivePolicies
{
    /// <summary>Live <see cref="TurnPolicy.Decide"/> with <paramref name="options"/>; live <see cref="CallPolicy"/> for calls and kans.</summary>
    public static SimPolicy Create(string name, EvalOptions options) => new(
        name,
        input => ToSimTurn(TurnPolicy.Decide(input with { Options = options })),
        q =>
        {
            PonSuggestion s = CallPolicy.EvaluatePon(q.Counts13, q.Melds, q.Tile, q.Context, q.OpponentRiichi, q.Seen);
            return new SimCall(s.Take, -1, -1, s.BestDiscard);
        },
        q =>
        {
            ChiSuggestion s = CallPolicy.EvaluateChi(q.Counts13, q.Melds, q.Tile, q.Context, q.OpponentRiichi, q.Seen);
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

    private static SimTurn ToSimTurn(TurnDecision d)
    {
        int[] fallbacks = d.Alternatives is { } alts ? alts.Select(static o => o.Scored.Option.Tile).ToArray() : [];
        return new SimTurn(d.Discard, d.DeclareRiichi, fallbacks);
    }
}
