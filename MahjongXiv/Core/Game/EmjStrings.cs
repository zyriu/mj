namespace MahjongXiv.Core.Game;

/// <summary>
/// Localized Emj panel-string matching. Only strings confirmed on a live client are listed here;
/// other client languages are deliberately absent rather than guessed — run <c>/mj state</c> on
/// the target client to capture the real seat-wind / riichi strings, then add them as verified
/// entries. Matched winds normalize to the canonical English word the rest of the code expects.
/// </summary>
internal static class EmjStrings
{
    private static readonly string[] Canonical = ["East", "South", "West", "North"];

    // Verified on an English client (self panel read "South"; riichi badge confirmed). Add other
    // languages only from captured panel text, one localized word -> wind index 0..3 (E/S/W/N).
    private static readonly Dictionary<string, int> WindIndex = new(StringComparer.Ordinal)
    {
        ["East"] = 0,
        ["South"] = 1,
        ["West"] = 2,
        ["North"] = 3,
    };

    // Riichi badge substrings, verified on an English client.
    private static readonly string[] RiichiTerms = ["Riichi"];

    /// <summary>The canonical English seat wind for a localized panel word, or null if unrecognized.</summary>
    public static string? CanonicalWind(string? text)
        => text is not null && WindIndex.TryGetValue(text.Trim(), out int i) ? Canonical[i] : null;

    /// <summary>0-3 (East..North) for a canonical wind string, or -1 if unknown.</summary>
    public static int WindToIndex(string? canonicalWind)
        => canonicalWind is not null && WindIndex.TryGetValue(canonicalWind.Trim(), out int i) ? i : -1;

    /// <summary>Display name for a 0-3 wind index, or "?" when unknown.</summary>
    public static string WindName(int wind)
        => wind is >= 0 and < 4 ? Canonical[wind] : "?";

    /// <summary>
    /// Parse a round-indicator label such as "East 1", "South 2", "East Round", or "South Round".
    /// Requires a round suffix/number so bare seat-wind labels ("East", "South") never false-match.
    /// </summary>
    public static bool TryParseRoundWind(string? text, out int roundWind)
    {
        roundWind = -1;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        string trimmed = text.Trim();
        for (int i = 0; i < Canonical.Length; i++)
        {
            string word = Canonical[i];
            if (!trimmed.StartsWith(word, StringComparison.OrdinalIgnoreCase) || trimmed.Length <= word.Length)
                continue;

            char sep = trimmed[word.Length];
            if (sep is not (' ' or '-' or ':'))
                continue;

            string rest = trimmed[(word.Length + 1)..].TrimStart();
            if (rest.Length > 0 && (char.IsDigit(rest[0]) || rest.StartsWith("Round", StringComparison.OrdinalIgnoreCase)))
            {
                roundWind = i;
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a panel text is a riichi badge in a recognized client language.</summary>
    public static bool IsRiichi(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        foreach (string term in RiichiTerms)
            if (text.Contains(term, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }
}
