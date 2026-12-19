using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using MahjongXiv.Core;
using MahjongXiv.Core.Game;
using MahjongXiv.Windows;

namespace MahjongXiv;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IDutyState DutyState { get; private set; } = null!;

    internal static Plugin Instance { get; private set; } = null!;
    internal static Configuration Cfg { get; private set; } = null!;

    internal Configuration Configuration { get; }
    internal WindowSystem WindowSystem { get; } = new("MahjongXiv");

    private readonly LiveBoard liveBoard;
    private readonly MainWindow mainWindow;
    private readonly SuggestionOverlay suggestionOverlay;

    public Plugin()
    {
        Instance = this;

        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Cfg = Configuration;

        liveBoard = new LiveBoard();
        mainWindow = new MainWindow(liveBoard);
        suggestionOverlay = new SuggestionOverlay(liveBoard);

        WindowSystem.AddWindow(mainWindow);

        CommandManager.AddHandler(MjConstants.PrimaryCommand, new CommandInfo(OnCommand)
        {
            HelpMessage = "Toggle the advisor window. /mj on|off|toggle, /mj highlight [on|off]. Read-only debug: dump|tree|board|state|melds|values|options|round.",
        });
        CommandManager.AddHandler(MjConstants.AliasCommand, new CommandInfo(OnCommand)
        {
            HelpMessage = "Alias for /mj.",
        });

        PluginInterface.UiBuilder.Draw += WindowSystem.Draw;
        PluginInterface.UiBuilder.Draw += suggestionOverlay.Draw;
        PluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;
        PluginInterface.UiBuilder.OpenConfigUi += ToggleMainUi;
    }

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        PluginInterface.UiBuilder.Draw -= suggestionOverlay.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleMainUi;

        WindowSystem.RemoveAllWindows();
        mainWindow.Dispose();

        CommandManager.RemoveHandler(MjConstants.PrimaryCommand);
        CommandManager.RemoveHandler(MjConstants.AliasCommand);
    }

    private void OnCommand(string command, string args)
    {
        string[] parts = args.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        switch (parts.Length == 0 ? string.Empty : parts[0])
        {
            case "on":
                SetEnabled(true);
                break;
            case "off":
                SetEnabled(false);
                break;
            case "toggle":
                SetEnabled(!Cfg.Enabled);
                break;
            case "highlight":
                string sub = parts.Length > 1 ? parts[1] : "toggle";
                Cfg.HighlightSuggestedTile = sub switch
                {
                    "on" => true,
                    "off" => false,
                    _ => !Cfg.HighlightSuggestedTile,
                };
                Cfg.Save();
                MjLog.Info($"Tile highlight {(Cfg.HighlightSuggestedTile ? "ON" : "OFF")}.");
                break;
            case "dump":
                EmjAddonDumper.Dump();
                break;
            case "tree":
                EmjAddonDumper.DumpTree();
                break;
            case "board":
                EmjAddonDumper.DumpBoard();
                break;
            case "state":
                EmjAddonDumper.DumpState();
                break;
            case "melds":
                EmjAddonDumper.DumpMelds();
                break;
            case "values":
                EmjAddonDumper.DumpValues();
                break;
            case "options":
                EmjAddonDumper.DumpOptions();
                break;
            case "round":
                MjLog.Info($"Match progress: {liveBoard.DescribeProgress()}");
                break;
            default:
                ToggleMainUi();
                break;
        }
    }

    private void SetEnabled(bool on)
    {
        Cfg.Enabled = on;
        Cfg.Save();
        if (!on)
            liveBoard.Reset();
        MjLog.Info(on ? "Advisor ON (read-only)." : "Advisor PAUSED.");
    }

    public void ToggleMainUi() => mainWindow.Toggle();
}
