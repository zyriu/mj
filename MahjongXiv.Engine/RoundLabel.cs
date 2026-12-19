namespace MahjongXiv.Engine;

/// <summary>Parses an on-screen round indicator such as "East 1" or "South Round".</summary>
public static class RoundLabel
{
    private static readonly string[] Words = ["East", "South", "West", "North"];

    /// <summary>
    /// Parses "East 1", "South 3", "East-2", "East: 4", "East Round" (case-insensitive). Returns false for bare
    /// winds ("East") and for words that merely start with a wind ("Eastern"), so seat-wind labels never match.
    /// </summary>
    /// <param name="text">Text node content.</param>
    /// <param name="roundWind">0-3 (East..North) on success, else -1.</param>
    /// <param name="kyoku">1-4 when a single digit 1-4 follows the wind word, else -1.</param>
    public static bool TryParse(string? text, out int roundWind, out int kyoku)
    {
        roundWind = -1;
        kyoku = -1;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        string trimmed = text.Trim();
        for (int i = 0; i < Words.Length; i++)
        {
            string word = Words[i];
            if (!trimmed.StartsWith(word, StringComparison.OrdinalIgnoreCase) || trimmed.Length <= word.Length)
                continue;

            char sep = trimmed[word.Length];
            if (sep is not (' ' or '-' or ':'))
                continue;

            string rest = trimmed[(word.Length + 1)..].TrimStart();
            if (rest.Length == 0)
                continue;

            if (char.IsDigit(rest[0]))
            {
                roundWind = i;
                bool singleDigit = rest.Length == 1 || !char.IsDigit(rest[1]);
                if (singleDigit && rest[0] is >= '1' and <= '4')
                    kyoku = rest[0] - '0';
                return true;
            }

            if (rest.StartsWith("Round", StringComparison.OrdinalIgnoreCase))
            {
                roundWind = i;
                return true;
            }
        }

        return false;
    }
}
