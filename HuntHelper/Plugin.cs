using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Command;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using HuntHelper.Gui;
using HuntHelper.Gui.Native;
using HuntHelper.Gui.Resource;
using HuntHelper.Managers;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.MapData;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace HuntHelper
{
    public sealed class Plugin : IDalamudPlugin
    {
        public string Name => PluginInterface.Manifest.Name;

        private const string MapWindowCommand = "/hh";
        private const string MapWindowPresetOne = "/hh1";
        private const string MapWindowPresetTwo = "/hh2";
        private const string MapWindowPresetOneSave = "/hh1save";
        private const string MapWindowPresetTwoSave = "/hh2save";
        private const string SRankWindowCommand = "/hhs";
        private const string NextSRankMobCommand = "/hhsn";
        private const string CounterCommand = "/hhc";
        private const string SpawnPointCommand = "/hhr";
        private const string AfkSpotCommand = "/hhafk";
        private const string KirlirgerCommand = "/hhos";
        private const string SSMinionCommand = "/hhss";
        private const string TriggerPresetsCommand = "/hhtrigger";
        private const string QuickBarCommand = "/hhbar";
        private const string STriggerOverlayCommand = "/hhsc";
        private const string DebugCommand = "/hhdebug";

        [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
        private ICommandManager CommandManager { get; init; }
        private IDalamudPluginInterface PluginInterface { get; init; }
        private IClientState ClientState { get; init; }
        private ICondition Condition { get; init; }
        private IObjectTable ObjectTable { get; init; }
        private IPlayerState PlayerState { get; init; }

        private readonly NearbyPlayerCounter _nearbyPlayers;
        private readonly WorldTravelQueueEstimator _queueEstimator;
        private readonly HuntInstanceObserver _instanceObserver = new();
        private readonly HuntDeathMonitor _sDeathMonitor = new();
        private long _nextTrainScan;
        private long _nextDeathCheck;
        private long _nextSSMinionSightScan;
        private long _nextNativeSnapshot;
        private bool _lastNativeEnabled;
        private readonly Action<string, Vector2> _saveNativeSize;
        private string? _lastTrainScanError;

        private Configuration Configuration { get; init; }
        private MapUI MapUi { get; init; }
        private HuntTrainUI SRankUI { get; init; }
        private readonly IFontHandle? _copyLabelFont;
        private NativeTrainRuntime NativeTrains { get; init; }
        private TrainManager SRankManager { get; init; }
        private HuntPointMacroManager PointMacros { get; init; }
        private HuntPointMacroUI PointMacroUI { get; init; }
        private BucketFeedCache BucketCache { get; init; }
        private NarrowRiftBucketClient RiftBucket { get; init; }
        private AfkSpotClient AfkSpots { get; init; }
        private KirlirgerClient Kirlirger { get; init; }
        private SSMinionBroadcastManager SSMinionBroadcast { get; init; }
        private BearSKillClient BearSKills { get; init; }
        private STrainKillVerifier SKillVerifier { get; init; }
        private SonarChatRecorder SonarRecorder { get; init; }
        private EorzeaChatClock EorzeaClock { get; init; }
        private CounterUI CounterUI { get; init; }
        private STriggerOverlayService STriggerOverlay { get; init; }
        private STriggerOverlayUI STriggerOverlayUI { get; init; }
        private PointerUI PointerUI { get; init; }
        private SpawnPointFinderUI SpawnPointFinderUI { get; init; }
        private HuntManager HuntManager { get; init; }
        private MapDataManager MapDataManager { get; init; }
        private ChatCoordinateObserver ChatCoordObserver { get; init; }

        public static string PluginDir { get; set; } = string.Empty;
        private DebugUI DebugUI { get; set; } = null!;

        public Plugin(
            IDalamudPluginInterface pluginInterface,
            IFramework framework,
            ICommandManager commandManager,
            IClientState clientState,
            IPlayerState playerState,
            ICondition condition,
            IObjectTable objectTable,
            IDataManager dataManager,
            IChatGui chatGui,
            IFlyTextGui flyTextGui,
            IGameGui gameGui,
            IFateTable fateTable,
            IPluginLog pluginLog,
            IAetheryteList aeth,
            IGameInteropProvider gameInterop,
            ISigScanner scanner,
            ITargetManager targets,
            INotificationManager notificationManager)
        {
            CommandManager = commandManager;
            PluginInterface = pluginInterface;
            ClientState = clientState;
            Condition = condition;
            PlayerState = playerState;
            ObjectTable = objectTable;
            _nearbyPlayers = new(clientState, playerState, condition, objectTable);

            PluginLog.Logger = pluginLog;

            if (pluginInterface.InstalledPlugins.Any(plugin => plugin.InternalName is "HuntHelperCN" or "RankA helper" && plugin.IsLoaded))
                throw new InvalidOperationException("请先在卫月停用 RankA/S Helper 或旧版 HuntHelperCN，再启用 S车助手。");

            PluginDir = pluginInterface.AssemblyLocation.Directory?.FullName!;

            if (!GuiResources.LoadGuiText(clientState.ClientLanguage))
            {
                PluginLog.Error("Unable to find localisation file. What did you do?! gonna crash ok");
            }

            MapHelpers.SetUp(dataManager, clientState);
            Constants.SetCounterLanguage(clientState.ClientLanguage);

            var loadedConfig = pluginInterface.GetPluginConfig() as Configuration;
            var freshConfig = loadedConfig == null;
            Configuration = loadedConfig ?? new Configuration();
            Configuration.Initialize(pluginInterface);
            _queueEstimator = new(clientState, playerState, condition, Configuration, _nearbyPlayers, gameGui);

            if (Configuration.RepairLegacyMapImageVisibility()) Configuration.Save();
            if (!Configuration.AutoMapImagesInitialized)
            {
                Configuration.UseMapImages = true;
                Configuration.AutoMapImagesInitialized = true;
                Configuration.Save();
            }

            MapDataManager = new MapDataManager(Path.Combine(PluginDir, @"Data\SpawnPointData.json"));
            HuntManager? huntManagerRef = null;
            SRankManager = new TrainManager(chatGui, gameGui, Path.Combine(pluginInterface.ConfigDirectory.FullName, "SRankTrain.json"),
                playerState, mob => huntManagerRef?.GetSRankVersion(mob.MobID).HasValue ?? false)
            {
                WorldTabOrder = () => Configuration.SRankTrain.HuntTrainWorldTabOrder ??= new(),
            };
            _instanceObserver.RecordsForWorld = w => SRankManager.GetTrainRecords(w);
            huntManagerRef = HuntManager = new HuntManager(pluginInterface, SRankManager, chatGui, flyTextGui, Configuration.TTSVolume,
                MapHelpers.GetHuntTerritories(MapDataManager.SpawnPointsList.Select(m => (uint)m.MapID)));
            EorzeaClock = new EorzeaChatClock(chatGui);

            MapUi = new MapUI(Configuration, clientState, playerState, objectTable, HuntManager, MapDataManager, gameGui);
            ChatCoordObserver = new ChatCoordinateObserver(
                gameInterop,
                new TextCoordinateChat(new ChatCoordinateMaps(dataManager, clientState)),
                () => Configuration.ConvertTextMapCoordinates && clientState.IsLoggedIn,
                gameGui);

            var sonarReader = new SonarLiveReader(commandManager);
            BucketCache = new BucketFeedCache(
                diskCachePath: Path.Combine(pluginInterface.ConfigDirectory.FullName, "point-center-cache.json"));
            BucketCache.LocalSKillsProvider = () =>
            {
                if (!sonarReader.TryReadSKills(out var kills, out _) || kills.Count == 0) return [];
                var list = new List<(uint MobId, string WorldName, uint Instance, long KilledMs)>(kills.Count);
                for (var i = 0; i < kills.Count; i++)
                {
                    var k = kills[i];
                    if (k.KilledUtc is not { } kt) continue;
                    var wName = CnWorldCatalog.ResolveWorldName(k.WorldId);
                    if (string.IsNullOrEmpty(wName)) continue;
                    list.Add((k.MobId, wName, k.Instance, new DateTimeOffset(DateTime.SpecifyKind(kt, DateTimeKind.Utc)).ToUnixTimeMilliseconds()));
                }
                return list;
            };
            BucketCache.LocalObservationsProvider = territoryId =>
            {
                return sonarReader.TryReadABObservations(
                    territoryId,
                    wid => CnWorldCatalog.ResolveWorldName(wid),
                    tid =>
                    {
                        var zone = dataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(tid);
                        if (zone == null || zone.Value.Map.ValueNullable is not { } map || map.TerritoryType.RowId != tid)
                            return 0f;
                        return map.SizeFactor;
                    },
                    out var obs)
                    ? obs
                    : [];
            };

            var nestReader = new NestLiveReader(BucketCache);
            SonarRecorder = new SonarChatRecorder(chatGui, clientState, dataManager, HuntManager, SRankManager,
                Configuration, _instanceObserver.GetMapInstances)
            {
                ReadSnapshot = sonarReader.TryRead,
                ReadLocalSKills = () => sonarReader.TryReadSKills(out var sk, out _) ? sk : [],
                RequestRelayData = sonarReader.TryRequestRelayData,
                NestReader = nestReader,
                ResolveMap = territory =>
                {
                    var zone = dataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory);
                    if (zone == null || zone.Value.Map.ValueNullable is not { } map || map.TerritoryType.RowId != territory)
                        return default;
                    return new(zone.Value.Map.RowId, map.SizeFactor, (int)zone.Value.ExVersion.RowId, MapHelpers.GetMapName(territory));
                },
                SaveWorldOrder = Configuration.Save,
            };

            Configuration.PointMacros ??= new();
            var macroDefaultsChanged = Configuration.PointMacros.UpgradeLegacyDefaults(isFreshInstall: freshConfig);
            macroDefaultsChanged |= Configuration.UpgradeRiftMacroDefault();
            if (macroDefaultsChanged) Configuration.Save();

            PointMacros = new HuntPointMacroManager(Configuration, playerState, clientState, framework)
            {
                FormatName = GameHuntNameMask.Create(scanner, clientState, pluginLog),
                IsCurrentTarget = mob => targets.Target is IBattleNpc npc &&
                    npc.NameId == mob.MobID && npc.Name.TextValue == mob.Name,
            };

            PointMacroUI = new HuntPointMacroUI(Configuration.PointMacros, Configuration.Save, () => PointMacros.Busy, () => PointMacros.Status, PointMacros.Cancel,
                (text, _) => PointMacros.SendTemplate(text, SRankUI?.SelectedMacroMob, "S"),
                selectedSMob: () => SRankUI?.SelectedMacroMob, currentWorld: () => playerState.CurrentWorld.RowId);
            PointMacroUI.SendSavedEntry = (entry, _) =>
                PointMacros.SendTemplate(entry.SendText, SRankUI?.SelectedMacroMob, "S");
            PointMacroUI.FormatHuntName = PointMacros.DisplayName;
            PointMacroUI.TargetPlayer = () =>
            {
                if (targets.Target is not IPlayerCharacter player) return null;
                var home = player.HomeWorld;
                if (home.RowId == 0 || home.ValueNullable is not { } world) return null;
                return (player.Name.TextValue, home.RowId, world.Name.ToString());
            };
            PointMacroUI.ThanksWorlds = () =>
            {
                var worlds = MapHelpers.GetImportableWorlds(playerState.CurrentWorld.RowId, out var chineseRegion);
                return HuntFinderWorldCatalog.ForTriggerThanks(worlds, chineseRegion);
            };
            PointMacroUI.ReadRiftMacro = () => Configuration.RiftMacro;
            PointMacroUI.WriteRiftMacro = Configuration.SaveRiftMacro;
            PointMacroUI.GetClickCoordOpensMap = () => Configuration.SRankTrain.ClickCoordOpensMap;
            PointMacroUI.SetClickCoordOpensMap = value => { Configuration.SRankTrain.ClickCoordOpensMap = value; Configuration.Save(); };
            PointMacroUI.GetShowQuickBar = _ => Configuration.SRankTrain.ShowQuickBar;
            PointMacroUI.SetShowQuickBar = (_, value) => { Configuration.SRankTrain.ShowQuickBar = value; Configuration.Save(); };
            PointMacroUI.GetQuickBarOpacity = _ => Configuration.WindowBgOpacity;
            PointMacroUI.SetQuickBarOpacity = (_, value) => { Configuration.WindowBgOpacity = Math.Clamp(value, 0.15f, 1.0f); Configuration.Save(); };

            SRankUI = new HuntTrainUI(SRankManager, Configuration, _instanceObserver.GetMapInstances, MapUi.ToggleWindow,
                mob => HuntManager.GetSRankVersion(mob.MobID), HuntManager.SRankRoster, "S",
                () => SonarRecorder.CombinedSStatus, PointMacros, () => PointMacroUI.ToggleWindow("S"));
            SRankUI.RequestLiveSync = () => SonarRecorder.TriggerManualSync(Environment.TickCount64);
            SRankUI.CompactRelayStatus = () => SonarRecorder.CompactSStatus;
            SRankUI.MacroLibrary = PointMacroUI.Library;
            SRankUI.UseQuickBarMacro = (entry, targetMob) =>
            {
                if (entry.CopyOnly)
                {
                    if (HuntPointMacro.TryRenderNativeText(entry.Text, targetMob, "S", playerState.CurrentWorld.RowId, out var text, PointMacros.DisplayName))
                    {
                        try { Dalamud.Bindings.ImGui.ImGui.SetClipboardText(text); SRankUI.SetActionMessage($"已复制「{entry.Name}」"); }
                        catch { SRankUI.SetActionMessage("剪贴板写入失败"); }
                    }
                    return;
                }
                if (PointMacros.Busy) return;
                PointMacros.SendTemplate(entry.SendText, targetMob ?? SRankUI.SelectedMacroMob, entry.SendRank("S"));
            };

            BearSKills = new BearSKillClient();
            SKillVerifier = new STrainKillVerifier(
                SRankManager,
                () => HuntManager.RelaySpecies,
                _instanceObserver.GetMapInstances,
                () => sonarReader.TryReadSKills(out var kills, out _) ? (true, kills) : (false, new List<SonarLiveEntry>()),
                (sWorlds, ssWorlds, token) => nestReader.ReadSKillsAsync(sWorlds, ssWorlds, token),
                (worldNames, mobByEnglish, token) => BearSKills.QueryKillsAsync(worldNames, mobByEnglish, token),
                SonarRecorder.RememberSKill);
            SRankUI.ConsumeVerifiedDeadOverlap = SKillVerifier.ConsumeVerifiedDeadOverlap;
            SRankUI.StartSKillVerify = removedBefore =>
            {
                SKillVerifier.TryStartVerify(removedBefore, Environment.TickCount64, out var msg);
                return msg;
            };
            SRankUI.IsSKillVerifyBusy = () => SKillVerifier.Busy;
            SRankUI.ReadQueueEstimate = (targetId, targetName) => _queueEstimator.Read(true, targetId, targetName, Environment.TickCount64);
            SRankUI.SetQueueTailPosition = (pos, targetId, targetName) => _queueEstimator.SetManualTail(pos, targetId, targetName, Environment.TickCount64);
            SRankUI.ClearQueueTail = _queueEstimator.ClearManualTail;
            SRankUI.ReadQueueTailPosition = () => _queueEstimator.ManualTailPosition;
            SRankUI.ResetQueueSamples = _queueEstimator.ResetSamples;

            EorzeaClock.PublicEtAnnounced += minute =>
            {
                if (!clientState.IsLoggedIn || !playerState.IsLoaded || condition[ConditionFlag.BetweenAreas] ||
                    condition[ConditionFlag.BetweenAreas51] || condition[ConditionFlag.LoggingOut]) return;
                SRankUI.AcceptPublicEt(minute, playerState.CurrentWorld.RowId, clientState.TerritoryType, MapHelpers.CurrentInstance);
            };
            PointMacroUI.SendBoundThanks = (line, guard) =>
            {
                PointMacros.SendTemplate(line, null, "S", () =>
                {
                    if (!guard()) throw new InvalidOperationException("触发人已变更，已取消感谢");
                    return true;
                });
                return PointMacros.Status;
            };
            SRankUI.EditTrigger = PointMacroUI.OpenTriggerEditor;
            SRankUI.LeaderThanksState = PointMacroUI.LeaderThanksState;
            SRankUI.ThankLeader = PointMacroUI.ThankLeader;
            SRankUI.ChooseThanks = PointMacroUI.OpenThanksChoices;
            PointMacroUI.SaveTrigger = (mob, people) =>
                SRankUI.SelectedMacroMob == mob && SRankManager.SaveTrigger(mob, people);

            RiftBucket = new NarrowRiftBucketClient(BucketCache);
            AfkSpots = new AfkSpotClient(sharedCache: BucketCache);
            Kirlirger = new KirlirgerClient(sharedCache: BucketCache);
            SSMinionBroadcast = new SSMinionBroadcastManager(chatGui, gameGui, clientState, playerState, dataManager, notificationManager, Configuration, PointMacros);
            var riftStops = new HuntRiftStore(Configuration.RiftStops ??= new(), Configuration.Save);
            SRankUI.RiftWindow = new NarrowRiftUI(
                riftStops, RiftBucket, AfkSpots, Kirlirger, SSMinionBroadcast, SRankManager, Configuration,
                () => PointMacros.Busy, PointMacros.Cancel,
                (stop, _) =>
                {
                    PointMacros.SendRiftPointDirect(stop);
                    return PointMacros.Status;
                },
                () => Configuration.RiftMacro, Configuration.SaveRiftMacro,
                () => playerState.CurrentWorld.RowId, () => clientState.TerritoryType)
            {
                FocusSTrainRecord = SRankUI.FocusRecord,
                PrepareLocalSonarSnapshot = () =>
                {
                    BucketCache.RefreshLocalSKillsFromProvider();
                    BucketCache.RefreshLocalObservationsOnGameThread([
                        NarrowRiftBucketClient.TerritoryId,
                        KirlirgerClient.TerritoryId,
                        1188u, 956u, 816u,
                    ]);
                },
            };
            SonarRecorder.SKillObservedTimed += OnPointCenterSKillTimed;
            SRankManager.ManualDeadStateChanged += _sDeathMonitor.ManualChange;
            SRankManager.ManualDeadStateChanged += OnSRankManualDeadChanged;
            SSMinionBroadcast.MinionAlertTriggered += territoryId =>
                SRankUI.RiftWindow?.OpenFromSSAlert(territoryId, playerState.CurrentWorld.RowId);
            SSMinionBroadcast.BossAlertTriggered += territoryId =>
            {
                SRankUI.RiftWindow?.OpenFromSSAlert(territoryId, playerState.CurrentWorld.RowId);
                if (SRankManager.RecordTrain && SSMinionCatalog.TryGetZone(territoryId, out var zone))
                {
                    var currentWorld = SRankManager.GetCurrentWorld();
                    var (mapId, placeName, _) = SSMinionBroadcast.GetZoneMeta(territoryId);
                    if (currentWorld.WorldID != 0 && mapId != 0)
                    {
                        var bossName = SSMinionBroadcast.ResolveBossName(zone);
                        var displayZone = string.IsNullOrWhiteSpace(placeName) ? zone.ZoneName : placeName;
                        SRankManager.AddManualLiveMob(new HuntHelper.Managers.Hunts.Models.HuntTrainMob(
                            bossName, zone.BossNameId, territoryId, mapId, MapHelpers.CurrentInstance, displayZone,
                            zone.BossPoint, DateTime.UtcNow, worldId: currentWorld.WorldID,
                            worldName: currentWorld.WorldName, dataCenterName: currentWorld.DataCenterName));
                    }
                }
            };
            SSMinionBroadcast.ZoneChanged += () => SRankUI.RiftWindow?.OnZoneChanged();
            PointMacroUI.OpenNativeUi = () => Configuration.SetNativeHuntWindows(true);
            PointMacroUI.OpenLegacyUi = () => Configuration.SetNativeHuntWindows(false);

            bool GameReadyForWindows() => clientState.IsLoggedIn && playerState.IsLoaded && objectTable.LocalPlayer != null &&
                playerState.CurrentWorld.RowId != 0 && clientState.TerritoryType != 0 && !condition[ConditionFlag.BetweenAreas] && !condition[ConditionFlag.BetweenAreas51] &&
                !condition[ConditionFlag.LoggingOut] && !gameGui.GameUiHidden;
            _saveNativeSize = SaveNativeSize;
            NativeTrains = new NativeTrainRuntime(pluginInterface, framework, pluginLog,
                Configuration.SRankTrain.NativeTrainWindowSize, Configuration.NativeMacroWindowSize,
                GameReadyForWindows, () => GameReadyForWindows() && !condition[ConditionFlag.ReadyingVisitOtherWorld] &&
                    !condition[ConditionFlag.WaitingToVisitOtherWorld] ? playerState.CurrentWorld.RowId : 0);

            CounterUI = new CounterUI(clientState, chatGui, gameGui, Configuration, objectTable, fateTable);
            STriggerOverlay = new STriggerOverlayService(pluginInterface.ConfigDirectory.FullName, clientState, playerState, condition, chatGui, objectTable, fateTable, Configuration);
            STriggerOverlayUI = new STriggerOverlayUI(STriggerOverlay, Configuration);
            SpawnPointFinderUI = new SpawnPointFinderUI(MapDataManager, Configuration);
            MapUi.ToggleCounterWindow = () => CounterUI.WindowVisible = !CounterUI.WindowVisible;
            MapUi.ToggleSpawnPointWindow = () => SpawnPointFinderUI.WindowVisible = !SpawnPointFinderUI.WindowVisible;
            PointerUI = new PointerUI(HuntManager, Configuration, gameGui);
#if DEBUG
            DebugUI = new DebugUI(aeth, dataManager, clientState, HuntManager, objectTable);
#endif

            CommandManager.AddHandler(MapWindowCommand, new CommandInfo(HuntMapCommand) { HelpMessage = GuiResources.PluginText["/hh helpmessage"] });
            CommandManager.AddHandler(MapWindowPresetOne, new CommandInfo(ApplyPresetOneCommand) { HelpMessage = GuiResources.PluginText["/hh1 helpmessage"] });
            CommandManager.AddHandler(MapWindowPresetTwo, new CommandInfo(ApplyPresetTwoCommand) { HelpMessage = GuiResources.PluginText["/hh2 helpmessage"] });
            CommandManager.AddHandler(MapWindowPresetOneSave, new CommandInfo(SavePresetOneCommand) { HelpMessage = GuiResources.PluginText["/hh1save helpmessage"] });
            CommandManager.AddHandler(MapWindowPresetTwoSave, new CommandInfo(SavePresetTwoCommand) { HelpMessage = GuiResources.PluginText["/hh2save helpmessage"] });
            CommandManager.AddHandler(SRankWindowCommand, new CommandInfo(SRankCommand) { HelpMessage = "打开 S车助手主窗口（/hhs native|legacy|macro）" });
            CommandManager.AddHandler(NextSRankMobCommand, new CommandInfo((_, _) => SRankUI.GetNextMobCommand()) { HelpMessage = "标记当前 S 怪已击杀并切换到下一只" });
#if DEBUG
            CommandManager.AddHandler(DebugCommand, new CommandInfo(DebugWindowCommand) { HelpMessage = "显示调试数据" });
#endif
            CommandManager.AddHandler(CounterCommand, new CommandInfo(CounterWindowCommand) { HelpMessage = GuiResources.PluginText["/hhc helpmessage"] });
            CommandManager.AddHandler(SpawnPointCommand, new CommandInfo(SpawnPointWindowCommand) { HelpMessage = GuiResources.PluginText["/hhr helpmessage"] });
            CommandManager.AddHandler(AfkSpotCommand, new CommandInfo((_, _) => SRankUI.RiftWindow?.OpenTab(PointCenterTab.Afk, playerState.CurrentWorld.RowId, toggleIfSameOpen: true)) { HelpMessage = "打开国服挂机 S 怪点位图（湿地/迷津/伊尔美格）" });
            CommandManager.AddHandler(KirlirgerCommand, new CommandInfo((_, _) => SRankUI.RiftWindow?.OpenTab(PointCenterTab.Kirlirger, playerState.CurrentWorld.RowId, toggleIfSameOpen: true)) { HelpMessage = "打开奥山奇里格全服进度与共享薄雾天气窗口" });
            CommandManager.AddHandler(SSMinionCommand, new CommandInfo((_, _) => SRankUI.RiftWindow?.OpenTab(PointCenterTab.SSMinion, playerState.CurrentWorld.RowId, toggleIfSameOpen: true)) { HelpMessage = "打开 SS 前置小怪与 SS 本体固定位置播报面板" });
            CommandManager.AddHandler(TriggerPresetsCommand, new CommandInfo((_, _) => PointMacroUI.ToggleTriggerPresetsWindow()) { HelpMessage = "打开触发人预填排序与历史记录管理模块" });
            CommandManager.AddHandler(QuickBarCommand, new CommandInfo(ToggleQuickBarCommand) { HelpMessage = "切换 S 车快捷悬浮条（/hhbar）" });
            CommandManager.AddHandler(STriggerOverlayCommand, new CommandInfo((_, _) => { Configuration.ShowSTriggerOverlay = !Configuration.ShowSTriggerOverlay; Configuration.Save(); }) { HelpMessage = "切换 S 怪触发悬浮窗（默认关闭；开启后仅在进入对应 2.0~7.0 S 怪地图时自动显示）" });

            var chinese = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "msyhbd.ttc");
            if (File.Exists(chinese))
            {
                _copyLabelFont = pluginInterface.UiBuilder.FontAtlas.NewDelegateFontHandle(step => step.OnPreBuild(tk =>
                    tk.AddFontFromFile(chinese, new SafeFontConfig
                    {
                        SizePx = Dalamud.Interface.UiBuilder.DefaultFontSizePx,
                        GlyphRanges = ['制', '制', '复', '复', '序', '序', '车', '车', 0],
                    })));
                SRankUI.CopyLabelFont = () => _copyLabelFont.Push();
            }

            pluginInterface.UiBuilder.Draw += DrawUI;
            pluginInterface.UiBuilder.OpenConfigUi += OpenMapUI;
            pluginInterface.UiBuilder.OpenMainUi += OpenSRankUI;
        }

        private void OnSRankManualDeadChanged(HuntHelper.Managers.Hunts.Models.HuntTrainMob mob)
        {
            if (mob.Dead && !string.IsNullOrWhiteSpace(mob.WorldName))
            {
                var killedUtc = mob.LatestKillUtc ?? DateTime.UtcNow;
                OnPointCenterSKillTimed(mob.MobID, mob.TerritoryID, mob.WorldName, mob.Instance, killedUtc);
            }
        }

        private void OnPointCenterSKillTimed(uint mobId, uint territoryId, string worldName, uint instance, DateTime killedUtc)
        {
            var utc = killedUtc.Kind == DateTimeKind.Utc ? killedUtc : DateTime.SpecifyKind(killedUtc, DateTimeKind.Utc);
            if (utc >= DateTime.UtcNow.AddMinutes(-30))
                STriggerOverlay.NotifyMobKilled(mobId, territoryId, worldName);
            if (!TryResolvePointCenterMob(mobId, out var resolvedTerritory, out var huntKey)) return;
            var targetTerritory = resolvedTerritory != 0 ? resolvedTerritory : territoryId;
            var worldLabel = CnWorldCatalog.WorldToNestLabel.TryGetValue(worldName, out var lbl) ? lbl : "";
            BucketCache.RecordLocalSKill(mobId, worldName, instance, new DateTimeOffset(utc).ToUnixTimeMilliseconds());
            BucketCache.InvalidateMobDeath(mobId, targetTerritory, huntKey, worldName, worldLabel, invalidateTimers: false);
        }

        private static bool TryResolvePointCenterMob(uint mobId, out uint territoryId, out string huntKey)
        {
            if (mobId == NarrowRiftBucketClient.MobId)
            {
                territoryId = NarrowRiftBucketClient.TerritoryId;
                huntKey = NarrowRiftBucketClient.HuntKey;
                return true;
            }
            if (mobId == KirlirgerClient.MobId)
            {
                territoryId = KirlirgerClient.TerritoryId;
                huntKey = KirlirgerClient.HuntKey;
                return true;
            }
            for (int i = 0; i < AfkSpotClient.AfkHunts.Count; i++)
            {
                var h = AfkSpotClient.AfkHunts[i];
                if (h.MobId == mobId)
                {
                    territoryId = h.TerritoryId;
                    huntKey = h.HuntKey;
                    return true;
                }
            }
            territoryId = 0;
            huntKey = "";
            return false;
        }

        public void Dispose()
        {
            SonarRecorder.SKillObservedTimed -= OnPointCenterSKillTimed;
            SRankManager.ManualDeadStateChanged -= _sDeathMonitor.ManualChange;
            SRankManager.ManualDeadStateChanged -= OnSRankManualDeadChanged;
            PluginInterface.UiBuilder.Draw -= DrawUI;
            _copyLabelFont?.Dispose();
            PluginInterface.UiBuilder.OpenConfigUi -= OpenMapUI;
            PluginInterface.UiBuilder.OpenMainUi -= OpenSRankUI;
            NativeTrains.Dispose();
            SRankUI.SaveSettings();
            CounterUI.SaveSettings();
            SpawnPointFinderUI.SaveSettings();

            SKillVerifier.Dispose();
            BearSKills.Dispose();
            SonarRecorder.Dispose();
            EorzeaClock.Dispose();
            SSMinionBroadcast.Dispose();
            Kirlirger.Dispose();
            AfkSpots.Dispose();
            RiftBucket.Dispose();
            BucketCache.Dispose();
            PointMacros.Dispose();
            ChatCoordObserver.Dispose();
            SRankUI.Dispose();
            SRankManager.Dispose();
            SpawnPointFinderUI.Dispose();
            CounterUI.Dispose();
            STriggerOverlay.Dispose();
            MapUi.Dispose();
#if DEBUG
            CommandManager.RemoveHandler(DebugCommand);
#endif
            CommandManager.RemoveHandler(MapWindowCommand);
            CommandManager.RemoveHandler(MapWindowPresetOne);
            CommandManager.RemoveHandler(MapWindowPresetTwo);
            CommandManager.RemoveHandler(MapWindowPresetOneSave);
            CommandManager.RemoveHandler(MapWindowPresetTwoSave);
            CommandManager.RemoveHandler(SRankWindowCommand);
            CommandManager.RemoveHandler(NextSRankMobCommand);
            CommandManager.RemoveHandler(CounterCommand);
            CommandManager.RemoveHandler(SpawnPointCommand);
            CommandManager.RemoveHandler(AfkSpotCommand);
            CommandManager.RemoveHandler(KirlirgerCommand);
            CommandManager.RemoveHandler(SSMinionCommand);
            CommandManager.RemoveHandler(TriggerPresetsCommand);
            CommandManager.RemoveHandler(QuickBarCommand);
            CommandManager.RemoveHandler(STriggerOverlayCommand);

            HuntManager.Dispose();
            MapHelpers.ClearCaches();
        }

        private void DebugWindowCommand(string command, string args) => DebugUI.RandomDebugWindowVisisble = !DebugUI.RandomDebugWindowVisisble;
        private void HuntMapCommand(string command, string args) => MapUi.ToggleWindow();
        private void OpenMapUI() => MapUi.MapVisible = true;
        private void OpenSRankUI() => SRankUI.HuntTrainWindowVisible = true;

        private void ToggleHuntTrainUI(HuntTrainUI window)
        {
            if (window.HuntTrainWindowVisible && Configuration.UseNativeHuntWindows && NativeTrains.IsTrainCloseLocked()) return;
            window.ToggleWindow();
        }

        private void SRankCommand(string _, string args)
        {
            switch (args.Trim().ToLowerInvariant())
            {
                case "native":
                    Configuration.SetNativeHuntWindows(true);
                    OpenSRankUI();
                    break;
                case "legacy":
                case "original":
                    Configuration.SetNativeHuntWindows(false);
                    OpenSRankUI();
                    break;
                case "macro":
                    PointMacroUI.Open("S");
                    break;
                default:
                    ToggleHuntTrainUI(SRankUI);
                    break;
            }
        }

        private void TickLocalObservers(long nowMs)
        {
            var loggedIn = ClientState.IsLoggedIn;
            var local = ObjectTable.LocalPlayer;
            var worldId = loggedIn && PlayerState.IsLoaded ? PlayerState.CurrentWorld.RowId : 0u;
            var territory = (uint)ClientState.TerritoryType;
            var mapId = ClientState.MapId;
            var instance = MapHelpers.CurrentInstance;
            var ready = loggedIn && PlayerState.IsLoaded && local != null && worldId != 0 && territory != 0 && mapId != 0 &&
                !Condition[ConditionFlag.BetweenAreas] && !Condition[ConditionFlag.BetweenAreas51] && !Condition[ConditionFlag.LoggingOut];

            _instanceObserver.Observe(nowMs, ready, worldId, territory, instance);

            if (!Configuration.HuntSDeathMonitoring)
            {
                _sDeathMonitor.Reset();
                return;
            }
            if (nowMs < _nextDeathCheck) return;
            _nextDeathCheck = nowMs + 500;

            var context = new HuntObserverContext(
                loggedIn,
                ready,
                worldId,
                territory,
                mapId,
                instance,
                local?.Position ?? Vector3.Zero,
                local?.IsDead ?? false);
            var sRecords = SRankManager.GetAllTrainRecords();
            var hasInZone = false;
            if (context.LoggedIn && context.Ready && context.World != 0)
            {
                for (var i = 0; i < sRecords.Count; i++)
                {
                    var m = sRecords[i];
                    if (m.WorldID == context.World && m.TerritoryID == context.Territory && m.MapID == context.Map && m.Instance == context.Instance)
                    {
                        hasInZone = true;
                        break;
                    }
                }
            }
            IReadOnlyList<HuntObservation> observations = hasInZone
                ? ObjectTable.OfType<IBattleNpc>().Select(n => new HuntObservation(n.NameId, n.Position, n.CurrentHp, n.MaxHp)).ToList()
                : Array.Empty<HuntObservation>();
            if (_sDeathMonitor.Update(context, sRecords, observations, nowMs, SRankManager.RecordTrain))
                SRankManager.SaveHuntTrainRecord();
        }

        private void ScanHuntTrain()
        {
            var scanPreRecordedS = SRankManager.HasPreRecordedLiving;
            if (!SRankManager.RecordTrain && !scanPreRecordedS) return;
            var now = Environment.TickCount64;
            if (now < _nextTrainScan) return;
            _nextTrainScan = now + 250;
            if (!ClientState.IsLoggedIn || ClientState.TerritoryType == 0 || ClientState.MapId == 0 || ObjectTable.LocalPlayer == null) return;
            try
            {
                var territory = (uint)ClientState.TerritoryType;
                var scale = HuntManager.GetMapZoneScale(territory);
                var name = MapHelpers.GetMapName(territory);
                var instance = MapHelpers.CurrentInstance;
                foreach (var obj in ObjectTable)
                {
                    if (obj is IBattleNpc mob && !mob.IsDead && mob.CurrentHp > 0 && mob.MaxHp > 1 &&
                        HuntManager.GetSRankVersion(mob.NameId).HasValue)
                    {
                        if (SRankManager.RecordTrain)
                            SRankManager.ObserveMob(mob, true, territory, ClientState.MapId, instance, name, scale);
                        else if (scanPreRecordedS)
                            SRankManager.PromoteExistingPreRecordedScan(mob, territory, instance, scale);
                    }
                }
                _lastTrainScanError = null;
            }
            catch (Exception ex)
            {
                if (_lastTrainScanError != ex.Message) PluginLog.Warning(ex, "Could not scan nearby S hunts for train recording");
                _lastTrainScanError = ex.Message;
            }
        }

        private void ScanLivingSSMinion()
        {
            if (!Configuration.SSMinionListenEnabled || SSMinionBroadcast.ReconActive) return;
            var now = Environment.TickCount64;
            if (now < _nextSSMinionSightScan) return;
            _nextSSMinionSightScan = now + 1000;
            if (!ClientState.IsLoggedIn || !PlayerState.IsLoaded || ObjectTable.LocalPlayer == null) return;
            var territory = (uint)ClientState.TerritoryType;
            if (!SSMinionCatalog.TryGetZone(territory, out _)) return;
            foreach (var obj in ObjectTable)
            {
                if (obj is IBattleNpc npc && !npc.IsDead && npc.CurrentHp > 0 && HuntMobMarkerPalette.IsSSMinion(npc.NameId))
                {
                    SSMinionBroadcast.ObserveLivingMinion(territory, PlayerState.CurrentWorld.RowId);
                    return;
                }
            }
        }

        private void ApplyPresetOneCommand(string _, string __) => MapUi.ApplyPreset(1);
        private void ApplyPresetTwoCommand(string _, string __) => MapUi.ApplyPreset(2);
        private void SavePresetOneCommand(string _, string __) => MapUi.SavePresetByCommand(1);
        private void SavePresetTwoCommand(string _, string __) => MapUi.SavePresetByCommand(2);
        private void CounterWindowCommand(string _, string __) => CounterUI.WindowVisible = !CounterUI.WindowVisible;
        private void SpawnPointWindowCommand(string _, string __) => SpawnPointFinderUI.WindowVisible = !SpawnPointFinderUI.WindowVisible;

        private void ToggleQuickBarCommand(string _, string args)
        {
            Configuration.SRankTrain.ShowQuickBar = !Configuration.SRankTrain.ShowQuickBar;
            Configuration.Save();
        }

        private void SaveNativeSize(string rank, Vector2 size)
        {
            if (rank == "Macro")
            {
                if (Configuration.NativeMacroWindowSize == size) return;
                Configuration.NativeMacroWindowSize = size;
            }
            else
            {
                if (Configuration.SRankTrain.NativeTrainWindowSize == size) return;
                Configuration.SRankTrain.NativeTrainWindowSize = size;
            }
            Configuration.Save();
        }

        private void DrawUI()
        {
            var now = Environment.TickCount64;
            NativeTrains.Drain(SRankUI, PointMacroUI, _saveNativeSize);
            var native = Configuration.UseNativeHuntWindows && !NativeTrains.Failed;
            if (native && !_lastNativeEnabled) _nextNativeSnapshot = 0;
            if (!native && _lastNativeEnabled) NativeTrains.HideAll();
            _lastNativeEnabled = native;
            SRankUI.NativePresentation = PointMacroUI.NativePresentation = native;
            TrainTheme.SetNativeSurface(native, NativeTrains.ActiveColorTheme, NativeTrains.IsLightGameTheme);
            TrainTheme.SharedWindowBgOpacity = Math.Clamp(Configuration.WindowBgOpacity, 0.15f, 1.0f);

            TickLocalObservers(now);
            SonarRecorder.TickSRecording(now);
            if (SKillVerifier.Drain() is { } verifyOutcome)
                SRankUI.SetActionMessage(verifyOutcome.Message);
            ScanHuntTrain();
            STriggerOverlay.Tick(now);
            ScanLivingSSMinion();

            try
            {
                SRankUI.NearbyPlayersText = _nearbyPlayers.Read(SRankUI.HuntTrainWindowVisible, now);
                _queueEstimator.TickBackground(now);
                MapUi.Draw();
                SRankUI.Draw();
                if (native && !NativeTrains.Failed && now >= _nextNativeSnapshot && NativeTrains.GameReady)
                {
                    _nextNativeSnapshot = now + 160;
                    NativeTrains.Publish(
                        SRankUI.NativeSnapshot(),
                        PointMacroUI.NativeSnapshot(),
                        SRankUI.NativeSettingsSnapshot());
                }
                PointMacroUI.Draw();
                SRankUI.DrawQuickBar();
                CounterUI.Draw();
                STriggerOverlayUI.Draw();
                SpawnPointFinderUI.Draw();
                PointerUI.Draw();
#if DEBUG
                DebugUI.Draw();
#endif
            }
            catch (Exception e)
            {
                PluginLog.Error(e, "DrawUI failed");
                MapUi.MapVisible = false;
                if (!native) SRankUI.HuntTrainWindowVisible = false;
                CounterUI.WindowVisible = false;
                SpawnPointFinderUI.WindowVisible = false;
            }
        }
    }
}
