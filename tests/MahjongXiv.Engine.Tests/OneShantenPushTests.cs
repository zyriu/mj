using MahjongXiv.Engine;
using Xunit;

namespace MahjongXiv.Engine.Tests;

/// <summary>Step 6: 1-shanten push/fold against a hard threat by placement utility (<see cref="EvalOptions.OneShantenPushEv"/>).</summary>
public class OneShantenPushTests
{
    private static readonly EvalOptions On = EvalOptions.Default with { OneShantenPushEv = true };
    private static readonly EvalOptions Off = EvalOptions.Default with { OneShantenPushEv = false };

    // Two sequences (234m, 678p), ryanmen 45m and 67s, pair 99m (genbutsu), floaters 4z and 7z.
    // Cutting 4z or 7z keeps 1-shanten; cutting 9m (the only danger-0 tile) drops to 2-shanten.
    // Dora indicator 7p makes 8p dora: riichi pinfu dora 1.
    private const string Dora1Hand = "23445m99m678p67s4z7z";

    // Same as Dora1Hand but the 4z floater is 1z, which is in the riichi river (danger 0).
    private const string Dora1HandGenbutsuFloater = "23445m99m678p67s1z7z";

    // No dora, no tanyao: the only 1-shanten cuts are the live floaters 4p and 6s.
    private const string CheapLiveMidHand = "23445m99m789p4p23s6s";

    // As CheapLiveMidHand, with the 4p floater replaced by 2p (suji of the 5p in the riichi river).
    private const string CheapSujiHand = "23445m99m789p2p23s6s";

    /// <summary>West (non-dealer) riichi river; 9m is genbutsu, 2p is replaced by 5p for the suji scenario.</summary>
    private static int[] RiichiRiver(bool fiveP) =>
        new[] { "1z", "9p", "1m", "3z", "1s", "8m", "6z", fiveP ? "5p" : "2p", "9m" }.Select(Tiles.Index).ToArray();

    /// <summary>Other players' discards: two more 4z (so 4z is a 1-live honor), one 7z, 1p, 5z.</summary>
    private static readonly int[] OtherRivers = new[] { "4z", "4z", "7z", "1p", "5z" }.Select(Tiles.Index).ToArray();

    /// <summary>Other players' discards with no 4z, so 4z is a fully live honor.</summary>
    private static readonly int[] OtherRiversLive4z = new[] { "2s", "8s", "7z", "1p", "5z" }.Select(Tiles.Index).ToArray();

    /// <summary>Self is South (non-dealer); AllScores[0] = self, index 1 = West (the riichi player).</summary>
    private static TurnInput Input(
        string hand,
        string doraIndicator,
        int remainingDraws = 46,
        int roundNumber = 0,
        int[]? scores = null,
        bool fiveP = false,
        EvalOptions? options = null,
        bool live4z = false)
    {
        scores ??= [25000, 25000, 25000, 25000];
        int[] counts = Tiles.ParseCounts(hand);
        int[] river = RiichiRiver(fiveP);
        int[] seen = (int[])counts.Clone();
        foreach (int t in river.Concat(live4z ? OtherRiversLive4z : OtherRivers))
            seen[t]++;

        return new TurnInput
        {
            Counts14 = counts,
            Seen = seen,
            Context = new EvalContext
            {
                SeatWind = 1,
                RoundWind = 0,
                Dealer = false,
                RemainingDraws = remainingDraws,
                IsQuickMatch = true,
                RoundNumber = roundNumber,
                OwnScore = scores[0],
                AllScores = scores,
                AllSeatWinds = [1, 2, 3, 0],
                DoraIndicators = [Tiles.Index(doraIndicator)],
            },
            Threats = [new ThreatInfo { River = river, IsRiichi = true, IsDealer = false, SeatWind = 2 }],
            Options = options ?? On,
        };
    }

    private static EvaluatedOption Cut(TurnDecision dec, string tile)
        => Assert.Single(dec.Alternatives!, a => a.Scored.Option.Tile == Tiles.Index(tile));

    /// <summary>Checks the Dora1Hand properties the scenarios rely on.</summary>
    private static void AssertDora1HandShape(TurnDecision dec)
    {
        EvaluatedOption honor = Cut(dec, "4z");
        Assert.Equal(1, honor.Scored.Option.Shanten);
        Assert.True(honor.Scored.Option.UkeireCount >= 12);
        Assert.InRange(honor.Scored.AvgWinPoints, 3900, 6000);
        Assert.Equal("1-live honor", honor.Danger.Tag);
        Assert.True(honor.Danger.Score > 0);

        EvaluatedOption genbutsu = Cut(dec, "9m");
        Assert.Equal(0, genbutsu.Danger.Score);
        Assert.Equal(2, genbutsu.Scored.Option.Shanten);
    }

    [Fact]
    public void NearSafeCut_DecentHand_Pushes()
    {
        TurnDecision dec = TurnPolicy.Decide(Input(Dora1Hand, "7p"));

        AssertDora1HandShape(dec);
        Assert.Equal(Tiles.Index("4z"), dec.Discard);
        Assert.False(dec.IsFold);
        Assert.StartsWith("push 1-shanten (1-live honor", dec.Reason);
        Assert.EndsWith("[U]", dec.Reason);
    }

    [Fact]
    public void DangerousCut_CheapHand_Folds()
    {
        TurnDecision dec = TurnPolicy.Decide(Input(CheapLiveMidHand, "1z"));

        EvaluatedOption[] oneShanten = dec.Alternatives!.Where(a => a.Scored.Option.Shanten == 1).ToArray();
        Assert.Equal(
            new[] { Tiles.Index("4p"), Tiles.Index("6s") }.Order(),
            oneShanten.Select(a => a.Scored.Option.Tile).Order());
        Assert.All(oneShanten, a =>
        {
            Assert.InRange(a.Scored.AvgWinPoints, 1000, 3200);
            Assert.True(a.Scored.Option.UkeireCount >= 12);
            Assert.Equal("Live mid", a.Danger.Tag);
        });

        Assert.True(dec.IsFold);
        Assert.Equal(Tiles.Index("9m"), dec.Discard);
    }

    [Fact]
    public void LateInTheHand_FoldsOrCutsDangerZero()
    {
        // No 1-live honor this time: the safest 1-shanten cut is 7z (2-live yakuhai). Pushed with 46 draws left, folded with 10.
        TurnDecision early = TurnPolicy.Decide(Input(Dora1Hand, "7p", remainingDraws: 46, live4z: true));
        TurnDecision late = TurnPolicy.Decide(Input(Dora1Hand, "7p", remainingDraws: 10, live4z: true));

        Assert.Equal("Live honor", Cut(late, "4z").Danger.Tag);
        EvaluatedOption honor = Cut(late, "7z");
        Assert.Equal(1, honor.Scored.Option.Shanten);
        Assert.Equal("2-live yakuhai", honor.Danger.Tag);
        Assert.InRange(honor.Danger.DealInProbability, 0.0, 0.12);
        Assert.Equal(2, Cut(late, "9m").Scored.Option.Shanten);

        Assert.False(early.IsFold);
        Assert.Equal(Tiles.Index("7z"), early.Discard);

        Assert.True(late.IsFold || late.DiscardDanger == 0, late.Reason);
    }

    [Fact]
    public void LastHand_LeaderTheRiichiPlayerCanOvertake_Folds()
    {
        // 10,000 ahead of the riichi player (West, 2nd): dealing in costs 1st place, winning gains little.
        TurnDecision dec = TurnPolicy.Decide(Input(Dora1Hand, "7p", roundNumber: 3, scores: [35000, 25000, 20000, 20000]));

        AssertDora1HandShape(dec);
        Assert.True(dec.IsFold);
        Assert.Equal(Tiles.Index("9m"), dec.Discard);
    }

    [Fact]
    public void LastHand_FourthPlace_CheapSujiCut_Pushes()
    {
        // 3,000 behind 3rd (North): any win of this hand passes it.
        TurnDecision dec = TurnPolicy.Decide(Input(CheapSujiHand, "1z", roundNumber: 3, scores: [20000, 30000, 23000, 27000], fiveP: true));

        EvaluatedOption suji = Cut(dec, "2p");
        Assert.Equal(1, suji.Scored.Option.Shanten);
        Assert.Equal("Suji", suji.Danger.Tag);
        Assert.InRange(suji.Scored.AvgWinPoints, 3000, 3900);

        Assert.Equal(Tiles.Index("2p"), dec.Discard);
        Assert.False(dec.IsFold);
        Assert.EndsWith("[U]", dec.Reason);
    }

    [Fact]
    public void FlagOff_NearSafeDecentHand_Folds()
    {
        // Documents the old rule: below 7,600 points a 1-shanten folds unless a cut has danger 0.
        TurnDecision dec = TurnPolicy.Decide(Input(Dora1Hand, "7p", options: Off));

        AssertDora1HandShape(dec);
        Assert.True(dec.IsFold);
        Assert.Equal(Tiles.Index("9m"), dec.Discard);
        Assert.StartsWith("fold 1-shanten vs riichi", dec.Reason);
    }

    [Fact]
    public void DangerZeroOneShantenCut_StillPreferred()
    {
        TurnDecision dec = TurnPolicy.Decide(Input(Dora1HandGenbutsuFloater, "7p"));

        EvaluatedOption genbutsu = Cut(dec, "1z");
        Assert.Equal(1, genbutsu.Scored.Option.Shanten);
        Assert.Equal(0, genbutsu.Danger.Score);

        Assert.Equal(Tiles.Index("1z"), dec.Discard);
        Assert.False(dec.IsFold);
        Assert.StartsWith("safe 1-shanten", dec.Reason);
    }
}
