using System;
using System.Collections.Concurrent;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using KamiToolKit;
using KamiToolKit.Classes;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace HuntHelper.Gui.Native;

internal sealed class NativeTrainRuntime : IDisposable
{
    private sealed class Slot
    {
        internal NativeTrainSnapshot? Snapshot;
        internal NativeTrainWindow? Window;
        internal volatile bool UserClosed;
        internal NativeClearWindow? ClearWindow;
        internal string? ClearToken;
        internal bool ClearClosed;
    }
    private readonly IFramework framework;
    private readonly IPluginLog log;
    private readonly Func<bool> canShow;
    private readonly Func<uint> readInteractiveWorld;
    private readonly NativeWindowTravel travel = new();
    internal bool GameReady => canShow();
    private uint InteractiveWorld() => travel.Observe(readInteractiveWorld(), Environment.TickCount64);
    private readonly Task init;
    private readonly Slot s = new();
    private sealed class FormSlot
    {
        internal NativeFormSnapshot Snapshot = NativeFormSnapshot.Hidden;
        internal NativeFormWindow? Window;
        internal volatile bool UserClosed;
    }
    private readonly FormSlot macro = new(), sSettings = new();
    private readonly ConcurrentQueue<(string Kind, NativeFormRequest Request)> forms = new();
    private readonly ConcurrentQueue<(string Rank, NativeTrainRequest Request)> requests = new();
    private readonly ConcurrentQueue<(string Rank, Vector2 Size)> sizes = new();
    private readonly Vector2 sSize, macroSize;
    private long nextUpdate;
    private bool disposed;
    private int theme = -1;
    private int themeGeneration;
    private Vector4 textColor, buttonColor;
    internal bool Failed { get; private set; }
    internal int ActiveColorTheme => theme;
    internal bool IsLightGameTheme => textColor.X * .2126f + textColor.Y * .7152f + textColor.Z * .0722f < .5f;
    internal bool IsTrainCloseLocked() => !Failed && s.Window?.CloseLocked == true;

    internal NativeTrainRuntime(IDalamudPluginInterface pi, IFramework framework, IPluginLog log, Vector2 sSize, Vector2 macroSize, Func<bool> canShow, Func<uint> readInteractiveWorld)
    {
        this.framework = framework; this.log = log; this.sSize = sSize;
        this.macroSize = macroSize;
        this.canShow = canShow;
        this.readInteractiveWorld = readInteractiveWorld;
        init = KamiToolKitLibrary.InitializeAsync(pi);
        framework.Update += OnUpdate;
    }

    internal void HideAll()
    {
        static void ClearTrainSlot(Slot slot)
        {
            if (Volatile.Read(ref slot.Snapshot) is { } prev)
                Volatile.Write(ref slot.Snapshot, prev with { Visible = false, Clear = null });
            slot.ClearToken = null;
            slot.ClearClosed = false;
            slot.UserClosed = false;
            slot.ClearWindow?.CloseFromModel();
            slot.Window?.CloseFromModel();
        }
        static void ClearFormSlot(FormSlot slot)
        {
            Volatile.Write(ref slot.Snapshot, NativeFormSnapshot.Hidden);
            slot.UserClosed = false;
            slot.Window?.CloseFromModel();
        }
        ClearTrainSlot(s);
        ClearFormSlot(macro);
        ClearFormSlot(sSettings);
    }

    internal void Publish(NativeTrainSnapshot sSnapshot, NativeFormSnapshot macroSnapshot, NativeFormSnapshot? sSettingsSnapshot = null)
    {
        Volatile.Write(ref s.Snapshot, sSnapshot);
        Volatile.Write(ref macro.Snapshot, macroSnapshot);
        Volatile.Write(ref sSettings.Snapshot, sSettingsSnapshot ?? NativeFormSnapshot.Hidden);
    }

    internal void Drain(HuntTrainUI sUi, HuntPointMacroUI macroUi, Action<string, Vector2> saveSize)
    {
        for (int i = 0; i < 64 && requests.TryDequeue(out var next); i++)
        {
            sUi.NativeDispatch(next.Request);
            if (next.Request.Action != NativeTrainAction.Close) continue;
            if (Volatile.Read(ref s.Snapshot) is { } previous)
                Volatile.Write(ref s.Snapshot, previous with { Visible = false, Clear = null });
            s.UserClosed = false;
        }
        for (int i = 0; i < 128 && forms.TryDequeue(out var next); i++)
        {
            if (next.Kind == "Macro") macroUi.NativeDispatch(next.Request);
            else if (next.Kind == "SSettings") sUi.NativeSettingsDispatch(next.Request);
            if (next.Request.Key != "close") continue;
            var slot = next.Kind switch
            {
                "Macro" => macro,
                "SSettings" => sSettings,
                _ => null
            };
            if (slot != null)
            {
                Volatile.Write(ref slot.Snapshot, NativeFormSnapshot.Hidden);
                slot.UserClosed = false;
            }
        }
        while (sizes.TryDequeue(out var next)) saveSize(next.Rank, next.Size);

        // KamiToolKit text tooltips cannot include the external source icons.
        if (disposed || Failed || HoveredRecord(s) is not { } row ||
            !canShow() || ImGui.GetIO().WantCaptureMouse) return;
        var prefix = (row.IsLeaderCurrent ? "当前站\n" : "") +
            (row.Trigger.Length > 0 ? $"触发人：{row.Trigger}\n" : "");
        HuntRecordTooltip.Draw(prefix + row.Tooltip, row.OriginIcon, row.UpdateIcon);
    }

    private static NativeTrainRow? HoveredRecord(Slot slot) =>
        !slot.UserClosed && Volatile.Read(ref slot.Snapshot) is { Visible: true } ? slot.Window?.HoveredRecord : null;

    private void OnUpdate(IFramework unused)
    {
        if (disposed || Failed || !init.IsCompleted) return;
        if (!init.IsCompletedSuccessfully)
        { Failed = true; log.Error(init.Exception!, "[HHS Native] KamiToolKit 初始化失败，恢复原窗口"); return; }
        try
        {
            if (s.Snapshot?.Visible == true || macro.Snapshot.Visible)
                InteractiveWorld();
            if (Environment.TickCount64 < nextUpdate) return;
            nextUpdate = Environment.TickCount64 + 160;
            RefreshTheme();
            var createBudget = 1;
            var morePending = false;
            Tick(s, "S", sSize, ref createBudget, ref morePending);
            TickForm(macro, "Macro", macroSize, ref createBudget, ref morePending);
            TickForm(sSettings, "SSettings", new Vector2(420, 420), ref createBudget, ref morePending);
            if (morePending) nextUpdate = 0;
        }
        catch (Exception ex) { Failed = true; log.Error(ex, "[HHS Native] 原生窗口异常，恢复原窗口"); s.Window?.CloseFromModel(); s.ClearWindow?.CloseFromModel(); macro.Window?.CloseFromModel(); sSettings.Window?.CloseFromModel(); }
    }

    private void TickForm(FormSlot slot, string kind, Vector2 size, ref int createBudget, ref bool morePending)
    {
        var snapshot = Volatile.Read(ref slot.Snapshot);
        if (slot.Window == null && snapshot.Visible)
        {
            if (createBudget <= 0) { morePending = true; return; }
            createBudget--;
            var title = kind switch
            {
                "Macro" => "功能窗口",
                "SSettings" => "S 车 · 设置",
                _ => "S车助手"
            };
            slot.Window = new NativeFormWindow(request => {
                if (request.Key == "close") slot.UserClosed = true;
                forms.Enqueue((kind, request));
            }, changed => { if (kind == "Macro") sizes.Enqueue((kind, changed)); }, InteractiveWorld, title) {
                InternalName = "HHSNative" + kind, Title = title, DepthLayer = 5,
                Size = Vector2.Clamp(size, new(380, 380), new(1600, 1600)) };
        }
        if (slot.Window == null) return;
        slot.Window.Apply(snapshot, themeGeneration);
        slot.Window.SyncVisibility(snapshot.Visible && !slot.UserClosed, canShow());
    }

    private void TickClear(Slot slot, string rank, NativeClearSnapshot? snapshot, ref int createBudget, ref bool morePending)
    {
        if (slot.ClearToken != snapshot?.Token)
        { slot.ClearToken = snapshot?.Token; slot.ClearClosed = false; }
        if (slot.ClearWindow == null && snapshot != null)
        {
            if (createBudget <= 0) { morePending = true; return; }
            createBudget--;
            slot.ClearWindow = new NativeClearWindow(() => {
                slot.ClearClosed = true;
                requests.Enqueue((rank, new(NativeTrainAction.CancelClear, Key: slot.ClearToken ?? "")));
            }, token => {
                slot.ClearClosed = true;
                requests.Enqueue((rank, new(NativeTrainAction.ConfirmClear, Key: token)));
            }, InteractiveWorld) {
                InternalName = "HHSNativeClear",
                Title = "确认清除记录", DepthLayer = 6, Size = new(440, 230) };
        }
        if (slot.ClearWindow == null) return;
        if (snapshot != null) slot.ClearWindow.Apply(snapshot, themeGeneration);
        slot.ClearWindow.SyncVisibility(snapshot != null && !slot.ClearClosed, canShow());
    }

    private unsafe void RefreshTheme()
    {
        var stage = AtkStage.Instance();
        if (stage == null || stage->AtkUIColorHolder == null) return;
        var nextTheme = (int)stage->AtkUIColorHolder->ActiveColorThemeType;
        var nextText = ColorHelper.GetColor(8);
        var nextButton = ColorHelper.GetColor(50);
        if (theme == nextTheme && textColor == nextText && buttonColor == nextButton) return;
        theme = nextTheme; textColor = nextText; buttonColor = nextButton;
        themeGeneration++;
        ColorHelper.RefreshColorTheme();
    }

    private void Tick(Slot slot, string rank, Vector2 size, ref int createBudget, ref bool morePending)
    {
        var snapshot = Volatile.Read(ref slot.Snapshot);
        if (snapshot == null) return;
        if (slot.Window == null && snapshot.Visible)
        {
            if (createBudget <= 0) { morePending = true; return; }
            createBudget--;
            slot.Window = new NativeTrainWindow(request => {
                if (request.Action == NativeTrainAction.Close) slot.UserClosed = true;
                requests.Enqueue((rank, request));
            }, changed => sizes.Enqueue((rank, changed)), InteractiveWorld) {
                InternalName = "HHSNativeTrain",
                Title = "S车", DepthLayer = 5,
                Size = Vector2.Clamp(size, new(350, 300), new(1500, 1400)) };
        }
        if (slot.Window == null) return;
        slot.Window.Apply(snapshot, themeGeneration);
        slot.Window.SyncVisibility(snapshot.Visible && !slot.UserClosed, canShow());
        TickClear(slot, rank, snapshot.Visible && !slot.UserClosed ? snapshot.Clear : null, ref createBudget, ref morePending);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true; framework.Update -= OnUpdate;
        void Cleanup()
        {
            s.ClearWindow?.Dispose(); s.Window?.Dispose(); macro.Window?.Dispose(); sSettings.Window?.Dispose(); KamiToolKitLibrary.Dispose();
        }
        // The library's synchronous disposal restores native vtables before nodes are freed.
        // Do not block the framework on its own scheduler.
        if (init.IsCompletedSuccessfully)
        {
            if (framework.IsInFrameworkUpdateThread) Cleanup();
            else framework.RunOnFrameworkThread(Cleanup).GetAwaiter().GetResult();
        }
        else if (!init.IsCompleted)
            _ = init.ContinueWith(task => { if (task.IsCompletedSuccessfully) _ = framework.RunOnFrameworkThread(Cleanup); }, TaskScheduler.Default);
    }
}
