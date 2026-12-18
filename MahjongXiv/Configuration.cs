using Dalamud.Configuration;

namespace MahjongXiv;

/// <summary>The shape the in-game discard highlight takes (see <c>SuggestionOverlay</c>).</summary>
public enum HighlightStyle
{
    /// <summary>Glowing corner brackets framing the tile — a targeting reticle.</summary>
    Brackets,

    /// <summary>A bobbing arrow pointing down at the tile from above.</summary>
    Arrow,

    /// <summary>A soft pulsing halo around a filled tile tint.</summary>
    Glow,
}

/// <summary>Colour palette for the in-game discard highlight; index maps to <c>OverlayTheme</c>.</summary>
public enum HighlightColor
{
    Violet,
    Cyan,
    Green,
    Amber,
    Rose,
    Magenta,
    White,
}

/// <summary>Override for whether open tanyao (kuitan) is enabled when evaluating hands and calls.</summary>
public enum KuitanSetting
{
    /// <summary>Infer automatically from the active Duty Finder table (ContentFinderCondition).</summary>
    Auto,
    ForceOn,
    ForceOff,
}

/// <summary>Override for the table round wind when evaluating yakuhai and call decisions.</summary>
public enum RoundWindSetting
{
    /// <summary>Detect from the table UI (or East automatically on quick matches).</summary>
    Auto,
    East,
    South,
}

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 2;

    /// <summary>Whether live suggestions and the tile overlay are active.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Paint a marker over the recommended discard tile on the live mahjong board.</summary>
    public bool HighlightSuggestedTile { get; set; } = true;

    /// <summary>Which shape the in-game discard highlight uses.</summary>
    public HighlightStyle HighlightStyle { get; set; } = HighlightStyle.Brackets;

    /// <summary>Which colour palette the in-game discard highlight uses.</summary>
    public HighlightColor HighlightColor { get; set; } = HighlightColor.Violet;

    /// <summary>Show a compact badge (RIICHI / DAMA / FOLD) above the highlighted tile on the board.</summary>
    public bool ShowOverlayBadge { get; set; } = true;

    /// <summary>Show ranked alternative discards with EV, waits, and danger tags in the advisor window.</summary>
    public bool ShowAlternatives { get; set; } = true;

    /// <summary>Number of alternative discards to display below the primary recommendation.</summary>
    public int AlternativeCount { get; set; } = 4;

    /// <summary>Show table context (round/seat wind, kuitan, dora, remaining draws, riichi threats).</summary>
    public bool ShowBoardSummary { get; set; } = true;

    /// <summary>Open tanyao (kuitan) rule handling.</summary>
    public KuitanSetting KuitanOverride { get; set; } = KuitanSetting.Auto;

    /// <summary>Round wind detection override (useful on non-English clients in full matches).</summary>
    public RoundWindSetting RoundWindOverride { get; set; } = RoundWindSetting.Auto;

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
