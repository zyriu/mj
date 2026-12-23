using System.Globalization;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Component.GUI;
using MahjongXiv.Engine;

namespace MahjongXiv.Core.Game;

/// <summary>A read-only snapshot of the player's closed hand and called melds parsed from the Emj addon.</summary>
internal readonly struct HandSnapshot(
    int[] counts,
    int[] akaByType,
    int tilesRead,
    string notation,
    int[] slotTiles,
    int[] slotIcons,
    IReadOnlyList<Meld> melds,
    int visibleNodes,
    int meldAka = 0)
{
    public int[] Counts { get; } = counts;

    /// <summary>Red-five copies in concealed hand per tile type (only the 5m/5p/5s entries can be non-zero).</summary>
    public int[] AkaByType { get; } = akaByType;

    /// <summary>Red-five copies inside the player's own called melds.</summary>
    public int MeldAka { get; } = meldAka;

    public int AkaCount => AkaByType.Sum() + MeldAka;
    public int TilesRead { get; } = tilesRead;

    /// <summary>Hand-tile nodes that were visible (i.e. decode was attempted). Visible &gt; 0 with TilesRead == 0 means the textures weren't recognized.</summary>
    public int VisibleNodes { get; } = visibleNodes;
    public string Notation { get; } = notation;

    /// <summary>Tile index per hand slot 0-13 (node order; slot 13 = drawn tile), or -1 if empty.</summary>
    public int[] SlotTiles { get; } = slotTiles;

    /// <summary>Raw 0760xx texture icon id per hand slot, or -1 if empty.</summary>
    public int[] SlotIcons { get; } = slotIcons;

    /// <summary>The player's open melds, left to right; empty for a fully concealed hand.</summary>
    public IReadOnlyList<Meld> Melds { get; } = melds;

    /// <summary>Number of completed called sets, which the solver treats as fixed blocks.</summary>
    public int MeldCount => Melds.Count;
}

/// <summary>A selectable button in a call / self-action popup and its zero-based position.</summary>
internal readonly record struct ActionOption(string Label, int Option);

/// <summary>One seat's info panel: name, seat wind text, score (null if unreadable), and whether a Riichi! badge is up.</summary>
internal readonly record struct PlayerPanel(string Name, string Wind, int? Score, bool Riichi);

/// <summary>Per-seat summary of an opponent's visible melds read from their meld strip (113/114/115).</summary>
internal readonly record struct OpponentSeatMelds(
    int OpenMeldCount,
    IReadOnlyList<int> Tiles,
    int AkaCount,
    bool AllTriplets);

/// <summary>
/// Everything visible on the table beyond our own hand: the four rivers, dora indicators, opponent
/// meld tiles (flat + per-seat), per-seat panels, and best-effort round wind. Index 0 of <see cref="Rivers"/>/<see cref="Panels"/>
/// is the local player; the opponent river↔panel pairing follows node-id order (confirm live via <c>/mj state</c>).
/// </summary>
internal sealed class BoardSnapshot
{
    public required IReadOnlyList<IReadOnlyList<int>> Rivers { get; init; }

    /// <summary>Per river slot: whether the slot's tile is a red five. Index-aligned with <see cref="Rivers"/>.</summary>
    public required IReadOnlyList<IReadOnlyList<bool>> RiverAka { get; init; }
    public required IReadOnlyList<int> DoraIndicators { get; init; }
    public required IReadOnlyList<int> OpponentMeldTiles { get; init; }
    public required IReadOnlyList<OpponentSeatMelds> OpponentMeldsBySeat { get; init; }
    public required IReadOnlyList<PlayerPanel> Panels { get; init; }

    /// <summary>Parsed table round wind (0-3 East..North), or -1 if not found on screen.</summary>
    public int RoundWind { get; init; } = -1;

    public IReadOnlyList<int> OwnRiver => Rivers[MjConstants.SelfIndex];

    public bool OwnRiichi => Panels[MjConstants.SelfIndex].Riichi;

    public int TotalRiverTiles
    {
        get
        {
            int sum = 0;
            for (int i = 0; i < Rivers.Count; i++)
                sum += Rivers[i].Count;
            return sum;
        }
    }

    /// <summary>
    /// Estimated live-wall draws left between discards (70 at deal; each draw adds 1 net river tile across pon/chi,
    /// and each kan consumes 1 extra wall replacement tile). Subtract 1 while holding a 14th tile on your turn.
    /// </summary>
    public int EstimatedRemainingDraws
        => Math.Clamp(70 - TotalRiverTiles - Math.Max(0, DoraIndicators.Count - 1), 0, 70);

    public bool AnyOpponentRiichi
    {
        get
        {
            for (int i = 0; i < Panels.Count; i++)
                if (i != MjConstants.SelfIndex && Panels[i].Riichi)
                    return true;
            return false;
        }
    }

    /// <summary>Copies of each tile type visible anywhere: our hand and melds, all rivers, dora indicators, opponent melds.</summary>
    public int[] BuildSeen(int[] concealedCounts, IReadOnlyList<Meld> melds)
    {
        var seen = new int[Tiles.TypeCount];
        Array.Copy(concealedCounts, seen, Tiles.TypeCount);

        foreach (Meld meld in melds)
            foreach (int t in meld.Tiles)
                seen[t]++;
        foreach (IReadOnlyList<int> river in Rivers)
            foreach (int t in river)
                seen[t]++;
        foreach (int t in DoraIndicators)
            seen[t]++;
        foreach (int t in OpponentMeldTiles)
            seen[t]++;

        for (int t = 0; t < Tiles.TypeCount; t++)
            seen[t] = Math.Min(seen[t], 4);
        return seen;
    }
}

/// <summary>
/// Strictly read-only observer of the Doman Mahjong "Emj" / "EmjL" addon. Never mutates game state
/// or fires callbacks; every pointer and node-type cast is bounds- and type-checked before dereference.
/// </summary>
internal static unsafe class EmjBoardReader
{
    private static string? lastAddonName;

    /// <summary>The name of the table addon most recently found, or null before any was seen.</summary>
    public static string? CurrentAddonName => lastAddonName;

    public static bool TryGetAddon(out AtkUnitBase* addon)
    {
        foreach (string name in MjConstants.EmjAddonNames)
        {
            addon = (AtkUnitBase*)Plugin.GameGui.GetAddonByName(name, 1).Address;
            if (addon == null || !addon->IsVisible)
                continue;

            if (name != lastAddonName)
            {
                lastAddonName = name;
                MjLog.Info($"table UI found: addon '{name}'.");
            }
            return true;
        }

        addon = null;
        return false;
    }

    /// <summary>The addon's AtkValues[0] state code (6/28/30 = our turn, 15 = call), or -1 if unavailable.</summary>
    public static int ReadStateCode()
    {
        if (!TryGetAddon(out AtkUnitBase* addon))
            return -1;
        return ReadStateCode(addon);
    }

    internal static int ReadStateCode(AtkUnitBase* addon)
        => addon != null && addon->AtkValues != null && addon->AtkValuesCount > 0
            ? addon->AtkValues[0].Int
            : -1;

    /// <summary>Read a string AtkValue by index (e.g. an action label at [7]), or null.</summary>
    public static string? ReadActionLabel(int index)
    {
        if (!TryGetAddon(out AtkUnitBase* addon) || addon->AtkValues == null)
            return null;
        if (index < 0 || index >= addon->AtkValuesCount)
            return null;

        AtkValue v = addon->AtkValues[index];
        if (!v.Type.ToString().Contains("String"))
            return null;
        return v.String.ToString();
    }

    /// <summary>
    /// The action buttons currently offered by a call / self-action popup, left to right. Labels live in
    /// consecutive string AtkValues from <see cref="MjConstants.ActionButtonBaseIndex"/>.
    /// </summary>
    public static IReadOnlyList<ActionOption> ReadActionOptions()
    {
        if (!TryGetAddon(out AtkUnitBase* addon) || addon->AtkValues == null)
            return Array.Empty<ActionOption>();

        var options = new List<ActionOption>();
        for (int i = MjConstants.ActionButtonBaseIndex; i < addon->AtkValuesCount; i++)
        {
            AtkValue v = addon->AtkValues[i];
            if (!v.Type.ToString().Contains("String"))
                break;

            string? label = v.String.ToString();
            if (string.IsNullOrEmpty(label))
                break;

            options.Add(new ActionOption(label, i - MjConstants.ActionButtonBaseIndex));
        }

        return options;
    }

    public static bool TryReadHand(out HandSnapshot snapshot, bool skipDrawnSlot = false)
    {
        snapshot = default;
        if (!TryGetAddon(out AtkUnitBase* addon))
            return false;

        var counts = new int[Tiles.TypeCount];
        var akaByType = new int[Tiles.TypeCount];
        var slots = new int[14];
        var icons = new int[14];
        Array.Fill(slots, -1);
        Array.Fill(icons, -1);
        int read = 0;
        int visible = 0;

        int slotLimit = skipDrawnSlot ? MjConstants.HandTileNodeIds.Length : 14;
        for (int i = 0; i < slotLimit; i++)
        {
            uint id = i < MjConstants.HandTileNodeIds.Length
                ? MjConstants.HandTileNodeIds[i]
                : MjConstants.DrawnTileNodeId;

            AtkResNode* node = addon->GetNodeById(id);
            if (!IsEffectivelyVisible(node))
                continue;

            visible++;
            string? path = ReadHandTileTexture(node);
            if (EmjTiles.TryIconId(path, out int iconId) && EmjTiles.TryFromIconId(iconId, out int tile, out bool isAka))
            {
                counts[tile]++;
                slots[i] = tile;
                icons[i] = iconId;
                if (isAka) akaByType[tile]++;
                read++;
            }
        }

        IReadOnlyList<Meld> melds = ReadMelds(addon, out int meldAka);
        snapshot = new HandSnapshot(counts, akaByType, read, ToNotation(counts), slots, icons, melds, visible, meldAka);
        return read > 0;
    }

    /// <summary>
    /// Screen-space bounding box of a hand slot's tile node (0-12 = closed hand left to right, 13 = the
    /// drawn tile), for painting an overlay over the live board.
    /// </summary>
    public static bool TryGetHandSlotRect(int slot, out Vector2 min, out Vector2 max)
    {
        min = default;
        max = default;
        if (slot is < 0 or > 13 || !TryGetAddon(out AtkUnitBase* addon))
            return false;

        uint id = slot < MjConstants.HandTileNodeIds.Length
            ? MjConstants.HandTileNodeIds[slot]
            : MjConstants.DrawnTileNodeId;

        AtkResNode* node = addon->GetNodeById(id);
        if (node == null || !node->IsVisible())
            return false;

        Vector2 scale = NodeScale(node);
        min = new Vector2(node->ScreenX, node->ScreenY);
        max = min + new Vector2(node->Width * scale.X, node->Height * scale.Y);
        return true;
    }

    /// <summary>
    /// Screen-space box of the game's action button showing <paramref name="label"/> ("Pon", "Pass", ...),
    /// found by its text node. Read-only: used to paint a marker over the button, never to press it.
    /// </summary>
    public static bool TryGetActionButtonRect(string label, out Vector2 min, out Vector2 max)
    {
        min = default;
        max = default;
        if (string.IsNullOrEmpty(label) || !TryGetAddon(out AtkUnitBase* addon))
            return false;

        AtkResNode* text = null;
        AtkUldManager* root = &addon->UldManager;
        if (root->NodeList == null)
            return false;
        for (int i = 0; i < root->NodeListCount && text == null; i++)
            text = FindTextNode(root->NodeList[i], label, depth: 0);
        if (text == null)
            return false;

        // Prefer the enclosing button over the bare text; a far larger ancestor is a container, not the button.
        AtkResNode* box = text;
        AtkResNode* up = text->ParentNode;
        for (int hops = 0; up != null && hops < 3; hops++, up = up->ParentNode)
        {
            if (up->Width >= text->Width && up->Height >= text->Height
                && up->Width <= Math.Max(text->Width * 4, 320) && up->Height <= Math.Max(text->Height * 5, 140))
            {
                box = up;
            }
        }

        Vector2 scale = NodeScale(box);
        min = new Vector2(box->ScreenX, box->ScreenY);
        max = min + new Vector2(box->Width * scale.X, box->Height * scale.Y);
        return max.X - min.X > 4f && max.Y - min.Y > 4f;
    }

    private static AtkResNode* FindTextNode(AtkResNode* node, string label, int depth)
    {
        if (node == null || depth > MjConstants.NodeWalkMaxDepth || !node->IsVisible())
            return null;

        if (node->Type == NodeType.Text)
        {
            string text = ((AtkTextNode*)node)->NodeText.ToString();
            return text.Trim().Equals(label, StringComparison.OrdinalIgnoreCase) ? node : null;
        }

        if ((int)node->Type >= 1000)
        {
            AtkComponentBase* component = ((AtkComponentNode*)node)->Component;
            if (component != null && component->UldManager.NodeList != null)
            {
                AtkUldManager* uld = &component->UldManager;
                for (int i = 0; i < uld->NodeListCount; i++)
                {
                    AtkResNode* found = FindTextNode(uld->NodeList[i], label, depth + 1);
                    if (found != null)
                        return found;
                }
            }
        }

        return null;
    }

    private static Vector2 NodeScale(AtkResNode* node)
    {
        var scale = new Vector2(node->ScaleX, node->ScaleY);
        for (AtkResNode* parent = node->ParentNode; parent != null; parent = parent->ParentNode)
            scale *= new Vector2(parent->ScaleX, parent->ScaleY);
        return scale;
    }

    /// <summary>Read the whole visible table state. Best-effort: returns null when the addon is not up.</summary>
    public static BoardSnapshot? TryReadBoard(bool readRoundWind = true)
    {
        if (!TryGetAddon(out AtkUnitBase* addon))
            return null;

        var rivers = new IReadOnlyList<int>[MjConstants.RiverNodeIds.Length];
        var riverAka = new IReadOnlyList<bool>[MjConstants.RiverNodeIds.Length];
        for (int i = 0; i < rivers.Length; i++)
            rivers[i] = ReadRiver(addon, MjConstants.RiverNodeIds[i].FirstSlot, out riverAka[i]);

        var dora = new List<int>();
        CollectTiles(addon->GetNodeById(MjConstants.DoraGroupNodeId), dora, depth: 0);

        var meldTiles = new List<int>();
        var oppMeldsBySeat = new OpponentSeatMelds[4];
        oppMeldsBySeat[0] = new OpponentSeatMelds(0, Array.Empty<int>(), 0, false);

        var oppSlotTiles = new List<int>();
        // Opponent meld strips follow panel order: seat 1 -> 113 family (0..3), seat 2 -> 114 (4..7), seat 3 -> 115 (8..11).
        for (int seat = 1; seat < 4; seat++)
        {
            int startIdx = (seat - 1) * 4;
            var seatTiles = new List<int>();
            int seatOpenMelds = 0;
            int seatAka = 0;
            bool allTriplets = true;

            for (int slot = 0; slot < 4 && startIdx + slot < MjConstants.OpponentMeldAreaNodeIds.Length; slot++)
            {
                uint id = MjConstants.OpponentMeldAreaNodeIds[startIdx + slot];
                oppSlotTiles.Clear();
                int slotAka = 0;
                CollectTilesWithAka(addon->GetNodeById(id), oppSlotTiles, ref slotAka, depth: 0);
                if (oppSlotTiles.Count == 0)
                    continue;
                if (Meld.CollapseTripledRead(oppSlotTiles) == 3)
                    slotAka /= 3;

                if (oppSlotTiles.Count == 2 && oppSlotTiles[0] == oppSlotTiles[1])
                {
                    // Concealed ankan displays 2 face-up + 2 face-down tiles: count all 4 in seen, but not as an open meld.
                    int t = oppSlotTiles[0];
                    for (int c = 0; c < 4; c++)
                        meldTiles.Add(t);
                }
                else
                {
                    meldTiles.AddRange(oppSlotTiles);
                    seatTiles.AddRange(oppSlotTiles);
                    seatAka += slotAka;
                    seatOpenMelds++;
                    if (Meld.TryClassify(oppSlotTiles, out Meld classified) && classified.Kind == MeldKind.Chii)
                        allTriplets = false;
                }
            }

            oppMeldsBySeat[seat] = new OpponentSeatMelds(
                seatOpenMelds,
                seatTiles,
                seatAka,
                seatOpenMelds > 0 && allTriplets);
        }

        var panels = new PlayerPanel[MjConstants.PlayerPanelNodeIds.Length];
        for (int i = 0; i < panels.Length; i++)
            panels[i] = ReadPanel(addon, MjConstants.PlayerPanelNodeIds[i]);

        for (int i = 0; i < rivers.Length && i < panels.Length; i++)
            rivers[i] = WithRiichiTile(addon, i, rivers[i], ref riverAka[i], panels[i].Riichi);

        int roundWind = readRoundWind ? FindRoundWind(addon) : -1;

        return new BoardSnapshot
        {
            Rivers = rivers,
            RiverAka = riverAka,
            DoraIndicators = dora,
            OpponentMeldTiles = meldTiles,
            OpponentMeldsBySeat = oppMeldsBySeat,
            Panels = panels,
            RoundWind = roundWind,
        };
    }

    /// <summary>Scan visible text nodes for a round label such as "East 1" or "South 2", returning 0-3 or -1.</summary>
    public static int TryReadRoundWind()
        => TryGetAddon(out AtkUnitBase* addon) ? FindRoundWind(addon) : -1;

    /// <summary>
    /// Scan visible text nodes for the first round label <see cref="RoundLabel.TryParse"/> accepts, returning its
    /// round wind (0-3) and hand number (1-4, or -1 when the label carries none). False when no label is on screen.
    /// </summary>
    public static bool TryReadRoundInfo(out int roundWind, out int kyoku)
    {
        roundWind = -1;
        kyoku = -1;
        return TryGetAddon(out AtkUnitBase* addon)
            && addon->RootNode != null
            && FindRoundInfoNode(addon->RootNode, depth: 0, out roundWind, out kyoku);
    }

    private static int FindRoundWind(AtkUnitBase* addon)
    {
        if (addon->RootNode == null)
            return -1;
        return FindRoundInfoNode(addon->RootNode, depth: 0, out int wind, out _) ? wind : -1;
    }

    private static bool FindRoundInfoNode(AtkResNode* node, int depth, out int roundWind, out int kyoku)
    {
        roundWind = -1;
        kyoku = -1;
        if (node == null || depth > MjConstants.NodeWalkMaxDepth || !node->IsVisible())
            return false;

        if (node->Type == NodeType.Text)
        {
            string text = ((AtkTextNode*)node)->NodeText.ToString();
            return RoundLabel.TryParse(text, out roundWind, out kyoku);
        }

        if ((int)node->Type >= 1000)
        {
            AtkComponentBase* component = ((AtkComponentNode*)node)->Component;
            if (component != null && component->UldManager.NodeList != null)
            {
                AtkUldManager* uld = &component->UldManager;
                for (int i = 0; i < uld->NodeListCount; i++)
                {
                    if (FindRoundInfoNode(uld->NodeList[i], depth + 1, out roundWind, out kyoku))
                        return true;
                }
                return false;
            }
        }

        for (AtkResNode* child = node->ChildNode; child != null; child = child->PrevSiblingNode)
        {
            if (FindRoundInfoNode(child, depth + 1, out roundWind, out kyoku))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Read one discard river in order: slot 0 is FirstSlot, slot k is FirstSlot*10000+k.
    /// Scans all 24 slots without breaking on a hidden/empty gap so called-out tiles or rotated
    /// riichi slots cannot truncate the remainder of the river. <paramref name="aka"/> is index-aligned with the
    /// result and records whether the slot's first tile image is a red-five icon.
    /// </summary>
    private static readonly int[] riichiTileIndex = [-1, -1, -1, -1];
    private static readonly int[] riichiTile = [-1, -1, -1, -1];
    private static readonly bool[] riichiTileMissLogged = new bool[4];

    /// <summary>
    /// Seen live: the sideways tile a riichi is declared with is not in the river's regular slots, so it was
    /// missing from the river (own riichi discard never seen, calls on it "unreadable", one tile short in the
    /// seen counts). It is looked for as the one tile under the river container that the slots do not account
    /// for, on a seat showing the Riichi badge, and inserted where it was first seen so later discards still
    /// append after it.
    /// </summary>
    private static IReadOnlyList<int> WithRiichiTile(
        AtkUnitBase* addon, int seat, IReadOnlyList<int> river, ref IReadOnlyList<bool> aka, bool riichi)
    {
        if (!riichi)
        {
            riichiTileIndex[seat] = riichiTile[seat] = -1;
            riichiTileMissLogged[seat] = false;
            return river;
        }

        if (riichiTileIndex[seat] > river.Count)
            riichiTileIndex[seat] = riichiTile[seat] = -1; // river restarted

        if (riichiTile[seat] < 0)
        {
            var all = new List<int>();
            var allAka = new List<bool>();
            int akaCount = 0;
            CollectTilesWithAka(addon->GetNodeById(MjConstants.RiverNodeIds[seat].Container), all, ref akaCount, depth: 0, allAka, lenient: true);

            Span<int> surplus = stackalloc int[Tiles.TypeCount];
            foreach (int t in all)
                surplus[t]++;
            int factor = river.Count > 0 ? Math.Clamp(all.Count / river.Count, 1, 3) : 1;
            foreach (int t in river)
                surplus[t] -= factor;

            int extra = -1, extras = 0;
            for (int t = 0; t < Tiles.TypeCount; t++)
            {
                if (surplus[t] <= 0)
                    continue;
                extra = t;
                extras++;
            }

            if (extras != 1)
            {
                if (!riichiTileMissLogged[seat])
                {
                    riichiTileMissLogged[seat] = true;
                    MjLog.Info($"TRACE riichi tile: seat {seat} not found (container reads={all.Count}, slots={river.Count}, candidates={extras})");
                }
                return river;
            }

            riichiTile[seat] = extra;
            riichiTileIndex[seat] = river.Count;
            MjLog.Info($"TRACE riichi tile: seat {seat} {Tiles.Name(extra)} at river index {river.Count} (container reads={all.Count}, slots={river.Count})");
        }

        var tiles = new List<int>(river);
        var akaFlags = new List<bool>(aka);
        int at = Math.Min(riichiTileIndex[seat], tiles.Count);
        tiles.Insert(at, riichiTile[seat]);
        akaFlags.Insert(Math.Min(at, akaFlags.Count), false);
        aka = akaFlags;
        return tiles;
    }

    private static IReadOnlyList<int> ReadRiver(AtkUnitBase* addon, uint firstSlot, out IReadOnlyList<bool> aka)
    {
        var tiles = new List<int>();
        var akaFlags = new List<bool>();
        var slotTiles = new List<int>();
        var slotAkaFlags = new List<bool>();

        for (int k = 0; k <= MjConstants.RiverMaxSlots; k++)
        {
            uint id = k == 0 ? firstSlot : firstSlot * 10000u + (uint)k;
            AtkResNode* node = addon->GetNodeById(id);
            if (!IsEffectivelyVisible(node))
                continue;

            slotTiles.Clear();
            slotAkaFlags.Clear();
            int slotAka = 0;
            CollectTilesWithAka(node, slotTiles, ref slotAka, depth: 0, slotAkaFlags);
            if (slotTiles.Count == 0)
                continue;

            tiles.Add(slotTiles[0]);
            akaFlags.Add(slotAkaFlags[0]);
        }

        aka = akaFlags;
        return tiles;
    }

    /// <summary>
    /// Parse a seat's info panel from its text nodes: the wind is the one compass word, the score
    /// the integer value with largest magnitude (handles negative scores and comma separators),
    /// the riichi state a "Riichi" badge, and the name the first remaining non-badge text.
    /// </summary>
    private static PlayerPanel ReadPanel(AtkUnitBase* addon, uint id)
    {
        var texts = new List<string>();
        CollectTexts(addon->GetNodeById(id), texts, depth: 0);

        string name = string.Empty;
        string wind = string.Empty;
        int? score = null;
        bool riichi = false;
        bool paddedScore = false;

        foreach (string text in texts)
        {
            if (EmjStrings.CanonicalWind(text) is { } seatWind)
            {
                if (wind.Length == 0)
                    wind = seatWind;
            }
            else if (EmjStrings.IsRiichi(text))
            {
                riichi = true;
            }
            else if (TryParseScore(text, out int value))
            {
                // The panel shows the score twice ("025000" and "25000") and, after a hand, the points won or
                // lost ("-12600"), which can outlast the result screen. The zero-padded text is always the
                // score; without one, keep the highest-magnitude number.
                bool padded = text.Length == 6 && text[0] == '0' && text.All(char.IsAsciiDigit);
                if (padded)
                {
                    score = value;
                    paddedScore = true;
                }
                else if (!paddedScore && (score is null || Math.Abs(value) > Math.Abs(score.Value)))
                {
                    score = value;
                }
            }
            else if (name.Length == 0 && !text.Contains('!') && !text.StartsWith('+') && !text.StartsWith('-'))
            {
                name = text;
            }
        }

        return new PlayerPanel(name, wind, score, riichi);
    }

    private static bool TryParseScore(string text, out int value)
    {
        value = 0;
        if (string.IsNullOrEmpty(text) || text.StartsWith('+'))
            return false;

        // Ignore small delta/count numbers that aren't score-shaped; accept optional leading '-' and commas.
        return int.TryParse(
            text,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowThousands,
            CultureInfo.InvariantCulture,
            out value);
    }

    /// <summary>Raw, unclassified text nodes under a seat panel — used to capture localized strings for verification.</summary>
    public static IReadOnlyList<string> ReadPanelTexts(uint panelId)
    {
        if (!TryGetAddon(out AtkUnitBase* addon))
            return Array.Empty<string>();
        var texts = new List<string>();
        CollectTexts(addon->GetNodeById(panelId), texts, depth: 0);
        return texts;
    }

    private static void CollectTexts(AtkResNode* node, List<string> texts, int depth)
    {
        if (node == null || depth > MjConstants.NodeWalkMaxDepth || !node->IsVisible())
            return;

        if (node->Type == NodeType.Text)
        {
            string text = ((AtkTextNode*)node)->NodeText.ToString();
            if (!string.IsNullOrWhiteSpace(text))
                texts.Add(text.Trim());
            return;
        }

        if ((int)node->Type >= 1000)
        {
            AtkComponentBase* component = ((AtkComponentNode*)node)->Component;
            if (component != null && component->UldManager.NodeList != null)
            {
                AtkUldManager* uld = &component->UldManager;
                for (int i = 0; i < uld->NodeListCount; i++)
                    CollectTexts(uld->NodeList[i], texts, depth + 1);
                return;
            }
        }

        for (AtkResNode* child = node->ChildNode; child != null; child = child->PrevSiblingNode)
            CollectTexts(child, texts, depth + 1);
    }

    private static string lastOwnMeldNote = string.Empty;

    /// <summary>Diagnostic: per seat, how many river slots hold a tile under the strict and the lenient visibility check.</summary>
    public static string DescribeRiverReads()
    {
        if (!TryGetAddon(out AtkUnitBase* addon))
            return "no addon";

        var sb = new System.Text.StringBuilder();
        var slot = new List<int>();
        for (int i = 0; i < MjConstants.RiverNodeIds.Length; i++)
        {
            uint firstSlot = MjConstants.RiverNodeIds[i].FirstSlot;
            int strict = 0, lenient = 0;
            for (int k = 0; k <= MjConstants.RiverMaxSlots; k++)
            {
                uint id = k == 0 ? firstSlot : firstSlot * 10000u + (uint)k;
                AtkResNode* node = addon->GetNodeById(id);
                if (node == null)
                    continue;

                int aka = 0;
                slot.Clear();
                if (IsEffectivelyVisible(node))
                    CollectTilesWithAka(node, slot, ref aka, depth: 0);
                if (slot.Count > 0)
                    strict++;

                slot.Clear();
                CollectTilesWithAka(node, slot, ref aka, depth: 0, lenient: true);
                if (slot.Count > 0)
                    lenient++;
            }

            sb.Append(" seat").Append(i).Append(":strict=").Append(strict).Append("/lenient=").Append(lenient);
        }

        return sb.ToString();
    }

    public static IReadOnlyList<Meld> ReadMelds()
        => TryGetAddon(out AtkUnitBase* addon) ? ReadMelds(addon, out _) : Array.Empty<Meld>();

    private static IReadOnlyList<Meld> ReadMelds(AtkUnitBase* addon, out int meldAka)
    {
        meldAka = 0;
        if (MjConstants.MeldGroupNodeIds.Length == 0)
            return Array.Empty<Meld>();

        var melds = new List<Meld>();
        var tiles = new List<int>();
        var lenientTiles = new List<int>();
        var note = new System.Text.StringBuilder();

        foreach (uint id in MjConstants.MeldGroupNodeIds)
        {
            AtkResNode* container = addon->GetNodeById(id);
            if (container == null || !container->IsVisible())
                continue;

            tiles.Clear();
            int slotAka = 0;
            CollectTilesWithAka(container, tiles, ref slotAka, depth: 0);

            int strictRaw = tiles.Count;
            if (Meld.CollapseTripledRead(tiles) == 3)
                slotAka /= 3;

            bool classified = Meld.TryClassify(tiles, out Meld meld)
                || (tiles.Count == 2 && tiles[0] == tiles[1] && Meld.TryClassify(tiles, faceDownCount: 2, out meld));

            // Seen live: a pon's sideways (called) tile fails the strict visibility check, leaving two identical
            // tiles that look like a concealed kan. Re-read the slot accepting every visible node; a full
            // three- or four-tile set from that read wins over a missing or two-tile strict read.
            int lenientRaw = -1;
            if (!classified || meld.Kind == MeldKind.Kan)
            {
                lenientTiles.Clear();
                int lenientAka = 0;
                CollectTilesWithAka(container, lenientTiles, ref lenientAka, depth: 0, lenient: true);
                lenientRaw = lenientTiles.Count;
                if (Meld.CollapseTripledRead(lenientTiles) == 3)
                    lenientAka /= 3;
                if (lenientTiles.Count > tiles.Count && Meld.TryClassify(lenientTiles, out Meld lenientMeld))
                {
                    meld = lenientMeld;
                    slotAka = lenientAka;
                    classified = true;
                }
            }

            note.Append(' ').Append(id).Append(":strict=").Append(strictRaw).Append("/lenient=").Append(lenientRaw)
                .Append("->").Append(classified ? meld.ToString() : "unclassified");

            if (!classified)
                continue;

            // A 4-of-a-kind kan of any five always includes that suit's single red five in Doman Mahjong,
            // even when the red copy sits face-down in a concealed ankan.
            if (meld.Kind == MeldKind.Kan
                && meld.Tiles[0] is EmjTiles.RedFiveMan or EmjTiles.RedFivePin or EmjTiles.RedFiveSou
                && slotAka == 0)
            {
                slotAka = 1;
            }

            meldAka += slotAka;
            melds.Add(meld);
        }

        string noteText = note.ToString();
        if (noteText != lastOwnMeldNote)
        {
            lastOwnMeldNote = noteText;
            if (noteText.Length > 0)
                MjLog.Info("TRACE own melds:" + noteText);
        }

        return melds;
    }

    private static void CollectTiles(AtkResNode* node, List<int> tiles, int depth)
    {
        int ignored = 0;
        CollectTilesWithAka(node, tiles, ref ignored, depth);
    }

    /// <param name="node">Root of the walk.</param>
    /// <param name="tiles">Receives each decoded tile in walk order.</param>
    /// <param name="akaCount">Incremented for every red-five icon.</param>
    /// <param name="depth">Current walk depth.</param>
    /// <param name="akaFlags">Optional: receives one red-five flag per entry added to <paramref name="tiles"/>.</param>
    /// <param name="lenient">Accept any node the game marks visible, ignoring alpha and scale (sideways tiles fail the strict check).</param>
    private static void CollectTilesWithAka(AtkResNode* node, List<int> tiles, ref int akaCount, int depth, List<bool>? akaFlags = null, bool lenient = false)
    {
        if (node == null || depth > MjConstants.NodeWalkMaxDepth)
            return;
        if (lenient ? !node->IsVisible() : !IsEffectivelyVisible(node))
            return;

        if (node->Type == NodeType.Image)
        {
            string? path = GetTexturePath((AtkImageNode*)node);
            if (EmjTiles.TryFromTexturePath(path, out int tile, out bool isAka))
            {
                tiles.Add(tile);
                akaFlags?.Add(isAka);
                if (isAka)
                    akaCount++;
            }
            return;
        }

        if ((int)node->Type >= 1000)
        {
            AtkComponentBase* component = ((AtkComponentNode*)node)->Component;
            if (component != null && component->UldManager.NodeList != null)
            {
                AtkUldManager* uld = &component->UldManager;
                for (int i = 0; i < uld->NodeListCount; i++)
                    CollectTilesWithAka(uld->NodeList[i], tiles, ref akaCount, depth + 1, akaFlags, lenient);
                return;
            }
        }

        for (AtkResNode* child = node->ChildNode; child != null; child = child->PrevSiblingNode)
            CollectTilesWithAka(child, tiles, ref akaCount, depth + 1, akaFlags, lenient);
    }

    /// <summary>Hand tile node -> button (NodeList[0]) -> image (NodeList[ImageIndex]) -> texture path, visibility- and alpha-checked at every step.</summary>
    private static string? ReadHandTileTexture(AtkResNode* node)
    {
        if (!IsEffectivelyVisible(node) || (int)node->Type < 1000)
            return null;

        AtkComponentBase* component = ((AtkComponentNode*)node)->Component;
        if (component == null)
            return null;

        AtkResNode* button = GetChildFromUld(&component->UldManager, MjConstants.HandButtonNodeListIndex);
        if (!IsEffectivelyVisible(button) || (int)button->Type < 1000)
            return null;

        AtkComponentBase* buttonComponent = ((AtkComponentNode*)button)->Component;
        if (buttonComponent == null)
            return null;

        AtkResNode* image = GetChildFromUld(&buttonComponent->UldManager, MjConstants.HandImageNodeListIndex);
        if (!IsEffectivelyVisible(image) || image->Type != NodeType.Image)
            return null;

        return GetTexturePath((AtkImageNode*)image);
    }

    private static bool IsEffectivelyVisible(AtkResNode* node)
        => node != null
           && node->IsVisible()
           && node->Color.A > 0
           && node->ScaleX > 0.01f
           && node->ScaleY > 0.01f;

    private static AtkResNode* GetChildFromUld(AtkUldManager* uld, int index)
    {
        if (uld == null || uld->NodeList == null || index < 0 || index >= uld->NodeListCount)
            return null;
        return uld->NodeList[index];
    }

    public static string? GetTexturePath(AtkImageNode* node)
    {
        if (node == null)
            return null;

        AtkUldPartsList* partsList = node->PartsList;
        if (partsList == null)
            return null;

        uint partId = node->PartId;
        if (partId >= partsList->PartCount)
            return null;

        AtkUldAsset* asset = partsList->Parts[partId].UldAsset;
        if (asset == null || asset->AtkTexture.TextureType != TextureType.Resource)
            return null;

        var resource = asset->AtkTexture.Resource;
        if (resource == null)
            return null;

        var handle = resource->TexFileResourceHandle;
        if (handle == null)
            return null;

        return handle->ResourceHandle.FileName.ToString();
    }

    private static string ToNotation(int[] counts)
    {
        var sb = new System.Text.StringBuilder();
        AppendSuit(sb, counts, 0, 'm');
        AppendSuit(sb, counts, 9, 'p');
        AppendSuit(sb, counts, 18, 's');

        var honors = new System.Text.StringBuilder();
        for (int r = 0; r < 7; r++)
            for (int n = 0; n < counts[27 + r]; n++)
                honors.Append((char)('1' + r));
        if (honors.Length > 0)
            sb.Append(honors).Append('z');

        return sb.ToString();
    }

    private static void AppendSuit(System.Text.StringBuilder sb, int[] counts, int start, char suit)
    {
        bool any = false;
        for (int r = 0; r < 9; r++)
            for (int n = 0; n < counts[start + r]; n++)
            {
                sb.Append((char)('1' + r));
                any = true;
            }
        if (any)
            sb.Append(suit);
    }
}
