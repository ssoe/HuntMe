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
    private readonly TeleporterIpcService teleporter;
    private readonly MapRenderer mapRenderer;
    private readonly MainWindow mainWindow;
    private readonly MapWindow mapWindow;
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
        teleporter = new TeleporterIpcService(pluginInterface, aetheryteList, pluginLog);
        mapRenderer = new MapRenderer(config, client, mapTextures, aetherytes, teleporter, clientState, objectTable, gameGui);

        configWindow = new ConfigWindow(config, client);
        mapWindow = new MapWindow(mapRenderer);
        mainWindow = new MainWindow(
            config,
            client,
            weatherService,
            mapRenderer,
            clientState,
            gameGui,
            openConfig: () => configWindow.IsOpen = true,
            openMapPopout: () => mapWindow.IsOpen = true);

        windowSystem.AddWindow(mainWindow);
        windowSystem.AddWindow(mapWindow);
        windowSystem.AddWindow(configWindow);

        var cmdInfo = new CommandInfo(OnCommand)
        {
            HelpMessage = "Toggle HuntMe window. Subcommands: '/hm map' (pop-out S-Rank map), '/hm config' (settings).",
        };
        commandManager.AddHandler(PrimaryCommand, cmdInfo);
        commandManager.AddHandler(ShortCommand, cmdInfo);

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

    private void OnCommand(string command, string args)
    {
        var arg = args.Trim().ToLowerInvariant();
        if (arg is "config" or "settings")
        {
            configWindow.Toggle();
            return;
        }
        if (arg is "map")
        {
            mapWindow.Toggle();
            return;
        }
        mainWindow.Toggle();
    }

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

        windowSystem.RemoveAllWindows();
        client.Dispose();
    }
}
