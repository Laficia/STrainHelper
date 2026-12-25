using HuntHelper.Managers.Hunts.Models;
using HuntHelper.Utilities;
using System;
using System.Collections.Generic;

namespace HuntHelper.Managers;

internal sealed class HuntInstanceObserver
{
    private readonly HuntInstanceLayout _layout = new();
    private long _nextObserveMs;
    internal Func<uint, IEnumerable<HuntTrainMob>>? RecordsForWorld { get; set; }

    internal void Observe(long nowMs, bool ready, uint worldId, uint territoryId, uint instance)
    {
        if (!ready || worldId == 0 || territoryId == 0) return;
        if (nowMs < _nextObserveMs) return;
        _nextObserveMs = nowMs + 500;
        _layout.Observe(worldId, territoryId, instance);
    }

    internal IReadOnlyList<uint> GetMapInstances(uint worldId, uint territoryId) =>
        _layout.Instances(worldId, territoryId, RecordsForWorld?.Invoke(worldId) ?? Array.Empty<HuntTrainMob>());
}
