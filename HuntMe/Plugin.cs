using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using HuntMe.Services;
using HuntMe.Windows;

namespace HuntMe;

public sealed class Plugin : IDalamudPlugin
{
    private const string PrimaryCommand = "/huntme";
    private const string ShortCommand = "/hm";
    private const string MapCommand = "/hmap";
    private const string CounterCommand = "/hcount";
    private const string ConfigShortCommand = "/hmc";
    private const string ConfigCommand = "/hmconfig";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly IClientState clientState;
    private readonly IPlayerState playerState;
    private readonly WindowSystem windowSystem = new("HuntMe");

    private readonly Configuration config;
    private readonly HuntMeClient client;
    private readonly WeatherForecastService weatherService;
    private readonly MapTextureService mapTextures;
    private readonly AetheryteMapService aetherytes;
    private readonly TeleporterService teleporter;
    private readonly MapRenderer mapRenderer;
    private readonly KillCounterService killCounter;
    private readonly MainWindow mainWindow;
    private readonly MapWindow mapWindow;
    private readonly KillCounterWindow killCounterWindow;
    private readonly ConfigWindow configWindow;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IClientState clientState,
        IPlayerState playerState,
        IObjectTable objectTable,
        IDataManager dataManager,
        ITextureProvider textureProvider,
        IAetheryteList aetheryteList,
        IGameGui gameGui,
        IFramework framework,
        IPluginLog pluginLog)
    {
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;
        this.clientState = clientState;
        this.playerState = playerState;

        config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        config.Initialize(pluginInterface);

        client = new HuntMeClient(config, pluginLog);
        weatherService = new WeatherForecastService(dataManager);
        mapTextures = new MapTextureService(textureProvider);
        aetherytes = new AetheryteMapService(dataManager, textureProvider);
        teleporter = new TeleporterService(aetheryteList, pluginLog);
        mapRenderer = new MapRenderer(config, client, mapTextures, aetherytes, teleporter, clientState, objectTable, gameGui);
        killCounter = new KillCounterService(config, clientState, objectTable, dataManager, framework, pluginLog);

        configWindow = new ConfigWindow(config, client);
        mapWindow = new MapWindow(mapRenderer);
        killCounterWindow = new KillCounterWindow(config, killCounter);
        mainWindow = new MainWindow(
            config,
            client,
            weatherService,
            mapRenderer,
            killCounter,
            killCounterWindow,
            clientState,
            gameGui,
            openConfig: () => configWindow.IsOpen = true,
            openMapPopout: () => mapWindow.IsOpen = true);

        windowSystem.AddWindow(mainWindow);
        windowSystem.AddWindow(mapWindow);
        windowSystem.AddWindow(killCounterWindow);
        windowSystem.AddWindow(configWindow);

        var mainCmdInfo = new CommandInfo(OnMainCommand)
        {
            HelpMessage = "Toggle HuntMe main window.",
        };
        var mapCmdInfo = new CommandInfo(OnMapCommand)
        {
            HelpMessage = "Toggle HuntMe S-Rank map window.",
        };
        var counterCmdInfo = new CommandInfo(OnCounterCommand)
        {
            HelpMessage = "Toggle HuntMe S-Rank kill counter window.",
        };
        var configCmdInfo = new CommandInfo(OnConfigCommand)
        {
            HelpMessage = "Toggle HuntMe settings window.",
        };

        commandManager.AddHandler(PrimaryCommand, mainCmdInfo);
        commandManager.AddHandler(ShortCommand, mainCmdInfo);
        commandManager.AddHandler(MapCommand, mapCmdInfo);
        commandManager.AddHandler(CounterCommand, counterCmdInfo);
        commandManager.AddHandler(ConfigShortCommand, configCmdInfo);
        commandManager.AddHandler(ConfigCommand, configCmdInfo);

        clientState.Login += OnPlayerContextChanged;
        clientState.TerritoryChanged += OnTerritoryChanged;

        pluginInterface.UiBuilder.Draw += DrawUi;
        pluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;
        pluginInterface.UiBuilder.OpenConfigUi += ToggleConfigUi;

        SyncPlayerWorld();
        client.StartOrRestart();
    }

    private void OnPlayerContextChanged() => SyncPlayerWorld();
    private void OnTerritoryChanged(uint _) => SyncPlayerWorld();

    private void SyncPlayerWorld()
    {
        if (!playerState.IsLoaded) return;
        var worldId = (ushort)playerState.CurrentWorld.RowId;
        if (worldId != 0)
        {
            client.NotifyPlayerWorld(worldId);
        }
    }

    private void OnMainCommand(string command, string args) => mainWindow.Toggle();
    private void OnMapCommand(string command, string args) => mapWindow.Toggle();
    private void OnCounterCommand(string command, string args) => killCounterWindow.Toggle();
    private void OnConfigCommand(string command, string args) => configWindow.Toggle();

    private void DrawUi() => windowSystem.Draw();
    private void ToggleMainUi() => mainWindow.Toggle();
    private void ToggleConfigUi() => configWindow.Toggle();

    public void Dispose()
    {
        clientState.Login -= OnPlayerContextChanged;
        clientState.TerritoryChanged -= OnTerritoryChanged;

        pluginInterface.UiBuilder.Draw -= DrawUi;
        pluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;
        pluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUi;

        commandManager.RemoveHandler(PrimaryCommand);
        commandManager.RemoveHandler(ShortCommand);
        commandManager.RemoveHandler(MapCommand);
        commandManager.RemoveHandler(CounterCommand);
        commandManager.RemoveHandler(ConfigShortCommand);
        commandManager.RemoveHandler(ConfigCommand);

        windowSystem.RemoveAllWindows();
        killCounter.Dispose();
        client.Dispose();
    }
}
