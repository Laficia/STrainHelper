using Dalamud.Game.Chat;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using HuntHelper;
using HuntHelper.Managers;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;

internal static partial class SonarEventChecks
{
    public static readonly (string Name, Action Run)[] Tests =
    [
        ("S snapshot requires active S recording, groups worlds by first discovery and reads just once", SnapshotS),
        ("Nest S capture requires S recording and preserves map links across sharing", NestSRecording),
        ("Nest never overwrites Sonar, restores a deleted row or ignores a matching death", NestDeduplication),
        ("Stopping S recording cancels and discards an in-flight Nest request", NestStop),
        ("Confirmed S kill wins over stale scans and both feeds while a fresh line or other server remains independent", OldSKill),
        ("Manual S restoration persists through reload and a subsequent kill takes precedence again", RestoredS),
        ("Sonar snapshot errors do not block recording, and closed gates never mutate a train", SnapshotUnavailable),
        ("Sonar sightings require active S recording and ignore non-S ranks", TestRankRecordingGate),
        ("Disabling SRankTrain HuntTrainCaptureSonar stops S-rank Sonar capture", TestSRankCaptureDisabled),
        ("Sonar S-rank killed message with Lifestream trailing line marks S dead without adding dead record", TestSRankKillSyncWithLifestream),
        ("Stale dead S-rank record revives when a fresh Sonar spawn arrives after 30 minutes", TestSRankStaleDeadRevival),
        ("S manual recording start immediately triggers Sonar relay + Nest sync and guards rapid clicks", SManualSyncBypassesSharedCooldownWithGuard),
        ("S manual sync recovers prior S deaths before importing live snapshots", SManualSyncRecoversRecentKillsFirst),
        ("Spawned SS bosses enter S train via chat, Sonar snapshot and Nest across multiple zones while minions stay excluded", SpawnedSSMainEntersSTrainMultiZoneAndKillSync),
    ];
    private sealed class Host : IChatGui, IGameGui
    {
        public event Action<IHandleableChatMessage>? ChatMessage;
        public void Raise(IHandleableChatMessage message) => ChatMessage?.Invoke(message);
        public void Print(SeString _) => throw new Exception("Unexpected outgoing chat");
        public void OpenMapWithMapLink(MapLinkPayload _) => throw new Exception("Unexpected map open");
    }
    private sealed record RelayMessage(SeString Sender, SeString MessageBody) : IHandleableChatMessage
    { public SeString Message { get; set; } = MessageBody; }
    private sealed class Client : IClientState { public bool IsLoggedIn => true; }
    private sealed class Data : IDataManager
    { public TestSheet<T> GetExcelSheet<T>() where T : struct => new(); }
    private static void TestRankRecordingGate()
    {
        using var dir = new TemporaryDirectory(); var host = new Host();
        using var s = new TrainManager(host, host, Path.Combine(dir.Path, "s.json"), () => new HuntTrainWorld(101, "银泪湖", "豆豆柴", 0), m => m.MobID == 2);
        var config = new Configuration();
        using var recorder = new SonarChatRecorder(host, new Client(), new Data(), new HuntManager(), s, config, (_, _) => [0]);
        var message = new SeString();
        message.Payloads.Add(new TextPayload("Rank S: 测试S "));
        message.Payloads.Add(new MapLinkPayload(134, 30, 18.5f, 12.5f));
        message.Payloads.Add(new TextPayload(" <\uE05D银泪湖>\n乌尔达哈现世回廊 \uE06F 银泪湖 \uE06F \uE0BB烈士庵 [\uE0BBLifestream]"));
        var sonar = new SeString { TextValue = "Sonar" };
        host.Raise(new RelayMessage(sonar, message));
        if (s.GetAllTrainRecords().Count != 0)
            throw new Exception("Closed S recording must not capture S reports");
        s.RecordTrain = true;
        var aMessage = new SeString();
        aMessage.Payloads.Add(new TextPayload("Rank A: 女王蜂 "));
        aMessage.Payloads.Add(new MapLinkPayload(134, 30, 20, 20));
        aMessage.Payloads.Add(new TextPayload(" <银泪湖>"));
        host.Raise(new RelayMessage(sonar, aMessage));
        host.Raise(new RelayMessage(sonar, message));
        var rows = s.GetTrainRecords(101);
        if (rows.Count != 1 || rows[0].MobID != 2 || rows[0].Dead || rows[0].Source != HuntRecordSource.Sonar ||
            !recorder.SStatus.Contains("已录入"))
            throw new Exception($"S recording must only capture S reports: count={rows.Count}, status={recorder.SStatus}");
        if (rows[0].SonarUpdatedUtc.HasValue || !rows[0].SonarReceivedUtc.HasValue)
            throw new Exception("Chat receipt alone is not a Sonar tracker update");
    }

    private static void TestSRankCaptureDisabled()
    {
        using var dir = new TemporaryDirectory(); var host = new Host();
        using var s = new TrainManager(host, host, Path.Combine(dir.Path, "s.json"), () => new HuntTrainWorld(101, "银泪湖", "豆豆柴", 0), m => m.MobID == 2);
        var config = new Configuration();
        config.SRankTrain.HuntTrainCaptureSonar = false;
        s.RecordTrain = true;
        using var recorder = new SonarChatRecorder(host, new Client(), new Data(), new HuntManager(), s, config, (_, _) => [0]);
        var message = new SeString();
        message.Payloads.Add(new TextPayload("Rank S: 测试S "));
        message.Payloads.Add(new MapLinkPayload(134, 30, 18.5f, 12.5f));
        message.Payloads.Add(new TextPayload(" <\uE05D银泪湖>\n乌尔达哈现世回廊 \uE06F 银泪湖 \uE06F \uE0BB烈士庵 [\uE0BBLifestream]"));
        host.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, message));
        if (s.GetAllTrainRecords().Count != 0 || !recorder.SStatus.Contains("设置已关闭"))
            throw new Exception($"Disabled S-rank Sonar capture should ignore message: status={recorder.SStatus}");
    }

    private static void TestSRankKillSyncWithLifestream()
    {
        using var dir = new TemporaryDirectory(); var host = new Host();
        using var s = new TrainManager(host, host, Path.Combine(dir.Path, "s.json"), () => new HuntTrainWorld(101, "银泪湖", "豆豆柴", 0), m => m.MobID == 2);
        var config = new Configuration();
        using var recorder = new SonarChatRecorder(host, new Client(), new Data(), new HuntManager(), s, config, (_, _) => [0]);

        // First: killed message when S record does not exist must NOT record a dead mob as alive
        var killMsg = new SeString();
        killMsg.Payloads.Add(new TextPayload("Rank S: 测试S "));
        killMsg.Payloads.Add(new MapLinkPayload(134, 30, 18.5f, 12.5f));
        killMsg.Payloads.Add(new TextPayload(" <\uE05D银泪湖> was just killed\n乌尔达哈现世回廊 \uE06F 银泪湖 \uE06F \uE0BB烈士庵 [\uE0BBLifestream]"));
        host.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, killMsg));
        if (s.GetAllTrainRecords().Count != 0)
            throw new Exception("Lifestream-suffixed S kill message must not create a living record");

        // Second: record a living S-rank, then mark it dead via Lifestream-suffixed kill announcement
        s.AddMob(new("测试S", 2, 134, 30, 0, "地图", new(18.5f, 12.5f), DateTime.UtcNow.AddMinutes(-1), worldId: 101, worldName: "银泪湖"));
        host.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, killMsg));
        var sRow = s.GetTrainRecords(101).Single();
        if (!sRow.Dead || !sRow.SonarKilledUtc.HasValue || !recorder.SStatus.Contains("已标记死亡"))
            throw new Exception($"S-rank kill sync with Lifestream failed: dead={sRow.Dead}, status={recorder.SStatus}");
    }

    private static void TestSRankStaleDeadRevival()
    {
        using var dir = new TemporaryDirectory(); var host = new Host();
        using var s = new TrainManager(host, host, Path.Combine(dir.Path, "s.json"), () => new HuntTrainWorld(101, "银泪湖", "豆豆柴", 0), m => m.MobID == 2);
        s.AddMob(new("测试S", 2, 134, 30, 0, "地图", new(10, 10), DateTime.UtcNow.AddHours(-2), dead: true, worldId: 101, worldName: "银泪湖"));
        var config = new Configuration();
        using var recorder = new SonarChatRecorder(host, new Client(), new Data(), new HuntManager(), s, config, (_, _) => [0]);
        var message = new SeString();
        message.Payloads.Add(new TextPayload("Rank S: 测试S "));
        message.Payloads.Add(new MapLinkPayload(134, 30, 26.4f, 19.2f));
        message.Payloads.Add(new TextPayload(" <\uE05D银泪湖>\n乌尔达哈现世回廊 \uE06F 银泪湖 \uE06F \uE0BB烈士庵 [\uE0BBLifestream]"));
        host.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, message));
        var row = s.GetTrainRecords(101).Single();
        if (!row.Dead || row.Position != new System.Numerics.Vector2(10, 10) || row.SonarReceivedUtc.HasValue)
            throw new Exception("A living Sonar report must not change an existing record when S recording is off");
        s.RecordTrain = true;
        host.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, message));
        if (row.Dead || row.SonarKilledUtc.HasValue || row.Position != new System.Numerics.Vector2(26.4f, 19.2f))
            throw new Exception("Stale dead S-rank record must revive and update coordinates on fresh Sonar spawn");
    }
}

namespace Dalamud.Plugin.Services
{
    public interface IClientState { bool IsLoggedIn { get; } }
    public interface IDataManager { TestSheet<T> GetExcelSheet<T>() where T : struct; }
    public sealed class TestSheet<T> where T : struct
    {
        public T? GetRowOrDefault(uint id) => typeof(T) == typeof(Lumina.Excel.Sheets.Map)
            ? (T)(object)new Lumina.Excel.Sheets.Map(id switch { 695 => 956u, 700 => 961u, _ => 134u })
            : null;
    }
}
namespace Lumina.Excel.Sheets
{
    public struct Map(uint territory = 134) { public TestRow TerritoryType => new(territory); public uint SizeFactor => 100; }
}
namespace HuntHelper.Managers.Hunts
{
    public sealed class HuntManager
    {
        public IReadOnlyList<HuntHelper.Utilities.HuntRelaySpecies> RelaySpecies { get; } =
        [
            new("A", 1, "女王蜂", "Queen Hawk", 134, 7),
            new("S", 2, "测试S", "TestS", 134, 7),
            new("A", 3, "测试六", "Test A6", 135, 6),
            new("SS", 10615, "克尔", "Ker", 0, 6),
        ];
    }
}
