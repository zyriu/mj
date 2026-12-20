namespace MahjongXiv.Engine;

/// <summary>
/// Infers match progress (dealership index, honba, carried riichi sticks) from what a live table shows at the
/// start of each hand: the local player's seat wind, the four scores, and optionally a round label.
/// Pure state machine; the caller decides when a hand starts and ends.
/// </summary>
public sealed class MatchProgressTracker
{
    private int previousSelfWind = -1;
    private bool lastHandWasDraw;
    private bool handOpen;
    private (int Dealership, int Honba, bool HasHand, int PreviousSelfWind, bool LastHandWasDraw) beforeStart = (-1, 0, false, -1, false);
    private IReadOnlyList<int?> startScores = [];
    private bool startIsQuick;
    private int startLabelRoundWind = -1;
    private int startLabelKyoku = -1;

    /// <summary>Zero-based dealership index (0 = East 1, 4 = South 1), or -1 when unknown.</summary>
    public int DealershipIndex { get; private set; } = -1;

    /// <summary>Repeat counter (honba) of the current hand.</summary>
    public int Honba { get; private set; }

    /// <summary>Riichi sticks left on the table from earlier drawn hands (not counting riichi declared in the current hand).</summary>
    public int CarriedSticks { get; private set; }

    /// <summary>True once at least one hand start has been interpreted since the last <see cref="Reset"/>.</summary>
    public bool HasHand { get; private set; }

    /// <summary>Forget everything: unknown dealership, no honba, no carried sticks.</summary>
    public void Reset()
    {
        DealershipIndex = -1;
        Honba = 0;
        CarriedSticks = 0;
        HasHand = false;
        previousSelfWind = -1;
        lastHandWasDraw = false;
        handOpen = false;
    }

    /// <summary>
    /// Call once when a new hand's first readable state is seen.
    /// </summary>
    /// <param name="selfSeatWind">Local player's seat wind 0-3 (East..North); anything else is ignored.</param>
    /// <param name="scores">The four panel scores; null entries are unreadable.</param>
    /// <param name="isQuickMatch">East-only match (index clamps at 3) versus full (clamps at 7).</param>
    /// <param name="labelRoundWind">Round wind from an on-screen label (0 East, 1 South), or -1.</param>
    /// <param name="labelKyoku">Hand number 1-4 from an on-screen label, or -1.</param>
    public void OnHandStart(int selfSeatWind, IReadOnlyList<int?> scores, bool isQuickMatch,
                            int labelRoundWind = -1, int labelKyoku = -1)
    {
        if (selfSeatWind is < 0 or > 3)
            return;

        if (!handOpen)
        {
            beforeStart = (DealershipIndex, Honba, HasHand, previousSelfWind, lastHandWasDraw);
            startScores = scores;
            startIsQuick = isQuickMatch;
        }

        startLabelRoundWind = labelRoundWind;
        startLabelKyoku = labelKyoku;

        if (!HasHand)
        {
            DealershipIndex = IsFreshMatch(scores) ? 0 : -1;
            Honba = 0;
        }
        else if (!handOpen)
        {
            int steps = (previousSelfWind - selfSeatWind + 4) % 4;
            if (steps == 0)
            {
                Honba++;
            }
            else
            {
                if (DealershipIndex >= 0)
                    DealershipIndex += steps;
                Honba = lastHandWasDraw ? Honba + 1 : 0;
            }
        }

        if (labelKyoku is >= 1 and <= 4 && labelRoundWind is 0 or 1)
            DealershipIndex = labelRoundWind * 4 + (labelKyoku - 1);

        if (DealershipIndex >= 0)
            DealershipIndex = Math.Min(DealershipIndex, isQuickMatch ? 3 : 7);

        if (!handOpen)
            previousSelfWind = selfSeatWind;
        HasHand = true;
        handOpen = true;
        lastHandWasDraw = false;
    }

    /// <summary>
    /// Call with the local seat wind whenever it is read during a hand. The wind shown at the first readable
    /// state of a hand can still be the previous hand's (seen live: the dealership passed but the tracker
    /// counted a repeat). When the wind differs from the one the hand was opened with, the hand start is
    /// re-interpreted with the new wind.
    /// </summary>
    /// <returns>True when the hand start was re-interpreted.</returns>
    public bool ObserveSelfWind(int selfSeatWind)
    {
        if (!handOpen || selfSeatWind is < 0 or > 3 || selfSeatWind == previousSelfWind)
            return false;

        (DealershipIndex, Honba, HasHand, previousSelfWind, lastHandWasDraw) = beforeStart;
        handOpen = false;
        OnHandStart(selfSeatWind, startScores, startIsQuick, startLabelRoundWind, startLabelKyoku);
        return true;
    }

    /// <summary>Call once when the current hand is known to be over, before the next <see cref="OnHandStart"/>.</summary>
    /// <param name="exhaustiveDraw">The hand ended with the wall exhausted (sticks stay on the table).</param>
    /// <param name="riichiDeclaredThisHand">Number of riichi declared during the hand.</param>
    public void OnHandEnd(bool exhaustiveDraw, int riichiDeclaredThisHand)
    {
        if (!handOpen)
            return;

        handOpen = false;
        lastHandWasDraw = exhaustiveDraw;
        CarriedSticks = exhaustiveDraw ? CarriedSticks + Math.Max(0, riichiDeclaredThisHand) : 0;
    }

    private static bool IsFreshMatch(IReadOnlyList<int?> scores)
    {
        if (scores is null || scores.Count != 4)
            return false;
        foreach (int? s in scores)
            if (s != 25000)
                return false;
        return true;
    }
}
