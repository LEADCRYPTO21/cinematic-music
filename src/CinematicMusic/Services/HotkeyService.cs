using System.Windows.Input;
using static CinematicMusic.Interop.NativeMethods;
using WinForms = System.Windows.Forms;

namespace CinematicMusic.Services;

/// <summary>
/// System-wide hotkeys via RegisterHotKey. WM_HOTKEY is received by a hidden WinForms
/// NativeWindow (a plain invisible top-level window), which WPF's dispatcher pumps normally.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private readonly Sink _sink = new();
    private readonly Dictionary<int, (string Name, Action Action)> _actions = new();
    private int _nextId = 0xB000;

    public HotkeyService()
    {
        _sink.CreateHandle(new WinForms.CreateParams { Caption = "CinematicMusicHotkeys" });
        _sink.Hotkey = id =>
        {
            if (!_actions.TryGetValue(id, out var entry)) return;
            Log.Info($"Hotkey {entry.Name}");
            try { entry.Action(); }
            catch (Exception ex) { Log.Error($"Hotkey {entry.Name} failed", ex); }
        };
    }

    /// <summary>Registers a hotkey; returns false (and logs) if another app already owns it.</summary>
    public bool Register(ModifierKeys modifiers, Key key, Action action)
    {
        uint mods = MOD_NOREPEAT;
        if (modifiers.HasFlag(ModifierKeys.Alt)) mods |= MOD_ALT;
        if (modifiers.HasFlag(ModifierKeys.Control)) mods |= MOD_CONTROL;
        if (modifiers.HasFlag(ModifierKeys.Shift)) mods |= MOD_SHIFT;
        if (modifiers.HasFlag(ModifierKeys.Windows)) mods |= MOD_WIN;
        var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        var id = _nextId++;
        var name = $"{modifiers.ToString().Replace(", ", "+")}+{key}";
        if (!RegisterHotKey(_sink.Handle, id, mods, vk))
        {
            Log.Error($"Hotkey {name} could not be registered (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}); it is probably used by another application");
            return false;
        }
        Log.Info($"Hotkey {name} registered");
        _actions[id] = (name, action);
        return true;
    }

    public void Dispose()
    {
        foreach (var id in _actions.Keys) UnregisterHotKey(_sink.Handle, id);
        _actions.Clear();
        _sink.DestroyHandle();
    }

    private sealed class Sink : WinForms.NativeWindow
    {
        public Action<int>? Hotkey;

        protected override void WndProc(ref WinForms.Message m)
        {
            if (m.Msg == WM_HOTKEY) Hotkey?.Invoke(m.WParam.ToInt32());
            base.WndProc(ref m);
        }
    }
}
