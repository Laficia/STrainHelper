using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using HuntHelper.Utilities;
using System;

namespace HuntHelper.Managers;

/// <summary>Converts typed literal map coordinates in native chat input into game map link payloads.</summary>
public sealed unsafe class ChatCoordinateObserver : IDisposable
{
    private delegate void ChatEntry(UIModule* module, Utf8String* text, nint unused, bool saveHistory);
    private readonly Hook<ChatEntry> _hook;
    private readonly TextCoordinateChat? _coordinates;
    private readonly Func<bool>? _convertEnabled;
    private readonly IGameGui? _gameGui;
    private readonly GameHuntPointChatHost _chatHost = new();

    internal ChatCoordinateObserver(
        IGameInteropProvider interop,
        TextCoordinateChat? coordinates,
        Func<bool>? convertEnabled,
        IGameGui? gameGui)
    {
        _coordinates = coordinates;
        _convertEnabled = convertEnabled;
        _gameGui = gameGui;
        _hook = interop.HookFromAddress<ChatEntry>(UIModule.Addresses.ProcessChatBoxEntry.Value, Detour);
        _hook.Enable();
    }

    private void Detour(UIModule* module, Utf8String* text, nint unused, bool saveHistory)
    {
        Utf8String* converted = null;
        IDisposable? flag = null;
        try
        {
            if (module != null && text != null && _convertEnabled?.Invoke() == true && _coordinates != null &&
                text->Length is > 0 and <= 500 && !text->AsSpan().ContainsAnyInRange((byte)0, (byte)31) &&
                _coordinates.TryConvert(text->ToString(), out var rewritten, out var target))
            {
                int historyIndex = saveHistory ? ChatHistoryIndex() : -1;
                if (!saveHistory || historyIndex >= 0 && historyIndex < module->AtkHistory.Length)
                {
                    converted = Utf8String.FromString(rewritten);
                    if (converted != null)
                    {
                        flag = _chatHost.UseFlag(target);
                        if (saveHistory) module->AddAtkHistoryEntry(text, historyIndex);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            flag?.Dispose();
            flag = null;
            PluginLog.Warning(ex, "Could not prepare native chat entry");
        }
        try
        {
            _hook.Original(module, flag == null ? text : converted, unused, saveHistory && flag == null);
        }
        finally
        {
            flag?.Dispose();
            if (converted != null) converted->Dtor(true);
        }
    }

    private int ChatHistoryIndex()
    {
        var addon = _gameGui!.GetAddonByName<AddonChatLog>("ChatLog");
        return addon == null || addon->TextInput == null ? -1 : addon->TextInput->AtkHistoryIndex;
    }

    public void Dispose() => _hook.Dispose();
}
