using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using CinematicMusic.Controls;
using CinematicMusic.Core.Settings;
using CinematicMusic.Services;

namespace CinematicMusic.Windows;

/// <summary>
/// A borderless window that hosts the player panel, the lyrics panel, or both.
/// Two-screen mode uses one DisplayWindow per monitor (fullscreen). One-screen mode uses a single
/// DisplayWindow that can be fullscreen or a movable/resizable window, shows the panels side by
/// side (or stacked when tall), and offers an on-screen switcher (Both / Lyrics / Player).
/// </summary>
public sealed class DisplayWindow : Window
{
    private readonly AppController _app;
    private readonly Grid _content = new();
    private readonly NeonFrame _frame = new();
    private readonly Border _switcher;
    private readonly StackPanel _switcherButtons = new() { Orientation = Orientation.Horizontal };
    private readonly DispatcherTimer _switcherHide;
    private readonly DispatcherTimer _boundsSave;
    private PlayerPanel? _player;
    private LyricsPanel? _lyrics;
    private OneScreenView _view = OneScreenView.Both;
    private bool _windowed;
    private Point _lastMouse;
    private string _layoutKey = string.Empty;

    public DisplayWindow(AppController app)
    {
        _app = app;
        ThemeManager.Instance.Register(Resources);
        Title = "Cinematic Music";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = Brushes.Black;
        UseLayoutRounding = true;
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/app.ico"));

        _switcher = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 26, 0, 0),
            Padding = new Thickness(6),
            CornerRadius = new CornerRadius(20),
            Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x12, 0x12, 0x16)),
            BorderBrush = ThemeManager.Instance.EdgeBrush,
            BorderThickness = new Thickness(1),
            Child = _switcherButtons,
            Opacity = 0,
            Visibility = Visibility.Collapsed,
        };

        var root = new Grid { Background = Brushes.Black };
        root.Children.Add(_content);
        root.Children.Add(_frame);
        root.Children.Add(_switcher);
        Content = root;

        _switcherHide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _switcherHide.Tick += (_, _) =>
        {
            _switcherHide.Stop();
            if (!_switcher.IsMouseOver) FadeSwitcher(0);
            else _switcherHide.Start();
        };
        _boundsSave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _boundsSave.Tick += (_, _) =>
        {
            _boundsSave.Stop();
            if (_windowed && GetPhysicalBounds() is { } r) _app.RememberWindowBounds(r);
        };

        PreviewKeyDown += OnKey;
        MouseLeftButtonDown += OnMouseDown;
        MouseMove += OnMouseMove;
        SizeChanged += (_, _) =>
        {
            LayoutPanels();
            QueueBoundsSave();
        };
        LocationChanged += (_, _) => QueueBoundsSave();
        // Closing the window (Alt+F4, taskbar "Close window") hides to the tray; Exit really quits.
        Closing += (_, e) =>
        {
            if (_app.IsExiting) return;
            e.Cancel = true;
            _app.UserHide();
        };
    }

    /// <summary>One-screen mode: enables the switcher, Tab, F11 and double-click.</summary>
    public bool OneScreen { get; private set; }

    public bool IsWindowed => _windowed;

    // ------------------------------------------------------------------ content

    public void SetPanels(PlayerPanel? player, LyricsPanel? lyrics, OneScreenView view, bool oneScreen)
    {
        OneScreen = oneScreen;
        _view = view;
        _player = player;
        _lyrics = lyrics;
        Title = oneScreen ? "Cinematic Music" : lyrics is null ? "Cinematic Music — Player" : "Cinematic Music — Lyrics";
        // One-screen mode is the app's main window: show it in the taskbar so it is easy to find.
        ShowInTaskbar = oneScreen;
        RebuildSwitcher();
        LayoutPanels(force: true);
    }

    private void LayoutPanels(bool force = false)
    {
        var showPlayer = _player != null && (!OneScreen || _view != OneScreenView.Lyrics);
        var showLyrics = _lyrics != null && (!OneScreen || _view != OneScreenView.Player);
        var both = showPlayer && showLyrics;
        var tall = ActualHeight > ActualWidth * 1.05;

        // Resizing only needs a re-layout when the arrangement itself changes.
        var key = $"{showPlayer}{showLyrics}{(both && tall)}{OneScreen}";
        if (!force && key == _layoutKey) return;
        _layoutKey = key;

        _content.Children.Clear();
        _content.ColumnDefinitions.Clear();
        _content.RowDefinitions.Clear();

        if (_player != null) Detach(_player);
        if (_lyrics != null) Detach(_lyrics);

        if (both)
        {
            if (tall)
            {
                _content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40, GridUnitType.Star) });
                _content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(60, GridUnitType.Star) });
            }
            else
            {
                _content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38, GridUnitType.Star) });
                _content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62, GridUnitType.Star) });
            }
        }

        if (showPlayer)
        {
            _player!.Compact = both;
            _player.ShowFrame = !OneScreen;
            _content.Children.Add(_player);
            Grid.SetColumn(_player, 0);
            Grid.SetRow(_player, 0);
            _player.ApplySettings();
        }
        if (showLyrics)
        {
            _lyrics!.Compact = both;
            _lyrics.ShowFrame = !OneScreen;
            _content.Children.Add(_lyrics);
            Grid.SetColumn(_lyrics, both && !tall ? 1 : 0);
            Grid.SetRow(_lyrics, both && tall ? 1 : 0);
            _lyrics.ApplySettings();
        }

        // One frame around the whole window in one-screen mode; per-panel frames otherwise.
        _frame.Visibility = OneScreen ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Detach(FrameworkElement panel)
    {
        if (panel.Parent is Panel p && !ReferenceEquals(p, _content)) p.Children.Remove(panel);
    }

    public void ApplySettings()
    {
        Topmost = _app.Settings.AlwaysOnTop;
        if (_player?.Parent != null) _player.ApplySettings();
        if (_lyrics?.Parent != null) _lyrics.ApplySettings();
    }

    // ------------------------------------------------------------------ fullscreen / windowed

    public void ShowFullscreen(Int32Rect bounds, bool activate)
    {
        _windowed = false;
        WindowChrome.SetWindowChrome(this, null);
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Normal;
        ShowOn(bounds, activate);
    }

    public void ShowWindowed(Int32Rect bounds, bool activate)
    {
        _windowed = true;
        // Borderless but resizable from every edge; dragging anywhere moves the window.
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(8),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });
        ResizeMode = ResizeMode.CanResize;
        MinWidth = 420;
        MinHeight = 260;
        WindowState = WindowState.Normal;
        ShowOn(bounds, activate);
    }

    private void ShowOn(Int32Rect bounds, bool activate)
    {
        ShowActivated = activate;
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowPlacement.Place(this, bounds);
        if (!IsVisible) Show();
        WindowPlacement.Place(this, bounds);
        if (activate)
        {
            Activate();
            Focus();
        }
        RebuildSwitcher();
    }

    private void QueueBoundsSave()
    {
        if (!_windowed || !IsLoaded) return;
        _boundsSave.Stop();
        _boundsSave.Start();
    }

    private Int32Rect? GetPhysicalBounds()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return null;
        return new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    // ------------------------------------------------------------------ input

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (OneScreen)
        {
            if (e.Key == Key.Tab)
            {
                _app.CycleOneScreenView();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.F11)
            {
                _app.ToggleOneScreenWindowed();
                e.Handled = true;
                return;
            }
        }
        DisplayInput.Handle(_app, e, this);
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!OneScreen) return;
        if (e.ClickCount == 2)
        {
            _app.ToggleOneScreenWindowed();
            e.Handled = true;
            return;
        }
        if (_windowed && e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch (InvalidOperationException) { }
        }
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!OneScreen) return;
        var p = e.GetPosition(this);
        if ((p - _lastMouse).Length < 3) return;
        _lastMouse = p;
        FadeSwitcher(1);
        _switcherHide.Stop();
        _switcherHide.Start();
    }

    private void FadeSwitcher(double to)
    {
        if (to > 0) _switcher.Visibility = Visibility.Visible;
        var anim = new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(to > 0 ? 180 : 450)));
        if (to <= 0) anim.Completed += (_, _) => { if (_switcher.Opacity <= 0.01) _switcher.Visibility = Visibility.Collapsed; };
        _switcher.BeginAnimation(OpacityProperty, anim);
    }

    // ------------------------------------------------------------------ switcher

    private void RebuildSwitcher()
    {
        _switcherButtons.Children.Clear();
        if (!OneScreen)
        {
            _switcher.Visibility = Visibility.Collapsed;
            return;
        }

        AddPill("Player + Lyrics", _view == OneScreenView.Both, () => _app.SetOneScreenView(OneScreenView.Both));
        AddPill("Lyrics", _view == OneScreenView.Lyrics, () => _app.SetOneScreenView(OneScreenView.Lyrics));
        AddPill("Player", _view == OneScreenView.Player, () => _app.SetOneScreenView(OneScreenView.Player));
        _switcherButtons.Children.Add(new Border { Width = 1, Margin = new Thickness(6, 6, 6, 6), Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)) });
        AddPill(_windowed ? "Fullscreen" : "Window", false, _app.ToggleOneScreenWindowed);
        AddPill("Search", false, () => _app.OpenLibrary());
        AddPill("Settings", false, _app.OpenSettings);
        AddPill("Hide", false, _app.UserHide);
    }

    private void AddPill(string text, bool selected, Action onClick)
    {
        var button = new Button
        {
            Style = (Style)FindResource("IconButton"),
            Margin = new Thickness(2, 0, 2, 0),
            Content = new Border
            {
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(14, 6, 14, 6),
                Background = selected ? ThemeManager.Instance.AccentGradientBrush : new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)),
                Child = new TextBlock
                {
                    Text = text,
                    Foreground = Brushes.White,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    FontFamily = (FontFamily)FindResource("TextFont"),
                },
            },
        };
        button.Click += (_, _) => onClick();
        _switcherButtons.Children.Add(button);
    }
}
