namespace MahjongXiv.Engine;

/// <summary>
/// Per-decision placement helper: maps an <see cref="EvalContext"/> into the <see cref="PlacementModel"/> seat frame
/// once, then prices point swings of the current hand in rating utility (weights <see cref="PlacementModel.RatingWeights"/>).
/// All point arguments are by seat wind (0 = dealer of the current hand).
/// </summary>
public sealed class PlacementEval
{
    private readonly int[] scores = new int[4];
    private readonly int[] seatOfWind = new int[4];
    private readonly int self;
    private readonly int selfWind;
    private readonly int dealerSeat;
    private readonly PlacementKernel kernel;

    private PlacementEval(PlacementKernel kernel, int selfWind, int dealerSeat, int handsToPlay, bool isStateKnown)
    {
        this.kernel = kernel;
        this.selfWind = selfWind;
        this.dealerSeat = dealerSeat;
        self = (selfWind + dealerSeat) % 4;
        HandsToPlay = handsToPlay;
        IsStateKnown = isStateKnown;
    }

    /// <summary>True when all four scores and the hand number are really known (not defaults).</summary>
    public bool IsStateKnown { get; }

    /// <summary>Hands still to be played, including the current hand.</summary>
    public int HandsToPlay { get; }

    /// <summary>True when the local player deals the current hand.</summary>
    public bool SelfIsDealer => selfWind == 0;

    /// <summary>Value if the current hand ends with no point change and the dealership passes.</summary>
    public double Neutral { get; private set; }

    /// <summary>Builds the helper for one decision.</summary>
    /// <param name="ctx">Decision context. <see cref="EvalContext.AllScores"/> index 0 is taken to be self.</param>
    /// <param name="kernel">Outcome kernel; <see cref="PlacementKernel.Human"/> when null.</param>
    public static PlacementEval Create(EvalContext ctx, PlacementKernel? kernel = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        Span<int> raw = stackalloc int[4];
        if (ctx.AllScores is { Count: 4 } all)
        {
            for (int i = 0; i < 4; i++)
                raw[i] = all[i];
        }
        else
        {
            raw[0] = ctx.OwnScore;
            raw[1] = raw[2] = raw[3] = 25000;
        }

        int selfWind = ctx.SeatWind is >= 0 and < 4 ? ctx.SeatWind : 1;
        Span<int> winds = stackalloc int[4];
        winds[0] = selfWind;
        if (!TryOtherWinds(ctx.AllSeatWinds, selfWind, winds))
        {
            int idx = 1;
            for (int w = 0; w < 4; w++)
                if (w != selfWind)
                    winds[idx++] = w;
        }

        int k = ctx.RoundNumber >= 0 ? ctx.RoundNumber % 4 : 0;
        int handsToPlay = ctx.RoundNumber >= 0
            ? Math.Max(1, (ctx.IsQuickMatch ? 4 : 8) - ctx.RoundNumber)
            : (ctx.IsQuickMatch ? 2 : 4);
        bool known = ctx.AllScores is { Count: 4 } && ctx.RoundNumber >= 0;

        var eval = new PlacementEval(kernel ?? PlacementKernel.Human, selfWind, k % 4, handsToPlay, known);
        for (int i = 0; i < 4; i++)
        {
            int seat = (winds[i] + k) % 4;
            eval.seatOfWind[winds[i]] = seat;
            eval.scores[seat] = raw[i];
        }

        eval.Neutral = eval.AfterHand(stackalloc int[4], dealerRepeats: false);
        return eval;
    }

    private double otherwise = double.NaN;

    /// <summary>
    /// Expected value of the current hand when the local player neither wins nor deals in: the kernel's draws,
    /// other players' self-draws and rons between other players, renormalised. This is the baseline a win or a
    /// deal-in really replaces; <see cref="Neutral"/> ("nothing happens") overstates it for a leader and
    /// understates it for a trailer. Computed on first use.
    /// </summary>
    public double Otherwise
    {
        get
        {
            if (double.IsNaN(otherwise))
                otherwise = ComputeOtherwise();
            return otherwise;
        }
    }

    /// <summary><see cref="Neutral"/> minus <see cref="Otherwise"/>: add to a win gain and subtract from a deal-in loss to price them against the realistic baseline.</summary>
    public double BaselineShift => Neutral - Otherwise;

    private double ComputeOtherwise()
    {
        ReadOnlySpan<double> p = kernel.OutcomeProbabilities(dealerSeat);
        ReadOnlySpan<int> changes = kernel.OutcomeChanges(dealerSeat);
        int draws = kernel.OutcomeCount - 4 * kernel.Levels.Count * 4;
        Span<int> next = stackalloc int[4];
        double sum = 0, mass = 0;
        for (int i = 0; i < p.Length; i++)
        {
            ReadOnlySpan<int> c = changes.Slice(i * 4, 4);
            bool repeats;
            if (i < draws)
            {
                // Dealer tenpai (gains at a draw) or nobody/everybody tenpai with the dealer among them.
                repeats = (i & (1 << dealerSeat)) != 0;
            }
            else
            {
                int winner = -1, losers = 0;
                for (int s = 0; s < 4; s++)
                {
                    if (c[s] > 0)
                        winner = s;
                    else if (c[s] < 0)
                        losers++;
                }

                if (winner == self || (losers == 1 && c[self] < 0))
                    continue;
                repeats = winner == dealerSeat;
            }

            bool bust = false;
            for (int s = 0; s < 4; s++)
            {
                next[s] = scores[s] + c[s];
                if (next[s] < 0)
                    bust = true;
            }

            sum += p[i] * ValueAfter(next, bust, repeats);
            mass += p[i];
        }

        return mass > 0 ? sum / mass : Neutral;
    }

    /// <summary>Value after the current hand ends with these changes. deltaByWind[w] = change for the player whose seat wind is w.</summary>
    public double AfterHand(ReadOnlySpan<int> deltaByWind, bool dealerRepeats)
    {
        Span<int> next = stackalloc int[4];
        bool bust = false;
        for (int w = 0; w < 4; w++)
        {
            int seat = seatOfWind[w];
            next[seat] = scores[seat] + deltaByWind[w];
            if (next[seat] < 0)
                bust = true;
        }

        return ValueAfter(next, bust, dealerRepeats);
    }

    private double ValueAfter(ReadOnlySpan<int> next, bool bust, bool dealerRepeats)
    {
        ReadOnlySpan<double> weights = PlacementModel.RatingWeights;
        if (bust)
            return Terminal(next);
        if (!dealerRepeats)
            return PlacementModel.Value(next, self, (dealerSeat + 1) % 4, HandsToPlay - 1, weights, kernel);
        if (HandsToPlay == 1 && PlacementModel.Place(next, dealerSeat) == 1)
            return Terminal(next);
        return PlacementModel.Value(next, self, dealerSeat, HandsToPlay, weights, kernel);
    }

    /// <summary>Utility gained by winning <paramref name="points"/> (ron from <paramref name="payerWind"/>, -1 = average opponent, or tsumo). Normally &gt;= 0.</summary>
    public double WinGain(int points, bool tsumo, int payerWind = -1)
    {
        Span<int> delta = stackalloc int[4];
        if (tsumo)
        {
            delta.Clear();
            int received = 0;
            for (int w = 0; w < 4; w++)
            {
                if (w == selfWind)
                    continue;
                int pay = PlacementKernel.TsumoPayment(points, winnerIsDealer: SelfIsDealer, payerIsDealer: w == 0);
                delta[w] = -pay;
                received += pay;
            }

            delta[selfWind] = received;
            return AfterHand(delta, dealerRepeats: SelfIsDealer) - Neutral;
        }

        if (payerWind is >= 0 and < 4 && payerWind != selfWind)
            return RonValue(selfWind, payerWind, points, SelfIsDealer) - Neutral;

        double sum = 0;
        for (int o = 0; o < 4; o++)
            if (o != selfWind)
                sum += RonValue(selfWind, o, points, SelfIsDealer);
        return sum / 3.0 - Neutral;
    }

    /// <summary>Utility lost by dealing <paramref name="points"/> into <paramref name="winnerWind"/> (-1 = average opponent). Normally &gt;= 0.</summary>
    public double DealInLoss(int points, int winnerWind)
    {
        if (winnerWind is >= 0 and < 4 && winnerWind != selfWind)
            return Neutral - RonValue(winnerWind, selfWind, points, winnerWind == 0);

        double sum = 0;
        for (int o = 0; o < 4; o++)
            if (o != selfWind)
                sum += RonValue(o, selfWind, points, o == 0);
        return Neutral - sum / 3.0;
    }

    /// <summary>Utility lost when opponent <paramref name="winnerWind"/> (-1 = average opponent) tsumos for <paramref name="points"/> in total.</summary>
    public double TsumoLoss(int points, int winnerWind)
    {
        if (winnerWind is >= 0 and < 4 && winnerWind != selfWind)
            return Neutral - OpponentTsumoValue(winnerWind, points);

        double sum = 0;
        for (int o = 0; o < 4; o++)
            if (o != selfWind)
                sum += OpponentTsumoValue(o, points);
        return Neutral - sum / 3.0;
    }

    /// <summary>Utility lost when we lose <paramref name="points"/> and nobody gains them (riichi stick, drain).</summary>
    public double PointLoss(int points)
    {
        Span<int> delta = stackalloc int[4];
        delta.Clear();
        delta[selfWind] = -points;
        return Neutral - AfterHand(delta, dealerRepeats: false);
    }

    /// <summary>value(tenpai at draw) - value(noten at draw), averaged over which opponent is the other tenpai seat.</summary>
    public double KeitenSwing()
    {
        Span<int> delta = stackalloc int[4];
        double sum = 0;
        for (int o = 0; o < 4; o++)
        {
            if (o == selfWind)
                continue;

            for (int w = 0; w < 4; w++)
                delta[w] = w == selfWind || w == o ? 1500 : -1500;
            double tenpai = AfterHand(delta, dealerRepeats: SelfIsDealer || o == 0);

            for (int w = 0; w < 4; w++)
                delta[w] = w == o ? 3000 : -1000;
            double noten = AfterHand(delta, dealerRepeats: o == 0);

            sum += tenpai - noten;
        }

        return sum / 3.0;
    }

    private double RonValue(int winnerWind, int payerWind, int points, bool dealerRepeats)
    {
        Span<int> delta = stackalloc int[4];
        delta.Clear();
        delta[winnerWind] = points;
        delta[payerWind] = -points;
        return AfterHand(delta, dealerRepeats);
    }

    private double OpponentTsumoValue(int winnerWind, int points)
    {
        Span<int> delta = stackalloc int[4];
        delta.Clear();
        int received = 0;
        for (int w = 0; w < 4; w++)
        {
            if (w == winnerWind)
                continue;
            int pay = PlacementKernel.TsumoPayment(points, winnerIsDealer: winnerWind == 0, payerIsDealer: w == 0);
            delta[w] = -pay;
            received += pay;
        }

        delta[winnerWind] = received;
        return AfterHand(delta, dealerRepeats: winnerWind == 0);
    }

    private double Terminal(ReadOnlySpan<int> finalScores)
        => PlacementModel.RatingWeights[PlacementModel.Place(finalScores, self) - 1];

    /// <summary>Copies <paramref name="allSeatWinds"/>[1..3] into winds[1..3] when they form a permutation of 0-3 with self.</summary>
    private static bool TryOtherWinds(IReadOnlyList<int>? allSeatWinds, int selfWind, Span<int> winds)
    {
        if (allSeatWinds is not { Count: 4 })
            return false;

        int seen = 1 << selfWind;
        for (int i = 1; i < 4; i++)
        {
            int w = allSeatWinds[i];
            if (w is < 0 or > 3 || (seen & (1 << w)) != 0)
                return false;
            seen |= 1 << w;
        }

        for (int i = 1; i < 4; i++)
            winds[i] = allSeatWinds[i];
        return true;
    }
}
