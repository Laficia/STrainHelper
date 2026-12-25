using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;

namespace HuntHelper.Managers;

internal enum SonarRelayRequest { Unavailable, Sent, Filtered }

public sealed partial class SonarChatRecorder
{
    internal delegate bool SnapshotReader(bool sRank, out List<SonarLiveEntry> entries, out string error);
    internal readonly record struct SnapshotMap(uint MapId, float Scale, int Expansion, string Name);
    internal SnapshotReader? ReadSnapshot { get; set; }
    internal Func<SonarRelayRequest>? RequestRelayData { get; set; }
    internal Func<uint, SnapshotMap>? ResolveMap { get; set; }
    internal Action? SaveWorldOrder { get; set; }

    internal event Action<uint, uint, string>? SKillObserved;
    internal event Action<uint, uint, string, uint, DateTime>? SKillObservedTimed;
    private bool _sRecording;
    private readonly Dictionary<(uint World, uint Mob, uint Territory, uint Instance), DateTime> _sKills = new();

    private static (uint World, uint Mob, uint Territory, uint Instance) SpawnKey(uint world, uint mob, uint territory, uint instance) =>
        (world, mob, HuntMobMarkerPalette.IsSSMain(mob) ? territory : 0u, instance);

    internal void RememberSKill(HuntTrainMob mob, DateTime time) => RememberSKillCore(mob, time, notify: true);

    private void RememberSKillCore(HuntTrainMob mob, DateTime time, bool notify)
    {
        var key = SpawnKey(mob.WorldID, mob.MobID, mob.TerritoryID, mob.Instance);
        var updated = false;
        if (!_sKills.TryGetValue(key, out var previous) || previous < time)
        {
            _sKills[key] = time;
            updated = true;
        }
        if (notify && updated && !string.IsNullOrWhiteSpace(mob.WorldName))
        {
            SKillObserved?.Invoke(mob.MobID, mob.TerritoryID, mob.WorldName);
            SKillObservedTimed?.Invoke(mob.MobID, mob.TerritoryID, mob.WorldName, mob.Instance, time);
        }
    }

    private bool StaleSReport(uint world, uint mob, uint territory, uint instance, DateTime sighting) =>
        _sKills.TryGetValue(SpawnKey(world, mob, territory, instance), out var killed) &&
        sighting - killed < TimeSpan.FromMinutes(30);

    private void BeginSRecording()
    {
        // Recover recent kills even after a clear and reload. Never use a backup to add train rows.
        foreach (var snapshot in _s.Snapshots.List())
            foreach (var row in snapshot.Records)
                if (row.HasConfirmedKill) RememberSKillCore(row, row.LatestKillUtc!.Value, notify: false);
                else if (row.Dead && snapshot.Operation == "清理死亡") RememberSKillCore(row, row.LastSeenUTC, notify: false);
        foreach (var row in _s.GetAllTrainRecords())
            if (row.HasConfirmedKill) RememberSKillCore(row, row.LatestKillUtc!.Value, notify: false);
        _s.ReconcileRecordedSKills();
    }

    private sealed class SonarCapture(long generation)
    {
        internal readonly long Generation = generation;
        internal readonly HashSet<(uint World, uint Mob, uint Territory, uint Instance)> Seen = [];
        internal long NextRead;
        internal int Failures, FollowUps;
        internal SonarRelayRequest Relay;
        internal bool ReadOnce;
    }

    private SonarCapture? _captureS;
    private SonarRelayRequest _lastRelay;
    private long _nextRelayRequest;
    private long _lastManualRelayRequest;
    private const long ManualSyncCooldownMs = 5_000;

    internal void TriggerManualSync(long now)
    {
        if (!_client.IsLoggedIn || !_s.CanRecord) return;
        if (!_sRecording)
        {
            try { BeginSRecording(); }
            catch (Exception ex) { PluginLog.Warning(ex, "Unable to check previous S deaths"); }
            _sRecording = true;
        }
        if (_config.SRankTrain.HuntTrainCaptureSonar)
        {
            _captureS = new(_s.RecordingGeneration);
            if (_lastManualRelayRequest == 0 || now - _lastManualRelayRequest >= ManualSyncCooldownMs)
            {
                if (now < _nextRelayRequest) _nextRelayRequest = now;
                _lastManualRelayRequest = now;
            }
            ReadSonar(_captureS, now);
        }
        if (_config.SRankTrain.HuntTrainCaptureNest)
            RequestManualNestSync(now);
    }

    internal Func<IReadOnlyList<SonarLiveEntry>>? ReadLocalSKills { get; set; }
    private long _nextLocalKillPoll;
    private const long LocalKillPollIntervalMs = 15_000;

    private static readonly int[] RelayDelays = [1000, 3000, 6000, 10000, 15000];
    private void ReadSonar(SonarCapture capture, long now)
    {
        if (now < capture.NextRead) return;
        var world = _s.CurrentWorldId;
        if (world == 0) return;
        if (RequestRelayData != null && capture.Relay == SonarRelayRequest.Unavailable && capture.Failures < 3)
        {
            if (now >= _nextRelayRequest)
            {
                _lastRelay = RequestRelayData();
                _nextRelayRequest = now + (_lastRelay == SonarRelayRequest.Unavailable ? 2500 : 30000);
            }
            capture.Relay = _lastRelay;
        }

        var ok = Snapshot(world, capture);
        if (ok && !capture.ReadOnce && RequestRelayData != null)
        {
            if (capture.Relay == SonarRelayRequest.Filtered)
                Report("已请求同步，仅接收 Sonar 追踪范围内的狩猎");
            else if (capture.Relay == SonarRelayRequest.Unavailable)
                Report("暂时无法请求同步，已读取本地列表");
        }
        capture.ReadOnce |= ok;
        if ((!ok || RequestRelayData != null && capture.Relay == SonarRelayRequest.Unavailable) && ++capture.Failures < 3)
            capture.NextRead = now + 2500;
        else if (capture.Relay != SonarRelayRequest.Unavailable && capture.FollowUps < RelayDelays.Length)
            capture.NextRead = now + RelayDelays[capture.FollowUps++];
        else capture.NextRead = long.MaxValue;
    }

    internal void TickSRecording(long now)
    {
        var active = _s.RecordTrain && _client.IsLoggedIn;
        if (active && !_sRecording)
        {
            try { BeginSRecording(); }
            catch (Exception ex) { PluginLog.Warning(ex, "Unable to check previous S deaths"); }
        }
        _sRecording = active;
        TickNest(now);
        PollLocalSonarKills(now);
        if (!_s.CanRecord || !_config.SRankTrain.HuntTrainCaptureSonar || !_client.IsLoggedIn)
        {
            _captureS = null;
            return;
        }
        if (_captureS?.Generation != _s.RecordingGeneration) _captureS = new(_s.RecordingGeneration);
        ReadSonar(_captureS, now);
    }

    // Zero-traffic local Sonar memory check every 15s (never calls RequestRelayData or any HTTP endpoint).
    private void PollLocalSonarKills(long now)
    {
        if (now < _nextLocalKillPoll) return;
        _nextLocalKillPoll = now + LocalKillPollIntervalMs;
        if (!_client.IsLoggedIn) return;
        try
        {
            if (_s.CanRecord && _config.SonarSyncSKills && _config.SRankTrain.HuntTrainCaptureSonar && ReadLocalSKills != null)
            {
                var sKills = ReadLocalSKills();
                var freshCutoff = DateTime.UtcNow.AddMinutes(-30);
                for (var i = 0; i < sKills.Count; i++)
                {
                    var k = sKills[i];
                    if (k.KilledUtc is not { } killedUtc) continue;
                    var wName = CnWorldCatalog.ResolveWorldName(k.WorldId);
                    if (string.IsNullOrEmpty(wName)) continue;
                    var synthetic = new HuntTrainMob(
                        "", k.MobId, k.TerritoryId, 0, k.Instance, "", default, killedUtc,
                        dead: true, worldId: k.WorldId, worldName: wName);
                    if (!_sKills.TryGetValue(SpawnKey(k.WorldId, k.MobId, k.TerritoryId, k.Instance), out var prev) || killedUtc > prev)
                        RememberSKillCore(synthetic, killedUtc, notify: killedUtc >= freshCutoff);
                }
            }
        }
        catch
        {
            // Strictly best-effort local memory poll.
        }
    }

    // Keep manually arranged tabs. Append new servers in order of the first reported hunt.
    private void SynchronizeWorlds(List<HuntTrainMob> candidates)
    {
        var order = _config.SRankTrain.HuntTrainWorldTabOrder ??= new();
        var incoming = candidates.Select(m => m.WorldID).Distinct();
        var occupied = _s.GetAllTrainRecords().Select(m => m.WorldID).Distinct();
        if (WorldTabOrder.Synchronize(order, incoming.Concat(occupied))) SaveWorldOrder?.Invoke();
    }

    private bool Snapshot(uint currentWorld, SonarCapture capture)
    {
        try
        {
            if (ReadSnapshot == null || ResolveMap == null) return false;
            if (!ReadSnapshot(true, out var entries, out var error))
            {
                Report(error + "，仍可现场录制");
                return false;
            }
            if (entries.Count == 0)
            {
                if (!capture.ReadOnce)
                {
                    var prefix = RequestRelayData != null && capture.Relay == SonarRelayRequest.Sent ? "已请求同步，" : string.Empty;
                    Report($"{prefix}暂无存活的 S 怪");
                }
                return true;
            }
            var worlds = _worlds.Get(currentWorld, []).ToDictionary(w => w.WorldID);
            if (!worlds.ContainsKey(currentWorld)) return false;
            var maps = new Dictionary<uint, SnapshotMap>();
            var candidates = new List<HuntTrainMob>();
            var now = DateTime.UtcNow;
            var newest = entries
                .OrderByDescending(e => e.SeenUtc).ThenBy(e => e.KilledUtc.HasValue)
                .DistinctBy(e => (e.WorldId, e.TerritoryId, e.Instance, e.MobId))
                .OrderBy(e => e.FoundUtc).ThenBy(e => e.WorldId).ThenBy(e => e.MobId);
            foreach (var entry in newest)
            {
                var seenKey = SpawnKey(entry.WorldId, entry.MobId, entry.TerritoryId, entry.Instance);
                if (!entry.KilledUtc.HasValue && capture.Seen.Contains(seenKey) &&
                    !_s.GetTrainRecords(entry.WorldId).Any(row => !row.Dead && row.TerritoryID == entry.TerritoryId &&
                        row.IsSameAs(entry.MobId, entry.Instance) && (row.SonarUpdatedUtc ?? DateTime.MinValue) < entry.SeenUtc)) continue;
                if (StaleSReport(entry.WorldId, entry.MobId, entry.TerritoryId, entry.Instance, entry.FoundUtc)) continue;
                if (!worlds.TryGetValue(entry.WorldId, out var world) || entry.TerritoryId == 0 || entry.Instance > 9 ||
                    entry.FoundUtc == default || entry.SeenUtc < entry.FoundUtc || entry.SeenUtc > now.AddMinutes(2)) continue;
                var species = _hunts.RelaySpecies.FirstOrDefault(h =>
                    (h.Rank == "S" || (h.Rank == "SS" && HuntMobMarkerPalette.IsSSMain(h.NameId))) &&
                    h.NameId == entry.MobId);
                if (species == null || species.TerritoryId != 0 && species.TerritoryId != entry.TerritoryId) continue;
                if (!maps.TryGetValue(entry.TerritoryId, out var map))
                    maps[entry.TerritoryId] = map = ResolveMap(entry.TerritoryId);
                if (map.MapId == 0 || !float.IsFinite(map.Scale) || map.Scale <= 0 || species.Version != map.Expansion + 2) continue;
                if (entry.Instance == 0 && _mapInstances(entry.WorldId, entry.TerritoryId).Any(i => i > 0)) continue;
                if (entry.KilledUtc.HasValue) continue;
                var pos = entry.Position;
                if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || !float.IsFinite(pos.Z) || pos == default ||
                    Math.Abs(pos.X) > 102400f / map.Scale || Math.Abs(pos.Z) > 102400f / map.Scale) continue;
                candidates.Add(new(species.Name, entry.MobId, entry.TerritoryId, map.MapId, entry.Instance, map.Name,
                    MapHelpers.ConvertToMapCoordinate(pos, map.Scale), entry.SeenUtc, false, entry.WorldId, world.WorldName,
                    world.DataCenterName, pos, HuntRecordSource.Sonar, recordedAtUtc: now, sonarReceivedUtc: now)
                {
                    SonarUpdatedUtc = entry.SeenUtc,
                });
            }
            if (!_s.CanRecord || !_client.IsLoggedIn || _s.CurrentWorldId != currentWorld ||
                _s.RecordingGeneration != capture.Generation || !_config.SRankTrain.HuntTrainCaptureSonar) return true;
            if (capture.ReadOnce && candidates.Count == 0) return true;
            var count = _s.AddLiveSnapshot(candidates);
            if (count < 0) { Report(_s.ActionError ?? "补录失败"); return true; }
            foreach (var row in candidates) capture.Seen.Add(SpawnKey(row.WorldID, row.MobID, row.TerritoryID, row.Instance));
            if (count > 0) SynchronizeWorlds(candidates);
            if (!capture.ReadOnce || count > 0)
            {
                var prefix = !capture.ReadOnce && RequestRelayData != null && capture.Relay == SonarRelayRequest.Sent ? "已请求同步 · " : string.Empty;
                Report($"{prefix}已补录 {count} 只存活的 S 怪");
            }
            return true;
        }
        catch (Exception ex)
        {
            Report("读取狩猎列表失败，仍可现场录制");
            PluginLog.Warning(ex, "Unable to read the local Sonar hunt list");
            return false;
        }
    }
}
