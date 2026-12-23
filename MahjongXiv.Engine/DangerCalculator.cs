namespace MahjongXiv.Engine;

/// <summary>Information about one active opponent threat (declared riichi or open-meld furo threat).</summary>
public sealed record ThreatInfo
{
    /// <summary>The threat's own discard river (genbutsu).</summary>
    public required IReadOnlyList<int> River { get; init; }

    /// <summary>Tiles discarded by other players after this seat declared riichi (genbutsu via riichi furiten only).</summary>
    public IReadOnlyList<int> PassThroughSafe { get; init; } = Array.Empty<int>();

    /// <summary>True for a declared riichi; false for a non-riichi open-hand (furo) threat.</summary>
    public bool IsRiichi { get; init; } = true;

    /// <summary>Whether this opponent is the dealer (East seat), whose wins score 1.5x more.</summary>
    public bool IsDealer { get; init; }

    /// <summary>This opponent's seat wind (0-3), or -1 if unknown — flags their yakuhai wind.</summary>
    public int SeatWind { get; init; } = -1;

    /// <summary>Number of open melds called by this opponent (used for furo threat modeling).</summary>
    public int OpenMeldCount { get; init; }

    /// <summary>Visible tiles inside this opponent's open melds (for flush, toitoi, tanyao, and dora estimation).</summary>
    public IReadOnlyList<int> MeldTiles { get; init; } = Array.Empty<int>();

    /// <summary>Tile discarded to declare riichi (for sengenhai / matagi-suji), or -1 if unknown.</summary>
    public int RiichiDeclareTile { get; init; } = -1;

    /// <summary>Index into <see cref="River"/> of the riichi declaration discard (earlier tiles inform sotogawa), or -1.</summary>
    public int RiichiTurn { get; init; } = -1;

    /// <summary>True on the turn immediately following this opponent's riichi declaration (+1 guaranteed han).</summary>
    public bool IsIppatsuTurn { get; init; }

    /// <summary>Visible dora + red-five count inside this opponent's open melds.</summary>
    public int VisibleDoraInMelds { get; init; }

    /// <summary>True when all of this opponent's open melds are triplets/quads (pon/kan), signaling toitoi risk.</summary>
    public bool AllMeldsTriplets { get; init; }

    /// <summary>
    /// True for threats that warrant full push/fold defense: declared riichi, obvious flush (honitsu/chinitsu),
    /// 3+ open melds (dealer, visible dora, or late), or 2 open melds with visible dora / dealer + late.
    /// Cheap 0-dora 1-2 meld open hands stay soft threats (weave around danger instead of auto-folding 1-2 shanten).
    /// </summary>
    public bool IsHardThreat => IsRiichi
        || DetectFlushSuit() >= 0
        || (OpenMeldCount >= 3 && (IsDealer || VisibleDoraInMelds >= 1 || River.Count >= 8))
        || (OpenMeldCount >= 2 && (VisibleDoraInMelds >= 2 || (IsDealer && (VisibleDoraInMelds >= 1 || River.Count >= 10))));

    /// <summary>Expected point swing when dealing into this threat (before tile-specific dora/ippatsu scaling).</summary>
    public int EstimatedLoss => IsRiichi
        ? (IsDealer ? 8400 : 5600)
        : EstimateOpenLoss();

    /// <summary>
    /// Returns the single number suit (0=m, 1=p, 2=s) if this open hand's melds and river strongly
    /// indicate a honitsu/chinitsu flush, or -1 otherwise.
    /// </summary>
    public int DetectFlushSuit()
    {
        if (OpenMeldCount == 0 || MeldTiles.Count < 3)
            return -1;

        int suit = -1;
        foreach (int t in MeldTiles)
        {
            if (Tiles.IsHonor(t))
                continue;
            int s = (int)Tiles.SuitOf(t);
            if (suit >= 0 && suit != s)
                return -1;
            suit = s;
        }

        if (suit < 0)
            return -1;

        int inSuitRiver = 0;
        int offSuitRiver = 0;
        foreach (int t in River)
        {
            if (Tiles.IsHonor(t))
                continue;
            if ((int)Tiles.SuitOf(t) == suit)
                inSuitRiver++;
            else
                offSuitRiver++;
        }

        // 2+ melds in one suit with almost no discards of that suit, OR 1 meld with heavy off-suit river dumping.
        if (OpenMeldCount >= 2 && inSuitRiver <= 1 && offSuitRiver >= 3)
            return suit;
        if (OpenMeldCount == 1 && inSuitRiver == 0 && offSuitRiver >= 5)
            return suit;

        return -1;
    }

    /// <summary>
    /// Han already shown in this open hand's melds: one per triplet of dragons, of its seat wind and of the
    /// round wind (a double wind counts twice).
    /// </summary>
    public int SecuredYakuHan(int roundWind)
    {
        Span<int> counts = stackalloc int[7];
        foreach (int t in MeldTiles)
            if (t >= 27 && t < 34)
                counts[t - 27]++;

        int han = 0;
        for (int z = 0; z < 7; z++)
        {
            if (counts[z] < 3)
                continue;
            if (z >= 4)
                han++;
            if (SeatWind is >= 0 and <= 3 && z == SeatWind)
                han++;
            if (roundWind is >= 0 and <= 3 && z == roundWind)
                han++;
        }

        return han;
    }

    /// <summary>
    /// <see cref="EstimatedLoss"/> for an open hand, raised when its melds already show two or more han
    /// (seen live: a dealer's double-East pon paid 12,000 while the estimate was 3,900). The base estimate
    /// already assumes one yaku; each further secured han is worth what a visible dora is.
    /// </summary>
    public int OpenLossWithSecuredYaku(int roundWind)
    {
        int loss = EstimatedLoss;
        if (IsRiichi || DetectFlushSuit() >= 0)
            return loss;

        int extraHan = SecuredYakuHan(roundWind) - 1;
        if (extraHan <= 0)
            return loss;

        return Math.Min(IsDealer ? 12000 : 8000, loss + extraHan * (IsDealer ? 2600 : 1800));
    }

    private int EstimateOpenLoss()
    {
        int flushSuit = DetectFlushSuit();
        if (flushSuit >= 0)
        {
            int baseFlush = IsDealer ? 10500 : 7200;
            return Math.Min(IsDealer ? 18000 : 12000, baseFlush + VisibleDoraInMelds * (IsDealer ? 2500 : 1800));
        }

        int basePts = IsDealer ? 3900 : 2600;
        int doraBonus = VisibleDoraInMelds * (IsDealer ? 2600 : 1800);
        int meldBonus = OpenMeldCount >= 3 ? (IsDealer ? 1800 : 1200) : 0;
        int toitoiBonus = AllMeldsTriplets && OpenMeldCount >= 2 ? (IsDealer ? 1800 : 1200) : 0;
        return Math.Min(IsDealer ? 12000 : 8000, basePts + doraBonus + meldBonus + toitoiBonus);
    }
}

/// <summary>Combined danger evaluation of discarding a tile against all active riichi and open-hand threats.</summary>
public readonly record struct DangerAssessment(int Score, double DealInProbability, double ExpectedLoss, string Tag);

/// <summary>
/// Statistical deal-in danger model against riichi and open-hand (furo) threats. Accounts for:
/// <list type="bullet">
/// <item>Genbutsu (own river) and post-riichi pass-through genbutsu (tagged separately).</item>
/// <item>Remaining-suji (nokori suji) scaling across the 18 standard ryanmen suji.</item>
/// <item>Empirically calibrated suji / half-suji / honor hierarchy (Full Suji 4/5/6 safer than Suji 3/7 and 2-live yakuhai).</item>
/// <item>Kabe: no-chance (4 visible) and one-chance (3 visible).</item>
/// <item>Riichi declaration tile (sengenhai / matagi-suji) and early outer discards (sotogawa).</item>
/// <item>Dora proximity, Ippatsu turn penalty, and open-hand (furo) tenpai / flush / toitoi / tanyao modeling.</item>
/// </list>
/// </summary>
public static class DangerCalculator
{
    public static DangerAssessment Assess(
        int tile,
        IReadOnlyList<ThreatInfo> threats,
        ReadOnlySpan<int> seen,
        int roundWind = -1,
        IReadOnlyList<int>? doraIndicators = null,
        int remainingDraws = 35,
        bool refine = false,
        bool openYaku = false)
    {
        if (threats.Count == 0)
            return new DangerAssessment(0, 0.0, 0.0, string.Empty);

        int unseen = Math.Max(0, 4 - seen[tile]);
        (bool isDora, bool nearDora) = CheckDoraProximity(tile, doraIndicators);

        double survival = 1.0;
        double scoreSurvival = 1.0;
        double expectedLoss = 0.0;
        int worstScore = 0;
        string worstTag = "Genbutsu";
        int safeCount = 0;
        bool anyPassThroughOnly = false;

        for (int i = 0; i < threats.Count; i++)
        {
            ThreatInfo threat = threats[i];
            (int score, double prob, double lossMult, string tag) = threat.IsRiichi
                ? AssessRiichi(tile, threat, seen, unseen, roundWind, isDora, nearDora, refine)
                : AssessOpenHand(tile, threat, seen, unseen, roundWind, isDora, nearDora, remainingDraws);

            if (score == 0)
            {
                safeCount++;
                if (tag == "Pass-through")
                    anyPassThroughOnly = true;
                continue;
            }

            survival *= 1.0 - prob;
            scoreSurvival *= 1.0 - score / 100.0;
            int loss = openYaku && !threat.IsRiichi
                ? threat.OpenLossWithSecuredYaku(roundWind)
                : threat.EstimatedLoss;
            expectedLoss += prob * loss * lossMult;

            if (score > worstScore)
            {
                worstScore = score;
                worstTag = tag;
            }
        }

        if (safeCount == threats.Count)
            return new DangerAssessment(0, 0.0, 0.0, anyPassThroughOnly ? "Pass-through" : "Genbutsu");

        int combinedScore = threats.Count == 1
            ? worstScore
            : Math.Clamp((int)Math.Round(100.0 * (1.0 - scoreSurvival)), 1, 100);

        double combinedProb = 1.0 - survival;
        string finalTag = threats.Count > 1 && safeCount > 0
            ? $"{worstTag} (safe vs {safeCount}/{threats.Count})"
            : worstTag;

        return new DangerAssessment(combinedScore, combinedProb, expectedLoss, finalTag);
    }

    /// <summary>Convenience overload taking raw riichi threat rivers (without metadata).</summary>
    public static int Danger(int tile, IReadOnlyList<IReadOnlyList<int>> threatRivers, ReadOnlySpan<int> seen)
    {
        if (threatRivers.Count == 0)
            return 0;

        var threats = new ThreatInfo[threatRivers.Count];
        for (int i = 0; i < threatRivers.Count; i++)
            threats[i] = new ThreatInfo { River = threatRivers[i] };

        return Assess(tile, threats, seen).Score;
    }

    private static (int Score, double Prob, double LossMult, string Tag) AssessRiichi(
        int tile, ThreatInfo threat, ReadOnlySpan<int> seen, int unseen, int roundWind, bool isDora, bool nearDora, bool refine)
    {
        if (threat.River.Contains(tile))
            return (0, 0.0, 1.0, "Genbutsu");
        if (threat.PassThroughSafe.Contains(tile))
            return (0, 0.0, 1.0, "Pass-through");

        double lossMult = threat.IsIppatsuTurn ? 1.32 : 1.0;

        if (Tiles.IsHonor(tile))
            return AssessRiichiHonor(tile, threat, unseen, roundWind, isDora, lossMult, refine);

        return AssessRiichiNumber(tile, threat, seen, unseen, isDora, nearDora, lossMult, refine);
    }

    private static (int Score, double Prob, double LossMult, string Tag) AssessRiichiHonor(
        int tile, ThreatInfo threat, int unseen, int roundWind, bool isDora, double lossMult, bool refine)
    {
        bool yakuhaiForThreat = tile >= 31
            || (threat.SeatWind is >= 0 and <= 3 && tile == 27 + threat.SeatWind)
            || (roundWind is >= 0 and <= 3 && tile == 27 + roundWind);

        (int score, double prob, string tag) = unseen switch
        {
            // All 4 copies visible: tanki and shanpon impossible (only 13-wait kokushi).
            0 => (2, 0.002, "Dead honor"),
            // 1 copy unseen: shanpon impossible, tanki only.
            1 => (10, 0.012, "1-live honor"),
            // 2 copies unseen: tanki or shanpon possible — yakuhai pair carries extra han + fu.
            2 => yakuhaiForThreat ? (38, 0.052, "2-live yakuhai") : (25, 0.034, "2-live honor"),
            _ => yakuhaiForThreat ? (60, 0.095, "Live yakuhai") : (46, 0.068, "Live honor"),
        };

        if (yakuhaiForThreat && unseen >= 2)
            lossMult *= 1.15;

        // DangerRefine: the round wind is a double wind (two han) for the riichi player whose seat wind matches it.
        if (refine && roundWind is >= 0 and <= 3 && tile == 27 + roundWind && threat.SeatWind == roundWind && unseen >= 2)
        {
            lossMult *= 1.25;
            tag += " (double wind)";
        }

        if (isDora && unseen >= 1)
        {
            prob = Math.Min(0.45, prob * 1.30);
            score = Math.Clamp(score + 12, 1, 100);
            lossMult *= 1.35;
            tag += " (dora)";
        }

        return (score, prob, lossMult, tag);
    }

    private static (int Score, double Prob, double LossMult, string Tag) AssessRiichiNumber(
        int tile, ThreatInfo threat, ReadOnlySpan<int> seen, int unseen, bool isDora, bool nearDora, double lossMult, bool refine)
    {
        int rank = Tiles.Rank(tile);

        bool lowSuji = rank <= 3 || IsSafeAgainstRiichi(tile - 3, threat);
        bool highSuji = rank >= 7 || IsSafeAgainstRiichi(tile + 3, threat);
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
                return Tiles.IsTerminal(tile)
                    ? (3, 0.003, lossMult, "No-chance (dead)")
                    : (1, 0.001, lossMult, "No-chance (dead)");
            }

            (int ncScore, double ncProb) = unseen == 1 ? (12, 0.015) : (18, 0.025);
            if (isDora)
            {
                ncProb *= 1.25;
                ncScore = Math.Min(100, ncScore + 6);
                lossMult *= 1.35;
            }
            return (ncScore, ncProb, lossMult, "No-chance");
        }

        // Remaining unpassed suji (Nokori Suji): fewer unpassed suji concentrate ryanmen risk dramatically.
        int unpassedSuji = CountUnpassedSuji(threat, seen);
        double sujiScale = Math.Clamp(12.0 / Math.Max(3, unpassedSuji), 0.72, 2.25);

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

        // DangerRefine: one-chance for inner ranks, where a two-sided wait needs tiles on one (3, 7) or both (4-6) sides.
        bool innerOneChance = refine && rank switch
        {
            3 => seen[tile + 1] == 3 || seen[tile + 2] == 3,
            7 => seen[tile - 1] == 3 || seen[tile - 2] == 3,
            4 or 5 or 6 => (seen[tile - 2] == 3 || seen[tile - 1] == 3) && (seen[tile + 1] == 3 || seen[tile + 2] == 3),
            _ => false,
        };

        double prob;
        string tag;

        if (bothRyanmenDead)
        {
            // Calibrated to Tenhou Houou stats: Full Suji 4/5/6 (~2.8%) is safer than Suji 2/8 (~3.8%) and Suji 3/7 (~5.5%).
            prob = rank switch
            {
                1 or 9 => 0.025,
                4 or 5 or 6 => 0.028,
                2 or 8 => 0.038,
                _ => 0.055, // 3/7 can still lose to both penchan and kanchan
            };

            if (kanchanBlocked && rank is >= 2 and <= 8)
                prob *= 0.78;

            // Suji created ONLY by the riichi declaration tile itself is slightly trap-prone (e.g., 2344 -> cut 4).
            if (IsSengenhaiOnlySuji(tile, rank, threat))
                prob *= 1.22;

            tag = fullSuji ? "Suji" : "Kabe/Suji";
        }
        else if (oneRyanmenDead)
        {
            prob = 0.095 * sujiScale;
            tag = "Half-suji";
        }
        else
        {
            (prob, tag) = rank switch
            {
                1 or 9 => (0.062 * sujiScale, "Live 1/9"),
                2 or 8 => (0.088 * sujiScale, "Live 2/8"),
                3 or 7 => (0.105 * sujiScale, "Live 3/7"),
                _ => (0.145 * sujiScale, "Live mid"),
            };

            if (oneChance)
            {
                prob *= 0.72;
                tag = "One-chance";
            }
            else if (innerOneChance)
            {
                prob *= 0.80;
                tag = "One-chance";
            }

            // Early outer discard (sotogawa): an early 3/4 (or 6/7) before riichi makes outer 1/2 (or 8/9) much safer.
            double sotoMult = SotogawaMultiplier(tile, rank, threat);
            if (sotoMult < 0.99)
            {
                prob *= sotoMult;
                if (tag.StartsWith("Live", StringComparison.Ordinal))
                    tag = "Outer (early)";
            }
        }

        // Matagi-suji around the riichi declaration tile (e.g., cutting 5m from 455m/556m).
        if (!bothRyanmenDead && IsMatagiOfDeclareTile(tile, rank, threat, lowRyanmenDead, highRyanmenDead))
        {
            prob *= 1.25;
            if (!tag.Contains("matagi", StringComparison.OrdinalIgnoreCase))
                tag += " (matagi)";
        }

        // Discount tanki/shanpon risk when few or no copies remain unseen.
        if (unseen == 0)
            prob *= 0.80;
        else if (unseen == 1)
            prob *= 0.91;

        // Dora proximity increases both wait frequency and deal-in cost.
        if (isDora)
        {
            prob *= 1.30;
            lossMult *= 1.35;
            tag += " (dora)";
        }
        else if (nearDora)
        {
            prob *= 1.15;
            lossMult *= 1.12;
        }

        prob = Math.Clamp(prob, 0.001, 0.55);
        int score = ProbToScore(prob, bothRyanmenDead);
        return (score, prob, lossMult, tag);
    }

    /// <summary>
    /// Non-riichi open-hand (furo) threat model: estimates tenpai probability from meld count and turn,
    /// detects flush (honitsu/chinitsu), toitoi, and open-tanyao shapes, and weights tile danger accordingly.
    /// </summary>
    private static (int Score, double Prob, double LossMult, string Tag) AssessOpenHand(
        int tile,
        ThreatInfo threat,
        ReadOnlySpan<int> seen,
        int unseen,
        int roundWind,
        bool isDora,
        bool nearDora,
        int remainingDraws)
    {
        if (threat.OpenMeldCount <= 0)
            return (0, 0.0, 1.0, string.Empty);

        // Only the open player's own river is genbutsu (no riichi furiten on pass-through discards).
        if (threat.River.Contains(tile))
            return (0, 0.0, 1.0, "Genbutsu");

        int turn = Math.Clamp((70 - remainingDraws) / 4, 1, 18);
        int flushSuit = threat.DetectFlushSuit();

        double pTenpai = threat.OpenMeldCount switch
        {
            1 => Math.Clamp(0.05 + Math.Max(0, turn - 4) * 0.032, 0.05, 0.45),
            2 => Math.Clamp(0.25 + Math.Max(0, turn - 3) * 0.048, 0.25, 0.85),
            _ => Math.Clamp(0.72 + Math.Max(0, turn - 4) * 0.020, 0.72, 0.94),
        };
        if (flushSuit >= 0)
            pTenpai = Math.Min(0.95, pTenpai * 1.15);
        if (threat.IsDealer && threat.OpenMeldCount >= 2)
            pTenpai = Math.Min(0.95, pTenpai * 1.08);

        double lossMult = 1.0;
        double condProb;
        string tag;

        if (Tiles.IsHonor(tile))
        {
            bool yakuhai = tile >= 31
                || (threat.SeatWind is >= 0 and <= 3 && tile == 27 + threat.SeatWind)
                || (roundWind is >= 0 and <= 3 && tile == 27 + roundWind);

            condProb = unseen switch
            {
                0 => 0.002,
                1 => 0.015,
                2 => yakuhai ? 0.065 : 0.040,
                _ => yakuhai ? 0.115 : 0.075,
            };

            if (flushSuit >= 0)
            {
                condProb *= 1.55;
                tag = unseen <= 1 ? "Flush honor (safe)" : "Flush honor";
            }
            else if (threat.AllMeldsTriplets && threat.OpenMeldCount >= 2)
            {
                condProb *= 1.45;
                tag = "Toitoi honor";
            }
            else if (LooksLikeOpenTanyao(threat))
            {
                condProb *= 0.25;
                tag = "Open safe honor";
            }
            else
            {
                tag = unseen <= 1 ? "Open 1-live honor" : "Open honor";
            }
        }
        else
        {
            int rank = Tiles.Rank(tile);
            int suit = (int)Tiles.SuitOf(tile);

            bool lowSeqBlocked = rank <= 2 || seen[tile - 2] >= 4 || seen[tile - 1] >= 4;
            bool highSeqBlocked = rank >= 8 || seen[tile + 1] >= 4 || seen[tile + 2] >= 4;
            bool kanchanBlocked = rank is 1 or 9 || seen[tile - 1] >= 4 || seen[tile + 1] >= 4;
            bool allSeqBlocked = lowSeqBlocked && highSeqBlocked && kanchanBlocked;

            // Against open hands, suji is less reliable (more non-ryanmen waits & no pass-through furiten),
            // so only the threat's own river creates partial suji.
            bool lowSuji = rank <= 3 || threat.River.Contains(tile - 3);
            bool highSuji = rank >= 7 || threat.River.Contains(tile + 3);
            bool bothSuji = (lowSuji || lowSeqBlocked) && (highSuji || highSeqBlocked);

            if (allSeqBlocked)
            {
                condProb = unseen == 0 ? 0.002 : unseen == 1 ? 0.016 : 0.032;
                tag = "Open no-chance";
            }
            else if (threat.AllMeldsTriplets && threat.OpenMeldCount >= 2)
            {
                condProb = unseen switch { 0 => 0.004, 1 => 0.025, 2 => 0.095, _ => 0.130 };
                tag = "Toitoi threat";
            }
            else if (bothSuji)
            {
                condProb = rank is 1 or 9 ? 0.035 : 0.048;
                tag = "Open suji";
            }
            else
            {
                condProb = rank switch
                {
                    1 or 9 => 0.068,
                    2 or 8 => 0.095,
                    3 or 7 => 0.115,
                    _ => 0.145,
                };
                tag = threat.OpenMeldCount >= 2 ? "Open threat" : "1-meld live";
            }

            if (flushSuit >= 0)
            {
                if (suit == flushSuit)
                {
                    condProb = Math.Min(0.42, condProb * 2.15);
                    tag = "Flush risk";
                }
                else
                {
                    condProb *= 0.12;
                    tag = "Off-flush";
                }
            }
            else if (LooksLikeOpenTanyao(threat))
            {
                if (Tiles.IsTerminal(tile))
                {
                    condProb *= 0.30;
                    tag = "Open safe 1/9";
                }
                else
                {
                    condProb *= 1.12;
                }
            }

            if (unseen == 0)
                condProb *= 0.78;
            else if (unseen == 1)
                condProb *= 0.90;
        }

        if (isDora && unseen >= 1)
        {
            condProb *= 1.30;
            lossMult *= 1.35;
            if (!tag.Contains("dora", StringComparison.OrdinalIgnoreCase))
                tag += " (dora)";
        }
        else if (nearDora)
        {
            condProb *= 1.12;
            lossMult *= 1.10;
        }

        double prob = Math.Clamp(condProb * pTenpai, 0.001, 0.50);
        int score = ProbToScore(prob, isSuji: false);
        return (score, prob, lossMult, tag);
    }

    private static int ProbToScore(double prob, bool isSuji)
    {
        // Smooth mapping from deal-in probability to 1..100 score preserving clear ordering across risk bands.
        double scaled = isSuji
            ? prob * 680.0
            : prob * 560.0;
        return Math.Clamp((int)Math.Round(scaled), 1, 100);
    }

    private static int CountUnpassedSuji(ThreatInfo threat, ReadOnlySpan<int> seen)
    {
        int count = 0;
        for (int suit = 0; suit < 3; suit++)
        {
            int b = suit * 9;
            for (int lo = 0; lo < 6; lo++)
            {
                int a = b + lo;
                int c = a + 3;
                if (IsSafeAgainstRiichi(a, threat) || IsSafeAgainstRiichi(c, threat))
                    continue;
                if (seen[a + 1] >= 4 || seen[a + 2] >= 4)
                    continue;
                count++;
            }
        }
        return count;
    }

    private static bool IsSengenhaiOnlySuji(int tile, int rank, ThreatInfo threat)
    {
        int decl = threat.RiichiDeclareTile;
        if (decl < 0 || !Tiles.IsNumber(decl) || Tiles.SuitOf(decl) != Tiles.SuitOf(tile))
            return false;

        int diff = tile - decl;
        if (diff != 3 && diff != -3)
            return false;

        // Only penalize if the suji partner is NOT also present earlier in the river or pass-through.
        if (threat.PassThroughSafe.Contains(decl))
            return false;

        int occurrences = 0;
        for (int i = 0; i < threat.River.Count; i++)
            if (threat.River[i] == decl)
                occurrences++;
        return occurrences <= 1;
    }

    private static bool IsMatagiOfDeclareTile(
        int tile, int rank, ThreatInfo threat, bool lowRyanmenDead, bool highRyanmenDead)
    {
        int decl = threat.RiichiDeclareTile;
        if (decl < 0 || !Tiles.IsNumber(decl) || Tiles.SuitOf(decl) != Tiles.SuitOf(tile))
            return false;

        int dRank = Tiles.Rank(decl);
        if (dRank is < 2 or > 8)
            return false;

        // Cutting d from (d-1, d, d) or (d, d, d+1) leaves ryanmen waits (d-2)-(d+1) or (d-1)-(d+2).
        bool lowMatagi = !lowRyanmenDead && (rank == dRank - 2 || rank == dRank + 1);
        bool highMatagi = !highRyanmenDead && (rank == dRank - 1 || rank == dRank + 2);
        return lowMatagi || highMatagi;
    }

    private static double SotogawaMultiplier(int tile, int rank, ThreatInfo threat)
    {
        int earlyLimit = threat.RiichiTurn >= 0
            ? Math.Min(threat.River.Count, Math.Min(threat.RiichiTurn, 5))
            : Math.Min(threat.River.Count, 4);

        if (earlyLimit <= 0)
            return 1.0;

        int suitBase = (int)Tiles.SuitOf(tile) * 9;
        for (int i = 0; i < earlyLimit; i++)
        {
            int r = threat.River[i];
            if (!Tiles.IsNumber(r) || (int)Tiles.SuitOf(r) * 9 != suitBase)
                continue;
            int rr = Tiles.Rank(r);
            if (rank == 1 && rr is 3 or 4)
                return 0.72;
            if (rank == 2 && rr == 4)
                return 0.78;
            if (rank == 9 && rr is 6 or 7)
                return 0.72;
            if (rank == 8 && rr == 6)
                return 0.78;
        }

        return 1.0;
    }

    private static bool LooksLikeOpenTanyao(ThreatInfo threat)
    {
        if (threat.MeldTiles.Count < 3)
            return false;
        foreach (int t in threat.MeldTiles)
            if (Tiles.IsTerminalOrHonor(t))
                return false;

        int termHonorDiscards = 0;
        foreach (int t in threat.River)
            if (Tiles.IsTerminalOrHonor(t))
                termHonorDiscards++;
        return termHonorDiscards >= 4;
    }

    private static (bool IsDora, bool NearDora) CheckDoraProximity(int tile, IReadOnlyList<int>? doraIndicators)
    {
        if (doraIndicators is null || doraIndicators.Count == 0)
            return (false, false);

        bool isDora = false;
        bool nearDora = false;
        for (int i = 0; i < doraIndicators.Count; i++)
        {
            int dora = YakuCalculator.DoraFromIndicator(doraIndicators[i]);
            if (tile == dora)
            {
                isDora = true;
            }
            else if (Tiles.IsNumber(tile) && Tiles.IsNumber(dora)
                     && Tiles.SuitOf(tile) == Tiles.SuitOf(dora)
                     && Math.Abs(tile - dora) == 1)
            {
                nearDora = true;
            }
        }

        return (isDora, nearDora);
    }

    private static bool IsSafeAgainstRiichi(int tile, ThreatInfo threat)
        => threat.River.Contains(tile) || threat.PassThroughSafe.Contains(tile);
}
