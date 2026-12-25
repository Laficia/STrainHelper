using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace HuntHelper.Managers;

public sealed partial class SonarChatRecorder
{
    internal NestLiveReader? NestReader { get; set; }
    internal Func<CancellationToken, Task<IReadOnlyList<NestLiveEntry>>>? ReadNest { get; set; }

    private sealed class NestCapture
    {
        public string Status { get; set; } = string.Empty;
        public bool Error { get; set; }
        public bool SnapshotDone { get; set; }
        public HashSet<(uint World, uint Mob, uint Territory, uint Instance)> Seen { get; } = new();
    }

    private CancellationTokenSource? _nestSession;
    private Task<IReadOnlyList<NestLiveEntry>>? _nestRequest;
    private IReadOnlyList<NestLiveEntry>? _latestNest;
    private NestCapture? _nestS, _requestS;
    private long _nextNest, _lastManualNestRequest;
    private bool _hasNestRequest;
    internal string CombinedSStatus => CombinedStatus(SStatus, _nestS?.Status);
    internal string CompactSStatus => FormatCompactSyncStatus(SStatus, _nestS?.Status, _config.SRankTrain.HuntTrainCaptureSonar, _config.SRankTrain.HuntTrainCaptureNest);

    private static string CombinedStatus(string sonar, string? nest) => string.IsNullOrEmpty(nest) ? sonar :
        string.IsNullOrEmpty(sonar) ? nest : $"{sonar} · {nest}";

    internal static string FormatCompactSyncStatus(string? sonar, string? nest, bool sonarEnabled, bool nestEnabled)
    {
        var parts = new List<string>(2);
        if (sonarEnabled)
        {
            var s = ShortenSonarStatus(sonar);
            if (s.Length > 0) parts.Add(s);
        }
        if (nestEnabled)
        {
            var n = ShortenNestStatus(nest);
            if (n.Length > 0) parts.Add(n);
        }
        return string.Join(" · ", parts);
    }

    private static string ShortenSonarStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return string.Empty;
        if (status.Contains("未加载")) return "Sonar未加载";
        if (status.Contains("追踪范围")) return "Sonar已请求(限范围)";
        if (status.Contains("暂时无法请求")) return "Sonar本地读取";
        if (status.Contains("已请求同步"))
        {
            var idx = status.IndexOf("已补录 ", StringComparison.Ordinal);
            if (idx >= 0)
            {
                var rest = status[(idx + 4)..];
                var end = rest.IndexOf(' ');
                if (end > 0 && int.TryParse(rest[..end], out var count) && count > 0)
                    return $"Sonar+{count}";
            }
            return "Sonar已请求";
        }
        if (status.Contains("已补录 "))
        {
            var idx = status.IndexOf("已补录 ", StringComparison.Ordinal);
            var rest = status[(idx + 4)..];
            var end = rest.IndexOf(' ');
            if (end > 0 && int.TryParse(rest[..end], out var count))
                return count > 0 ? $"Sonar+{count}" : "Sonar已同步";
        }
        if (status.Contains("已录入") || status.Contains("已更新")) return "Sonar已收录";
        if (status.Contains("暂无存活")) return "Sonar已同步";
        return string.Empty;
    }

    private static string ShortenNestStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return string.Empty;
        if (status.Contains("正在同步")) return "雀巢同步中";
        if (status.Contains("不可用")) return "雀巢重试中";
        if (status.Contains("暂无存活")) return "雀巢0";
        var idx = status.IndexOf("新增 ", StringComparison.Ordinal);
        if (idx >= 0)
        {
            var rest = status[(idx + 3)..];
            var end = rest.IndexOf(' ');
            if (end > 0 && int.TryParse(rest[..end], out var added))
                return added > 0 ? $"雀巢+{added}" : "雀巢已同步";
        }
        return string.Empty;
    }

    private const long ManualNestSyncCooldownMs = 300_000; // 5-minute cooldown for manual Nest refreshes

    private void RequestManualNestSync(long now)
    {
        if (!_client.IsLoggedIn || ResolveMap == null || (NestReader == null && ReadNest == null)) return;
        if (!CaptureNestS) return;
        if (_nestRequest is { IsCompleted: true }) TickNest(now);
        var nestCooldownReady = !_hasNestRequest || now - _lastManualNestRequest >= ManualNestSyncCooldownMs;
        _nestS ??= new();
        if (_nestRequest is { IsCompleted: false })
        {
            _requestS = _nestS;
            if (string.IsNullOrEmpty(_nestS.Status)) _nestS.Status = "雀巢：正在同步…";
            return;
        }
        if (nestCooldownReady)
        {
            _nestS.SnapshotDone = false;
            _nestS.Status = "雀巢：正在同步…";
            _requestS = null;
            _nextNest = now;
            _lastManualNestRequest = now;
            _hasNestRequest = true;
            TickNest(now);
        }
        else if (_latestNest != null)
        {
            _nestS.SnapshotDone = true;
            ApplyNest(_nestS, _latestNest);
        }
        else
        {
            var remainSec = Math.Max(1, (int)Math.Ceiling((ManualNestSyncCooldownMs - (now - _lastManualNestRequest)) / 1000.0));
            _nestS.Status = $"雀巢冷却中（{remainSec}s 后可手动重刷）";
        }
    }

    private void StopNest()
    {
        _nestSession?.Cancel();
        _nestSession?.Dispose();
        _nestSession = null;
        _nestS = _requestS = null;
        if (_nestRequest is { IsCompleted: true }) _nestRequest = null;
    }

    private bool CaptureNestS => _s.RecordTrain && _config.SRankTrain.HuntTrainCaptureNest;

    private void JoinNest(NestCapture capture, ref NestCapture? subscriber, long now)
    {
        if (subscriber == null && (_nestRequest != null || (_latestNest != null && now < _nextNest)))
        {
            subscriber = capture;
            if (_nestRequest == null && _latestNest != null)
            {
                capture.SnapshotDone = true;
                ApplyNest(capture, _latestNest);
            }
        }
    }

    private void TickNest(long now)
    {
        var s = CaptureNestS;
        if (!s || !_client.IsLoggedIn || ResolveMap == null || (NestReader == null && ReadNest == null))
        {
            if (_nestSession != null || _nestRequest != null || _nestS != null) StopNest();
            return;
        }
        if (_nestS == null)
        {
            _nestS = new();
            JoinNest(_nestS, ref _requestS, now);
        }

        try
        {
            if (NestReader == null && ReadNest == null) return;
            if (_nestRequest is { IsCompleted: false }) return;
            if (_nestSession == null) _nestRequest = null;
            if (_nestRequest == null)
            {
                if (_nestS.SnapshotDone) return;
                if (now < _nextNest)
                {
                    if (_latestNest != null)
                    {
                        _nestS.SnapshotDone = true;
                        ApplyNest(_nestS, _latestNest);
                    }
                    return;
                }
                if (_s.CurrentWorldId == 0) return;
                _lastManualNestRequest = now;
                _hasNestRequest = true;
                _nestSession ??= new CancellationTokenSource();
                _nextNest = now + NestReconnectCooldownMs;
                _requestS = _nestS;
                _nestS.SnapshotDone = true;
                _latestNest = null;
                _nestRequest = (ReadNest ?? NestReader!.ReadAsync)(_nestSession.Token);
                _ = _nestRequest.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return;
            }

            var pending = _nestRequest;
            _nestRequest = null;
            _latestNest = pending.GetAwaiter().GetResult();
            if (_nestS != null && _nestS == _requestS) ApplyNest(_nestS, _latestNest);
        }
        catch (Exception ex)
        {
            if (_nestS != null) NestFailure(_nestS, ex);
            _nextNest = now + NestReconnectCooldownMs;
            _lastManualNestRequest = now - ManualNestSyncCooldownMs + NestFailureRetryMs;
            _hasNestRequest = true;
        }
    }

    private const int NestReconnectCooldownMs = 90_000;
    private const long NestFailureRetryMs = 60_000;

    private static void NestFailure(NestCapture capture, Exception error)
    {
        if (capture.Error) return;
        capture.Status = "雀巢暂时不可用，稍后自动重试";
        capture.Error = true;
        PluginLog.Warning(error, "Unable to add live hunts from Nest");
    }

    private void ApplyNest(NestCapture capture, IReadOnlyList<NestLiveEntry> entries)
    {
        try
        {
            var current = _s.CurrentWorldId;
            if (current == 0) return;
            var relevant = entries.Where(e => e.KilledUtc == null && (e.Rank == "S" || (e.Rank == "SS" && HuntMobMarkerPalette.IsSSMain(e.MobId))))
                .OrderByDescending(e => e.SeenUtc).DistinctBy(e => (e.WorldId, e.MobId, e.TerritoryId, e.Instance))
                .OrderBy(e => e.SeenUtc).ToList();
            var added = AddNestEntries(capture, current, relevant);
            capture.Status = relevant.Count == 0 ? $"雀巢：暂无存活播报 · {DateTime.Now:HH:mm:ss}" :
                $"雀巢：存活播报 {relevant.Count}，新增 {added} · {DateTime.Now:HH:mm:ss}";
            capture.Error = false;
        }
        catch (Exception ex) { NestFailure(capture, ex); }
    }

    private int AddNestEntries(NestCapture capture, uint current, IReadOnlyList<NestLiveEntry> entries)
    {
        if (entries.Count == 0 || ResolveMap == null) return 0;
        var worlds = _worlds.Get(current, []).ToDictionary(w => w.WorldID);
        var now = DateTime.UtcNow;
        var minSeenUtc = now.AddMinutes(-2);
        var candidates = new List<HuntTrainMob>();
        foreach (var entry in entries)
        {
            var key = SpawnKey(entry.WorldId, entry.MobId, entry.TerritoryId, entry.Instance);
            if (StaleSReport(entry.WorldId, entry.MobId, entry.TerritoryId, entry.Instance, entry.SeenUtc)) continue;
            if (!worlds.TryGetValue(entry.WorldId, out var world) ||
                world.WorldName != entry.WorldName || entry.Instance > 9 || entry.TerritoryId == 0 ||
                entry.SeenUtc < minSeenUtc || entry.SeenUtc > now.AddSeconds(10)) continue;
            if (capture.Seen.Contains(key) && !_s.GetTrainRecords(entry.WorldId).Any(m =>
                    m.IsSameAs(entry.MobId, entry.Instance, entry.WorldId) && m.TerritoryID == entry.TerritoryId &&
                    !m.Dead && entry.SeenUtc > m.NestUpdatedUtc.GetValueOrDefault())) continue;
            if (entry.Rank == "SS" && !HuntMobMarkerPalette.IsSSMain(entry.MobId)) continue;
            var species = _hunts.RelaySpecies.FirstOrDefault(h => h.NameId == entry.MobId && h.Rank == entry.Rank);
            if (species == null || species.TerritoryId != 0 && species.TerritoryId != entry.TerritoryId) continue;
            var map = ResolveMap(entry.TerritoryId);
            if (map.MapId == 0 || map.Expansion + 2 != species.Version || !float.IsFinite(map.Scale) || map.Scale <= 0) continue;
            var max = MapHelpers.MapScaleToMaxCoord((ushort)map.Scale) + 1;
            var pos = entry.Position;
            if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || pos.X < 1 || pos.Y < 1 || pos.X > max || pos.Y > max) continue;
            if (entry.Instance == 0 && _mapInstances(entry.WorldId, entry.TerritoryId).Any(i => i > 0)) continue;
            candidates.Add(new(species.Name, entry.MobId, entry.TerritoryId, map.MapId, entry.Instance, map.Name,
                pos, entry.SeenUtc, false, entry.WorldId, world.WorldName, world.DataCenterName,
                source: HuntRecordSource.Nest, recordedAtUtc: now) { NestUpdatedUtc = entry.SeenUtc });
        }
        if (candidates.Count == 0 || !_client.IsLoggedIn || _s.CurrentWorldId != current || !CaptureNestS) return 0;
        var added = _s.AddLiveSnapshot(candidates);
        if (added < 0) throw new InvalidOperationException(_s.ActionError);
        foreach (var row in candidates) capture.Seen.Add(SpawnKey(row.WorldID, row.MobID, row.TerritoryID, row.Instance));
        if (added > 0) SynchronizeWorlds(candidates);
        return added;
    }
}
