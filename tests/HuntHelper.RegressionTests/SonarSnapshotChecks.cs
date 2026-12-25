using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using HuntHelper;
using HuntHelper.Managers;
using HuntHelper.Managers.Hunts;
using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;

internal static partial class SonarEventChecks
{
    private sealed class LiveFixture : IDisposable
    {
        private readonly TemporaryDirectory _dir = new();
        internal readonly Host Chat = new();
        internal readonly TrainManager S;
        internal readonly Configuration Config = new();
        internal readonly SonarChatRecorder Recorder;
        internal readonly List<SonarLiveEntry> Entries = [];
        internal readonly DateTime Now = DateTime.UtcNow;
        internal int Reads, Saves;
        internal bool Fail;
        internal uint World = 101;
        internal LiveFixture()
        {
            var host = Chat;
            HuntTrainWorld Visited() => new(World, World == 101 ? "银泪湖" : "水晶塔", "", 0);
            S = new(host, host, Path.Combine(_dir.Path, "s.json"), Visited, m => m.MobID == 2 || m.MobID == 10615);
            Recorder = new(host, new Client(), new Data(), new HuntManager(), S, Config, (_, _) => [0])
            {
                ReadSnapshot = (bool sRank, out List<SonarLiveEntry> rows, out string error) =>
                {
                    Reads++;
                    rows = Entries;
                    error = Fail ? "Sonar 未加载" : "";
                    return !Fail;
                },
                ResolveMap = id => id switch
                {
                    134 => new(30, 100, 5, "地图"),
                    135 => new(31, 100, 4, "旧图"),
                    956 => new(695, 100, 4, "迷津"),
                    961 => new(700, 100, 4, "厄尔庇斯"),
                    _ => default
                },
                SaveWorldOrder = () => Saves++,
            };
        }
        internal SonarLiveEntry Row(uint id, uint world, uint instance, int minutes) =>
            new(id, world, 134, instance, new(15, 30, 48), Now.AddMinutes(-minutes), Now.AddMinutes(-minutes + 1));
        public void Dispose() { Recorder.Dispose(); S.Dispose(); _dir.Dispose(); }
    }

    private static void SnapshotS()
    {
        using var f = new LiveFixture();
        f.Entries.AddRange([f.Row(2, 101, 1, 4), f.Row(2, 102, 2, 5), f.Row(2, 101, 2, 6), f.Row(2, 102, 1, 10),
            f.Row(1, 101, 1, 14), f.Row(2, 999, 1, 15), f.Row(2, 101, 2, 3) with { Position = new(20, 30, 47), FoundUtc = f.Now.AddMinutes(-6) },
            f.Row(2, 101, 3, 4) with { Position = new(float.NaN, 100, 100) }, f.Row(2, 101, 4, 1) with { TerritoryId = 777 }]);
        f.S.RecordTrain = true;
        f.Recorder.TickSRecording(1);
        var order = f.Config.SRankTrain.HuntTrainWorldTabOrder;
        var rows = f.S.GetAllTrainRecords(order);
        if (f.Saves != 1 || !rows.Select(m => (m.WorldID, m.Instance)).SequenceEqual([(102u, 1u), (102u, 2u), (101u, 2u), (101u, 1u)]) ||
            rows.Any(m => m.MobID != 2 || m.Dead || m.LastObservedUtc.HasValue || m.Source != HuntRecordSource.Sonar) ||
            rows[2].WorldPosition?.X != 20 || rows[2].Position != MapHelpers.ConvertToMapCoordinate(new(20, 30, 47), 100))
            throw new Exception("S grouping or coordinates: " + f.Recorder.SStatus);
        f.S.TrainRemove(rows[0]);
        f.Recorder.TickSRecording(20000);
        if (f.Reads != 1 || f.S.GetAllTrainRecords().Count != 3)
            throw new Exception("No re-add during recording");
        f.S.RecordTrain = false;
        f.Recorder.TickSRecording(21000);
        f.S.RecordTrain = true;
        f.Recorder.TickSRecording(22000);
        if (f.Reads != 2 || f.S.GetAllTrainRecords().Count != 4) throw new Exception("New session resync");
        var previous = f.S.GetAllTrainRecords(order);
        var manual = previous.AsEnumerable().Reverse().ToList();
        if (!f.S.ReorderSAll(order, previous, manual)) throw new Exception("manual order");
        f.S.RecordTrain = false; f.Recorder.TickSRecording(23000);
        f.S.RecordTrain = true; f.Entries.Add(f.Row(2, 101, 5, 1)); f.Recorder.TickSRecording(24000);
        var after = f.S.GetAllTrainRecords(order);
        if (after.Count != 5 || after[2].Instance != 5 || !after.Where(m => m.Instance != 5).SequenceEqual(manual))
            throw new Exception("Existing manual order lost");
    }

    private static void SnapshotUnavailable()
    {
        using var f = new LiveFixture();
        f.Entries.Add(f.Row(2, 101, 0, 1));
        f.Fail = true;
        f.S.RecordTrain = true;
        f.Recorder.TickSRecording(0);
        if (!f.S.RecordTrain || !f.Recorder.SStatus.Contains("未加载")) throw new Exception("unavailable");
        f.S.RecordTrain = false;
        f.Fail = false;
        f.Recorder.TickSRecording(3000);
        f.S.RecordTrain = true; f.Config.SRankTrain.HuntTrainCaptureSonar = false;
        f.Recorder.TickSRecording(6000);
        if (f.S.GetAllTrainRecords().Count != 0 || f.Reads != 1) throw new Exception("recorded while disabled");
    }

    private static void SManualSyncBypassesSharedCooldownWithGuard()
    {
        using var f = new LiveFixture();
        var sonarRequests = 0;
        var nestRequests = 0;
        f.Recorder.RequestRelayData = () => { sonarRequests++; return SonarRelayRequest.Sent; };
        f.Recorder.ReadNest = _ =>
        {
            nestRequests++;
            return Task.FromResult<IReadOnlyList<NestLiveEntry>>([
                new(2, 102, "水晶塔", 134, 1, new(18.5f, 12.5f), DateTime.UtcNow.AddSeconds(-4))
            ]);
        };

        // Start S recording to trigger initial Sonar + Nest sync.
        f.Entries.Add(f.Row(2, 101, 0, 2));
        f.S.RecordTrain = true;
        f.Recorder.TickSRecording(1_000);
        f.Recorder.TickSRecording(1_001);
        if (sonarRequests != 1 || nestRequests != 1)
            throw new Exception($"Expected initial S sync: sonar={sonarRequests} nest={nestRequests}");

        // Manual sync immediately refreshes Sonar while reusing the fresh all-world Nest snapshot.
        f.Recorder.TriggerManualSync(3_000);
        f.Recorder.TickSRecording(3_001);
        if (sonarRequests != 2 || nestRequests != 1)
            throw new Exception($"Expected S manual sync to refresh Sonar and reuse fresh Nest snapshot: sonar={sonarRequests} nest={nestRequests}");
        if (!f.Recorder.SStatus.Contains("已请求同步") || !f.Recorder.CompactSStatus.Contains("Sonar"))
            throw new Exception($"Missing explicit sync status: SStatus={f.Recorder.SStatus} Compact={f.Recorder.CompactSStatus}");
        if (f.S.GetAllTrainRecords().Count != 2)
            throw new Exception($"Expected both Sonar (101) and Nest (102) S rows, got {f.S.GetAllTrainRecords().Count}");

        // Rapid click 1 second later must be throttled by both Sonar (5s) and Nest (5m) guards.
        f.Recorder.TriggerManualSync(4_000);
        if (sonarRequests != 2 || nestRequests != 1)
            throw new Exception($"Anti-spam guard failed: sonar={sonarRequests} nest={nestRequests}");

        // After 5 seconds Sonar refreshes locally, while Nest stays blocked by its 5-minute manual cooldown.
        f.Recorder.TriggerManualSync(9_000);
        f.Recorder.TickSRecording(9_001);
        if (sonarRequests != 3 || nestRequests != 1)
            throw new Exception($"Expected Sonar refresh + Nest 5-min cooldown at +6s, got sonar={sonarRequests} nest={nestRequests}");

        // After 5 minutes from the initial Nest fetch (t=1000), Nest refreshes again.
        f.Recorder.TriggerManualSync(302_000);
        f.Recorder.TickSRecording(302_001);
        if (sonarRequests != 4 || nestRequests != 2)
            throw new Exception($"Manual refresh after 5-min Nest cooldown did not fire: sonar={sonarRequests} nest={nestRequests}");
    }

    private static void SManualSyncRecoversRecentKillsFirst()
    {
        using var f = new LiveFixture();
        var old = OldWorm(f);
        f.S.RecordTrain = true;
        f.Recorder.TickSRecording(1_000);
        if (f.S.TrainRemoveDead() != 1) throw new Exception("Expected dead S row removal");
        f.S.RecordTrain = false;
        f.Recorder.TickSRecording(2_000);

        // Fresh manual S start must recover the snapshot death before reading stale Sonar live rows.
        f.Entries.Add(f.Row(2, 101, 0, 26));
        f.S.RecordTrain = true;
        f.Recorder.TriggerManualSync(10_000);
        if (f.S.GetAllTrainRecords().Count != 0)
            throw new Exception("Manual sync resurrected a recently killed S mob before BeginSRecording ran");
    }

    private static void SpawnedSSMainEntersSTrainMultiZoneAndKillSync()
    {
        using var f = new LiveFixture();
        f.S.RecordTrain = true;

        // 1. Sonar live snapshot reports Ker (10615) in Labyrinthos (956) + Nest reports Ker (10615) in Elpis (961) on the SAME world,
        // plus an SS minion (10616) that must be ignored.
        f.Entries.Add(new SonarLiveEntry(10615, 101, 956, 0, new(10, 20, 30), f.Now.AddMinutes(-3), f.Now.AddMinutes(-1)));
        f.Entries.Add(new SonarLiveEntry(10616, 101, 956, 0, new(12, 20, 32), f.Now.AddMinutes(-2), f.Now.AddMinutes(-1)));
        f.Recorder.ReadNest = _ => Task.FromResult<IReadOnlyList<NestLiveEntry>>([
            new(10615, 101, "银泪湖", 961, 0, new(22.7f, 19.8f), DateTime.UtcNow.AddSeconds(-4), "SS"),
            new(10616, 101, "银泪湖", 961, 0, new(17.2f, 6.8f), DateTime.UtcNow.AddSeconds(-4), "SS"),
        ]);

        f.Recorder.TickSRecording(1_000);
        f.Recorder.TickSRecording(1_001);
        var rows = f.S.GetTrainRecords(101);
        if (rows.Count != 2 || !rows.Any(m => m.MobID == 10615 && m.TerritoryID == 956) || !rows.Any(m => m.MobID == 10615 && m.TerritoryID == 961))
            throw new Exception($"Expected two Ker SS entries across distinct zones on same world, got {rows.Count}");

        // 2. Sonar chat report for Ker in Elpis on world 102 also enters S train.
        var chatSpawn = new SeString();
        chatSpawn.Payloads.Add(new TextPayload("Rank SS: 克尔 "));
        chatSpawn.Payloads.Add(new MapLinkPayload(961, 700, 22.7f, 19.8f));
        chatSpawn.Payloads.Add(new TextPayload(" <水晶塔>"));
        f.Chat.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, chatSpawn));
        if (f.S.GetTrainRecords(102).Single().MobID != 10615)
            throw new Exception("Sonar Rank SS chat message did not enter S train");

        // 3. Sonar kill for Ker in Labyrinthos (956) marks ONLY 956 dead, leaving Elpis (961) alive.
        var chatKill = new SeString();
        chatKill.Payloads.Add(new TextPayload("Rank SS: 克尔 "));
        chatKill.Payloads.Add(new MapLinkPayload(956, 695, 25.0f, 16.0f));
        chatKill.Payloads.Add(new TextPayload(" <银泪湖> was just killed"));
        f.Chat.Raise(new RelayMessage(new SeString { TextValue = "Sonar" }, chatKill));
        var lab = f.S.GetTrainRecords(101).Single(m => m.TerritoryID == 956);
        var elpis = f.S.GetTrainRecords(101).Single(m => m.TerritoryID == 961);
        if (!lab.Dead || elpis.Dead)
            throw new Exception($"Expected only Labyrinthos Ker dead: lab={lab.Dead}, elpis={elpis.Dead}");
    }
}
