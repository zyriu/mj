using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game;
using Dalamud.Interface.Windowing;
using MahjongXiv.Core.Game;
using MahjongXiv.Engine;

namespace MahjongXiv.Windows;

/// <summary>
/// Read-only EV advisor window: live table context, primary recommendation (discard, riichi/dama,
/// defense fold, call, self-kan, nine-terminals), ranked alternatives with danger scores, and settings.
/// </summary>
public sealed class MainWindow : Window, IDisposable
{
    private readonly LiveBoard board;

    internal MainWindow(LiveBoard board) : base("MahjongXIV Advisor###MahjongXivMain")
    {
        this.board = board;
        Size = new Vector2(390, 360);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(330, 220),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public void Dispose() { }

    public override void Draw()
    {
        Configuration cfg = Plugin.Cfg;

        if (cfg.Enabled)
            board.Refresh();

        DrawHeader(cfg);
        ImGui.Separator();

        DrawWarnings();

        if (!cfg.Enabled)
        {
            ImGui.TextColored(Styling.TextDim, "Advisor is paused. Click Enable to resume live EV suggestions.");
        }
        else
        {
            if (cfg.ShowBoardSummary && board.Present)
                DrawBoardSummary();

            DrawAdvice(cfg);
        }

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("Settings"))
            DrawSettings(cfg);

        ImGui.Spacing();
        ImGui.TextColored(Styling.TextMuted, "Read-only advisor · AGPL-3.0");
    }

    // ---- Header & warnings ------------------------------------------------

    private void DrawHeader(Configuration cfg)
    {
        (string text, Vector4 color) = !cfg.Enabled
            ? ("Paused", Styling.TextMuted)
            : board.Phase switch
            {
                BoardPhase.OurTurn => ("Your turn", Styling.AccentSoft),
                BoardPhase.CallOffered => ("Call offered", Styling.AccentAmberSoft),
                BoardPhase.BetweenHands => ("Between hands", Styling.AccentBlueSoft),
                BoardPhase.Watching => ("Watching the table", Styling.TextDim),
                _ => ("No match open", Styling.TextMuted),
            };

        ImGui.TextColored(color, $"● {text}");
        ImGui.SameLine();

        float width = 76f * ImGui.GetIO().FontGlobalScale;
        ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX(), ImGui.GetWindowContentRegionMax().X - width));
        if (ImGui.Button(cfg.Enabled ? "Pause" : "Enable", new Vector2(width, 0)))
        {
            cfg.Enabled = !cfg.Enabled;
            cfg.Save();
            if (!cfg.Enabled)
                board.Reset();
        }
    }

    private void DrawWarnings()
    {
        if (board.TilesUnreadable)
            ImGui.TextColored(Styling.AccentRose, "Tiles not recognized: use the default tile design.");
        if (Plugin.ClientState.ClientLanguage != ClientLanguage.English)
            ImGui.TextColored(Styling.AccentAmber, "Non-English client: seat wind, round wind, and riichi may be misread.");
    }

    private void DrawBoardSummary()
    {
        EvalContext ctx = board.Context;
        string round = ctx.RoundWind >= 0 ? EmjStrings.WindName(ctx.RoundWind) : "Round ?";
        string seat = EmjStrings.WindName(ctx.SeatWind);
        string kuitan = ctx.Kuitan ? "Kuitan ON" : "No Kuitan";
        string hand = LiveBoard.HandLabel(ctx.RoundNumber);
        if (ctx.IsAllLast)
            hand += " · all-last";
        if (ctx.Honba > 0)
            hand += $" · honba {ctx.Honba}";
        ImGui.TextColored(Styling.TextDim, $"{board.Rules.Label} · {(ctx.RoundNumber >= 0 ? hand : $"{round} · {hand}")} · Seat {seat} · {kuitan} · ~{ctx.RemainingDraws} left");

        string threatBanner = BuildThreatBanner(board.Threats);
        if (board.Board is { DoraIndicators.Count: > 0 } b)
        {
            string doraTiles = string.Join(" ", b.DoraIndicators.Select(t => Tiles.Name(YakuCalculator.DoraFromIndicator(t))));
            ImGui.TextColored(Styling.TextSecondary, $"Dora: {doraTiles}");
            if (!string.IsNullOrEmpty(threatBanner))
            {
                ImGui.SameLine();
                ImGui.TextColored(Styling.AccentAmber, $"   ⚠ {threatBanner}");
            }
        }
        else if (!string.IsNullOrEmpty(threatBanner))
        {
            ImGui.TextColored(Styling.AccentAmber, $"⚠ {threatBanner}");
        }

        ImGui.Spacing();
    }

    // ---- Primary advice ---------------------------------------------------

    private void DrawAdvice(Configuration cfg)
    {
        if (!board.Present)
        {
            ImGui.TextColored(Styling.TextDim, "Open a Doman Mahjong table to see live EV suggestions.");
            return;
        }

        if (!board.HandRead)
        {
            ImGui.TextColored(Styling.TextDim, "Reading your hand…");
            return;
        }

        string meldNote = board.Snapshot.MeldCount > 0 ? $", {board.Snapshot.MeldCount} meld{(board.Snapshot.MeldCount > 1 ? "s" : "")}" : "";
        ImGui.TextColored(Styling.TextSecondary, $"Hand: {board.Snapshot.Notation}  ({ShantenText(board.Shanten)}{meldNote})");
        ImGui.Spacing();

        switch (board.Advice)
        {
            case AdviceKind.Tsumo:
                DrawTsumoAdvice();
                break;
            case AdviceKind.NineTerminals:
                DrawNineTerminalsAdvice();
                break;
            case AdviceKind.Tsumogiri:
                DrawTsumogiriAdvice();
                break;
            case AdviceKind.Discard:
                DrawDiscardAdvice(cfg);
                break;
            case AdviceKind.Call:
                DrawCallAdvice();
                break;
            case AdviceKind.Wait:
                DrawWaitAdvice();
                break;
            default:
                ImGui.TextColored(Styling.TextMuted, "Waiting for next action…");
                break;
        }
    }

    private void DrawTsumoAdvice()
    {
        ImGui.TextColored(Styling.AccentMint, "DECLARE TSUMO");
        if (board.TsumoWin is { HasYaku: true } win)
        {
            string yakuNames = string.Join(", ", win.Yaku.Select(y => y.Yaku.ToString()));
            string score = win.IsYakuman ? $"Yakuman · {board.TsumoPoints:N0}" : $"{win.TotalHan} han {win.Fu} fu · {board.TsumoPoints:N0}";
            ImGui.TextColored(Styling.TextSecondary, score);
            ImGui.TextWrapped(yakuNames);
        }
    }

    private void DrawNineTerminalsAdvice()
    {
        NineTerminalsSuggestion nt = board.NineTerminals;
        Vector4 color = nt.Redeal ? Styling.AccentAmber : Styling.AccentMint;
        ImGui.TextColored(color, nt.Redeal ? "REDEAL (Nine Terminals)" : "KEEP HAND (Kokushi)");
        ImGui.TextColored(Styling.TextDim, nt.Reason);
    }

    private void DrawTsumogiriAdvice()
    {
        string tile = board.BestDiscard >= 0 ? Tiles.Name(board.BestDiscard) : "drawn tile";
        ImGui.TextColored(Styling.AccentSoft, $"Tsumogiri {tile}");
        ImGui.TextColored(Styling.TextDim, "Locked in riichi.");

        if (board.SelfKan.Take)
        {
            ImGui.Spacing();
            ImGui.TextColored(Styling.AccentMintSoft, $"Kan recommended: {board.SelfKan.Reason}");
        }
    }

    private void DrawDiscardAdvice(Configuration cfg)
    {
        TurnDecision dec = board.TurnDecision;
        string tile = Tiles.Name(dec.Discard);

        if (dec.IsFold)
        {
            ImGui.TextColored(Styling.AccentAmber, $"FOLD → Cut {tile}");
        }
        else
        {
            ImGui.Text("Discard");
            ImGui.SameLine();
            ImGui.TextColored(Styling.AccentSoft, tile);

            if (dec.DeclareRiichi)
            {
                ImGui.SameLine();
                ImGui.TextColored(Styling.AccentMint, "[RIICHI]");
            }
            else if (dec.IsDama)
            {
                ImGui.SameLine();
                ImGui.TextColored(Styling.AccentBlueSoft, "[DAMA]");
            }
        }

        ReasonInline(dec.Reason);

        // Show primary tenpai / wait detail if available.
        if (dec.Alternatives is { Count: > 0 } alts)
        {
            EvaluatedOption chosen = FindChosen(alts, dec.Discard);
            if (chosen.Scored.Tenpai is { Waits.Count: > 0 } tenpai && !dec.IsFold)
            {
                string waits = string.Join(" ", tenpai.Waits.Select(w => $"{Tiles.Name(w.Tile)}({w.Remaining})"));
                int avg = dec.DeclareRiichi
                    ? tenpai.AvgPoints
                    : dec.IsDama
                        ? (tenpai.DamaAvgPoints > 0 ? tenpai.DamaAvgPoints : tenpai.DamaTsumoAvgPoints)
                        : (tenpai.DamaAvgPoints == 0 && tenpai.DamaTsumoAvgPoints > 0 ? tenpai.DamaTsumoAvgPoints : tenpai.AvgPoints);
                ImGui.TextColored(Styling.TextSecondary, $"Waits: {waits}  ·  avg ~{avg:N0}");
                if (chosen.IsFuriten)
                    ImGui.TextColored(Styling.AccentRose, "Furiten wait (tsumo only)");
            }
            else if (!dec.IsFold && chosen.Scored.Option.UkeireCount > 0)
            {
                string avgSuffix = chosen.Scored.AvgWinPoints > 0 ? $" · ~{chosen.Scored.AvgWinPoints:N0} tenpai avg" : "";
                ImGui.TextColored(Styling.TextSecondary, $"{ShantenText(chosen.Scored.Option.Shanten)}, {chosen.Scored.Option.UkeireCount} live tiles{avgSuffix}");
            }
        }

        if (board.SelfKan.Take)
        {
            ImGui.Spacing();
            ImGui.TextColored(Styling.AccentMintSoft, $"Self-Kan: {board.SelfKan.Reason}");
        }

        if (cfg.ShowAlternatives && dec.Alternatives is { Count: > 1 } list)
        {
            ImGui.Spacing();
            bool hasThreats = board.Threats.Count > 0;
            ImGui.TextColored(Styling.TextMuted, dec.IsFold && hasThreats ? "Other safe cuts:" : "Alternatives:");

            IEnumerable<EvaluatedOption> ordered = dec.IsFold && hasThreats
                ? list.OrderBy(a => a.Danger.Score)
                : list;

            int shown = 0;
            foreach (EvaluatedOption alt in ordered)
            {
                if (shown >= cfg.AlternativeCount)
                    break;
                if (alt.Scored.Option.Tile == dec.Discard)
                    continue;

                shown++;
                string name = Tiles.Name(alt.Scored.Option.Tile);
                string shanten = ShantenText(alt.Scored.Option.Shanten);
                int altAvg = alt.Scored.Tenpai is { Waits.Count: > 0, DamaAvgPoints: 0, DamaTsumoAvgPoints: > 0 } altTenpai
                    && altTenpai.Waits.All(w => w.RonPoints == 0)
                    ? altTenpai.DamaTsumoAvgPoints
                    : alt.Scored.AvgWinPoints;
                string detail = alt.Scored.Option.Shanten == 0 && altAvg > 0
                    ? $"{alt.Scored.LiveWinTiles} win tiles, ~{altAvg:N0}"
                    : $"{alt.Scored.Option.UkeireCount} live";
                string furiten = alt.IsFuriten ? " [FURITEN]" : "";
                string danger = hasThreats ? $" · {alt.Danger.Tag} ({alt.Danger.Score})" : "";

                Vector4 rowColor = hasThreats && alt.Danger.Score == 0
                    ? Styling.AccentMintSoft
                    : hasThreats && alt.Danger.Score >= 70
                        ? Styling.AccentRose
                        : Styling.TextMuted;

                ImGui.TextColored(rowColor, $"  {name}: {shanten}, {detail}{furiten}{danger}");
            }
        }
    }

    /// <summary>The reason for the advice, on the same line as its headline, wrapping at the window edge.</summary>
    private static void ReasonInline(string? reason)
    {
        if (string.IsNullOrEmpty(reason))
            return;

        ImGui.SameLine();
        ImGui.PushStyleColor(ImGuiCol.Text, Styling.TextSecondary);
        ImGui.PushTextWrapPos(0f);
        ImGui.TextUnformatted($"- {reason}");
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
    }

    private void DrawCallAdvice()
    {
        CallAdvice c = board.Call;
        string offered = c.OfferedTile >= 0 ? Tiles.Name(c.OfferedTile) : "";

        ImGui.SetWindowFontScale(1.6f);
        switch (c.Action)
        {
            case CallAction.Ron:
                ImGui.TextColored(Styling.AccentAmberSoft, ">>> CALL RON <<<");
                break;
            case CallAction.Tsumo:
                ImGui.TextColored(Styling.AccentAmberSoft, ">>> CALL TSUMO <<<");
                break;
            case CallAction.Pon:
                string ponCut = c.FollowUpDiscard >= 0 ? $" → cut {Tiles.Name(c.FollowUpDiscard)}" : "";
                ImGui.TextColored(Styling.AccentMint, $">>> CALL PON {offered}{ponCut} <<<");
                break;
            case CallAction.Chi:
                string pair = c.ConsumeA >= 0 && c.ConsumeB >= 0
                    ? $" with {Tiles.Name(c.ConsumeA)}{Tiles.Name(c.ConsumeB)}"
                    : "";
                string chiCut = c.FollowUpDiscard >= 0 ? $" → cut {Tiles.Name(c.FollowUpDiscard)}" : "";
                ImGui.TextColored(Styling.AccentMint, $">>> CALL CHI {offered}{pair}{chiCut} <<<");
                break;
            default:
                ImGui.TextColored(Styling.AccentRose, "PASS");
                break;
        }

        ImGui.SetWindowFontScale(1f);
        ReasonInline(c.Reason);
    }

    private void DrawWaitAdvice()
    {
        if (board.WaitTenpai is { Waits.Count: > 0 } tenpai)
        {
            if (board.WaitFuriten)
                ImGui.TextColored(Styling.AccentRose, "FURITEN (tsumo only)");

            ImGui.TextColored(Styling.AccentSoft, $"Tenpai — {tenpai.LiveWinTiles} live winning tile{(tenpai.LiveWinTiles == 1 ? "" : "s")}");
            foreach (WaitDetail w in tenpai.Waits)
            {
                string pts = w.RonPoints > 0
                    ? $"{w.TotalHan}h {w.Fu}f · {w.RonPoints:N0}"
                    : w.TsumoPoints > 0
                        ? $"tsumo only · {w.TotalHan}h {w.Fu}f · {w.TsumoPoints:N0}"
                        : "no yaku";
                ImGui.TextColored(w.RonPoints > 0 ? Styling.TextSecondary : Styling.TextMuted,
                    $"  {Tiles.Name(w.Tile)} ({w.Remaining} left): {pts}");
            }
            return;
        }

        if (board.WaitAcceptance.Count > 0)
        {
            string waits = string.Join(" ", board.WaitAcceptance.Tiles.Select(t => $"{Tiles.Name(t.Tile)}({t.Remaining})"));
            ImGui.TextColored(Styling.TextSecondary, $"Accepts ({board.WaitAcceptance.Count} live):");
            ImGui.TextWrapped(waits);
        }
        else
        {
            ImGui.TextColored(Styling.TextMuted, "No live improving tiles remaining.");
        }
    }

    // ---- Settings ---------------------------------------------------------

    private static void DrawSettings(Configuration cfg)
    {
        bool highlight = cfg.HighlightSuggestedTile;
        if (ImGui.Checkbox("Highlight suggested tile on board", ref highlight))
        {
            cfg.HighlightSuggestedTile = highlight;
            cfg.Save();
        }

        if (cfg.HighlightSuggestedTile)
        {
            EnumCombo("Style", cfg.HighlightStyle, v => cfg.HighlightStyle = v);
            EnumCombo("Colour", cfg.HighlightColor, v => cfg.HighlightColor = v);

            bool badge = cfg.ShowOverlayBadge;
            if (ImGui.Checkbox("Show RIICHI / DAMA / FOLD badge", ref badge))
            {
                cfg.ShowOverlayBadge = badge;
                cfg.Save();
            }
        }

        bool summary = cfg.ShowBoardSummary;
        if (ImGui.Checkbox("Show table context & threats", ref summary))
        {
            cfg.ShowBoardSummary = summary;
            cfg.Save();
        }

        bool alts = cfg.ShowAlternatives;
        if (ImGui.Checkbox("Show alternative discards", ref alts))
        {
            cfg.ShowAlternatives = alts;
            cfg.Save();
        }

        if (cfg.ShowAlternatives)
        {
            int count = cfg.AlternativeCount;
            ImGui.SetNextItemWidth(120f * ImGui.GetIO().FontGlobalScale);
            if (ImGui.SliderInt("Alternatives", ref count, 1, 8))
            {
                cfg.AlternativeCount = count;
                cfg.Save();
            }
        }

        ImGui.Spacing();
        EnumCombo("Kuitan rule", cfg.KuitanOverride, v => cfg.KuitanOverride = v);
        EnumCombo("Round wind", cfg.RoundWindOverride, v => cfg.RoundWindOverride = v);
    }

    private static void EnumCombo<T>(string label, T current, Action<T> set) where T : struct, Enum
    {
        ImGui.SetNextItemWidth(140f * ImGui.GetIO().FontGlobalScale);
        if (!ImGui.BeginCombo(label, current.ToString()))
            return;

        foreach (T value in Enum.GetValues<T>())
        {
            if (ImGui.Selectable(value.ToString(), value.Equals(current)))
            {
                set(value);
                Plugin.Cfg.Save();
            }
        }

        ImGui.EndCombo();
    }

    private static EvaluatedOption FindChosen(IReadOnlyList<EvaluatedOption> list, int tile)
    {
        for (int i = 0; i < list.Count; i++)
            if (list[i].Scored.Option.Tile == tile)
                return list[i];
        return list[0];
    }

    private static string BuildThreatBanner(IReadOnlyList<ThreatInfo> threats)
    {
        if (threats.Count == 0)
            return string.Empty;

        int riichi = 0, openHard = 0, openSoft = 0;
        for (int i = 0; i < threats.Count; i++)
        {
            if (threats[i].IsRiichi) riichi++;
            else if (threats[i].IsHardThreat) openHard++;
            else openSoft++;
        }

        var parts = new List<string>(2);
        if (riichi > 0)
            parts.Add($"{riichi} Riichi");
        if (openHard > 0)
            parts.Add($"{openHard} Open threat{(openHard > 1 ? "s" : "")}");
        else if (openSoft > 0 && riichi == 0)
            parts.Add($"{openSoft} Open");

        return string.Join(" · ", parts);
    }

    private static string ShantenText(int shanten) => shanten switch
    {
        ShantenCalculator.Complete => "complete",
        0 => "tenpai",
        _ => $"{shanten}-shanten",
    };
}
