using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using CinematicMusic.Core.Settings;
using Microsoft.Win32;
using static CinematicMusic.Interop.NativeMethods;
using WinFormsScreen = System.Windows.Forms.Screen;

namespace CinematicMusic.Services;

public sealed class MonitorInfo
{
    public required string DeviceName { get; init; }      // \\.\DISPLAY1
    public required string FriendlyName { get; init; }    // DELL U2723QE
    public required Int32Rect Bounds { get; init; }        // physical pixels
    public required bool IsPrimary { get; init; }
    public required int Index { get; init; }
    public double Scale { get; init; } = 1.0;

    public bool IsPortrait => Bounds.Height > Bounds.Width;

    public string DisplayLabel =>
        $"{Index + 1}. {FriendlyName} — {Bounds.Width}×{Bounds.Height}{(Scale != 1.0 ? $" @ {Scale * 100:0}%" : "")}{(IsPrimary ? " (primary)" : "")}";

    public override string ToString() => DisplayLabel;
}

/// <summary>
/// Enumerates monitors (physical pixel bounds, friendly names, scale) and raises
/// <see cref="MonitorsChanged"/> when monitors are added/removed/rearranged.
/// </summary>
public sealed class MonitorService : IDisposable
{
    private readonly DispatcherTimer _debounce;

    public MonitorService()
    {
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            Refresh();
            MonitorsChanged?.Invoke(this, EventArgs.Empty);
        };
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Refresh();
    }

    public IReadOnlyList<MonitorInfo> Monitors { get; private set; } = Array.Empty<MonitorInfo>();

    public event EventHandler? MonitorsChanged;

    /// <summary>Called from window procs on WM_DISPLAYCHANGE as a second signal.</summary>
    public void NotifyDisplayChange()
    {
        _debounce.Stop();
        _debounce.Start();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Application.Current?.Dispatcher.BeginInvoke(NotifyDisplayChange);

    public void Refresh()
    {
        var names = GetFriendlyNames();
        var screens = WinFormsScreen.AllScreens
            .OrderBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y)
            .ToArray();
        var list = new List<MonitorInfo>(screens.Length);
        for (var i = 0; i < screens.Length; i++)
        {
            var s = screens[i];
            var friendly = names.TryGetValue(s.DeviceName, out var n) && !string.IsNullOrWhiteSpace(n)
                ? n
                : (s.Primary ? "Primary display" : "Display");
            list.Add(new MonitorInfo
            {
                DeviceName = s.DeviceName,
                FriendlyName = friendly,
                Bounds = new Int32Rect(s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height),
                IsPrimary = s.Primary,
                Index = i,
                Scale = GetScale(s.Bounds.X + s.Bounds.Width / 2, s.Bounds.Y + s.Bounds.Height / 2),
            });
        }
        Monitors = list;
    }

    /// <summary>
    /// Resolves the player/lyrics monitors from settings. Saved assignments that are currently
    /// disconnected fall back to sensible defaults without overwriting the saved preference,
    /// so the layout is restored automatically when the monitor comes back.
    /// </summary>
    public (MonitorInfo? Player, MonitorInfo? Lyrics) Resolve(AppSettings settings)
    {
        var mons = Monitors;
        if (mons.Count == 0) return (null, null);

        MonitorInfo? Find(string id) => mons.FirstOrDefault(m => string.Equals(m.DeviceName, id, StringComparison.OrdinalIgnoreCase));

        var primary = mons.FirstOrDefault(m => m.IsPrimary) ?? mons[0];
        var secondary = mons.FirstOrDefault(m => !m.IsPrimary);

        MonitorInfo? player = settings.PlayerMonitor switch
        {
            MonitorAssignment.Disabled => null,
            MonitorAssignment.Automatic => null,
            var id => Find(id),
        };
        MonitorInfo? lyrics = settings.LyricsMonitor switch
        {
            MonitorAssignment.Disabled => null,
            MonitorAssignment.Automatic => null,
            var id => Find(id),
        };

        var playerOff = settings.PlayerMonitor == MonitorAssignment.Disabled;
        var lyricsOff = settings.LyricsMonitor == MonitorAssignment.Disabled;

        // Defaults: player on primary, lyrics on the first non-primary monitor.
        if (!lyricsOff && lyrics is null)
            lyrics = player is null
                ? secondary ?? primary
                : mons.FirstOrDefault(m => m != player && !m.IsPrimary) ?? mons.FirstOrDefault(m => m != player) ?? player;
        if (!playerOff && player is null)
            player = mons.FirstOrDefault(m => m != lyrics && m.IsPrimary) ?? mons.FirstOrDefault(m => m != lyrics) ?? primary;

        return (playerOff ? null : player, lyricsOff ? null : lyrics);
    }

    private static double GetScale(int x, int y)
    {
        try
        {
            var hmon = MonitorFromPoint(new POINT(x, y), 2 /* MONITOR_DEFAULTTONEAREST */);
            if (GetDpiForMonitor(hmon, 0 /* MDT_EFFECTIVE_DPI */, out var dpiX, out _) == 0 && dpiX > 0)
                return dpiX / 96.0;
        }
        catch
        {
            // shcore unavailable: assume 100 %.
        }
        return 1.0;
    }

    private static Dictionary<string, string> GetFriendlyNames()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out var pathCount, out var modeCount) != 0) return result;
            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0) return result;

            for (var i = 0; i < pathCount; i++)
            {
                var p = paths[i];
                var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                        adapterId = p.sourceInfo.adapterId,
                        id = p.sourceInfo.id,
                    },
                };
                if (DisplayConfigGetDeviceInfo(ref source) != 0) continue;

                var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                        adapterId = p.targetInfo.adapterId,
                        id = p.targetInfo.id,
                    },
                };
                if (DisplayConfigGetDeviceInfo(ref target) != 0) continue;

                var name = target.monitorFriendlyDeviceName;
                if (string.IsNullOrWhiteSpace(name))
                    name = target.outputTechnology == 0x80000000 ? "Built-in display" : "Display";
                result[source.viewGdiDeviceName] = name;
            }
        }
        catch
        {
            // Friendly names are cosmetic; fall back to generic labels.
        }
        return result;
    }

    public void Dispose()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _debounce.Stop();
    }
}
