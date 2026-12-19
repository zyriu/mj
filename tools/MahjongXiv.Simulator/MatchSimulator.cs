namespace MahjongXiv.Simulator;

internal sealed class SimStats
{
    public int Hands;
    public int Draws;
    public int Tsumos;
    public int Rons;
    public long WinPointsTotal;
    public long WinHanTotal;
    public readonly int[] Wins = new int[4];
    public readonly int[] DealIns = new int[4];
    public readonly long[] DealInLossTotal = new long[4];
    public readonly int[] Riichis = new int[4];
    public readonly int[] Calls = new int[4];
    public readonly int[] Firsts = new int[4];
    public readonly int[] Fourths = new int[4];
    public readonly int[] PlacementSum = new int[4];
    public readonly long[] ScoreSum = new long[4];
    public readonly long[] RatingSum = new long[4];
    public int Matches;

    // FFXIV Advanced Ranked base placement deltas: 1st +60, 2nd +15, 3rd 0, 4th -30.
    public static int AdvancedRatingDelta(int place) => place switch
    {
        1 => 60,
        2 => 15,
        3 => 0,
        _ => -30,
    };

    public void Add(SimStats other)
    {
        Hands += other.Hands;
        Draws += other.Draws;
        Tsumos += other.Tsumos;
        Rons += other.Rons;
        WinPointsTotal += other.WinPointsTotal;
        WinHanTotal += other.WinHanTotal;
        Matches += other.Matches;
        for (int s = 0; s < 4; s++)
        {
            Wins[s] += other.Wins[s];
            DealIns[s] += other.DealIns[s];
            DealInLossTotal[s] += other.DealInLossTotal[s];
            Riichis[s] += other.Riichis[s];
            Calls[s] += other.Calls[s];
            Firsts[s] += other.Firsts[s];
            Fourths[s] += other.Fourths[s];
            PlacementSum[s] += other.PlacementSum[s];
            ScoreSum[s] += other.ScoreSum[s];
            RatingSum[s] += other.RatingSum[s];
        }
    }
}

/// <summary>Final standing of one match, by seat.</summary>
internal readonly record struct MatchResult(int[] Scores, int[] Places);

/// <summary>
/// Plays an East-only quick match (4 dealerships) or full East+South hanchan (8 dealerships),
/// with honba, dealer repeats, and bust termination.
/// </summary>
internal static class MatchSimulator
{
    public const int StartScore = 25000;

    public static MatchResult Play(SimPolicy[] policies, Random rng, SimStats stats, bool fullHanchan = false)
    {
        var scores = new int[4];
        Array.Fill(scores, StartScore);

        int maxDealerships = fullHanchan ? 8 : 4;
        int maxHands = fullHanchan ? 28 : 16;

        int dealer = 0;
        int dealerships = 1;
        int pot = 0;
        int honba = 0;
        int hands = 0;

        while (dealerships <= maxDealerships && hands < maxHands)
        {
            int roundWind = dealerships <= 4 ? 0 : 1;
            int roundNumber = dealerships - 1;
            HandOutcome outcome = HandSimulator.Play(dealer, roundWind, roundNumber, !fullHanchan, honba, policies, rng, pot, scores);
            hands++;
            stats.Hands++;

            for (int s = 0; s < 4; s++)
            {
                scores[s] += outcome.Deltas[s];
                if (outcome.RiichiDeclared[s])
                    stats.Riichis[s]++;
                if (outcome.OpenedHand[s])
                    stats.Calls[s]++;
            }

            if (outcome.ExhaustiveDraw)
            {
                stats.Draws++;
            }
            else
            {
                stats.Wins[outcome.Winner]++;
                stats.WinPointsTotal += outcome.WinPoints;
                stats.WinHanTotal += outcome.WinHan;
                if (outcome.DealIn >= 0)
                {
                    stats.Rons++;
                    stats.DealIns[outcome.DealIn]++;
                    stats.DealInLossTotal[outcome.DealIn] += outcome.DealInLoss;
                }
                else
                {
                    stats.Tsumos++;
                }
            }

            pot = outcome.SticksLeft;

            if (scores.Any(static s => s < 0))
                break;

            if (outcome.DealerKeeps)
            {
                honba++;
            }
            else
            {
                honba = outcome.ExhaustiveDraw ? honba + 1 : 0;
                dealer = (dealer + 1) % 4;
                dealerships++;
            }
        }

        int[] bySeat = [0, 1, 2, 3];
        Array.Sort(bySeat, (a, b) => scores[b] != scores[a] ? scores[b].CompareTo(scores[a]) : a.CompareTo(b));
        var places = new int[4];
        for (int place = 0; place < 4; place++)
            places[bySeat[place]] = place + 1;
        for (int s = 0; s < 4; s++)
        {
            stats.PlacementSum[s] += places[s];
            stats.ScoreSum[s] += scores[s];
            stats.RatingSum[s] += SimStats.AdvancedRatingDelta(places[s]);
            if (places[s] == 1) stats.Firsts[s]++;
            if (places[s] == 4) stats.Fourths[s]++;
        }

        stats.Matches++;
        return new MatchResult(scores, places);
    }
}
