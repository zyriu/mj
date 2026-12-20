using MahjongXiv.Engine;
using Xunit;

namespace MahjongXiv.Engine.Tests;

/// <summary>Step 9 Part A: <see cref="EvalOptions.CommonSafe"/> fold tie-break.</summary>
public class CommonSafeTests
{
    private static int I(string tile) => Tiles.Index(tile);

    // A hopeless (6-shanten) closed hand: folds against any riichi. Genbutsu candidates are 1m and 9s
    // (both in the riichi river); every other tile is live against the riichi player.
    private static readonly int[] Hand = Tiles.ParseCounts("1479m258p369s1234z");

    private static TurnDecision Decide(bool commonSafe, IReadOnlyList<int> riichiRiver, IReadOnlyList<IReadOnlyList<int>> allRivers)
        => TurnPolicy.Decide(new TurnInput
        {
            Counts14 = Hand,
            Context = new EvalContext { Closed = true, SeatWind = 1, RoundWind = 0, RemainingDraws = 30 },
            Threats = [new ThreatInfo { River = riichiRiver }],
            AllOpponentRivers = allRivers,
            Options = EvalOptions.Default with { CommonSafe = commonSafe },
        });

    // Riichi river holds both 1m and 9s; 9s is also in both quiet opponents' rivers, 1m in neither.
    private static readonly int[] RiichiRiver = [I("1m"), I("9s")];
    private static readonly IReadOnlyList<int>[] Rivers =
    [
        RiichiRiver,
        [I("9s"), I("5z")],
        [I("6z"), I("9s")],
    ];

    [Fact]
    public void FlagOn_PrefersGenbutsuThatIsAlsoSafeAgainstQuietOpponents()
    {
        TurnDecision dec = Decide(commonSafe: true, RiichiRiver, Rivers);
        Assert.True(dec.IsFold);
        Assert.Equal(I("9s"), dec.Discard);
    }

    [Fact]
    public void FlagOff_KeepsOldChoice()
    {
        // Equal danger, equal copies: the old code keeps the evaluated (value) order, where 1m comes first.
        TurnDecision dec = Decide(commonSafe: false, RiichiRiver, Rivers);
        Assert.True(dec.IsFold);
        Assert.Equal(I("1m"), dec.Discard);
    }

    [Fact]
    public void LowerExpectedLossStillBeatsMoreCommonTile()
    {
        // 1m is genbutsu (loss 0) but in no other river; 9m is live against the riichi (loss ~260) but in both
        // quiet rivers. The primary expected-loss rule picks 1m.
        int[] riichiRiver = [I("1m")];
        IReadOnlyList<int>[] rivers = [riichiRiver, [I("9m")], [I("9m")]];
        TurnDecision dec = Decide(commonSafe: true, riichiRiver, rivers);
        Assert.True(dec.IsFold);
        Assert.Equal(I("1m"), dec.Discard);
    }

    [Fact]
    public void EmptyRivers_IdenticalToFlagOff()
    {
        TurnDecision on = Decide(commonSafe: true, RiichiRiver, Array.Empty<IReadOnlyList<int>>());
        TurnDecision off = Decide(commonSafe: false, RiichiRiver, Array.Empty<IReadOnlyList<int>>());
        Assert.Equal(off.Discard, on.Discard);
        Assert.Equal(off.Reason, on.Reason);
        Assert.Equal(I("1m"), on.Discard);
    }
}
