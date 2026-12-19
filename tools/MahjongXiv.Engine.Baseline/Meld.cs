namespace MahjongXiv.Engine;

public enum MeldKind
{
    Chii,
    Pon,
    Kan,
}

/// <summary>
/// A called set: a run (chii), triplet (pon), or quad (kan), expressed in the canonical
/// 34-type tile space. Each meld is one completed block for shanten purposes regardless of tile
/// count; the tiles are retained for yaku/scoring. <paramref name="IsOpen"/> is false only for
/// a concealed kan (ankan), which keeps the hand closed for yaku purposes.
/// </summary>
public readonly record struct Meld(MeldKind Kind, IReadOnlyList<int> Tiles, bool IsOpen = true)
{
    /// <summary>
    /// Classify an unordered group of tiles into a meld. Accepts a triplet (three identical),
    /// a quad (four identical), or a run (three consecutive numbers of one suit).
    /// </summary>
    public static bool TryClassify(IReadOnlyList<int> tiles, out Meld meld)
        => TryClassify(tiles, faceDownCount: 0, out meld);

    /// <summary>
    /// Classify a meld container whose face-up tiles are in <paramref name="tiles"/> alongside
    /// <paramref name="faceDownCount"/> face-down tiles (e.g. a concealed ankan showing 2 face-up
    /// and 2 face-down tiles).
    /// </summary>
    public static bool TryClassify(IReadOnlyList<int> tiles, int faceDownCount, out Meld meld)
    {
        meld = default;
        if (tiles is null)
            return false;

        if (faceDownCount == 2 && tiles.Count == 2 && tiles[0] == tiles[1])
        {
            int t = tiles[0];
            meld = new Meld(MeldKind.Kan, [t, t, t, t], IsOpen: false);
            return true;
        }

        if (faceDownCount != 0 || tiles.Count is < 3 or > 4)
            return false;

        var sorted = tiles.ToArray();
        Array.Sort(sorted);

        if (sorted.Length == 4)
        {
            if (sorted[0] == sorted[1] && sorted[1] == sorted[2] && sorted[2] == sorted[3])
            {
                meld = new Meld(MeldKind.Kan, sorted);
                return true;
            }
            return false;
        }

        if (sorted[0] == sorted[1] && sorted[1] == sorted[2])
        {
            meld = new Meld(MeldKind.Pon, sorted);
            return true;
        }

        if (Engine.Tiles.IsNumber(sorted[0]) &&
            Engine.Tiles.SuitOf(sorted[0]) == Engine.Tiles.SuitOf(sorted[2]) &&
            sorted[1] == sorted[0] + 1 &&
            sorted[2] == sorted[0] + 2)
        {
            meld = new Meld(MeldKind.Chii, sorted);
            return true;
        }

        return false;
    }

    public override string ToString()
        => $"{Kind}:{string.Join(string.Empty, Tiles.Select(Engine.Tiles.Name))}";
}
