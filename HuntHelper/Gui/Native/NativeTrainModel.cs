using System.Collections.Generic;
using System.Linq;

namespace HuntHelper.Gui.Native;

// Immutable UI snapshots cross from the ImGui/model tick to the native framework tick.
// Native event handlers only enqueue commands; they never mutate train storage.
internal sealed record NativeTrainTab(uint Id, string Text, bool Selected);
internal enum HuntRecordIcon { None, Sonar, Nest }
internal sealed record NativeTrainRow(string Key, uint Territory, uint Instance, string Map, string Name,
    bool Missing, bool Dead, bool Selected, string Tooltip,
    uint WorldId = 0, string WorldName = "",
    bool IsLeaderCurrent = false, string Trigger = "",
    HuntRecordIcon OriginIcon = HuntRecordIcon.None, HuntRecordIcon UpdateIcon = HuntRecordIcon.None,
    bool UseRiftMacro = false);
internal sealed record TrainLeaderView(bool Enabled, string CurrentKey, string Current, string Next,
    string Clock, string Countdown, string Progress, bool CanUndo, string Feedback, bool CanReport,
    bool CanNext = false, string CurrentTrigger = "", string NextTrigger = "", string RoutePreview = "", bool StartsCountdown = false,
    bool CanThank = false, string ReportPreview = "", string NextPreview = "", string ThanksPreview = "", string CurrentCallPreview = "",
    int CurrentStation = 0, int TotalStations = 0, int CompletedStations = 0, string CurrentCoordsPreview = "")
{
    internal const string CurrentCall = HuntHelper.Utilities.HuntPointMacroSettings.DefaultCurrentCall;
}
internal sealed record NativeTrainGroup(uint WorldId, string Title, IReadOnlyList<NativeTrainRow> Rows);
internal sealed record NativeTrainSnapshot(bool Visible, string Rank, uint World, string CurrentWorld, string NearbyPlayersText,
    bool Recording, string Status,
    IReadOnlyList<NativeTrainTab> Worlds, IReadOnlyList<NativeTrainTab> Versions, IReadOnlyList<NativeTrainRow> Rows,
    NativeClearSnapshot? Clear = null, bool AllWorlds = false, TrainLeaderView? Leader = null, bool Verifying = false,
    string RecordingSummary = "", string QueueEstimateText = "",
    string AllFilterLabel = "全部", IReadOnlyList<NativeTrainTab>? SAllFilters = null)
{
    internal uint? SelectedVersion => Versions.FirstOrDefault(tab => tab.Selected)?.Id;
    internal bool InlineWorlds => AllWorlds && Rank == "S";
    internal IReadOnlyList<NativeTrainGroup> DisplayGroups => AllWorlds && !InlineWorlds
        ? Rows.GroupBy(row => row.WorldId)
            .Select(server => new NativeTrainGroup(server.Key, server.First().WorldName, server.ToList())).ToList()
        : new[] { new NativeTrainGroup(World, "", Rows) };

    internal bool CanDrop(NativeTrainRow source, NativeTrainRow target) =>
        !source.Missing && !target.Missing && (InlineWorlds || source.WorldId == target.WorldId);

    internal bool SameRowOrder(NativeTrainSnapshot other) =>
        Visible && other.Visible && World == other.World && SelectedVersion == other.SelectedVersion &&
        AllWorlds == other.AllWorlds && Rows.Count == other.Rows.Count &&
        Rows.Select(row => row.Key).SequenceEqual(other.Rows.Select(row => row.Key));

    internal bool ContentEquals(NativeTrainSnapshot? other) =>
        other != null &&
        Visible == other.Visible &&
        Rank == other.Rank &&
        World == other.World &&
        CurrentWorld == other.CurrentWorld &&
        NearbyPlayersText == other.NearbyPlayersText &&
        Recording == other.Recording &&
        Status == other.Status &&
        AllWorlds == other.AllWorlds &&
        Verifying == other.Verifying &&
        RecordingSummary == other.RecordingSummary &&
        QueueEstimateText == other.QueueEstimateText &&
        AllFilterLabel == other.AllFilterLabel &&
        ((SAllFilters == null && other.SAllFilters == null) ||
            (SAllFilters != null && other.SAllFilters != null && SAllFilters.SequenceEqual(other.SAllFilters))) &&
        Clear == other.Clear &&
        Leader == other.Leader &&
        Worlds.SequenceEqual(other.Worlds) &&
        Versions.SequenceEqual(other.Versions) &&
        Rows.SequenceEqual(other.Rows);
}

internal enum NativeTrainAction
{
    Close = 0,
    Recording = 2,
    Macros = 3,
    World = 5,
    // Preserve the IDs stored by the compact toolbar (1, 4, 6 and 8 were retired shortcuts/actions).
    Version = 7,
    Select = 9, Map = 10, Coordinates = 13, Dead = 14, Import = 15, Export = 16, Backups = 17, Settings = 18,
    ClearDead = 19, Revive = 20, Clear = 21, ReorderRow = 22, ReorderWorld = 23, ReorderVersion = 24,
    SelectOnly = 25, RowUp = 26, RowDown = 27, RemoveRow = 28, ShiftWorld = 29, DeleteWorld = 30, ShiftVersion = 31, ClearVersion = 32,
    ClearAll = 33, ConfirmClear = 34, CancelClear = 35, ToggleHuntMap = 36, AllWorlds = 37, NarrowRift = 39,
    LeaderToggle = 40, LeaderTime = 41, LeaderCopy = 42, LeaderCall = 43, LeaderReport = 44, LeaderNext = 45, LeaderAdvance = 46, LeaderThank = 47, LeaderUndo = 48,
    EditTrigger = 49,
    ThankTrigger = 50,
    AllFilter = 51,
    LeaderCoords = 52,
    SwitchLegacy = 53,
    ToggleQuickBar = 54,
}

internal sealed record NativeClearSnapshot(string Token, string Rank, string Scope, int Count, int WorldCount, bool AllWorlds);

internal sealed record NativeTrainRequest(NativeTrainAction Action, uint World = 0, string Key = "", string Target = "", bool Value = false, uint? VersionTab = null);
