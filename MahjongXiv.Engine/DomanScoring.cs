namespace MahjongXiv.Engine;

/// <summary>Tsumo payment split: what each non-dealer pays, what the dealer pays (same as non-dealer when dealer wins), and total received.</summary>
public readonly record struct TsumoSplit(int NonDealerPay, int DealerPay, int Total);

/// <summary>
/// FFXIV Doman Mahjong scoring: standard Japanese riichi han/fu formula with kiriage mangan
/// (4 han 30 fu and 3 han 60 fu round up to mangan). All payouts are rounded up to 100 points.
/// </summary>
public static class DomanScoring
{
    public const int DefaultFu = 30;
    public const int YakumanBase = 8000;
    public const int YakumanPoints = 32000;

    /// <summary>Basic points before the dealer (6x) / non-dealer (4x) multiplier and 100-point rounding.</summary>
    public static int BasePoints(int han, int fu = DefaultFu, bool yakuman = false)
    {
        if (yakuman || han >= 13)
            return YakumanBase;
        if (han <= 0)
            return 0;

        return han switch
        {
            >= 11 => 6000, // Sanbaiman
            >= 8 => 4000,  // Baiman
            >= 6 => 3000,  // Haneman
            5 => 2000,     // Mangan
            _ => SubManganBase(han, fu),
        };
    }

    private static int SubManganBase(int han, int fu)
    {
        int safeFu = Math.Max(20, fu);
        int raw = safeFu * (1 << (han + 2));
        // Kiriage mangan: 4 han 30 fu (1920) and 3 han 60 fu (1920) round up to mangan (2000).
        return raw >= 1920 ? 2000 : raw;
    }

    /// <summary>Ron payout for a hand of <paramref name="han"/> han and <paramref name="fu"/> fu.</summary>
    public static int Points(int han, int fu, bool dealer, bool yakuman = false)
    {
        int basic = BasePoints(han, fu, yakuman);
        if (basic == 0)
            return 0;
        return RoundUp100(basic * (dealer ? 6 : 4));
    }

    /// <summary>Ron payout assuming standard 30 fu.</summary>
    public static int Points(int han, bool dealer, bool yakuman = false)
        => Points(han, DefaultFu, dealer, yakuman);

    /// <summary>Tsumo split and total received for a hand of <paramref name="han"/> han and <paramref name="fu"/> fu.</summary>
    public static TsumoSplit TsumoPayments(int han, int fu, bool dealer, bool yakuman = false)
    {
        int basic = BasePoints(han, fu, yakuman);
        if (basic == 0)
            return default;

        if (dealer)
        {
            int each = RoundUp100(basic * 2);
            return new TsumoSplit(each, each, each * 3);
        }

        int nonDealer = RoundUp100(basic);
        int dealerPay = RoundUp100(basic * 2);
        return new TsumoSplit(nonDealer, dealerPay, nonDealer * 2 + dealerPay);
    }

    public static int Points(WinResult result, bool dealer, bool tsumo = false)
    {
        if (!result.HasYaku)
            return 0;
        return tsumo
            ? TsumoPayments(result.TotalHan, result.Fu, dealer, result.IsYakuman).Total
            : Points(result.TotalHan, result.Fu, dealer, result.IsYakuman);
    }

    public static int RoundUp100(int points) => (points + 99) / 100 * 100;
}
