namespace MahjongXiv.Core.Game;

public enum TableKind
{
    Casual,
    Ranked,
    Unknown,
}

/// <summary>Table rules inferred from the active Doman Mahjong Duty Finder entry.</summary>
internal readonly record struct TableRules(TableKind Kind, bool KuitanEnabled, bool IsQuickMatch, string Label);

/// <summary>
/// Reads the current Doman Mahjong Duty Finder row (ContentFinderCondition) so the advisor knows
/// whether kuitan is enabled and whether the match is an East-only quick match or a full hanchan.
/// Every Doman Mahjong duty shares territory 831 (The Manderville Tables), so CFC is the exact discriminator.
/// </summary>
internal static class EmjTableGuard
{
    // Ranked: Full (Novice 643, Advanced 644), Quick (Novice 766, Advanced 767). All use kuitan ON.
    private static readonly HashSet<uint> RankedFullCfc = [643, 644];
    private static readonly HashSet<uint> RankedQuickCfc = [766, 767];

    // Casual: Full (Kuitan ON 645, OFF 650), Quick (Kuitan ON 768, OFF 769).
    private const uint CasualFullKuitanOn = 645;
    private const uint CasualFullKuitanOff = 650;
    private const uint CasualQuickKuitanOn = 768;
    private const uint CasualQuickKuitanOff = 769;

    public static uint CurrentCfc => Plugin.DutyState.ContentFinderCondition.RowId;

    public static TableRules CurrentRules => Classify(CurrentCfc);

    public static TableRules Classify(uint cfc)
    {
        if (RankedQuickCfc.Contains(cfc))
            return new TableRules(TableKind.Ranked, KuitanEnabled: true, IsQuickMatch: true, "Ranked Quick");
        if (RankedFullCfc.Contains(cfc))
            return new TableRules(TableKind.Ranked, KuitanEnabled: true, IsQuickMatch: false, "Ranked Full");

        return cfc switch
        {
            CasualQuickKuitanOn => new TableRules(TableKind.Casual, KuitanEnabled: true, IsQuickMatch: true, "Casual Quick"),
            CasualQuickKuitanOff => new TableRules(TableKind.Casual, KuitanEnabled: false, IsQuickMatch: true, "Casual Quick (No Kuitan)"),
            CasualFullKuitanOn => new TableRules(TableKind.Casual, KuitanEnabled: true, IsQuickMatch: false, "Casual Full"),
            CasualFullKuitanOff => new TableRules(TableKind.Casual, KuitanEnabled: false, IsQuickMatch: false, "Casual Full (No Kuitan)"),
            _ => new TableRules(TableKind.Unknown, KuitanEnabled: true, IsQuickMatch: false, "Table"),
        };
    }
}
