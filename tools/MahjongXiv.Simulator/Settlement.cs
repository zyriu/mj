using MahjongXiv.Engine;

namespace MahjongXiv.Simulator;

/// <summary>
/// Pure payment arithmetic for the end of a hand. Every method returns a new <c>int[4]</c> of point changes
/// by seat and never mutates its inputs. Riichi sticks already on the table (<c>pot</c>) are paid out here;
/// the 1,000-point deduction for declaring riichi is applied elsewhere when the stick is placed.
/// </summary>
internal static class Settlement
{
    /// <summary>
    /// Self-draw win. Each other seat pays its share of <paramref name="split"/> plus <c>honba × 100</c>;
    /// the winner receives the sum plus <c>pot × 1000</c>.
    /// </summary>
    public static int[] Tsumo(int winner, int dealer, int honba, int pot, TsumoSplit split)
    {
        var deltas = new int[4];
        for (int s = 0; s < 4; s++)
        {
            if (s == winner)
                continue;
            int share = (s == dealer && winner != dealer ? split.DealerPay : split.NonDealerPay) + honba * 100;
            deltas[s] -= share;
            deltas[winner] += share;
        }

        deltas[winner] += pot * 1000;
        return deltas;
    }

    /// <summary>
    /// Ron by one or two winners, ordered by turn order from the seat after the discarder. The discarder pays
    /// each winner that winner's points; honba (<c>honba × 300</c>, paid once) and the pot go only to the first winner.
    /// </summary>
    public static int[] Ron(IReadOnlyList<(int Seat, int Points)> winners, int discarder, int honba, int pot)
    {
        if (winners.Count is < 1 or > 2)
            throw new ArgumentException("Ron settles one or two winners.", nameof(winners));

        var deltas = new int[4];
        for (int i = 0; i < winners.Count; i++)
        {
            (int seat, int points) = winners[i];
            if (seat == discarder)
                throw new ArgumentException("The discarder cannot be a winner.", nameof(winners));
            int paid = points + (i == 0 ? honba * 300 : 0);
            deltas[discarder] -= paid;
            deltas[seat] += paid + (i == 0 ? pot * 1000 : 0);
        }

        return deltas;
    }

    /// <summary>
    /// Exhaustive-draw tenpai payments: with 1–3 tenpai seats, tenpai seats split +3,000 and noten seats split −3,000.
    /// </summary>
    public static int[] ExhaustiveDraw(bool[] tenpai)
    {
        var deltas = new int[4];
        int tenpaiCount = tenpai.Count(static t => t);
        if (tenpaiCount is > 0 and < 4)
        {
            int gain = 3000 / tenpaiCount;
            int loss = 3000 / (4 - tenpaiCount);
            for (int s = 0; s < 4; s++)
                deltas[s] = tenpai[s] ? gain : -loss;
        }

        return deltas;
    }
}
