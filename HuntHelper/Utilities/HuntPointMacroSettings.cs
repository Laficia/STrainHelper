using HuntHelper.Managers.Hunts.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace HuntHelper.Utilities;

public sealed class HuntPointMacroSettings
{
    public const int CurrentDefaultsVersion = 5;
    public const string DefaultTemplate = "/sh Make...狩猎..Gre..a...t..... (¦3[▓▓]<名字><flag>";
    public const string DefaultCustomMacroText = "/sh 下一站【<服务器>】<名字><flag>";
    public const string DefaultSTemplate = "/sh \uE048无\uE083\uE083下一站\uE0DA【<服务器>】<名字><flag>，请等待触发倒计时/定\uE0D2，不要抢开！\uE048";
    public const string DefaultTriggerThanksTemplate = "/sh 感谢本S的触发【<ID>@<服务器>】";
    public const string DefaultJointThanksTemplate = "/sh 感谢【<名单>】的共同触发";
    public const string DefaultCurrentCall = "/sh \uE034【<t>】这是什么库啵？原来是\uE071/\uE083级恶名精英在<pos>，血量<targethpp>\uE034";
    public const string DefaultRiftMacro = "/sh 请有小异亚的玩家携带小异亚前往\uE0DA<记录服务器><flag>触发";
    public const string DefaultSplitMacro = "/sh 目前S正在井喷，为了适当分流，减少跨服等待时间，接下来会多发个S点位，请大家自行选择吃什么";
    public const string DefaultQueueShoutMacro = "/sh 队尾<人数> 预计<时间>，大家请耐心等待";

    public static readonly IReadOnlyList<string> DefaultCustomCollectionIds = [];

    public static List<HuntCustomMacro> CreateDefaultCustomMacros() => [];

    public string TriggerThanksTemplate { get; set; } = DefaultTriggerThanksTemplate;
    public string JointThanksTemplate { get; set; } = DefaultJointThanksTemplate;
    public string CurrentCallTemplate { get; set; } = DefaultCurrentCall;
    public string SplitShoutTemplate { get; set; } = DefaultSplitMacro;
    public string QueueShoutTemplate { get; set; } = DefaultQueueShoutMacro;
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace, NullValueHandling = NullValueHandling.Ignore)]
    public Dictionary<string, string> ReportTemplates { get; set; } = new();
    [JsonIgnore] internal int ShoutRevision { get; set; }
    public bool SeparateFilteredHuntNames { get; set; } = true;
    public string S { get; set; } = DefaultSTemplate;
    public string SName { get; set; } = "S 报点";
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<HuntCustomMacro> Custom { get; set; } = new();
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<string> Collection { get; set; } = new() { "s" };
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    internal Dictionary<string, HuntSTrainTemplateOverride> STrainTemplateOverrides { get; set; } = new();
    // Older settings have no order. An explicitly saved empty list means the player removed every template.
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace, NullValueHandling = NullValueHandling.Ignore)]
    internal List<string>? STrainTemplateOrder { get; set; }
    public float? STrainLabelWidthRatio { get; set; }
    public int DefaultsVersion { get; set; }

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<HuntTrigger> TriggerPresets { get; set; } = new();

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<HuntTrigger> TriggerHistory { get; set; } = new();

    public const int MaxTriggerHistoryEntries = 40;

    public static bool SameTrigger(HuntTrigger a, HuntTrigger b) =>
        a.WorldId == b.WorldId &&
        string.Equals(a.Name.Trim(), b.Name.Trim(), StringComparison.OrdinalIgnoreCase);

    public bool RecordTriggerHistory(IEnumerable<HuntTrigger> people, int maxEntries = MaxTriggerHistoryEntries)
    {
        TriggerHistory ??= new();
        var list = new List<HuntTrigger>();
        foreach (var raw in people)
        {
            if (raw == null || raw.WorldId == 0 || string.IsNullOrWhiteSpace(raw.WorldName) ||
                !HuntTrigger.IsValidName(raw.Name))
                continue;
            list.Add(new HuntTrigger(raw.Name.Trim(), raw.WorldId, raw.WorldName.Trim()));
        }
        if (list.Count == 0) return false;

        var changed = false;
        // Reverse so the first person in recipients ends up at the very top of history
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var entry = list[i];
            var existingIdx = TriggerHistory.FindIndex(x => x != null && SameTrigger(x, entry));
            if (existingIdx == 0 && TriggerHistory[0] == entry) continue;
            if (existingIdx >= 0) TriggerHistory.RemoveAt(existingIdx);
            TriggerHistory.Insert(0, entry);
            changed = true;
        }
        var cap = Math.Max(1, maxEntries);
        if (TriggerHistory.Count > cap)
        {
            TriggerHistory.RemoveRange(cap, TriggerHistory.Count - cap);
            changed = true;
        }
        return changed;
    }

    public bool AddTriggerPreset(HuntTrigger person)
    {
        TriggerPresets ??= new();
        if (person == null || person.WorldId == 0 || string.IsNullOrWhiteSpace(person.WorldName) ||
            !HuntTrigger.IsValidName(person.Name))
            return false;
        var clean = new HuntTrigger(person.Name.Trim(), person.WorldId, person.WorldName.Trim());
        if (TriggerPresets.Any(x => x != null && SameTrigger(x, clean)))
            return false;
        TriggerPresets.Add(clean);
        return true;
    }

    public bool MoveTriggerPreset(int fromIndex, int toIndex)
    {
        TriggerPresets ??= new();
        if (fromIndex < 0 || fromIndex >= TriggerPresets.Count ||
            toIndex < 0 || toIndex >= TriggerPresets.Count || fromIndex == toIndex)
            return false;
        var item = TriggerPresets[fromIndex];
        TriggerPresets.RemoveAt(fromIndex);
        TriggerPresets.Insert(toIndex, item);
        return true;
    }

    public bool RemoveTriggerPreset(int index)
    {
        TriggerPresets ??= new();
        if (index < 0 || index >= TriggerPresets.Count) return false;
        TriggerPresets.RemoveAt(index);
        return true;
    }

    public bool RemoveTriggerHistory(int index)
    {
        TriggerHistory ??= new();
        if (index < 0 || index >= TriggerHistory.Count) return false;
        TriggerHistory.RemoveAt(index);
        return true;
    }

    public bool ClearTriggerHistory()
    {
        TriggerHistory ??= new();
        if (TriggerHistory.Count == 0) return false;
        TriggerHistory.Clear();
        return true;
    }

    public bool UpgradeLegacyDefaults(bool isFreshInstall = false)
    {
        if (DefaultsVersion >= CurrentDefaultsVersion) return false;
        Custom ??= new();
        Collection ??= new() { "s" };
        DefaultsVersion = CurrentDefaultsVersion;
        return true;
    }
}

internal sealed record HuntSTrainTemplateOverride(string? Name, string? Text, string? Label = null)
{
    // Before row labels existed, only the player's edited name was available.
    internal string RowLabel => Label ?? Name ?? string.Empty;
}

public sealed class HuntCustomMacro
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "自定义宏";
    public string Text { get; set; } = HuntPointMacroSettings.DefaultCustomMacroText;
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool CopyOnly { get; set; }
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public string? STrainTemplateId { get; set; }
}
