using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using MahjongXiv.Core;
using MahjongXiv.Core.Game;

namespace MahjongXiv.Windows;

/// <summary>
/// Paints a read-only marker over the recommended discard tile directly on the live Doman Mahjong
/// board, using the shared <see cref="LiveBoard"/> so the highlighted tile always matches the
/// advisor window. Never sends game inputs.
/// </summary>
internal sealed class SuggestionOverlay
{
    private readonly LiveBoard board;

    public SuggestionOverlay(LiveBoard board) => this.board = board;

    public void Draw()
    {
        Configuration cfg = Plugin.Cfg;
        if (!cfg.Enabled)
            return;

        board.Refresh();

        if (!cfg.HighlightSuggestedTile || !board.Present)
            return;

        DrawActionAdvice();

        if (board.Phase != BoardPhase.OurTurn || board.BestDiscard < 0)
            return;

        int slot = board.ForceDrawnSlot
            ? 13
            : PreferredSlot(board.Snapshot, board.BestDiscard);
        if (slot < 0 || !EmjBoardReader.TryGetHandSlotRect(slot, out Vector2 min, out Vector2 max))
            return;

        string? badge = null;
        if (cfg.ShowOverlayBadge)
        {
            badge = board.Advice switch
            {
                AdviceKind.Tsumogiri => "TSUMOGIRI",
                AdviceKind.Discard when board.TurnDecision.IsFold => "FOLD",
                AdviceKind.Discard when board.TurnDecision.DeclareRiichi => "RIICHI",
                AdviceKind.Discard when board.TurnDecision.IsDama => "DAMA",
                _ => null,
            };
        }

        DrawHighlight(min, max, badge);
    }

    private static readonly OverlayTheme.Palette TakePalette = new(new(0.36f, 0.90f, 0.50f, 1f), new(0.66f, 1.00f, 0.74f, 1f));
    private static readonly OverlayTheme.Palette WinPalette = new(new(1.00f, 0.76f, 0.24f, 1f), new(1.00f, 0.90f, 0.56f, 1f));
    private static readonly OverlayTheme.Palette PassPalette = new(new(0.99f, 0.36f, 0.48f, 1f), new(1.00f, 0.62f, 0.70f, 1f));

    private string lastButtonTrace = string.Empty;

    /// <summary>
    /// Button decisions (pon, chi, ron, tsumo, riichi, pass): brackets on the game's own button, found by its
    /// text node. What to call with and why is in the advisor window.
    /// </summary>
    private void DrawActionAdvice()
    {
        string? button = null;
        OverlayTheme.Palette palette = TakePalette;

        if (board.Phase == BoardPhase.CallOffered && board.Advice == AdviceKind.Call)
        {
            (button, palette) = board.Call.Action switch
            {
                CallAction.Ron => ("Ron", WinPalette),
                CallAction.Tsumo => ("Tsumo", WinPalette),
                CallAction.Pon => ("Pon", TakePalette),
                CallAction.Chi => ("Chi", TakePalette),
                _ => ("Pass", PassPalette),
            };
        }
        else if (board.Phase == BoardPhase.OurTurn && board.Advice == AdviceKind.Tsumo)
        {
            (button, palette) = ("Tsumo", WinPalette);
        }
        else if (board.Phase == BoardPhase.OurTurn && board.Advice == AdviceKind.Discard && board.TurnDecision.DeclareRiichi)
        {
            (button, palette) = ("Riichi", WinPalette);
        }

        if (button is null)
            return;

        bool found = EmjBoardReader.TryGetActionButtonRect(button, out Vector2 bMin, out Vector2 bMax);
        string trace = $"{button}:{found}";
        if (trace != lastButtonTrace)
        {
            lastButtonTrace = trace;
            MjLog.Info(found
                ? $"TRACE button '{button}' found at ({bMin.X:F0},{bMin.Y:F0})-({bMax.X:F0},{bMax.Y:F0})"
                : $"TRACE button '{button}' not found in the table UI");
        }

        if (found)
            DrawBrackets(bMin, bMax, palette);
    }

    /// <summary>Prefer cutting a plain copy over a red five so aka dora stays in the hand.</summary>
    private static int PreferredSlot(in HandSnapshot snap, int tile)
    {
        if (snap.SlotTiles is null)
            return -1;

        int akaSlot = -1;
        for (int slot = 0; slot < snap.SlotTiles.Length; slot++)
        {
            if (snap.SlotTiles[slot] != tile)
                continue;
            if (!EmjTiles.IsAkaIcon(snap.SlotIcons[slot]))
                return slot;
            akaSlot = slot;
        }

        return akaSlot;
    }

    private static void DrawHighlight(Vector2 min, Vector2 max, string? badge)
    {
        OverlayTheme.Palette palette = OverlayTheme.Resolve(Plugin.Cfg.HighlightColor);
        switch (Plugin.Cfg.HighlightStyle)
        {
            case HighlightStyle.Arrow:
                DrawArrow(min, max, palette);
                break;
            case HighlightStyle.Glow:
                DrawGlow(min, max, palette);
                break;
            default:
                DrawBrackets(min, max, palette);
                break;
        }

        if (!string.IsNullOrEmpty(badge))
            DrawBadge(min, max, badge, palette);
    }

    private static void DrawBadge(Vector2 min, Vector2 max, string text, OverlayTheme.Palette palette)
    {
        var draw = ImGui.GetForegroundDrawList();
        float scale = ImGuiHelpers.GlobalScale;
        Vector2 size = ImGui.CalcTextSize(text);
        var pad = new Vector2(6f * scale, 2.5f * scale);

        float cx = (min.X + max.X) * 0.5f;
        float topOffset = 10f * scale;
        if (Plugin.Cfg.HighlightStyle == HighlightStyle.Arrow)
        {
            (Vector2 pMin, Vector2 pMax) = Pad(min, max, scale, 0.06f, 0.04f);
            float w = pMax.X - pMin.X, h = pMax.Y - pMin.Y;
            float aw = MathF.Max(18f * scale, w * 0.72f);
            float ah = aw * 0.66f;
            float maxGap = 6f * scale + h * 0.16f;
            float padY = min.Y - pMin.Y;
            topOffset = padY + maxGap + ah + 6f * scale;
        }
        var pillMax = new Vector2(cx + size.X * 0.5f + pad.X, min.Y - topOffset);
        var pillMin = new Vector2(cx - size.X * 0.5f - pad.X, pillMax.Y - size.Y - pad.Y * 2f);

        draw.AddRectFilled(pillMin, pillMax, ImGui.GetColorU32(new Vector4(0.06f, 0.07f, 0.10f, 0.90f)), 4f * scale);
        draw.AddRect(pillMin, pillMax, ImGui.GetColorU32(Styling.WithAlpha(palette.Bright, 0.90f)), 4f * scale, ImDrawFlags.None, 1.4f * scale);
        draw.AddText(pillMin + pad, ImGui.GetColorU32(palette.Bright), text);
    }

    private static void DrawBrackets(Vector2 min, Vector2 max, OverlayTheme.Palette palette)
    {
        var draw = ImGui.GetForegroundDrawList();
        float scale = ImGuiHelpers.GlobalScale;
        float pulse = Styling.Pulse(Styling.PulseCalm);

        (min, max) = Pad(min, max, scale, 0.07f, 0.05f);
        float w = max.X - min.X, h = max.Y - min.Y;
        float thick = MathF.Max(2.6f * scale, h * 0.05f);
        float len = MathF.Min(w, h) * 0.34f;
        float rounding = Styling.TileRounding * scale * 1.5f;

        for (int i = 3; i >= 1; i--)
        {
            float grow = i * 2.4f * scale;
            draw.AddRect(min - new Vector2(grow), max + new Vector2(grow),
                ImGui.GetColorU32(Styling.WithAlpha(palette.Primary, 0.07f * i * (0.55f + 0.45f * pulse))),
                rounding + grow, ImDrawFlags.None, thick * 0.7f);
        }

        draw.AddRectFilled(min, max, ImGui.GetColorU32(Styling.WithAlpha(palette.Primary, 0.10f + 0.06f * pulse)), rounding);
        draw.AddRect(min, max, ImGui.GetColorU32(Styling.WithAlpha(palette.Primary, 0.32f)), rounding, ImDrawFlags.None, thick * 0.6f);

        uint bright = ImGui.GetColorU32(Styling.WithAlpha(palette.Bright, 0.85f + 0.15f * pulse));
        uint shadow = ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.5f));
        var off = new Vector2(scale, scale);

        void Corner(Vector2 c, Vector2 dir)
        {
            var hEnd = c + new Vector2(dir.X * len, 0f);
            var vEnd = c + new Vector2(0f, dir.Y * len);
            draw.AddLine(c + off, hEnd + off, shadow, thick);
            draw.AddLine(c + off, vEnd + off, shadow, thick);
            draw.AddLine(c, hEnd, bright, thick);
            draw.AddLine(c, vEnd, bright, thick);
        }

        Corner(min, new Vector2(1f, 1f));
        Corner(new Vector2(max.X, min.Y), new Vector2(-1f, 1f));
        Corner(new Vector2(min.X, max.Y), new Vector2(1f, -1f));
        Corner(max, new Vector2(-1f, -1f));
    }

    private static void DrawArrow(Vector2 min, Vector2 max, OverlayTheme.Palette palette)
    {
        var draw = ImGui.GetForegroundDrawList();
        float scale = ImGuiHelpers.GlobalScale;
        float bob = Styling.Pulse(Styling.PulseMedium);

        (min, max) = Pad(min, max, scale, 0.06f, 0.04f);
        float w = max.X - min.X, h = max.Y - min.Y;
        float rounding = Styling.TileRounding * scale * 1.5f;

        draw.AddRectFilled(min, max, ImGui.GetColorU32(Styling.WithAlpha(palette.Primary, 0.12f)), rounding);
        draw.AddRect(min, max, ImGui.GetColorU32(Styling.WithAlpha(palette.Bright, 0.8f)), rounding,
            ImDrawFlags.None, MathF.Max(2f * scale, h * 0.045f));

        float aw = MathF.Max(18f * scale, w * 0.72f);
        float ah = aw * 0.66f;
        float gap = 6f * scale + bob * h * 0.16f;
        float cx = (min.X + max.X) * 0.5f;
        var tip = new Vector2(cx, min.Y - gap);
        var left = new Vector2(cx - aw * 0.5f, tip.Y - ah);
        var right = new Vector2(cx + aw * 0.5f, tip.Y - ah);
        var shadowOff = new Vector2(1.5f * scale, 2f * scale);

        draw.AddTriangleFilled(tip + shadowOff, left + shadowOff, right + shadowOff,
            ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.45f)));
        draw.AddTriangleFilled(tip, left, right, ImGui.GetColorU32(Styling.WithAlpha(palette.Primary, 0.96f)));
        draw.AddTriangle(tip, left, right, ImGui.GetColorU32(palette.Bright), 2f * scale);
    }

    private static void DrawGlow(Vector2 min, Vector2 max, OverlayTheme.Palette palette)
    {
        var draw = ImGui.GetForegroundDrawList();
        float scale = ImGuiHelpers.GlobalScale;
        float pulse = Styling.Pulse(Styling.PulseBreath);

        (min, max) = Pad(min, max, scale, 0.05f, 0.04f);
        float h = max.Y - min.Y;
        float rounding = Styling.TileRounding * scale * 1.5f;

        for (int i = 5; i >= 1; i--)
        {
            float grow = i * 3f * scale;
            draw.AddRectFilled(min - new Vector2(grow), max + new Vector2(grow),
                ImGui.GetColorU32(Styling.WithAlpha(palette.Primary, 0.05f * i * (0.5f + 0.5f * pulse))),
                rounding + grow);
        }

        draw.AddRectFilled(min, max, ImGui.GetColorU32(Styling.WithAlpha(palette.Primary, 0.28f + 0.12f * pulse)), rounding);
        draw.AddRect(min, max, ImGui.GetColorU32(Styling.WithAlpha(palette.Bright, 0.85f + 0.15f * pulse)), rounding,
            ImDrawFlags.None, MathF.Max(2f * scale, h * 0.05f));
    }

    private static (Vector2 Min, Vector2 Max) Pad(Vector2 min, Vector2 max, float scale, float fracX, float fracY)
    {
        var pad = new Vector2(
            MathF.Max(2f * scale, (max.X - min.X) * fracX),
            MathF.Max(2f * scale, (max.Y - min.Y) * fracY));
        return (min - pad, max + pad);
    }
}
