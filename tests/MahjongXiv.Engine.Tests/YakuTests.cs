using MahjongXiv.Engine;
using Xunit;

namespace MahjongXiv.Engine.Tests;

public class YakuTests
{
    private static WinResult Eval(string notation, WinContext ctx, IReadOnlyList<Meld>? melds = null)
    {
        int[] counts = Tiles.ParseCounts(notation, out int aka);
        ctx = ctx with { AkaCount = ctx.AkaCount + aka };
        WinResult? result = YakuCalculator.Evaluate(counts, melds, ctx);
        Assert.NotNull(result);
        return result;
    }

    private static bool Has(WinResult r, Yaku yaku) => r.Yaku.Any(y => y.Yaku == yaku);

    private static WinContext Ron(string tile) => new() { WinTile = Tiles.Index(tile), Tsumo = false };
    private static WinContext Tsumo(string tile) => new() { WinTile = Tiles.Index(tile), Tsumo = true };

    [Fact]
    public void PinfuTsumoTanyao()
    {
        // 234m 567m 234p 567s 88s, tsumo 7m on the 56m ryanmen -> 20 fu
        WinResult r = Eval("234567m234p56788s", Tsumo("7m"));
        Assert.True(Has(r, Yaku.Pinfu));
        Assert.True(Has(r, Yaku.Tanyao));
        Assert.True(Has(r, Yaku.MenzenTsumo));
        Assert.Equal(3, r.YakuHanTotal);
        Assert.Equal(20, r.Fu);
    }

    [Fact]
    public void PinfuRon_IsThirtyFu()
    {
        WinResult r = Eval("234567m234p56788s", Ron("7m"));
        Assert.True(Has(r, Yaku.Pinfu));
        Assert.Equal(30, r.Fu);
    }

    [Fact]
    public void ClosedRonWithTripletAndKanchan_IsFortyFu()
    {
        // 111m (8 fu) + 456m (kanchan 5m: +2 fu) + 234p + 567s + 88s, closed ron (+10) -> 20+10+8+2 = 40 fu
        WinResult r = Eval("111456m234p56788s", Ron("5m") with { Riichi = true });
        Assert.Equal(40, r.Fu);
        Assert.Equal(1300, DomanScoring.Points(r, dealer: false));
    }

    [Fact]
    public void PenchanWait_DeniesPinfu_AndRonHandIsYakuless()
    {
        WinResult r = Eval("123456m789p23455s", Ron("3m"));
        Assert.False(Has(r, Yaku.Pinfu));
        Assert.Equal(0, r.YakuHanTotal);
        Assert.False(r.HasYaku);
    }

    [Fact]
    public void YaklessRonHand_StillWinsByTsumo()
    {
        WinResult r = Eval("123456m789p23455s", Tsumo("3m"));
        Assert.True(Has(r, Yaku.MenzenTsumo));
        Assert.Equal(1, r.YakuHanTotal);
    }

    [Fact]
    public void DoubleEastWind_CountsTwice()
    {
        WinResult r = Eval("123m456p789s11122z", Ron("2z") with { SeatWind = 0, RoundWind = 0 });
        Assert.True(Has(r, Yaku.SeatWind));
        Assert.True(Has(r, Yaku.RoundWind));
        Assert.Equal(2, r.YakuHanTotal);
    }

    [Fact]
    public void UnknownRoundWind_DoesNotAwardEastOrNineSou()
    {
        // Seat is South (1), round wind unknown (-1): triplet of East (1z) must not count as round wind.
        WinResult r = Eval("123m456p789s11122z", Ron("2z") with { SeatWind = 1, RoundWind = -1 });
        Assert.False(Has(r, Yaku.RoundWind));
        Assert.False(Has(r, Yaku.SeatWind));
        Assert.False(r.HasYaku);
    }

    [Fact]
    public void KuitanOff_DeniesOpenTanyao_ButAllowsClosedTanyao()
    {
        var openMelds = new[] { new Meld(MeldKind.Pon, [Tiles.Index("3m"), Tiles.Index("3m"), Tiles.Index("3m")]) };
        WinResult openOff = Eval("234p456p567s88s", Ron("4p") with { Kuitan = false }, openMelds);
        WinResult openOn = Eval("234p456p567s88s", Ron("4p") with { Kuitan = true }, openMelds);
        WinResult closedOff = Eval("333m234456p56788s", Ron("4p") with { Kuitan = false });

        Assert.False(Has(openOff, Yaku.Tanyao));
        Assert.False(openOff.HasYaku);
        Assert.True(Has(openOn, Yaku.Tanyao));
        Assert.True(Has(closedOff, Yaku.Tanyao));
    }

    [Fact]
    public void Chiitoitsu_Detected_IsTwentyFiveFu()
    {
        WinResult r = Eval("1122m334455p66s77z", Ron("7z"));
        Assert.True(Has(r, Yaku.Chiitoitsu));
        Assert.Equal(2, r.YakuHanTotal);
        Assert.Equal(25, r.Fu);
        Assert.Equal(1600, DomanScoring.Points(r, dealer: false));
    }

    [Fact]
    public void RyanpeikoBeatsChiitoi()
    {
        WinResult r = Eval("223344m556677p99s", Ron("9s"));
        Assert.True(Has(r, Yaku.Ryanpeiko));
        Assert.False(Has(r, Yaku.Chiitoitsu));
    }

    [Fact]
    public void Iipeiko_ClosedOnly()
    {
        WinResult r = Eval("223344m567p56799s", Ron("9s"));
        Assert.True(Has(r, Yaku.Iipeiko));
    }

    [Fact]
    public void ToitoiSanankou_RonOnFourthTripletDoesNotCountAsConcealed()
    {
        WinResult r = Eval("111m222p333s44455z", Ron("4z"));
        Assert.True(Has(r, Yaku.Toitoi));
        Assert.True(Has(r, Yaku.Sanankou));
        Assert.False(r.IsYakuman);
        Assert.Equal(4, r.YakuHanTotal);
    }

    [Fact]
    public void Suuankou_ByTsumo()
    {
        WinResult r = Eval("111m222p333s44455z", Tsumo("4z"));
        Assert.True(Has(r, Yaku.Suuankou));
        Assert.True(r.IsYakuman);
        Assert.Equal(13, r.YakuHanTotal);
    }

    [Fact]
    public void Kokushi_IsYakuman()
    {
        WinResult r = Eval("119m19p19s1234567z", Ron("1m"));
        Assert.True(Has(r, Yaku.KokushiMusou));
        Assert.True(r.IsYakuman);
    }

    [Fact]
    public void Ittsu_Closed()
    {
        WinResult r = Eval("123456789m234p11z", Ron("4p"));
        Assert.True(Has(r, Yaku.Ittsu));
        Assert.Equal(2, r.YakuHanTotal);
    }

    [Fact]
    public void SanshokuDoujun_Closed()
    {
        WinResult r = Eval("234m234p234s567m11z", Ron("4s"));
        Assert.True(Has(r, Yaku.SanshokuDoujun));
    }

    [Fact]
    public void Chanta_WithHonors()
    {
        WinResult r = Eval("123m789p999s22233z", Ron("3z") with { SeatWind = 0, RoundWind = 0 });
        Assert.True(Has(r, Yaku.Chanta));
    }

    [Fact]
    public void Junchan_NoHonors()
    {
        WinResult r = Eval("123789m123p78999s", Ron("9s"));
        Assert.True(Has(r, Yaku.Junchan));
        Assert.False(Has(r, Yaku.Chanta));
    }

    [Fact]
    public void Chinitsu_Closed()
    {
        WinResult r = Eval("11223344556677m", Ron("1m") with { SeatWind = 1 });
        Assert.True(Has(r, Yaku.Chinitsu));
        Assert.True(r.YakuHanTotal >= 6);
    }

    [Fact]
    public void Honitsu_OpenIsTwoHan()
    {
        var melds = new[] { new Meld(MeldKind.Pon, new[] { Tiles.Index("1z"), Tiles.Index("1z"), Tiles.Index("1z") }) };
        WinResult r = Eval("234567999m22z", Ron("7m") with { SeatWind = 1, RoundWind = 1 }, melds);
        Assert.True(Has(r, Yaku.Honitsu));
        Assert.Contains(r.Yaku, y => y.Yaku == Yaku.Honitsu && y.Han == 2);
    }

    [Fact]
    public void OpenPonOfDragon_IsYakuhai()
    {
        var melds = new[] { new Meld(MeldKind.Pon, new[] { Tiles.Index("5z"), Tiles.Index("5z"), Tiles.Index("5z") }) };
        WinResult r = Eval("234m567p23488s", Ron("4s"), melds);
        Assert.True(Has(r, Yaku.Haku));
    }

    [Fact]
    public void Ankan_KeepsHandClosed_ForMenzenTsumo()
    {
        var melds = new[] { new Meld(MeldKind.Kan, new[] { Tiles.Index("1z"), Tiles.Index("1z"), Tiles.Index("1z"), Tiles.Index("1z") }, IsOpen: false) };
        WinResult r = Eval("234m567p23488s", Tsumo("4s") with { SeatWind = 1, RoundWind = 1 }, melds);
        Assert.True(Has(r, Yaku.MenzenTsumo));
    }

    [Fact]
    public void RiichiIppatsuTsumo_Stack()
    {
        WinResult r = Eval("234567m234p56788s", Tsumo("7m") with { Riichi = true, Ippatsu = true });
        Assert.True(Has(r, Yaku.Riichi));
        Assert.True(Has(r, Yaku.Ippatsu));
        Assert.True(Has(r, Yaku.MenzenTsumo));
    }

    [Fact]
    public void Dora_CountsCopiesAndAka()
    {
        WinResult r = Eval("234055m789p23488s", Ron("4s") with
        {
            DoraIndicators = new[] { Tiles.Index("4m") },
        });
        Assert.Equal(4, r.DoraHan);
        Assert.Equal(0, r.YakuHanTotal);
        Assert.False(r.HasYaku);
    }

    [Fact]
    public void UraDora_OnlyWithRiichi()
    {
        int[] indicator = [Tiles.Index("4m")];
        WinResult noRiichi = Eval("234555m789p23488s", Ron("4s") with { UraIndicators = indicator });
        WinResult riichi = Eval("234555m789p23488s", Ron("4s") with { UraIndicators = indicator, Riichi = true });
        Assert.Equal(0, noRiichi.DoraHan);
        Assert.Equal(3, riichi.DoraHan);
    }

    [Fact]
    public void DoraIndicator_WrapsWithinSuitAndHonors()
    {
        Assert.Equal(Tiles.Index("1m"), YakuCalculator.DoraFromIndicator(Tiles.Index("9m")));
        Assert.Equal(Tiles.Index("1z"), YakuCalculator.DoraFromIndicator(Tiles.Index("4z")));
        Assert.Equal(Tiles.Index("5z"), YakuCalculator.DoraFromIndicator(Tiles.Index("7z")));
    }

    [Fact]
    public void NotAWinningHand_ReturnsNull()
    {
        Assert.Null(YakuCalculator.Evaluate(Tiles.ParseCounts("123456m789p2345s9s"), null, Ron("5s")));
    }
}

public class DomanScoringTests
{
    [Fact]
    public void NonDealerTable_30FuAndLimits()
    {
        Assert.Equal(1000, DomanScoring.Points(1, 30, dealer: false));
        Assert.Equal(2000, DomanScoring.Points(2, 30, dealer: false));
        Assert.Equal(3900, DomanScoring.Points(3, 30, dealer: false));
        Assert.Equal(8000, DomanScoring.Points(4, 30, dealer: false)); // kiriage mangan
        Assert.Equal(8000, DomanScoring.Points(3, 60, dealer: false)); // kiriage mangan
        Assert.Equal(12000, DomanScoring.Points(6, 30, dealer: false));
        Assert.Equal(16000, DomanScoring.Points(8, 30, dealer: false));
        Assert.Equal(24000, DomanScoring.Points(11, 30, dealer: false));
        Assert.Equal(32000, DomanScoring.Points(13, 30, dealer: false));
    }

    [Fact]
    public void DealerTable_ExactRiichiRounding()
    {
        Assert.Equal(1500, DomanScoring.Points(1, 30, dealer: true));
        Assert.Equal(2900, DomanScoring.Points(2, 30, dealer: true));
        Assert.Equal(5800, DomanScoring.Points(3, 30, dealer: true)); // not 5850
        Assert.Equal(12000, DomanScoring.Points(4, 30, dealer: true));
        Assert.Equal(48000, DomanScoring.Points(13, 30, dealer: true));
    }

    [Fact]
    public void FortyFuAndChiitoiPayouts()
    {
        Assert.Equal(1300, DomanScoring.Points(1, 40, dealer: false));
        Assert.Equal(2600, DomanScoring.Points(2, 40, dealer: false));
        Assert.Equal(5200, DomanScoring.Points(3, 40, dealer: false));
        Assert.Equal(1600, DomanScoring.Points(2, 25, dealer: false));
        Assert.Equal(2400, DomanScoring.Points(2, 25, dealer: true));
    }

    [Fact]
    public void TsumoSplits_Exact()
    {
        TsumoSplit pinfuTsumo = DomanScoring.TsumoPayments(2, 20, dealer: false);
        Assert.Equal(400, pinfuTsumo.NonDealerPay);
        Assert.Equal(700, pinfuTsumo.DealerPay);
        Assert.Equal(1500, pinfuTsumo.Total);

        TsumoSplit dealerMangan = DomanScoring.TsumoPayments(5, 30, dealer: true);
        Assert.Equal(4000, dealerMangan.NonDealerPay);
        Assert.Equal(12000, dealerMangan.Total);
    }

    [Fact]
    public void YakulessResultScoresZero()
    {
        var result = new WinResult { Yaku = [], YakuHanTotal = 0, DoraHan = 3, IsYakuman = false };
        Assert.Equal(0, DomanScoring.Points(result, dealer: false));
    }
}
