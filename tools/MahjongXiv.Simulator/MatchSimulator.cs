namespace MahjongXiv.Simulator;

internal sealed class SimStats
{
    public int Hands;
    public int Draws;

    /// <summary>Hands ended by an abortive draw (triple ron, four kans, nine terminals).</summary>
    public int Abortive;
    public int Tsumos;
    public int Rons;

    /// <summary>Number of winning hands (a double ron adds 2).</summary>
    public int WinCount;
    public long WinPointsTotal;
    public long WinHanTotal;
    public readonly int[] Wins = new int[4];
    public readonly int[] DealIns = new int[4];
    public readonly long[] DealInLossTotal = new long[4];
    public readonly int[] Riichis = new int[4];
    public readonly int[] Calls = new int[4];
    public readonly int[] Firsts = new int[4];
    public readonly int[] Seconds = new int[4];
    public readonly int[] Thirds = new int[4];
    public readonly int[] Fourths = new int[4];
    public readonly int[] PlacementSum = new int[4];
    public readonly long[] ScoreSum = new long[4];
    public int Matches;

    public void Add(SimStats other)
    {
        Hands += other.Hands;
        Draws += other.Draws;
        Abortive += other.Abortive;
        WinCount += other.WinCount;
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
            Seconds[s] += other.Seconds[s];
            Thirds[s] += other.Thirds[s];
            Fourths[s] += other.Fourths[s];
            PlacementSum[s] += other.PlacementSum[s];
            ScoreSum[s] += other.ScoreSum[s];
        }
    }
}

/// <summary>Receives a callback at the start and end of every hand of a match (measurement modes only).</summary>
internal interface IHandObserver
{
    /// <summary>A hand is about to start. <paramref name="dealershipsLeft"/> counts the current one.</summary>
    void OnHandStart(int[] scores, int dealer, int dealershipsLeft);

    /// <summary>A hand ended; <paramref name="honba"/> is the counter it was played with.</summary>
    void OnHandEnd(HandOutcome outcome, int dealer, int honba);
}

/// <summary>Final standing of one match, by seat.</summary>
internal readonly record struct MatchResult(int[] Scores, int[] Places);

/// <summary>
/// Plays an East-only quick match (4 dealerships) or full East+South hanchan (8 dealerships),
/// with honba, dealer repeats, all-last early ending, and bust termination.
/// </summary>
internal static class MatchSimulator
{
    public const int StartScore = 25000;

    /// <summary>Hands per match that indicate a simulator bug if reached.</summary>
    public const int SafetyHandCap = 64;

    public static MatchResult Play(
        SimPolicy[] policies, Random rng, SimStats stats, bool fullHanchan = false, IHandObserver? observer = null)
    {
        var scores = new int[4];
        Array.Fill(scores, StartScore);

        int maxDealerships = fullHanchan ? 8 : 4;

        int dealer = 0;
        int dealerships = 1;
        int pot = 0;
        int honba = 0;
        int hands = 0;

        while (true)
        {
            if (hands >= SafetyHandCap)
                throw new InvalidOperationException($"Match reached the {SafetyHandCap}-hand safety cap.");

            int roundWind = dealerships <= 4 ? 0 : 1;
            int roundNumber = dealerships - 1;
            observer?.OnHandStart(scores, dealer, maxDealerships - dealerships + 1);
            HandOutcome outcome = HandSimulator.Play(dealer, roundWind, roundNumber, !fullHanchan, honba, policies, rng, pot, scores);
            observer?.OnHandEnd(outcome, dealer, honba);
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

            if (outcome.AbortiveDraw)
            {
                stats.Abortive++;
            }
            else if (outcome.ExhaustiveDraw)
            {
                stats.Draws++;
            }
            else
            {
                stats.Wins[outcome.Winner]++;
                stats.WinCount++;
                stats.WinPointsTotal += outcome.WinPoints;
                stats.WinHanTotal += outcome.WinHan;
                if (outcome.SecondWinner >= 0)
                {
                    stats.Wins[outcome.SecondWinner]++;
                    stats.WinCount++;
                    stats.WinPointsTotal += outcome.SecondWinPoints;
                    stats.WinHanTotal += outcome.SecondWinHan;
                }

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

            if (outcome.AbortiveDraw)
            {
                honba++;
            }
            else if (outcome.DealerKeeps)
            {
                honba++;
                if (dealerships == maxDealerships && EndsAfterAllLastRepeat(scores, dealer))
                    break;
            }
            else
            {
                honba = outcome.ExhaustiveDraw ? honba + 1 : 0;
                dealer = (dealer + 1) % 4;
                dealerships++;
                if (dealerships > maxDealerships)
                    break;
            }
        }

        // Leftover riichi sticks go to the 1st-place seat.
        if (pot > 0)
        {
            scores[FirstPlaceSeat(scores)] += pot * 1000;
            pot = 0;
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
            if (places[s] == 1) stats.Firsts[s]++;
            if (places[s] == 2) stats.Seconds[s]++;
            if (places[s] == 3) stats.Thirds[s]++;
            if (places[s] == 4) stats.Fourths[s]++;
        }

        stats.Matches++;
        return new MatchResult(scores, places);
    }

    /// <summary>
    /// After an all-last hand the dealer keeps: the match ends if the dealer is now 1st
    /// (highest score, ties going to the lower seat index).
    /// </summary>
    internal static bool EndsAfterAllLastRepeat(int[] scores, int dealer) => FirstPlaceSeat(scores) == dealer;

    /// <summary>Seat with the highest score; ties go to the lower seat index.</summary>
    private static int FirstPlaceSeat(int[] scores)
    {
        int first = 0;
        for (int s = 1; s < 4; s++)
            if (scores[s] > scores[first])
                first = s;
        return first;
    }
}
