namespace MahjongXiv.Simulator;

/// <summary>Physical tile ids 0-135: type = id/4; copy 0 of each five is the red one (FFXIV has one aka per suit).</summary>
internal static class TileId
{
    public static int Type(int id) => id / 4;

    public static bool IsAka(int id) => id % 4 == 0 && (id / 4) is 4 or 13 or 22;
}

/// <summary>
/// A seeded, shuffled 136-tile wall with a 14-tile dead wall supporting up to 4 kans:
/// initial 1 dora + 1 ura indicator, plus 1 replacement draw and 1 new kandora/kan-ura per kan
/// (shrinking the live wall by 1 each time so 14 tiles remain in the dead wall).
/// </summary>
internal sealed class Wall
{
    private readonly int[] order = new int[136];
    private readonly List<int> doraIndicators = new(5);
    private readonly List<int> uraIndicators = new(5);
    private int liveEnd;
    private int next;
    private int replacementNext;

    public Wall(Random rng)
    {
        for (int i = 0; i < order.Length; i++)
            order[i] = i;
        for (int i = order.Length - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (order[i], order[j]) = (order[j], order[i]);
        }

        // Dead wall layout: order[122..135] (14 tiles).
        // [122..125] = 4 rinshan replacement draws; [126..130] = 5 dora indicators; [131..135] = 5 ura indicators.
        liveEnd = order.Length - 14;
        replacementNext = liveEnd;
        doraIndicators.Add(TileId.Type(order[126]));
        uraIndicators.Add(TileId.Type(order[131]));
    }

    public int KanCount { get; private set; }

    public IReadOnlyList<int> DoraIndicators => doraIndicators;

    public IReadOnlyList<int> UraIndicators => uraIndicators;

    public bool HasDraws => next < liveEnd;

    public bool CanKan => KanCount < 4 && next < liveEnd;

    public int Remaining => Math.Max(0, liveEnd - next);

    public int Draw() => order[next++];

    /// <summary>Draw one rinshan tile after a kan, shrink the live wall by 1, and flip the next kandora/kan-ura.</summary>
    public int DrawReplacement()
    {
        int tileId = order[replacementNext++];
        KanCount++;
        liveEnd = Math.Max(next, liveEnd - 1);
        doraIndicators.Add(TileId.Type(order[126 + KanCount]));
        uraIndicators.Add(TileId.Type(order[131 + KanCount]));
        return tileId;
    }
}
