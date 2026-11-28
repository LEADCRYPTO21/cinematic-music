using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace CinematicMusic.Services;

/// <summary>
/// Reads Spotify's main window title, which Spotify sets to "Artist - Song" while playing
/// (and "Spotify Premium"/"Spotify Free" when paused). This is a plain Win32 read, completely
/// independent of the Windows media-session service, so it updates the instant Spotify changes
/// songs even if the media session is slow or stale. Safe to call from any thread.
/// </summary>
public static class SpotifyWindow
{
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    /// <summary>Returns "Artist - Song" while Spotify plays, otherwise null.</summary>
    public static string? GetNowPlayingTitle()
    {
        HashSet<uint> pids;
        try
        {
            var procs = Process.GetProcessesByName("Spotify");
            pids = procs.Select(p => (uint)p.Id).ToHashSet();
            foreach (var p in procs) p.Dispose();
        }
        catch
        {
            return null;
        }
        if (pids.Count == 0) return null;

        string? found = null;
        EnumWindows((hWnd, _) =>
        {
            GetWindowThreadProcessId(hWnd, out var pid);
            if (!pids.Contains(pid)) return true;
            var len = GetWindowTextLength(hWnd);
            if (len <= 3) return true;
            var sb = new StringBuilder(len + 1);
            GetWindowText(hWnd, sb, sb.Capacity);
            var title = sb.ToString();
            if (title.Contains(" - ", StringComparison.Ordinal) && !title.StartsWith("Spotify", StringComparison.OrdinalIgnoreCase))
            {
                found = title;
                return false; // stop
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>Splits "Artist - Song" (the song may itself contain " - ").</summary>
    public static (string Artist, string Title) Split(string windowTitle)
    {
        var i = windowTitle.IndexOf(" - ", StringComparison.Ordinal);
        return i <= 0 ? (string.Empty, windowTitle.Trim()) : (windowTitle[..i].Trim(), windowTitle[(i + 3)..].Trim());
    }
}
