namespace MahjongXiv.Engine;

/// <summary>
/// Final-placement distribution and rating utility from the current scores and the number of hands left.
/// Seats are numbered 0-3 in initial seat order (seat 0 was East in the first hand); equal scores rank the
/// lower seat index higher. The future is modelled with a <see cref="PlacementKernel"/>: exact enumeration for
/// one hand left, a fixed sampled table for two or more.
/// </summary>
public static class PlacementModel
{
    /// <summary>Rating change per final place (1st..4th). Only the differences matter.</summary>
    public static ReadOnlySpan<double> RatingWeights => [30, 10, -10, -30];

    /// <summary>Fills probs[0..3] with P(final place = 1..4) for seat <paramref name="self"/>.</summary>
    /// <param name="scores">The four scores by model seat.</param>
    /// <param name="self">Model seat whose placement is predicted.</param>
    /// <param name="dealerSeat">Model seat that deals the hand about to start.</param>
    /// <param name="handsToPlay">Hands still to be played, counting the one about to start.</param>
    /// <param name="probs">Receives four probabilities.</param>
    /// <param name="kernel">Outcome kernel; <see cref="PlacementKernel.Human"/> when null.</param>
    public static void PlaceProbabilities(ReadOnlySpan<int> scores, int self, int dealerSeat, int handsToPlay,
                                          Span<double> probs, PlacementKernel? kernel = null)
    {
        if (scores.Length < 4)
            throw new ArgumentException("Four scores are required.", nameof(scores));
        if (probs.Length < 4)
            throw new ArgumentException("Four probability slots are required.", nameof(probs));
        if ((uint)self > 3)
            throw new ArgumentOutOfRangeException(nameof(self));
        if ((uint)dealerSeat > 3)
            throw new ArgumentOutOfRangeException(nameof(dealerSeat));

        probs[..4].Clear();
        if (handsToPlay <= 0 || scores[0] < 0 || scores[1] < 0 || scores[2] < 0 || scores[3] < 0)
        {
            probs[Place(scores, self) - 1] = 1.0;
            return;
        }

        kernel ??= PlacementKernel.Human;
        Span<int> next = stackalloc int[4];

        if (handsToPlay == 1)
        {
            ReadOnlySpan<double> p = kernel.OutcomeProbabilities(dealerSeat);
            ReadOnlySpan<int> changes = kernel.OutcomeChanges(dealerSeat);
            for (int i = 0; i < p.Length; i++)
            {
                for (int s = 0; s < 4; s++)
                    next[s] = scores[s] + changes[i * 4 + s];
                probs[Place(next, self) - 1] += p[i];
            }

            return;
        }

        ReadOnlySpan<int> table = kernel.SampleTable(Math.Min(handsToPlay, PlacementKernel.MaxSampledHands), dealerSeat);
        Span<int> counts = stackalloc int[4];
        counts.Clear();
        for (int e = 0; e < PlacementKernel.SampleCount; e++)
        {
            for (int s = 0; s < 4; s++)
                next[s] = scores[s] + table[e * 4 + s];
            counts[Place(next, self) - 1]++;
        }

        for (int k = 0; k < 4; k++)
            probs[k] = counts[k] / (double)PlacementKernel.SampleCount;
    }

    /// <summary>Expected utility for <paramref name="self"/> = sum(probs[i] * weights[i]).</summary>
    public static double Value(ReadOnlySpan<int> scores, int self, int dealerSeat, int handsToPlay,
                               ReadOnlySpan<double> weights, PlacementKernel? kernel = null)
    {
        Span<double> probs = stackalloc double[4];
        PlaceProbabilities(scores, self, dealerSeat, handsToPlay, probs, kernel);
        return probs[0] * weights[0] + probs[1] * weights[1] + probs[2] * weights[2] + probs[3] * weights[3];
    }

    /// <summary>1-4. Counts seats with a higher score, or an equal score and a lower index.</summary>
    public static int Place(ReadOnlySpan<int> scores, int self)
    {
        int mine = scores[self];
        int place = 1;
        for (int s = 0; s < 4; s++)
        {
            if (s == self)
                continue;
            if (scores[s] > mine || (scores[s] == mine && s < self))
                place++;
        }

        return place;
    }
}
