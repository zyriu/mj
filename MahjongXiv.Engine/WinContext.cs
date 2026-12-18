namespace MahjongXiv.Engine;

/// <summary>
/// Everything about the table state, beyond the tiles themselves, that affects the value of a win.
/// Winds are 0-3 (East..North), or -1 when unknown (round wind on a full match before read).
/// Dora/ura indicator lists hold the indicator tiles, not the dora.
/// </summary>
public readonly record struct WinContext
{
    public required int WinTile { get; init; }
    public bool Tsumo { get; init; }

    public bool Riichi { get; init; }
    public bool DoubleRiichi { get; init; }
    public bool Ippatsu { get; init; }
    public bool Haitei { get; init; }
    public bool Houtei { get; init; }
    public bool Rinshan { get; init; }
    public bool Chankan { get; init; }

    public int SeatWind { get; init; }
    public int RoundWind { get; init; }

    /// <summary>Whether open tanyao (all simples after calling) is enabled on this table.</summary>
    public bool Kuitan { get; init; } = true;

    public int AkaCount { get; init; }
    public IReadOnlyList<int>? DoraIndicators { get; init; }
    public IReadOnlyList<int>? UraIndicators { get; init; }

    public WinContext() { }
}

/// <summary>
/// The best-value interpretation of a winning hand. <see cref="YakuHanTotal"/> of 0 means the hand
/// has no yaku and cannot legally win (dora never qualify a hand on their own).
/// </summary>
public sealed class WinResult
{
    public required IReadOnlyList<YakuHan> Yaku { get; init; }

    /// <summary>Han from yaku alone; 13 for a yakuman regardless of how many stacked.</summary>
    public required int YakuHanTotal { get; init; }

    /// <summary>Dora + aka + ura han. Always 0 for a yakuman.</summary>
    public required int DoraHan { get; init; }

    /// <summary>Minipoints (fu) of the winning interpretation (20/25/30/40/...). Ignored on limit hands.</summary>
    public int Fu { get; init; } = 30;

    public required bool IsYakuman { get; init; }

    public int TotalHan => YakuHanTotal + DoraHan;

    public bool HasYaku => YakuHanTotal > 0;
}
