using MahjongXiv.Engine;
using Xunit;

namespace MahjongXiv.Engine.Tests;

/// <summary>Step 5: tenpai push/fold and riichi/dama priced in placement utility (<see cref="EvalOptions.PlacementEv"/>).</summary>
public class PlacementEvTests
{
    private static readonly EvalOptions On = EvalOptions.Default with { PlacementEv = true };
    private static readonly EvalOptions Off = EvalOptions.Default with { PlacementEv = false };

    /// <summary>The uncontested riichi/dama half has its own flag.</summary>
    private static readonly EvalOptions RiichiOn = EvalOptions.Default with { PlacementRiichi = true };

    /// <summary>Quick match, self is South (non-dealer) unless told otherwise; AllScores[0] = self.</summary>
    private static EvalContext Ctx(int roundNumber, int[] scores, int remainingDraws = 30) => new()
    {
        Closed = true,
        SeatWind = 1,
        Dealer = false,
        RoundWind = 0,
        RemainingDraws = remainingDraws,
        IsQuickMatch = true,
        RoundNumber = roundNumber,
        OwnScore = scores[0],
        AllScores = scores,
        AllSeatWinds = [1, 2, 3, 0],
    };

    /// <summary>Non-dealer (West) riichi; 1z / 9p / 1m are its genbutsu.</summary>
    private static ThreatInfo WestRiichi() => new()
    {
        River = [Tiles.Index("1z"), Tiles.Index("9p"), Tiles.Index("1m")],
        IsRiichi = true,
        IsDealer = false,
        SeatWind = 2,
    };

    // Closed tanyao pinfu ryanmen 4s-7s after cutting 1z: dama 2,000, riichi average 6,213.
    private const string TanyaoPinfu = "234567m234p5688s1z";

    // Only tenpai cut is the live middle 5m: pinfu 5s-8s, dama 1,000, riichi average ~3,600.
    private const string CheapPinfu = "3455m567p23467s99s";

    [Fact]
    public void LastHand_FirstPlaceBigLead_NoThreat_StaysDama()
    {
        var input = new TurnInput
        {
            Counts14 = Tiles.ParseCounts(TanyaoPinfu),
            Context = Ctx(3, [40000, 28000, 18000, 14000]),
            Options = RiichiOn,
        };

        TurnDecision dec = TurnPolicy.Decide(input);

        Assert.Equal(Tiles.Index("1z"), dec.Discard);
        Assert.False(dec.DeclareRiichi);
        Assert.True(dec.IsDama);
        Assert.EndsWith("(dama)", dec.Reason);

        // Without the score-aware rule ladder the points path riichis here; the utility path alone keeps dama.
        TurnDecision ladderOff = TurnPolicy.Decide(input with { Options = Off with { ScoreAwareness = false } });
        TurnDecision utilityOnly = TurnPolicy.Decide(input with { Options = RiichiOn with { ScoreAwareness = false } });
        Assert.True(ladderOff.DeclareRiichi);
        Assert.False(utilityOnly.DeclareRiichi);
        Assert.True(utilityOnly.IsDama);
    }

    [Fact]
    public void LastHand_FourthPlace_CheapDamaExpensiveRiichi_DeclaresRiichi()
    {
        TurnDecision dec = TurnPolicy.Decide(new TurnInput
        {
            Counts14 = Tiles.ParseCounts(TanyaoPinfu),
            Context = Ctx(3, [17000, 23000, 28000, 32000]),
            Options = RiichiOn,
        });

        EvaluatedOption cut = Assert.Single(dec.Alternatives!, a => a.Scored.Option.Shanten == 0);
        Assert.Equal(2000, cut.Scored.Tenpai!.Value.DamaAvgPoints);
        Assert.True(cut.Scored.Tenpai!.Value.AvgPoints > 6000);

        Assert.Equal(Tiles.Index("1z"), dec.Discard);
        Assert.True(dec.DeclareRiichi);
        Assert.False(dec.IsDama);
        Assert.EndsWith("+ riichi", dec.Reason);
    }

    [Fact]
    public void LastHand_FourthPlace_VsRiichi_PushesDangerousLiveMiddle()
    {
        // Cutting 5m (Half-suji, danger 40) reaches a riichi-only 3s kanchan; it is the only tenpai cut.
        TurnDecision dec = TurnPolicy.Decide(new TurnInput
        {
            Counts14 = Tiles.ParseCounts("1235m789p24888s11z"),
            Context = Ctx(3, [20000, 23000, 27000, 30000]),
            Threats = [WestRiichi()],
            Options = On,
        });

        Assert.Single(dec.Alternatives!, a => a.Scored.Option.Shanten == 0);
        Assert.Equal(Tiles.Index("5m"), dec.Discard);
        Assert.False(dec.IsFold);
        Assert.True(dec.DiscardDanger > 12);
        Assert.StartsWith("push tenpai vs riichi", dec.Reason);
        Assert.EndsWith("[U]", dec.Reason);
    }

    [Fact]
    public void LastHand_FirstPlaceLead_VsRiichi_PushesCheapTenpaiSilently()
    {
        // Winning anything ends the match in 1st, so the good-wait hand is pushed, but without paying a stick
        // and locking the hand: the points path chases with riichi, the utility path stays dama.
        var input = new TurnInput
        {
            Counts14 = Tiles.ParseCounts(CheapPinfu),
            Context = Ctx(3, [36000, 26000, 20000, 18000]),
            Threats = [WestRiichi()],
            RiichiAvailable = true,
            Options = On,
        };

        TurnDecision dec = TurnPolicy.Decide(input);

        EvaluatedOption cut = Assert.Single(dec.Alternatives!, a => a.Scored.Option.Shanten == 0);
        Assert.Equal(Tiles.Index("5m"), cut.Scored.Option.Tile);
        Assert.Equal(1000, cut.Scored.Tenpai!.Value.DamaAvgPoints);
        Assert.Equal("Live mid", cut.Danger.Tag);

        Assert.False(dec.IsFold);
        Assert.Equal(Tiles.Index("5m"), dec.Discard);
        Assert.False(dec.DeclareRiichi);
        Assert.EndsWith("[U]", dec.Reason);

        Assert.True(TurnPolicy.Decide(input with { Options = Off }).DeclareRiichi);
    }

    [Fact]
    public void LastHand_FirstPlace_VsRiichi_BadWait_FoldsWithSafeLead_PushesWhenThreatOvertakesAnyway()
    {
        // Riichi-only 3s kanchan behind a dangerous live middle cut; West (index 1) is the riichi player.
        TurnInput Input(int[] scores, EvalOptions options) => new()
        {
            Counts14 = Tiles.ParseCounts("1235m789p24888s11z"),
            Context = Ctx(3, scores),
            Threats = [WestRiichi()],
            RiichiAvailable = true,
            Options = options,
        };

        // 10,000 ahead: only a deal-in (or a big self-draw) costs 1st, so fold.
        TurnDecision safeLead = TurnPolicy.Decide(Input([36000, 26000, 20000, 18000], On));
        Assert.True(safeLead.IsFold);
        Assert.StartsWith("fold weak tenpai vs riichi", safeLead.Reason);
        Assert.EndsWith("[U]", safeLead.Reason);

        // 2,000 ahead: almost any win by the riichi player takes 1st, so folding protects nothing. Push.
        int[] thin = [31000, 29000, 22000, 18000];
        TurnDecision thinLead = TurnPolicy.Decide(Input(thin, On));
        Assert.False(thinLead.IsFold);
        Assert.Equal(Tiles.Index("5m"), thinLead.Discard);
        Assert.EndsWith("[U]", thinLead.Reason);

        // The points path folds both.
        Assert.True(TurnPolicy.Decide(Input(thin, Off)).IsFold);
    }

    [Fact]
    public void Otherwise_IsBelowNeutralForLeader_AndAboveForLastPlace()
    {
        PlacementEval leader = PlacementEval.Create(Ctx(3, [31000, 29000, 22000, 18000]));
        Assert.Equal(30.0, leader.Neutral);
        Assert.True(leader.Otherwise < leader.Neutral - 5);
        Assert.Equal(leader.Neutral - leader.Otherwise, leader.BaselineShift, 12);

        PlacementEval last = PlacementEval.Create(Ctx(3, [18000, 19000, 30000, 33000]));
        Assert.Equal(-30.0, last.Neutral);
        Assert.True(last.Otherwise > last.Neutral);
    }

    [Fact]
    public void FirstHand_EqualScores_VsRiichi_SamePushFoldAsPointsPath()
    {
        var input = new TurnInput
        {
            Counts14 = Tiles.ParseCounts(CheapPinfu),
            Context = Ctx(0, [25000, 25000, 25000, 25000]),
            Threats = [WestRiichi()],
            Options = On,
        };

        TurnDecision off = TurnPolicy.Decide(input with { Options = Off });
        TurnDecision on = TurnPolicy.Decide(input);

        // Flag off pushes 5m with chasing riichi.
        Assert.False(off.IsFold);
        Assert.Equal(Tiles.Index("5m"), off.Discard);
        Assert.DoesNotContain("[U]", off.Reason);

        Assert.Equal(off.IsFold, on.IsFold);
        Assert.Equal(off.Discard, on.Discard);
        Assert.EndsWith("[U]", on.Reason);
    }

    [Fact]
    public void FlagOff_ExistingThreatScenarios_Unchanged()
    {
        // TurnPolicyTests.SmartPushFold_FoldsCheapBadWaitIntoDealerRiichiWhenCuttingLiveMiddle
        TurnDecision a = TurnPolicy.Decide(new TurnInput
        {
            Counts14 = Tiles.ParseCounts("1235m789p24888s11z"),
            Context = new EvalContext { Closed = true, SeatWind = 1, RoundWind = 1, RemainingDraws = 16 },
            Threats = [new ThreatInfo { River = [Tiles.Index("1z")], IsDealer = true }],
            RiichiAvailable = true,
            Options = Off,
        });
        Assert.Equal(Tiles.Index("1z"), a.Discard);
        Assert.False(a.DeclareRiichi);
        Assert.True(a.IsFold);
        Assert.DoesNotContain("[U]", a.Reason);

        // TurnPolicyTests.SmartPushFold_PushesManganRyanmenTenpai_AndPrefersSaferEquivalentCut
        TurnDecision b = TurnPolicy.Decide(new TurnInput
        {
            Counts14 = Tiles.ParseCounts("5678m234555p5688s"),
            Context = new EvalContext { Closed = true, DoraIndicators = [Tiles.Index("4p")], RemainingDraws = 32 },
            Threats = [new ThreatInfo { River = [Tiles.Index("8s")], IsDealer = false }],
            RiichiAvailable = true,
            Options = Off,
        });
        Assert.Equal(Tiles.Index("8m"), b.Discard);
        Assert.True(b.DeclareRiichi); // recorded from the flag-off engine: chasing riichi on the mangan ryanmen
        Assert.False(b.IsFold);
        Assert.DoesNotContain("[U]", b.Reason);

        // TurnPolicyTests.ChasingRiichi_SafeCutOnWeakBadWait_StaysDamaInsteadOfSuicideLock
        TurnDecision c = TurnPolicy.Decide(new TurnInput
        {
            Counts14 = Tiles.ParseCounts("234m567p24789s155z"),
            Context = new EvalContext { Closed = true, SeatWind = 1, RoundWind = 0, RemainingDraws = 32 },
            Threats =
            [
                new ThreatInfo
                {
                    River = [Tiles.Index("1z"), Tiles.Index("9p"), Tiles.Index("1m")],
                    IsRiichi = true,
                    IsDealer = true,
                    IsIppatsuTurn = true,
                },
            ],
            RiichiAvailable = true,
            Options = Off,
        });
        Assert.Equal(Tiles.Index("1z"), c.Discard);
        Assert.False(c.DeclareRiichi);
        Assert.False(c.IsFold);
        Assert.DoesNotContain("[U]", c.Reason);
    }

    [Theory]
    [InlineData(TanyaoPinfu, new[] { 17000, 23000, 28000, 32000 })]
    [InlineData(TanyaoPinfu, new[] { 40000, 28000, 18000, 14000 })]
    [InlineData("234567m24p5688s1z", new[] { 30000, 25000, 25000, 20000 })]
    [InlineData("1235m789p24888s11z", new[] { 20000, 23000, 27000, 30000 })]
    public void MidMatch_UncontestedRiichiDecision_SameWithFlagOnAndOff(string hand, int[] scores)
    {
        var input = new TurnInput { Counts14 = Tiles.ParseCounts(hand), Context = Ctx(1, scores) };
        Assert.False(input.Context.IsLateMatch);

        TurnDecision off = TurnPolicy.Decide(input with { Options = Off });
        TurnDecision on = TurnPolicy.Decide(input with { Options = RiichiOn with { PlacementEv = true } });

        Assert.Equal(off.Discard, on.Discard);
        Assert.Equal(off.DeclareRiichi, on.DeclareRiichi);
        Assert.Equal(off.IsDama, on.IsDama);
        Assert.Equal(off.Reason, on.Reason);
    }
}
