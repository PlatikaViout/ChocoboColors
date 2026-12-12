using ChocoboColors.UI;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace ChocoboColors;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/chococolors";

    [PluginService]
    internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;

    [PluginService]
    internal static ICommandManager CommandManager { get; private set; } = null!;

    [PluginService]
    internal static IFramework Framework { get; private set; } = null!;

    [PluginService]
    internal static IPluginLog Log { get; private set; } = null!;

    [PluginService]
    internal static IClientState ClientState { get; private set; } = null!;

    [PluginService]
    internal static ICondition Condition { get; private set; } = null!;

    [PluginService]
    internal static IDataManager DataManager { get; private set; } = null!;

    [PluginService]
    internal static ITextureProvider TextureProvider { get; private set; } = null!;

    [PluginService]
    internal static IAddonLifecycle AddonLifecycle { get; private set; } = null!;

    [PluginService]
    internal static IChatGui ChatGui { get; private set; } = null!;

    [PluginService]
    internal static IGameGui GameGui { get; private set; } = null!;

    /// <summary>The stable's window for your own chocobo, opened by "Tend to Chocobo".</summary>
    private const string TendAddon = "HousingMyChocobo";

    public readonly WindowSystem WindowSystem = new("ChocoboColors");

    private readonly Configuration config;
    private readonly Feeding feeding;
    private readonly Game.FeedWatcher watcher;
    private readonly Game.AutoFeeder autoFeeder;
    private readonly MainWindow mainWindow;

    public Plugin()
    {
        config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        feeding = new Feeding(config);
        watcher = new Game.FeedWatcher(feeding);
        autoFeeder = new Game.AutoFeeder(feeding, watcher);
        mainWindow = new MainWindow(config, feeding, autoFeeder);

        WindowSystem.AddWindow(mainWindow);

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open the chocobo color helper."
        });

        AddonLifecycle.RegisterListener(AddonEvent.PostSetup, TendAddon, OnTendOpened);

        PluginInterface.UiBuilder.Draw += WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi += mainWindow.Toggle;
    }

    public void Dispose()
    {
        PluginInterface.UiBuilder.OpenMainUi -= mainWindow.Toggle;
        PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        AddonLifecycle.UnregisterListener(OnTendOpened);
        CommandManager.RemoveHandler(CommandName);

        WindowSystem.RemoveAllWindows();
        autoFeeder.Dispose();
        watcher.Dispose();
    }

    private void OnCommand(string command, string args) => mainWindow.Toggle();

    // The stable's window closes and reopens while you pick what to feed, so the plugin window only opens with it
    // and stays open.
    private void OnTendOpened(AddonEvent type, AddonArgs args)
    {
        if (config.OpenWithStable)
            mainWindow.IsOpen = true;
    }
}
