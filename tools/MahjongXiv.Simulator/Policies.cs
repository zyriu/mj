using System.Reflection;
using MahjongXiv.Engine;

namespace MahjongXiv.Simulator;

/// <summary>A policy's discard decision for one turn.</summary>
/// <param name="Discard">Tile type to discard.</param>
/// <param name="DeclareRiichi">Whether to declare riichi with this discard.</param>
/// <param name="Fallbacks">Remaining discards in preference order, used when the first choice is illegal.</param>
internal readonly record struct SimTurn(int Discard, bool DeclareRiichi, IReadOnlyList<int> Fallbacks);

/// <summary>A policy's answer to a pon or chi opportunity. For pon, <see cref="ConsumeA"/> and <see cref="ConsumeB"/> are -1.</summary>
internal readonly record struct SimCall(bool Take, int ConsumeA, int ConsumeB, int BestDiscard);

/// <summary>A policy's answer to a self-kan opportunity.</summary>
internal readonly record struct SimKan(bool Take, int Tile, bool IsAnkan);

/// <summary>Everything a policy may use to decide a pon or chi on another player's discard.</summary>
internal sealed record CallQuery
{
    public required int[] Counts13 { get; init; }
    public required IReadOnlyList<Meld> Melds { get; init; }
    public required int Tile { get; init; }

    /// <summary>The discarded tile is a red five.</summary>
    public required bool TileIsAka { get; init; }
    public required EvalContext Context { get; init; }
    public required bool OpponentRiichi { get; init; }
    public required int[] Seen { get; init; }

    /// <summary>The same threat list the turn input would carry for this seat.</summary>
    public required IReadOnlyList<ThreatInfo> Threats { get; init; }
    public required IReadOnlyList<int> OwnRiver { get; init; }
}

/// <summary>Everything a policy may use to decide an ankan or kakan on its own turn.</summary>
internal sealed record KanQuery
{
    public required int[] Counts14 { get; init; }
    public required IReadOnlyList<Meld> Melds { get; init; }
    public required EvalContext Context { get; init; }
    public required bool OpponentRiichi { get; init; }
    public required bool OwnRiichi { get; init; }
    public required int[] Seen { get; init; }
    public required int DrawnTile { get; init; }
    public required bool AnyHardOpenThreat { get; init; }
}

/// <summary>Engine-neutral policy: the simulator only sees simulator-owned result types.</summary>
internal sealed record SimPolicy(
    string Name,
    Func<TurnInput, SimTurn> Turn,
    Func<CallQuery, SimCall> Pon,
    Func<CallQuery, SimCall> Chi,
    Func<KanQuery, SimKan> SelfKan);

/// <summary>The candidate policy and its command-line option parser.</summary>
internal static class Policies
{
    /// <summary>Build the candidate: the live engine with <paramref name="options"/>.</summary>
    /// <param name="options">Engine options.</param>
    /// <param name="calledRedFiveIsDora">False to hide a called red five from the engine (fidelity checks only).</param>
    public static SimPolicy Candidate(EvalOptions options, bool calledRedFiveIsDora = true)
        => LivePolicies.Create("Candidate", options, calledRedFiveIsDora);

    /// <summary>Public settable bool/int properties of <see cref="EvalOptions"/>, keyed case-insensitively.</summary>
    public static IReadOnlyDictionary<string, PropertyInfo> OptionProperties { get; } =
        typeof(EvalOptions)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(static p => p.CanWrite && (p.PropertyType == typeof(bool) || p.PropertyType == typeof(int)))
            .ToDictionary(static p => p.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Apply <c>key=value</c> tokens to <see cref="EvalOptions.Default"/>. Keys match <see cref="EvalOptions"/>
    /// properties case-insensitively; <c>legacy=on</c> switches to <see cref="EvalOptions.Legacy"/>.
    /// Throws <see cref="ArgumentException"/> on an unknown key or a bad value.
    /// </summary>
    public static EvalOptions ParseOptions(IEnumerable<string> pairs)
    {
        EvalOptions opts = EvalOptions.Default;
        foreach (string pair in pairs)
        {
            string[] kv = pair.Split('=', 2);
            if (kv.Length != 2)
                throw new ArgumentException($"option '{pair}' is not key=value");
            string key = kv[0];
            string value = kv[1];

            if (key.Equals("legacy", StringComparison.OrdinalIgnoreCase))
            {
                if (ParseBool(key, value))
                    opts = EvalOptions.Legacy;
                continue;
            }

            if (!OptionProperties.TryGetValue(key, out PropertyInfo? prop))
                throw new ArgumentException(
                    $"unknown candidate option '{key}'. Valid keys: legacy, {string.Join(", ", OptionProperties.Keys.Order())}");

            object parsed = prop.PropertyType == typeof(bool)
                ? ParseBool(key, value)
                : int.TryParse(value, out int n) ? n : throw new ArgumentException($"option '{key}' needs an integer, got '{value}'");

            EvalOptions copy = opts with { };
            prop.SetValue(copy, parsed);
            opts = copy;
        }

        return opts;
    }

    private static bool ParseBool(string key, string value) => value.ToLowerInvariant() switch
    {
        "on" or "true" or "1" => true,
        "off" or "false" or "0" => false,
        _ => throw new ArgumentException($"option '{key}' needs on/off, got '{value}'"),
    };
}
