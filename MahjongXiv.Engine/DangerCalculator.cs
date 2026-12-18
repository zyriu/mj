namespace MahjongXiv.Engine;

/// <summary>Information about one riichi opponent used for defense evaluation.</summary>
public sealed record ThreatInfo
{
    /// <summary>The riichi player's own discard river (genbutsu).</summary>
    public required IReadOnlyList<int> River { get; init; }

    /// <summary>Tiles discarded by other players after this seat declared riichi (also genbutsu via riichi furiten).</summary>
    public IReadOnlyList<int> PassThroughSafe { get; init; } = Array.Empty<int>();

    /// <summary>Whether this riichi opponent is the dealer (East seat), whose wins score 1.5x more.</summary>
    public bool IsDealer { get; init; }

    /// <summary>This opponent's seat wind (0-3), or -1 if unknown — flags their yakuhai wind.</summary>
    public int SeatWind { get; init; } = -1;

    /// <summary>Expected point swing when dealing into this riichi.</summary>
    public int EstimatedLoss => IsDealer ? 8200 : 5500;
}

/// <summary>Combined danger evaluation of discarding a tile against all active riichi threats.</summary>
public readonly record struct DangerAssessment(int Score, double DealInProbability, double ExpectedLoss, string Tag);

/// <summary>
/// Deal-in danger model against one or more riichi opponents. Accounts for:
/// <list type="bullet">
/// <item>Genbutsu (the threat's own river and post-riichi pass-through discards by other seats).</item>
/// <item>Suji and half-suji (including post-riichi pass-through suji).</item>
/// <item>Kabe: no-chance (4 visible copies block sequence waits) and one-chance (3 visible copies).</item>
/// <item>Unseen copy counts (<c>4 - seen[tile]</c>, correctly accounting for held copies in <c>seen</c>).</item>
/// <item>Multi-threat probability combination and dealer threat weighting.</item>
/// </list>
/// </summary>
public static class DangerCalculator
{
    public static DangerAssessment Assess(
        int tile, IReadOnlyList<ThreatInfo> threats, ReadOnlySpan<int> seen, int roundWind = -1)
    {
        if (threats.Count == 0)
            return new DangerAssessment(0, 0.0, 0.0, string.Empty);

        int unseen = Math.Max(0, 4 - seen[tile]);
        double survival = 1.0;
        double scoreSurvival = 1.0;
        double expectedLoss = 0.0;
        int worstScore = 0;
        string worstTag = "Genbutsu";
        int safeCount = 0;

        for (int i = 0; i < threats.Count; i++)
        {
            ThreatInfo threat = threats[i];
            (int score, double prob, string tag) = AssessSingle(tile, threat, seen, unseen, roundWind);
            if (score == 0)
            {
                safeCount++;
                continue;
            }

            survival *= 1.0 - prob;
            scoreSurvival *= 1.0 - score / 100.0;
            expectedLoss += prob * threat.EstimatedLoss;

            if (score > worstScore)
            {
                worstScore = score;
                worstTag = tag;
            }
        }

        if (safeCount == threats.Count)
            return new DangerAssessment(0, 0.0, 0.0, "Genbutsu");

        int combinedScore = threats.Count == 1
            ? worstScore
            : Math.Clamp((int)Math.Round(100.0 * (1.0 - scoreSurvival)), 1, 100);

        double combinedProb = 1.0 - survival;
        string finalTag = threats.Count > 1 && safeCount > 0
            ? $"{worstTag} (safe vs {safeCount}/{threats.Count})"
            : worstTag;

        return new DangerAssessment(combinedScore, combinedProb, expectedLoss, finalTag);
    }

    /// <summary>Convenience overload taking raw threat rivers (without pass-through/dealer metadata).</summary>
    public static int Danger(int tile, IReadOnlyList<IReadOnlyList<int>> threatRivers, ReadOnlySpan<int> seen)
    {
        if (threatRivers.Count == 0)
            return 0;

        var threats = new ThreatInfo[threatRivers.Count];
        for (int i = 0; i < threatRivers.Count; i++)
            threats[i] = new ThreatInfo { River = threatRivers[i] };

        return Assess(tile, threats, seen).Score;
    }

    private static (int Score, double Prob, string Tag) AssessSingle(
        int tile, ThreatInfo threat, ReadOnlySpan<int> seen, int unseen, int roundWind)
    {
        if (IsSafeAgainst(tile, threat))
            return (0, 0.0, "Genbutsu");

        if (Tiles.IsHonor(tile))
            return AssessHonor(tile, threat, unseen, roundWind);

        return AssessNumber(tile, threat, seen, unseen);
    }

    private static (int Score, double Prob, string Tag) AssessHonor(
        int tile, ThreatInfo threat, int unseen, int roundWind)
    {
        bool yakuhaiForThreat = tile >= 31
            || (threat.SeatWind is >= 0 and <= 3 && tile == 27 + threat.SeatWind)
            || (roundWind is >= 0 and <= 3 && tile == 27 + roundWind);

        return unseen switch
        {
            // All 4 copies visible: tanki and shanpon impossible (only 13-wait kokushi could ever win on it).
            0 => (2, 0.002, "Dead honor"),
            // 1 copy unseen: shanpon impossible, tanki only.
            1 => (8, 0.012, "1-live honor"),
            // 2 copies unseen: tanki or shanpon possible.
            2 => yakuhaiForThreat ? (26, 0.045, "2-live yakuhai") : (20, 0.032, "2-live honor"),
            _ => yakuhaiForThreat ? (50, 0.085, "Live yakuhai") : (40, 0.065, "Live honor"),
        };
    }

    private static (int Score, double Prob, string Tag) AssessNumber(
        int tile, ThreatInfo threat, ReadOnlySpan<int> seen, int unseen)
    {
        int rank = Tiles.Rank(tile);

        // Suji (both threat's own river and post-riichi pass-through discards void ryanmen waits).
        bool lowSuji = rank <= 3 || IsSafeAgainst(tile - 3, threat);
        bool highSuji = rank >= 7 || IsSafeAgainst(tile + 3, threat);
        bool fullSuji = lowSuji && highSuji;

        // Kabe (no-chance): 4 visible copies of a barrier tile make sequences through it impossible.
        bool lowSeqBlocked = rank <= 2 || seen[tile - 2] >= 4 || seen[tile - 1] >= 4;
        bool highSeqBlocked = rank >= 8 || seen[tile + 1] >= 4 || seen[tile + 2] >= 4;
        bool kanchanBlocked = rank is 1 or 9 || seen[tile - 1] >= 4 || seen[tile + 1] >= 4;
        bool allSeqBlocked = lowSeqBlocked && highSeqBlocked && kanchanBlocked;

        if (allSeqBlocked)
        {
            if (unseen == 0)
            {
                // Non-terminal with all sequences blocked and 0 unseen copies cannot deal in at all.
                return Tiles.IsTerminal(tile)
                    ? (3, 0.003, "No-chance (dead)")
                    : (1, 0.001, "No-chance (dead)");
            }

            return unseen == 1
                ? (10, 0.015, "No-chance")
                : (16, 0.028, "No-chance");
        }

        // Suji and kabe combine: e.g., 5m with 2m suji on the low side and 6m kabe on the high side.
        bool lowRyanmenDead = rank <= 3 || lowSuji || lowSeqBlocked;
        bool highRyanmenDead = rank >= 7 || highSuji || highSeqBlocked;
        bool bothRyanmenDead = lowRyanmenDead && highRyanmenDead;
        bool oneRyanmenDead = rank is >= 4 and <= 6 && (lowRyanmenDead || highRyanmenDead) && !bothRyanmenDead;

        bool oneChance = rank switch
        {
            1 => seen[tile + 1] == 3 || seen[tile + 2] == 3,
            2 => seen[tile + 1] == 3,
            8 => seen[tile - 1] == 3,
            9 => seen[tile - 1] == 3 || seen[tile - 2] == 3,
            _ => false,
        };

        int score;
        double prob;
        string tag;

        if (bothRyanmenDead)
        {
            (score, prob) = rank switch
            {
                1 or 9 => (20, 0.032),
                2 or 8 => (28, 0.045),
                3 or 7 => (34, 0.055),
                _ => (42, 0.068),
            };
            if (kanchanBlocked && rank is >= 2 and <= 8)
            {
                score -= 6;
                prob *= 0.80;
            }
            tag = fullSuji ? "Suji" : "Kabe/Suji";
        }
        else if (oneRyanmenDead)
        {
            score = 62;
            prob = 0.115;
            tag = "Half-suji";
        }
        else
        {
            (score, prob, tag) = rank switch
            {
                1 or 9 => (45, 0.075, "Live 1/9"),
                2 or 8 => (60, 0.105, "Live 2/8"),
                3 or 7 => (70, 0.130, "Live 3/7"),
                _ => (85, 0.165, "Live mid"),
            };

            if (oneChance)
            {
                score -= 12;
                prob *= 0.72;
                tag = "One-chance";
            }
        }

        // Discount tanki/shanpon risk when few or no copies remain unseen.
        if (unseen == 0)
        {
            score -= 14;
            prob *= 0.82;
        }
        else if (unseen == 1)
        {
            score -= 6;
            prob *= 0.92;
        }

        return (Math.Clamp(score, 1, 100), prob, tag);
    }

    private static bool IsSafeAgainst(int tile, ThreatInfo threat)
        => threat.River.Contains(tile) || threat.PassThroughSafe.Contains(tile);
}
