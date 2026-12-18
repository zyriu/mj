using MahjongXiv.Engine;
using Xunit;

namespace MahjongXiv.Engine.Tests;

public class CallPolicyTests
{
    private static bool Pon(string hand13, string tile, EvalContext? ctx = null, bool riichi = false)
        => CallPolicy.ShouldPon(Tiles.ParseCounts(hand13), null, Tiles.Index(tile), ctx ?? new EvalContext(), riichi);

    [Fact]
    public void YakuhaiPon_ThatAdvancesTheHand_IsTaken()
    {
        Assert.True(Pon("22558m345p567s55z", "5z"));
    }

    [Fact]
    public void YakuhaiPon_FromClosedTenpai_IsDeclined()
    {
        Assert.False(Pon("223344m456p79s55z", "5z"));
    }

    [Fact]
    public void JunkPon_WithoutValue_IsDeclined()
    {
        Assert.False(Pon("22558m345p567s55z", "2m"));
    }

    [Fact]
    public void DoraTanyaoPon_WithTwoDora_IsTaken_WhenKuitanOn()
    {
        var ctx = new EvalContext { DoraIndicators = new[] { Tiles.Index("1m") }, Kuitan = true };
        Assert.True(Pon("225588m345p4567s", "2m", ctx));
    }

    [Fact]
    public void DoraTanyaoPon_IsDeclined_WhenKuitanOff()
    {
        var ctx = new EvalContext { DoraIndicators = new[] { Tiles.Index("1m") }, Kuitan = false };
        Assert.False(Pon("225588m345p4567s", "2m", ctx));
    }

    [Fact]
    public void TanyaoPon_IsDeclined_WhenTerminalRemainsAtTenpai()
    {
        // 9s is locked in 789s; ponning 6s reaches tenpai only by cutting 3m and keeping 9s (no tanyao).
        var ctx = new EvalContext { DoraIndicators = new[] { Tiles.Index("5s") }, Kuitan = true };
        Assert.False(Pon("2343m4555p66789s", "6s", ctx));
    }

    [Fact]
    public void NoPon_IntoADeclaredRiichi()
    {
        Assert.False(Pon("22558m345p567s55z", "5z", riichi: true));
    }

    [Fact]
    public void SeatWindCountsAsYakuhai_AndUnknownRoundWindDoesNotFalseTriggerEast()
    {
        var east = new EvalContext { SeatWind = 0, RoundWind = 0 };
        var south = new EvalContext { SeatWind = 1, RoundWind = 1 };
        var unknownRound = new EvalContext { SeatWind = 2, RoundWind = -1 };
        Assert.True(Pon("22558m345p567s11z", "1z", east));
        Assert.False(Pon("22558m345p567s11z", "1z", south));
        Assert.False(Pon("22558m345p567s11z", "1z", unknownRound));
    }

    [Fact]
    public void Chi_TakenWithSecuredYakuhai_AndIdentifiesExactTiles()
    {
        // 555z secured yakuhai, 23m + 1p + 45p + 88p + 789s (13 tiles, 1-shanten); chi 4m with 23m -> cut 1p -> tenpai!
        var counts = Tiles.ParseCounts("23m14588p789s555z");
        var ctx = new EvalContext { SeatWind = 1, RoundWind = 0 };
        ChiSuggestion chi = CallPolicy.EvaluateChi(counts, null, Tiles.Index("4m"), ctx, opponentRiichi: false);

        Assert.True(chi.Take);
        Assert.Equal(Tiles.Index("2m"), chi.ConsumeA);
        Assert.Equal(Tiles.Index("3m"), chi.ConsumeB);
        Assert.Equal(Tiles.Index("1p"), chi.BestDiscard);
        Assert.Equal(0, chi.ResultingShanten);
    }

    [Fact]
    public void Chi_DeclinedIntoOpponentRiichi()
    {
        var counts = Tiles.ParseCounts("23m14588p789s555z");
        ChiSuggestion chi = CallPolicy.EvaluateChi(counts, null, Tiles.Index("4m"), new EvalContext(), opponentRiichi: true);
        Assert.False(chi.Take);
    }

    [Fact]
    public void SelfKan_AnkanRecommendedWhenSafe_DeclinedAgainstRiichi()
    {
        // 1111z (4 East) + 234m 456p 67s + 88s (14 tiles): ankan of 1z keeps tenpai cleanly.
        var counts = Tiles.ParseCounts("234m456p6788s1111z");
        var ctx = new EvalContext { RemainingDraws = 30 };

        KanSuggestion safe = CallPolicy.EvaluateSelfKan(counts, null, ctx, opponentRiichi: false, ownRiichi: false);
        KanSuggestion vsRiichi = CallPolicy.EvaluateSelfKan(counts, null, ctx, opponentRiichi: true, ownRiichi: false);
        KanSuggestion late = CallPolicy.EvaluateSelfKan(counts, null, ctx with { RemainingDraws = 4 }, opponentRiichi: false, ownRiichi: false);

        Assert.True(safe.Take);
        Assert.True(safe.IsAnkan);
        Assert.Equal(Tiles.Index("1z"), safe.Tile);
        Assert.False(vsRiichi.Take);
        Assert.False(late.Take);
    }

    [Fact]
    public void TanyaoPon_DeclinedWhenExistingMeldContainsTerminal()
    {
        // Already opened 789m chii; remaining 10 concealed tiles are all simples with 2 dora, 2-shanten -> 1-shanten.
        // Existing terminal meld permanently kills tanyao, so kuitan pon must be declined even at 1-shanten.
        var melds = new[] { new Meld(MeldKind.Chii, [Tiles.Index("7m"), Tiles.Index("8m"), Tiles.Index("9m")]) };
        int[] counts = Tiles.ParseCounts("2255m35p46s78s");
        var ctx = new EvalContext { DoraIndicators = [Tiles.Index("1m")], Kuitan = true, Closed = false };

        Assert.False(CallPolicy.ShouldPon(counts, melds, Tiles.Index("2m"), ctx, opponentRiichi: false));
    }

    [Fact]
    public void RiichiAnkan_AllowsWaitPreservingKan_RejectsWaitChangingKan()
    {
        var ctx = new EvalContext { RemainingDraws = 30 };

        // 1111z + 234m 456p 67s 88s: ankan on drawn 1z preserves the exact 5s/8s wait set.
        KanSuggestion valid = CallPolicy.EvaluateSelfKan(
            Tiles.ParseCounts("234m456p6788s1111z"), null, ctx,
            opponentRiichi: false, ownRiichi: true, drawnTile: Tiles.Index("1z"));
        Assert.True(valid.Take);
        Assert.Equal(Tiles.Index("1z"), valid.Tile);

        // 222234m 456p 789s 88s: 22234m + 88s waits on 2m/5m; ankan on 2m drops the 2m wait (illegal).
        KanSuggestion illegal = CallPolicy.EvaluateSelfKan(
            Tiles.ParseCounts("222234m456p78988s"), null, ctx,
            opponentRiichi: false, ownRiichi: true, drawnTile: Tiles.Index("2m"));
        Assert.False(illegal.Take);

        // 1111222333m 45p 77s: waits are 3p/6p before and after, but 111222333m can decompose as
        // three 123m runs, so kanning 1m under riichi alters block structure and is illegal.
        KanSuggestion structureChanging = CallPolicy.EvaluateSelfKan(
            Tiles.ParseCounts("1111222333m45p77s"), null, ctx,
            opponentRiichi: false, ownRiichi: true, drawnTile: Tiles.Index("1m"));
        Assert.False(structureChanging.Take);
    }

    [Fact]
    public void SelfKan_WithoutSeenArray_DoesNotCountKanTileAsLiveWait()
    {
        // 123333m 456p 789s 55s: cutting 1m reaches 1m/4m ryanmen (7 live), whereas ankan on 3m
        // leaves 12m penchan waiting ONLY on 3m (0 live — all four 3m are in the kan).
        var ctx = new EvalContext { RemainingDraws = 30 };
        KanSuggestion deadKan = CallPolicy.EvaluateSelfKan(
            Tiles.ParseCounts("123333m456p789s55s"), null, ctx,
            opponentRiichi: false, ownRiichi: false, seen: null);
        Assert.False(deadKan.Take);
    }

    [Fact]
    public void YakuhaiPon_IntoDeadZeroLiveTenpai_IsDeclined()
    {
        // 22558m 345p 567s 55z: ponning 5z and cutting 8m waits on 2m/5m, but all copies are dead.
        var seen = new int[Tiles.TypeCount];
        seen[Tiles.Index("2m")] = 4;
        seen[Tiles.Index("5m")] = 4;
        var ctx = new EvalContext { RemainingDraws = 6 };

        Assert.False(CallPolicy.ShouldPon(
            Tiles.ParseCounts("22558m345p567s55z"), null, Tiles.Index("5z"), ctx, opponentRiichi: false, seen));
    }

    [Fact]
    public void NineTerminals_RedealsOnScattered_KeepsOnStrongKokushi()
    {
        NineTerminalsSuggestion scattered = CallPolicy.EvaluateNineTerminals(Tiles.ParseCounts("19m19p19s123z23456m"));
        NineTerminalsSuggestion kokushi = CallPolicy.EvaluateNineTerminals(Tiles.ParseCounts("19m19p19s12345z1m5p6s"));

        Assert.True(scattered.Redeal);
        Assert.False(kokushi.Redeal);
    }

    [Fact]
    public void KuitanPon_DoesNotCountTerminalDoraThatMustBeDiscarded()
    {
        // Indicators 8m (-> 9m terminal dora) and 4p (-> 5p simple dora).
        // Hand holds 9m + 5p: pre-cut dora is 2, but 9m must be discarded for tanyao leaving only 1 surviving dora.
        var ctx = new EvalContext
        {
            DoraIndicators = [Tiles.Index("8m"), Tiles.Index("4p")],
            Kuitan = true,
            RemainingDraws = 30,
        };
        Assert.False(Pon("2255889m345p456s", "2m", ctx));
    }

    [Fact]
    public void Kakan_PreservesTenpaiEv_AndDeclinesDeadWaitDegradation()
    {
        var openPon = new[] { new Meld(MeldKind.Pon, [Tiles.Index("3m"), Tiles.Index("3m"), Tiles.Index("3m")]) };
        var ctx = new EvalContext { Closed = false, Kuitan = true, RemainingDraws = 30 };

        // 223456m 456p 55s: cutting 2m gives live 4m/7m tanyao waits, whereas kakan on 3m drops into a dead 2m/5s shanpon.
        int[] degradingCounts = Tiles.ParseCounts("223456m456p55s");
        var seen = new int[Tiles.TypeCount];
        Array.Copy(degradingCounts, seen, Tiles.TypeCount);
        seen[Tiles.Index("3m")] = 4;
        seen[Tiles.Index("2m")] = 4;
        seen[Tiles.Index("5s")] = 4;

        KanSuggestion deadKakan = CallPolicy.EvaluateSelfKan(degradingCounts, openPon, ctx, opponentRiichi: false, ownRiichi: false, seen);
        Assert.False(deadKakan.Take);

        // 3456m 456p 5677s: kakan on floating 3m keeps the exact 4s/7s tanyao waits while adding kan fu/kandora.
        int[] cleanCounts = Tiles.ParseCounts("3456m456p5677s");
        KanSuggestion goodKakan = CallPolicy.EvaluateSelfKan(cleanCounts, openPon, ctx, opponentRiichi: false, ownRiichi: false);
        Assert.True(goodKakan.Take);
        Assert.False(goodKakan.IsAnkan);
        Assert.Equal(Tiles.Index("3m"), goodKakan.Tile);
    }
}
