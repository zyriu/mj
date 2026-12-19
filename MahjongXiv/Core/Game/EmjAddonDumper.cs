using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace MahjongXiv.Core.Game;

/// <summary>
/// Read-only diagnostic dumpers for verifying the Emj/EmjL addon node ids, panel texts, river↔panel
/// pairing, melds, and AtkValues against a live client. Output goes to the Dalamud log (/xllog).
/// </summary>
internal static unsafe class EmjAddonDumper
{
    public static void DumpValues()
    {
        if (!EmjBoardReader.TryGetAddon(out AtkUnitBase* addon))
        {
            MjLog.Warn("values: Emj addon not present.");
            return;
        }

        LogValues(addon);
    }

    internal static void LogValues(AtkUnitBase* addon)
    {
        if (addon == null || addon->AtkValues == null)
        {
            MjLog.Warn("values: AtkValues null.");
            return;
        }

        int count = Math.Clamp((int)addon->AtkValuesCount, 0, 64);
        int state = count > 0 ? addon->AtkValues[0].Int : -1;
        MjLog.Info($"AtkValues count={addon->AtkValuesCount} state={state}:");

        for (int i = 0; i < count; i++)
        {
            AtkValue v = addon->AtkValues[i];
            string typeName = v.Type.ToString();
            string label = string.Empty;
            if (typeName.Contains("String"))
            {
                string? s = v.String.ToString();
                if (!string.IsNullOrEmpty(s))
                    label = $" '{s}'";
            }

            MjLog.Info($"  [{i}] {typeName}={v.Int}{label}");
        }
    }

    public static void DumpTree()
    {
        if (!EmjBoardReader.TryGetAddon(out AtkUnitBase* addon))
        {
            MjLog.Warn("tree: Emj addon not found or not visible. Open a Doman Mahjong match first.");
            return;
        }

        int state = EmjBoardReader.ReadStateCode(addon);
        MjLog.Info($"Emj tree (state={state}, {TileSettings()}), NodeListCount={addon->UldManager.NodeListCount}:");
        if (addon->UldManager.NodeList == null)
            return;

        for (int i = 0; i < addon->UldManager.NodeListCount; i++)
            DumpNode(addon->UldManager.NodeList[i], "  ", 0);
    }

    private static string TileSettings()
    {
        EmjModule* module = EmjModule.Instance();
        return module == null
            ? "tileSet=?"
            : $"tileSet={module->TileSet} highRes={module->ShowHighResolutionLayout}";
    }

    private static void DumpNode(AtkResNode* node, string indent, int depth)
    {
        if (node == null || depth > MjConstants.NodeWalkMaxDepth)
            return;

        string extra = string.Empty;
        if (node->Type == NodeType.Image)
        {
            string? path = EmjBoardReader.GetTexturePath((AtkImageNode*)node);
            if (!string.IsNullOrEmpty(path))
                extra = EmjTiles.TryFromTexturePath(path, out int tile, out bool aka)
                    ? $" tex='{path}' -> {Engine.Tiles.Name(tile)}{(aka ? " aka" : "")}"
                    : $" tex='{path}'";
        }

        MjLog.Info($"{indent}id={node->NodeId} type={(int)node->Type} vis={node->IsVisible()}{extra}");

        if ((int)node->Type >= 1000)
        {
            AtkComponentBase* component = ((AtkComponentNode*)node)->Component;
            if (component != null && component->UldManager.NodeList != null)
            {
                AtkUldManager* uld = &component->UldManager;
                for (int i = 0; i < uld->NodeListCount; i++)
                    DumpNode(uld->NodeList[i], indent + "  ", depth + 1);
                return;
            }
        }

        for (AtkResNode* child = node->ChildNode; child != null; child = child->PrevSiblingNode)
            DumpNode(child, indent + "  ", depth + 1);
    }

    public static void DumpBoard()
    {
        if (!EmjBoardReader.TryGetAddon(out AtkUnitBase* addon))
        {
            MjLog.Warn("board: Emj addon not found or not visible. Open a Doman Mahjong match first.");
            return;
        }

        int state = EmjBoardReader.ReadStateCode(addon);
        MjLog.Info($"board survey (state={state}):");

        var tally = new Dictionary<string, int>();
        SurveyNode(addon->RootNode, string.Empty, 0, tally);

        MjLog.Info("board: tiles per container (path prefix -> count):");
        foreach (KeyValuePair<string, int> entry in tally.OrderByDescending(e => e.Value))
            MjLog.Info($"  {entry.Key} -> {entry.Value} tiles");
    }

    private static void SurveyNode(AtkResNode* node, string path, int depth, Dictionary<string, int> tally)
    {
        if (node == null || depth > MjConstants.NodeWalkMaxDepth || !node->IsVisible())
            return;

        string here = path.Length == 0 ? node->NodeId.ToString() : $"{path}>{node->NodeId}";

        if (node->Type == NodeType.Image)
        {
            string? tex = EmjBoardReader.GetTexturePath((AtkImageNode*)node);
            if (EmjTiles.TryFromTexturePath(tex, out int tile, out bool aka))
            {
                MjLog.Info($"  tile {Engine.Tiles.Name(tile)}{(aka ? " aka" : "")} @ {here}");
                string container = ContainerKey(here);
                tally[container] = tally.GetValueOrDefault(container) + 1;
            }
            return;
        }

        if (node->Type == NodeType.Text)
        {
            string text = ((AtkTextNode*)node)->NodeText.ToString();
            if (!string.IsNullOrWhiteSpace(text))
                MjLog.Info($"  text '{text}' @ {here}");
            return;
        }

        if ((int)node->Type >= 1000)
        {
            AtkComponentBase* component = ((AtkComponentNode*)node)->Component;
            if (component != null && component->UldManager.NodeList != null)
            {
                AtkUldManager* uld = &component->UldManager;
                for (int i = 0; i < uld->NodeListCount; i++)
                    SurveyNode(uld->NodeList[i], here, depth + 1, tally);
                return;
            }
        }

        for (AtkResNode* child = node->ChildNode; child != null; child = child->PrevSiblingNode)
            SurveyNode(child, here, depth + 1, tally);
    }

    private static string ContainerKey(string path)
    {
        int first = path.IndexOf('>');
        if (first < 0)
            return path;
        int second = path.IndexOf('>', first + 1);
        return second < 0 ? path : path[..second];
    }

    public static void DumpState()
    {
        BoardSnapshot? board = EmjBoardReader.TryReadBoard();
        if (board is null)
        {
            MjLog.Warn("state: Emj addon not present.");
            return;
        }

        TableRules rules = EmjTableGuard.CurrentRules;
        string round = board.RoundWind >= 0 ? EmjStrings.WindName(board.RoundWind) : (rules.IsQuickMatch ? "East (quick)" : "unknown");
        MjLog.Info($"board state (lang={Plugin.ClientState.ClientLanguage}, cfc={EmjTableGuard.CurrentCfc} '{rules.Label}', kuitan={rules.KuitanEnabled}, round={round}, ~{board.EstimatedRemainingDraws} draws left):");

        for (int i = 0; i < board.Rivers.Count; i++)
        {
            PlayerPanel panel = i < board.Panels.Count ? board.Panels[i] : default;
            string river = board.Rivers[i].Count == 0
                ? "(empty)"
                : string.Join(" ", board.Rivers[i].Select(Engine.Tiles.Name));
            string self = i == MjConstants.SelfIndex ? " (self)" : "";
            string riichi = panel.Riichi ? ", RIICHI" : "";
            string windNote = panel.Wind.Length == 0 ? " <wind unresolved>" : "";
            string scoreText = panel.Score?.ToString() ?? "?";
            string meldsNote = i > 0 && i < board.OpponentMeldsBySeat.Count && board.OpponentMeldsBySeat[i].OpenMeldCount > 0
                ? $" [melds={board.OpponentMeldsBySeat[i].OpenMeldCount}: {string.Join(" ", board.OpponentMeldsBySeat[i].Tiles.Select(Engine.Tiles.Name))}]"
                : "";
            MjLog.Info($"  [{i}]{self} {panel.Name} ({panel.Wind}, {scoreText}{riichi}){windNote}{meldsNote}: {river}");

            if (panel.Wind.Length == 0 && i < MjConstants.PlayerPanelNodeIds.Length)
            {
                IReadOnlyList<string> raw = EmjBoardReader.ReadPanelTexts(MjConstants.PlayerPanelNodeIds[i]);
                if (raw.Count > 0)
                    MjLog.Info($"      raw panel texts: {string.Join(" | ", raw)}");
            }
        }

        string indicators = string.Join(" ", board.DoraIndicators.Select(Engine.Tiles.Name));
        string dora = string.Join(" ", board.DoraIndicators.Select(t => Engine.Tiles.Name(Engine.YakuCalculator.DoraFromIndicator(t))));
        MjLog.Info($"  dora indicator(s): {indicators} -> dora {dora}");

        if (board.OpponentMeldTiles.Count > 0)
            MjLog.Info($"  opponent meld tiles: {string.Join(" ", board.OpponentMeldTiles.Select(Engine.Tiles.Name))}");

        if (EmjBoardReader.TryReadHand(out HandSnapshot snap) && snap.TilesRead > 0)
        {
            int[] seen = board.BuildSeen(snap.Counts, snap.Melds);
            MjLog.Info($"  hand: {snap.Notation} ({snap.TilesRead} tiles, {snap.MeldCount} melds), seen tiles total: {seen.Sum()}/136");
        }
    }

    public static void DumpMelds()
    {
        if (MjConstants.MeldGroupNodeIds.Length == 0)
        {
            MjLog.Info("melds: no meld container node ids configured.");
            return;
        }

        var melds = EmjBoardReader.ReadMelds();
        if (melds.Count == 0)
            MjLog.Info("melds: none decoded.");
        else
            MjLog.Info($"melds ({melds.Count}): {string.Join("  ", melds)}");
    }

    public static void DumpOptions()
    {
        var options = EmjBoardReader.ReadActionOptions();
        if (options.Count == 0)
        {
            MjLog.Info("options: no call/self-action buttons visible.");
            return;
        }

        foreach (ActionOption o in options)
            MjLog.Info($"  [opt {o.Option}] '{o.Label}'");
    }

    public static void Dump()
    {
        if (!EmjBoardReader.TryGetAddon(out AtkUnitBase* addon))
        {
            MjLog.Warn("Emj addon not found or not visible. Open a Doman Mahjong match first.");
            return;
        }

        MjLog.Info($"Emj addon @ 0x{(nint)addon:X}, NodeListCount={addon->UldManager.NodeListCount}");

        foreach (uint id in MjConstants.HandTileNodeIds.Append(MjConstants.DrawnTileNodeId))
        {
            AtkResNode* node = addon->GetNodeById(id);
            if (node == null)
            {
                MjLog.Info($"  node {id}: <not found>");
                continue;
            }

            MjLog.Info($"  node {id}: type={(int)node->Type} visible={node->IsVisible()} alpha={node->Color.A} scale=({node->ScaleX:F2},{node->ScaleY:F2})");
            DumpComponentImages(node, indent: "    ");
        }
    }

    private static void DumpComponentImages(AtkResNode* node, string indent)
    {
        if ((int)node->Type < 1000)
            return;

        var component = ((AtkComponentNode*)node)->Component;
        if (component == null)
            return;

        DumpUldImages(&component->UldManager, indent, "hand");

        if (component->UldManager.NodeList != null && component->UldManager.NodeListCount > 0)
        {
            AtkResNode* button = component->UldManager.NodeList[0];
            if (button != null && (int)button->Type >= 1000)
            {
                AtkComponentBase* buttonComponent = ((AtkComponentNode*)button)->Component;
                if (buttonComponent != null)
                    DumpUldImages(&buttonComponent->UldManager, indent + "  ", "button");
            }
        }
    }

    private static void DumpUldImages(AtkUldManager* uld, string indent, string label)
    {
        if (uld == null || uld->NodeList == null)
            return;

        for (int i = 0; i < uld->NodeListCount; i++)
        {
            AtkResNode* child = uld->NodeList[i];
            if (child == null)
                continue;

            string extra = string.Empty;
            if (child->Type == NodeType.Image)
            {
                string? path = EmjBoardReader.GetTexturePath((AtkImageNode*)child);
                bool decoded = EmjTiles.TryFromTexturePath(path, out int tile, out bool aka);
                extra = $" tex='{path}'{(decoded ? $" -> {Engine.Tiles.Name(tile)}{(aka ? " (aka)" : "")}" : "")}";
            }

            MjLog.Info($"{indent}[{label} {i}] type={(int)child->Type} vis={child->IsVisible()} a={child->Color.A}{extra}");
        }
    }
}
