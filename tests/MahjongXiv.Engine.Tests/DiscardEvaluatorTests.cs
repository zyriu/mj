using MahjongXiv.Engine;
using Xunit;

namespace MahjongXiv.Engine.Tests;

public class DiscardEvaluatorTests
{
    private static List<ScoredDiscard> Rank(string notation, EvalContext ctx, IReadOnlyList<Meld>? melds = null)
        => DiscardEvaluator.Rank(Tiles.ParseCounts(notation), melds, seen: null, ctx);

    private static ScoredDiscard Cut(List<ScoredDiscard> ranked, string tile)
        => ranked.First(r => r.Option.Tile == Tiles.Index(tile));

    [Fact]
    public void OneShanten_KeepsTheHonorsThatMakeValuableTankiWaits()
    {
        // 234m 678p 4567s 7s + lone East, West, White, sitting East with White as dora. All three
        // honor cuts leave the same acceptance, so one-step ranking cannot tell them apart. Looking
        // ahead to the tenpai: a tanki on East (double wind) or White (dora + dragon) pays far more
        // than one on West, so West is the cut.
        var ctx = new EvalContext { DoraIndicators = new[] { Tiles.Index("7z") } };
        var ranked = Rank("234m678p45677s135z", ctx);

        Assert.Equal(1, ranked[0].Option.Shanten);
        Assert.Equal(Tiles.Index("3z"), ranked[0].Option.Tile);
    }

    [Fact]
    public void ShantenStillDominatesValue()
    {
        var ranked = Rank("23455m234p234567s", new EvalContext());
        Assert.Equal(0, ranked[0].Option.Shanten);
        for (int i = 1; i < ranked.Count; i++)
            Assert.True(ranked[i - 1].Option.Shanten <= ranked[i].Option.Shanten);
    }

    [Fact]
    public void TenpaiValue_CountsDoraHeldInTheWinningHand()
    {
        // Indicator 1m makes 2m dora. Cutting 5m keeps the 2m (dora in every win, twice on a 2m
        // win); cutting 2m only sees dora when the 2m itself is won, so the dora-keeping cut gains
        // more from the indicator. (Cutting 2m can still rank higher overall — its 2m win carries
        // pinfu + sanshoku — which is exactly the point of valuing whole hands, not lone tiles.)
        var plain = new EvalContext();
        var dora = new EvalContext { DoraIndicators = new[] { Tiles.Index("1m") } };

        long cut5mPlain = Cut(Rank("23455m234p234567s", plain), "5m").Value;
        long cut5mDora = Cut(Rank("23455m234p234567s", dora), "5m").Value;
        long cut2mPlain = Cut(Rank("23455m234p234567s", plain), "2m").Value;
        long cut2mDora = Cut(Rank("23455m234p234567s", dora), "2m").Value;

        Assert.True(cut5mDora > cut5mPlain);
        Assert.True(cut5mDora - cut5mPlain > cut2mDora - cut2mPlain);
    }

    [Fact]
    public void OpenYakulessWait_IsWorthZero_ClosedSameShapeIsNot()
    {
        // 23455m 234p 567s + open chii 789m: every tenpai cut leaves a wait with no yaku (the 9m
        // kills tanyao), which can never win — value 0. Fully concealed, riichi makes it live.
        var openMelds = new[]
        {
            new Meld(MeldKind.Chii, new[] { Tiles.Index("7m"), Tiles.Index("8m"), Tiles.Index("9m") }),
        };
        var openRanked = Rank("23455m234p567s", new EvalContext { Closed = false }, openMelds);
        Assert.Equal(0, openRanked.First(r => r.Option.Shanten == 0).Value);

        var closedRanked = Rank("23455789m234p567s", new EvalContext());
        Assert.True(closedRanked.First(r => r.Option.Shanten == 0).Value > 0);
    }

    [Fact]
    public void DealerWinsAreWorthMore()
    {
        long nonDealer = Rank("23455m234p234567s", new EvalContext()).First(r => r.Option.Shanten == 0).Value;
        long dealer = Rank("23455m234p234567s", new EvalContext { Dealer = true }).First(r => r.Option.Shanten == 0).Value;
        Assert.True(dealer > nonDealer);
    }

    [Fact]
    public void Progress_AddsHeldDoraToNonTenpaiCuts()
    {
        // Cutting one 4z stays 1-shanten and keeps the other; with indicator 3z that kept 4z is
        // a dora worth one DoraWeight of held value.
        var plain = new EvalContext();
        var dora = new EvalContext { DoraIndicators = new[] { Tiles.Index("3z") } };

        ScoredDiscard cut4zPlain = Cut(Rank("234m5678p23488s44z", plain), "4z");
        ScoredDiscard cut4zDora = Cut(Rank("234m5678p23488s44z", dora), "4z");

        Assert.Equal(1, cut4zPlain.Option.Shanten);
        Assert.Equal(cut4zPlain.Value + 40, cut4zDora.Value);
    }

    [Fact]
    public void AkaIsOnlyLostWhenNoPlainCopyRemains()
    {
        // Single red 5p in hand: cutting the 5p loses the aka (no value change vs no-aka context);
        // cutting anything else keeps it (+1 aka of held value at 1-shanten).
        var aka = new int[Tiles.TypeCount];
        aka[Tiles.Index("5p")] = 1;
        var withAka = new EvalContext { AkaByType = aka };
        var without = new EvalContext();

        const string hand = "234m5678p23488s44z";
        long cut5pAka = Cut(Rank(hand, withAka), "5p").Value;
        long cut5pPlain = Cut(Rank(hand, without), "5p").Value;
        long cut4zAka = Cut(Rank(hand, withAka), "4z").Value;
        long cut4zPlain = Cut(Rank(hand, without), "4z").Value;

        Assert.Equal(cut5pPlain, cut5pAka);          // aka went with the discard
        Assert.Equal(cut4zPlain + 40, cut4zAka);     // aka kept: one dora of held value
    }

    [Fact]
    public void MeldAka_CountsInOpenTenpaiEv_AndSurvivesPlainFiveDiscard()
    {
        // Open pon of 5p containing red 5p (MeldAka = 1); concealed 234m 5p 234s 67s 88s (11 tiles).
        // Cutting plain 5p reaches tanyao tenpai (5s/8s) and must still score the melded red 5p.
        var melds = new[] { new Meld(MeldKind.Pon, [Tiles.Index("5p"), Tiles.Index("5p"), Tiles.Index("5p")]) };
        var noMeldAka = new EvalContext { Closed = false, Kuitan = true, MeldAka = 0 };
        var withMeldAka = new EvalContext { Closed = false, Kuitan = true, MeldAka = 1 };

        long plainVal = Cut(Rank("234m5p2346788s", noMeldAka, melds), "5p").Value;
        long akaVal = Cut(Rank("234m5p2346788s", withMeldAka, melds), "5p").Value;

        Assert.True(akaVal > plainVal);
    }

    [Fact]
    public void TwoShanten_ShapeLookahead_DoesNotDumpDoraForMinorUkeireGain()
    {
        // Indicator 1p -> 2p is dora. Hand is 2-shanten (123m + 78m + 56p + 13s + 44z + floating 2p dora + floating 8s).
        // Proper shanten-scaled ShapeReference must keep the 2p dora rather than dumping it for 1 extra ukeire tile.
        var ctx = new EvalContext { DoraIndicators = [Tiles.Index("1p")], RemainingDraws = 50 };
        var ranked = Rank("12378m256p138s44z", ctx);

        Assert.Equal(2, ranked[0].Option.Shanten);
        Assert.NotEqual(Tiles.Index("2p"), ranked[0].Option.Tile);
    }

    [Fact]
    public void OneShanten_PrefersCleanTenpaiPathOverFuritenPath()
    {
        // Symmetric 6-block 1-shanten: 888m + 888s + 22z + three symmetric ryanmens (45m, 45p, 45s = 14 tiles).
        // Must cut from one ryanmen; with 3m in OwnRiver, 45m leads to a furiten 3m/6m wait -> must cut 4m or 5m.
        int[] counts14 = Tiles.ParseCounts("45888m45p45888s22z");
        var ctx = new EvalContext { Closed = true, SeatWind = 1, RoundWind = 0, RemainingDraws = 30 };

        List<ScoredDiscard> ranked = DiscardEvaluator.Rank(counts14, null, null, ctx, EvalOptions.Default, ownRiver: [Tiles.Index("3m")]);
        int top = ranked[0].Option.Tile;
        Assert.True(top == Tiles.Index("4m") || top == Tiles.Index("5m"),
            $"Expected cutting furiten 45m block, got {Tiles.Name(top)}");
    }
}
