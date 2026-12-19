using MahjongXiv.Engine;
using Xunit;

namespace MahjongXiv.Engine.Tests;

public class TurnPolicyTests
{
    [Fact]
    public void ExactFuriten_CatchesDeadZeroRemainingWaitInOwnRiver()
    {
        // 234m 567m 234p 56s + 88s + 9p (discarding 9p waits on 4s and 7s).
        // Mark all 4 copies of 4s as seen AND put 4s in OwnRiver: still furiten even though 4s has 0 remaining!
        int[] counts14 = Tiles.ParseCounts("234567m2349p5688s");
        var seen = new int[Tiles.TypeCount];
        Array.Copy(counts14, seen, Tiles.TypeCount);
        seen[Tiles.Index("4s")] = 4;

        Assert.True(TurnPolicy.IsFuriten(counts14, Tiles.Index("9p"), meldCount: 0, [Tiles.Index("4s")]));

        TurnDecision dec = TurnPolicy.Decide(new TurnInput
        {
            Counts14 = counts14,
            Seen = seen,
            Context = new EvalContext { Closed = true, RemainingDraws = 25 },
            OwnRiver = [Tiles.Index("4s")],
        });
        EvaluatedOption cut9p = Assert.Single(dec.Alternatives!, a => a.Scored.Option.Tile == Tiles.Index("9p"));
        Assert.True(cut9p.IsFuriten);
    }

    [Fact]
    public void IsFuriten_CatchesSelfInflictedFuritenFromYakulessCompleteHand()
    {
        // Open pon 5p, concealed 123m 456p 678s 44s (complete without yaku after drawing 1m onto 23m).
        // Cutting 1m places a wait into our own river immediately, making the hand furiten even with an empty prior river.
        int[] counts14 = Tiles.ParseCounts("123m456p67844s");
        Assert.True(TurnPolicy.IsFuriten(counts14, Tiles.Index("1m"), meldCount: 1, Array.Empty<int>()));
    }

    [Fact]
    public void SmartDama_KeepsDamaOnYakuman()
    {
        // Daisangen / Suuankou tenpai (closed): 555z 666z 777z 222m + 3p + 4p (cut 4p -> 3p tanki yakuman)
        int[] counts14 = Tiles.ParseCounts("222m34p555666777z");
        TurnDecision dec = TurnPolicy.Decide(new TurnInput
        {
            Counts14 = counts14,
            Context = new EvalContext { Closed = true, RemainingDraws = 30 },
            RiichiAvailable = true,
        });

        Assert.False(dec.DeclareRiichi);
        Assert.True(dec.IsDama);
    }

    [Fact]
    public void SmartDama_KeepsDamaOnHanemanClosedTenpai()
    {
        // Closed chinitsu (6 han = haneman 12,000 dama): 11123456789m + 44m + 1z -> cut 1z for pure chinitsu tenpai
        int[] counts14 = Tiles.ParseCounts("1112344456789m1z");
        TurnDecision dec = TurnPolicy.Decide(new TurnInput
        {
            Counts14 = counts14,
            Context = new EvalContext { Closed = true, RemainingDraws = 30 },
            RiichiAvailable = true,
        });

        Assert.Equal(Tiles.Index("1z"), dec.Discard);
        Assert.False(dec.DeclareRiichi);
        Assert.True(dec.IsDama);
    }

    [Fact]
    public void SmartPushFold_FoldsYakulessOpenTenpaiAgainstRiichi()
    {
        // Open chii 789m kills tanyao; tenpai cut 5m has 0 value while 1z is genbutsu against opponent riichi.
        var melds = new[] { new Meld(MeldKind.Chii, [Tiles.Index("7m"), Tiles.Index("8m"), Tiles.Index("9m")]) };
        int[] counts14 = Tiles.ParseCounts("2345m234p56s11z"); // wait: 11 tiles = 14 - 3*1
        var threat = new ThreatInfo
        {
            River = [Tiles.Index("1z")],
            IsDealer = true,
        };

        TurnDecision dec = TurnPolicy.Decide(new TurnInput
        {
            Counts14 = counts14,
            Melds = melds,
            Context = new EvalContext { Closed = false, SeatWind = 1, RoundWind = 1, RemainingDraws = 25 },
            Threats = [threat],
        });

        Assert.True(dec.IsFold);
        Assert.Equal(Tiles.Index("1z"), dec.Discard);
    }

    [Fact]
    public void SmartPushFold_FoldsCheapBadWaitIntoDealerRiichiWhenCuttingLiveMiddle()
    {
        // 123m + 789p + 24s + 888s + 11z + 5m (14 tiles): cutting 5m reaches kanchan 3s tenpai (1 han riichi only).
        // Dealer opponent has 1z as genbutsu; 5m is a live middle tile into dealer riichi -> fold with 1z!
        int[] counts14 = Tiles.ParseCounts("1235m789p24888s11z");
        var threat = new ThreatInfo
        {
            River = [Tiles.Index("1z")],
            IsDealer = true,
        };

        TurnDecision dec = TurnPolicy.Decide(new TurnInput
        {
            Counts14 = counts14,
            Context = new EvalContext { Closed = true, SeatWind = 1, RoundWind = 1, RemainingDraws = 16 },
            Threats = [threat],
            RiichiAvailable = true,
        });

        Assert.True(dec.IsFold);
        Assert.Equal(Tiles.Index("1z"), dec.Discard);
    }

    [Fact]
    public void SmartPushFold_PushesManganRyanmenTenpai_AndPrefersSaferEquivalentCut()
    {
        // 5678m 234p 555p 5688s (dora indicator 4p -> 3 dora 5p = mangan+ ryanmen 4s/7s!).
        // Both cutting 5m and cutting 8m give the exact same mangan ryanmen, while 8s is genbutsu.
        // Policy must push (not fold with 8s) AND choose the safer 8m over live middle 5m!
        int[] counts14 = Tiles.ParseCounts("5678m234555p5688s");
        var threat = new ThreatInfo
        {
            River = [Tiles.Index("8s")],
            IsDealer = false,
        };

        TurnDecision dec = TurnPolicy.Decide(new TurnInput
        {
            Counts14 = counts14,
            Context = new EvalContext
            {
                Closed = true,
                DoraIndicators = [Tiles.Index("4p")],
                RemainingDraws = 32,
            },
            Threats = [threat],
            RiichiAvailable = true,
        });

        Assert.False(dec.IsFold);
        Assert.Equal(Tiles.Index("8m"), dec.Discard);
    }

    [Fact]
    public void AnalyzeTenpai_WithoutAssumeRiichi_ReportsYakulessClosedHandAsTsumoOnly()
    {
        // Closed penchan wait 12m + 456m 789p 234s 55s (waits on 3m only: yakuless dama, wins by MenzenTsumo only).
        int[] hand13 = Tiles.ParseCounts("12456m789p23455s");
        Acceptance acc = UkeireCalculator.Accept(hand13);
        TenpaiSummary dama = DiscardEvaluator.AnalyzeTenpai(hand13, Array.Empty<Meld>(), acc.Tiles, 0, new EvalContext { Closed = true }, assumeRiichi: false);

        WaitDetail w = Assert.Single(dama.Waits);
        Assert.Equal(0, w.RonPoints);
        Assert.True(w.TsumoPoints > 0);
        Assert.Equal(1, w.TotalHan); // MenzenTsumo only, NOT 2 han with fake Riichi
        Assert.Equal(w.TsumoPoints, dama.DamaTsumoAvgPoints);
    }

    [Fact]
    public void SmartPushFold_WhenRiichiUnavailable_FoldsYakulessTsumoOnlyTenpaiIntoDealerRiichi()
    {
        // 123m 789p 24s 888s 11z + 5m with 2 dora (indicators 1m, 6p -> 2m and 7p = 2 dora).
        // With RiichiAvailable = true, riichi + 2 dora (3h 40f ron / 4h mangan tsumo) pushes 5m;
        // with RiichiAvailable = false (< 1000 points), it is a tsumo-only 3h hand and must fold genbutsu 1z.
        int[] counts14 = Tiles.ParseCounts("1235m789p24888s11z");
        var threat = new ThreatInfo
        {
            River = [Tiles.Index("1z")],
            IsDealer = true,
        };
        var ctx = new EvalContext
        {
            Closed = true,
            SeatWind = 1,
            RoundWind = 1,
            DoraIndicators = [Tiles.Index("1m"), Tiles.Index("6p")],
            RemainingDraws = 16,
        };

        TurnDecision withRiichi = TurnPolicy.Decide(new TurnInput
        {
            Counts14 = counts14,
            Context = ctx,
            Threats = [threat],
            RiichiAvailable = true,
        });
        TurnDecision withoutRiichi = TurnPolicy.Decide(new TurnInput
        {
            Counts14 = counts14,
            Context = ctx,
            Threats = [threat],
            RiichiAvailable = false,
        });

        Assert.False(withRiichi.IsFold);
        Assert.True(withoutRiichi.IsFold);
        Assert.Equal(Tiles.Index("1z"), withoutRiichi.Discard);
    }

    [Fact]
    public void SmartPushFold_KeepsSafeFuritenKeitenNearExhaustiveDraw()
    {
        // Open chii 789m kills tanyao; cutting genbutsu 5m reaches yakuless 4s/7s keiten (furiten via 4s in OwnRiver).
        // Furiten still qualifies for exhaustive-draw tenpai payments, so with <= 8 draws left it must hold safe keiten.
        var melds = new[] { new Meld(MeldKind.Chii, [Tiles.Index("7m"), Tiles.Index("8m"), Tiles.Index("9m")]) };
        int[] counts14 = Tiles.ParseCounts("2345m234p56s11z");
        var threat = new ThreatInfo
        {
            River = [Tiles.Index("5m")],
            IsDealer = true,
        };

        TurnDecision dec = TurnPolicy.Decide(new TurnInput
        {
            Counts14 = counts14,
            Melds = melds,
            Context = new EvalContext { Closed = false, SeatWind = 1, RoundWind = 1, RemainingDraws = 6 },
            Threats = [threat],
            OwnRiver = [Tiles.Index("4s")],
        });

        Assert.False(dec.IsFold);
        Assert.False(dec.DeclareRiichi);
        Assert.Equal(Tiles.Index("5m"), dec.Discard);
    }

    [Fact]
    public void ChasingRiichi_SafeCutOnWeakBadWait_StaysDamaInsteadOfSuicideLock()
    {
        // 234m 567p 789s 24s 55z + 1z (cutting genbutsu 1z reaches 3s kanchan tenpai, 1-han yakuless dama vs Dealer Riichi).
        // Must cut safe 1z without locking into a suicidal chasing riichi on a weak kanchan into Dealer Riichi.
        int[] counts14 = Tiles.ParseCounts("234m567p24789s155z");
        var threat = new ThreatInfo
        {
            River = [Tiles.Index("1z"), Tiles.Index("9p"), Tiles.Index("1m")],
            IsRiichi = true,
            IsDealer = true,
            IsIppatsuTurn = true,
        };

        TurnDecision dec = TurnPolicy.Decide(new TurnInput
        {
            Counts14 = counts14,
            Context = new EvalContext { Closed = true, SeatWind = 1, RoundWind = 0, RemainingDraws = 32 },
            Threats = [threat],
            RiichiAvailable = true,
            // Pins the points-based path. With PlacementEv (default since the Step 6 review) the engine
            // declares the chasing riichi here; whether that is right is an open item for the final review.
            Options = EvalOptions.Default with { PlacementEv = false },
        });

        Assert.Equal(Tiles.Index("1z"), dec.Discard);
        Assert.False(dec.DeclareRiichi);
    }

    [Fact]
    public void AllLastFirstPlace_KeepsDamaWithYakuToProtectLead()
    {
        // Closed tanyao pinfu ryanmen tenpai (234567m 234p 56s 88s + 1z) in All-Last 1st place up 8,000 pts.
        int[] counts14 = Tiles.ParseCounts("234567m234p5688s1z");
        TurnDecision dec = TurnPolicy.Decide(new TurnInput
        {
            Counts14 = counts14,
            Context = new EvalContext
            {
                Closed = true,
                RemainingDraws = 34,
                IsQuickMatch = true,
                RoundNumber = 3,
                OwnScore = 34000,
                AllScores = [34000, 26000, 22000, 18000],
            },
            RiichiAvailable = true,
        });

        Assert.Equal(Tiles.Index("1z"), dec.Discard);
        Assert.False(dec.DeclareRiichi);
        Assert.True(dec.IsDama);
    }

    [Fact]
    public void HardOpenFlushThreat_FoldsTwoShantenHand()
    {
        // 2-shanten junk hand facing an obvious 2-meld pinzu flush opponent whose river has 1z genbutsu.
        int[] counts14 = Tiles.ParseCounts("137m458p249s1367z2m");
        var flushThreat = new ThreatInfo
        {
            IsRiichi = false,
            OpenMeldCount = 2,
            MeldTiles = [Tiles.Index("2p"), Tiles.Index("3p"), Tiles.Index("4p"), Tiles.Index("6p"), Tiles.Index("7p"), Tiles.Index("8p")],
            River = [Tiles.Index("1z"), Tiles.Index("1m"), Tiles.Index("8m"), Tiles.Index("2s"), Tiles.Index("9s")],
        };

        TurnDecision dec = TurnPolicy.Decide(new TurnInput
        {
            Counts14 = counts14,
            Context = new EvalContext { Closed = true, SeatWind = 1, RoundWind = 0, RemainingDraws = 26 },
            Threats = [flushThreat],
        });

        Assert.True(dec.IsFold);
        Assert.Equal(Tiles.Index("1z"), dec.Discard);
    }
}
