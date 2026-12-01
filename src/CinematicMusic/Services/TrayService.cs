using System.Drawing;
using System.IO;
using System.Windows;
using WinForms = System.Windows.Forms;

namespace CinematicMusic.Services;

/// <summary>Notification-area icon with a context menu.</summary>
public sealed class TrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ToolStripMenuItem _nowPlaying;
    private readonly WinForms.ToolStripMenuItem _toggleItem;
    private readonly WinForms.ToolStripMenuItem _settingsItem;
    private string _toggleHotkey = "Ctrl+Alt+M";
    private bool _visible;

    public TrayService()
    {
        var menu = new WinForms.ContextMenuStrip
        {
            Renderer = new WinForms.ToolStripProfessionalRenderer(new DarkColors()),
            ShowImageMargin = false,
            ForeColor = System.Drawing.Color.White,
            BackColor = System.Drawing.Color.FromArgb(18, 18, 22),
        };
        _nowPlaying = new WinForms.ToolStripMenuItem("Nothing playing") { Enabled = false };
        _toggleItem = new WinForms.ToolStripMenuItem("Show displays", null, (_, _) => ToggleDisplays?.Invoke(this, EventArgs.Empty));
        menu.Items.Add(_nowPlaying);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_toggleItem);
        menu.Items.Add(new WinForms.ToolStripMenuItem("Play / Pause", null, (_, _) => PlayPause?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(new WinForms.ToolStripMenuItem("Next track", null, (_, _) => Next?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(new WinForms.ToolStripMenuItem("Search && playlists…  (Ctrl+F)", null, (_, _) => OpenLibrary?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(new WinForms.ToolStripMenuItem("Load lyrics file (.lrc)…", null, (_, _) => LoadLrc?.Invoke(this, EventArgs.Empty)));
        _settingsItem = new WinForms.ToolStripMenuItem("Settings…", null, (_, _) => OpenSettings?.Invoke(this, EventArgs.Empty));
        menu.Items.Add(_settingsItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(new WinForms.ToolStripMenuItem("Exit", null, (_, _) => Exit?.Invoke(this, EventArgs.Empty)));

        _icon = new WinForms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "Cinematic Music",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left) ToggleDisplays?.Invoke(this, EventArgs.Empty);
        };
    }

    public event EventHandler? ToggleDisplays;
    public event EventHandler? PlayPause;
    public event EventHandler? Next;
    public event EventHandler? LoadLrc;
    public event EventHandler? OpenSettings;
    public event EventHandler? OpenLibrary;
    public event EventHandler? Exit;

    public void SetDisplaysVisible(bool visible)
    {
        _visible = visible;
        _toggleItem.Text = $"{(visible ? "Hide" : "Show")} displays  ({_toggleHotkey})";
    }

    public void SetHotkeys(string settings, string toggle)
    {
        _toggleHotkey = toggle;
        _settingsItem.Text = $"Settings…  ({settings})";
        SetDisplaysVisible(_visible);
    }

    public void SetNowPlaying(string title, string artist)
    {
        var text = string.IsNullOrWhiteSpace(title) ? "Nothing playing" : $"{title} — {artist}".Trim(' ', '—');
        _nowPlaying.Text = text.Length > 60 ? text[..57] + "…" : text;
        var tip = string.IsNullOrWhiteSpace(title) ? "Cinematic Music" : $"Cinematic Music\n{text}";
        _icon.Text = tip.Length > 63 ? tip[..62] : tip; // NotifyIcon limit
    }

    public void ShowBalloon(string title, string text) =>
        _icon.ShowBalloonTip(3000, title, text, WinForms.ToolTipIcon.None);

    private static Icon LoadIcon()
    {
        try
        {
            var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (info != null)
            {
                using var s = info.Stream;
                return new Icon(s, WinForms.SystemInformation.SmallIconSize);
            }
        }
        catch { }
        return SystemIcons.Application;
    }

    private sealed class DarkColors : WinForms.ProfessionalColorTable
    {
        private static readonly System.Drawing.Color Bg = System.Drawing.Color.FromArgb(18, 18, 22);
        private static readonly System.Drawing.Color Hover = System.Drawing.Color.FromArgb(60, 40, 90);
        public override System.Drawing.Color ToolStripDropDownBackground => Bg;
        public override System.Drawing.Color MenuBorder => System.Drawing.Color.FromArgb(90, 60, 140);
        public override System.Drawing.Color MenuItemBorder => Hover;
        public override System.Drawing.Color MenuItemSelected => Hover;
        public override System.Drawing.Color MenuItemSelectedGradientBegin => Hover;
        public override System.Drawing.Color MenuItemSelectedGradientEnd => Hover;
        public override System.Drawing.Color SeparatorDark => System.Drawing.Color.FromArgb(50, 50, 60);
        public override System.Drawing.Color SeparatorLight => Bg;
        public override System.Drawing.Color ImageMarginGradientBegin => Bg;
        public override System.Drawing.Color ImageMarginGradientMiddle => Bg;
        public override System.Drawing.Color ImageMarginGradientEnd => Bg;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
