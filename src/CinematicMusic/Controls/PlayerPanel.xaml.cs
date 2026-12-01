using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using CinematicMusic.Core.Media;
using CinematicMusic.Services;
using CinematicMusic.Windows;

namespace CinematicMusic.Controls;

public partial class PlayerPanel : UserControl
{
    private readonly AppController _app;
    private readonly CursorHider _cursor;
    private bool _artAFront;
    private string _lastTrackIdentity = "\0";
    private int _lastShownSecond = -1;
    private DateTime _volumeRefresh;
    private bool _portrait;
    private Geometry? _playGeometry;
    private Geometry? _pauseGeometry;
    private DateTime _seekPendingUntil;
    private bool _cArtAFront;

    public PlayerPanel(AppController app)
    {
        ThemeManager.Instance.Register(Resources);
        InitializeComponent();
        _app = app;
        _cursor = new CursorHider(Root);
        _cursor.Activity += (_, _) => FlashHint();
        _playGeometry = (Geometry)FindResource("IconPlay");
        _pauseGeometry = (Geometry)FindResource("IconPause");

        PlayButton.Click += async (_, _) => await _app.Media.TogglePlayPauseAsync();
        NextButton.Click += async (_, _) => await _app.Media.NextAsync();
        PrevButton.Click += async (_, _) => await _app.Media.PreviousAsync();

        SeekBar.ValueChanging += (_, v) => PositionText.Text = Format(TimeSpan.FromSeconds(v * _app.Media.Duration.TotalSeconds));
        SeekBar.ValueCommitted += async (_, v) =>
        {
            _seekPendingUntil = DateTime.UtcNow.AddMilliseconds(800);
            await _app.Media.SeekAsync(TimeSpan.FromSeconds(v * _app.Media.Duration.TotalSeconds));
        };

        // ---- compact layout controls
        CPlay.Click += async (_, _) => await _app.Media.TogglePlayPauseAsync();
        CNext.Click += async (_, _) => await _app.Media.NextAsync();
        CPrev.Click += async (_, _) => await _app.Media.PreviousAsync();
        CShuffle.Click += async (_, _) => await _app.Media.ToggleShuffleAsync();
        CRepeat.Click += async (_, _) => await _app.Media.CycleRepeatAsync();
        CLyricsButton.Click += (_, _) => _app.CycleLyricsStyle();
        CSearchButton.Click += (_, _) => _app.OpenLibrary();
        CLike.Click += async (_, _) => await _app.ToggleLikeAsync();
        LikeButton.Click += async (_, _) => await _app.ToggleLikeAsync();
        CSettingsButton.Click += (_, _) => _app.OpenSettings();
        CHideButton.Click += (_, _) => _app.UserHide();
        CSeek.ValueChanging += (_, v) => CPos.Text = Format(TimeSpan.FromSeconds(v * _app.Media.Duration.TotalSeconds));
        CSeek.ValueCommitted += async (_, v) =>
        {
            _seekPendingUntil = DateTime.UtcNow.AddMilliseconds(800);
            await _app.Media.SeekAsync(TimeSpan.FromSeconds(v * _app.Media.Duration.TotalSeconds));
        };
        CVolume.WheelStep = 0.04;
        CVolume.ValueChanging += (_, v) => SetVolume(v);
        CVolume.ValueCommitted += (_, v) => SetVolume(v);

        VolumeBar.WheelStep = 0.04;
        VolumeBar.ValueChanging += (_, v) => SetVolume(v);
        VolumeBar.ValueCommitted += (_, v) => SetVolume(v);
        MouseWheel += (_, e) =>
        {
            if (VolumeBar.IsMouseOver || CVolume.IsMouseOver) return;
            SetVolume(Math.Clamp(CurrentVolume + Math.Sign(e.Delta) * 0.04, 0, 1));
        };

        SizeChanged += (_, _) => ApplyOrientation();

        Loaded += (_, _) =>
        {
            ThemeManager.Instance.Frame += OnFrame;
            _app.Media.TrackChanged += OnTrackChanged;
            _app.Media.ArtworkChanged += OnArtworkChanged;
            _app.Media.PlaybackStateChanged += OnPlaybackChanged;
            _app.Spotify.StateChanged += OnLikeStateChanged;
            OnLikeStateChanged(null, EventArgs.Empty);
            OnTrackChanged(null, EventArgs.Empty);
            OnArtworkChanged(null, EventArgs.Empty);
            OnPlaybackChanged(null, EventArgs.Empty);
            RefreshVolume();
            ApplySettings();
        };
        Unloaded += (_, _) => Detach();
    }

    /// <summary>When sharing a monitor with lyrics, the player gets a compact side layout.</summary>
    public bool Compact { get; set; }

    /// <summary>False when the host window draws one neon frame around several panels.</summary>
    public bool ShowFrame
    {
        get => Frame.Visibility == Visibility.Visible;
        set => Frame.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ApplySettings()
    {
        var s = _app.Settings;
        Backdrop.Configure(s.AlbumBackdrop, s.BackdropOpacity * 1.3, s.AmbientLight);
        _cursor.Enabled = s.HideCursor;
        Frame.Strength = Compact ? 0.7 : 1.0;
        var compactLayout = s.PlayerLayout == Core.Settings.PlayerLayout.Compact;
        CompactScaler.Visibility = compactLayout ? Visibility.Visible : Visibility.Collapsed;
        Scaler.Visibility = compactLayout ? Visibility.Collapsed : Visibility.Visible;
        CLyricsLabel.Text = $"Lyrics · {SettingsWindow.StyleShortName(s.LyricsStyle)}";
        ApplyOrientation();
    }

    private void Detach()
    {
        ThemeManager.Instance.Frame -= OnFrame;
        _app.Media.TrackChanged -= OnTrackChanged;
        _app.Media.ArtworkChanged -= OnArtworkChanged;
        _app.Media.PlaybackStateChanged -= OnPlaybackChanged;
        _app.Spotify.StateChanged -= OnLikeStateChanged;
    }

    private LikeState _lastLike = LikeState.NotConnected;

    /// <summary>Filled accent heart when the song is in Liked Songs; outline otherwise.</summary>
    private void OnLikeStateChanged(object? sender, EventArgs e)
    {
        var spotify = _app.Spotify;
        var state = spotify.State;
        var accent = (Brush)FindResource("AccentBrush");
        var idle = new SolidColorBrush(Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF));
        var tip = state switch
        {
            LikeState.NotConnected => "Like songs on Spotify — connect your account in Settings (H)",
            LikeState.Liked => "In your Liked Songs — click to remove (H)",
            LikeState.NotOnSpotify => "This song wasn't found on Spotify",
            LikeState.Unknown => "Checking Spotify…",
            _ => "Add to Spotify Liked Songs (H)",
        };
        foreach (var (button, icon) in new[] { (CLike, CLikeIcon), (LikeButton, LikeIcon) })
        {
            var liked = state == LikeState.Liked;
            icon.Fill = liked ? accent : Brushes.Transparent;
            icon.Stroke = liked ? accent : idle;
            icon.Effect = liked ? (System.Windows.Media.Effects.Effect)FindResource("TextGlow") : null;
            button.Opacity = state == LikeState.NotOnSpotify ? 0.35 : spotify.IsBusy ? 0.6 : 1;
            button.ToolTip = tip;
            if (liked && _lastLike != LikeState.Liked && _lastLike != LikeState.Unknown && icon.RenderTransform is ScaleTransform st)
            {
                // Little heart "pop" when the user likes a song.
                var pop = new DoubleAnimation(1.45, 1, new Duration(TimeSpan.FromMilliseconds(520)))
                {
                    EasingFunction = new ElasticEase { Oscillations = 1, Springiness = 4, EasingMode = EasingMode.EaseOut },
                };
                st.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                st.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            }
        }
        _lastLike = state;
    }

    public void ShowToast(string text)
    {
        ToastText.Text = text;
        Toast.BeginAnimation(OpacityProperty, new DoubleAnimationUsingKeyFrames
        {
            KeyFrames =
            {
                new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(200))),
                new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1800))),
                new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2400))),
            },
        });
    }

    // ------------------------------------------------------------------ layout

    private void ApplyOrientation()
    {
        // Compact player: just swap the design canvas so the column stays a sensible size.
        var tall = ActualHeight > ActualWidth * 1.05 || Compact;
        CompactLayout.Width = tall ? 900 : 1600;
        CompactLayout.Height = tall ? 1600 : 900;

        var portrait = Compact || ActualHeight > ActualWidth * 1.05;
        if (portrait == _portrait && Layout.Children.Count > 0 && Layout.ColumnDefinitions.Count + Layout.RowDefinitions.Count > 0) return;
        _portrait = portrait;

        Layout.ColumnDefinitions.Clear();
        Layout.RowDefinitions.Clear();
        if (portrait)
        {
            Layout.Width = 900;
            Layout.Height = 1600;
            Layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(ArtBlock, 0); Grid.SetColumn(ArtBlock, 0);
            Grid.SetRow(InfoBlock, 1); Grid.SetColumn(InfoBlock, 0);
            ArtBlock.Width = ArtBlock.Height = 720;
            ArtBlock.VerticalAlignment = VerticalAlignment.Bottom;
            ArtBlock.Margin = new Thickness(0, 0, 0, 90);
            InfoBlock.Width = 780;
            InfoBlock.Margin = new Thickness(0, 0, 0, 40);
            foreach (var tb in new[] { SourceLabel, TitleText, ArtistText, AlbumText })
            {
                tb.TextAlignment = TextAlignment.Center;
                tb.HorizontalAlignment = HorizontalAlignment.Center;
            }
        }
        else
        {
            Layout.Width = 1600;
            Layout.Height = 900;
            Layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetRow(ArtBlock, 0); Grid.SetColumn(ArtBlock, 0);
            Grid.SetRow(InfoBlock, 0); Grid.SetColumn(InfoBlock, 1);
            ArtBlock.Width = ArtBlock.Height = 620;
            ArtBlock.VerticalAlignment = VerticalAlignment.Center;
            ArtBlock.Margin = new Thickness(0, 0, 40, 0);
            InfoBlock.Width = 780;
            InfoBlock.Margin = new Thickness(40, 0, 60, 0);
            foreach (var tb in new[] { SourceLabel, TitleText, ArtistText, AlbumText })
            {
                tb.TextAlignment = TextAlignment.Left;
                tb.HorizontalAlignment = HorizontalAlignment.Left;
            }
        }
    }

    // ------------------------------------------------------------------ media events

    private void OnTrackChanged(object? sender, EventArgs e)
    {
        var track = _app.Media.Track;
        if (track.Identity == _lastTrackIdentity)
        {
            // Same song, details filled in later (album).
            AlbumText.Text = track.Album;
            AlbumText.Visibility = string.IsNullOrWhiteSpace(track.Album) ? Visibility.Collapsed : Visibility.Visible;
            return;
        }
        _lastTrackIdentity = track.Identity;

        if (track.IsEmpty)
        {
            SetTexts("Waiting for music", "Play something in Spotify, YouTube Music or any media app", "", "N O W   P L A Y I N G");
        }
        else
        {
            var source = track.SourceAppName;
            var label = string.IsNullOrEmpty(source) ? "NOW PLAYING" : $"NOW PLAYING  ·  {source.ToUpperInvariant()}";
            SetTexts(track.Title, track.Artist, track.Album, Spaced(label));
        }
        _lastShownSecond = -1;
        RefreshVolume();
    }

    private void SetTexts(string title, string artist, string album, string label)
    {
        SourceLabel.Text = label;
        TitleText.Text = title;
        ArtistText.Text = artist;
        CTitle.Text = title;
        CArtist.Text = artist;
        AlbumText.Text = album;
        AlbumText.Visibility = string.IsNullOrWhiteSpace(album) ? Visibility.Collapsed : Visibility.Visible;

        // Staggered slide-and-fade entrance.
        var i = 0;
        foreach (FrameworkElement el in new FrameworkElement[] { TitleText, ArtistText, AlbumText, CTitle, CArtist })
        {
            if (el == CTitle) i = 0;
            var delay = TimeSpan.FromMilliseconds(80 * i++);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(700))) { BeginTime = delay, EasingFunction = ease });
            if (el.RenderTransform is TranslateTransform t)
            {
                var vertical = _portrait || el == CTitle || el == CArtist;
                var axis = vertical ? TranslateTransform.YProperty : TranslateTransform.XProperty;
                t.BeginAnimation(axis, new DoubleAnimation(vertical ? 20 : 36, 0, new Duration(TimeSpan.FromMilliseconds(800))) { BeginTime = delay, EasingFunction = ease });
            }
        }
    }

    private void OnArtworkChanged(object? sender, EventArgs e)
    {
        var art = _app.Media.Artwork;
        Backdrop.SetArtwork(art);
        ArtGlow.Source = art;
        CArtGlow.Source = art;
        ArtPlaceholder.Visibility = art is null ? Visibility.Visible : Visibility.Collapsed;
        CArtPlaceholder.Visibility = ArtPlaceholder.Visibility;
        Crossfade(CArtA, CArtB, ref _cArtAFront, art, CArtBlock);

        var front = _artAFront ? ArtA : ArtB;
        var back = _artAFront ? ArtB : ArtA;
        if (ReferenceEquals(front.Source, art) && art != null) return;
        back.Source = art;
        _artAFront = !_artAFront;

        var d = new Duration(TimeSpan.FromMilliseconds(900));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        back.BeginAnimation(OpacityProperty, new DoubleAnimation(0, art is null ? 0 : 1, d) { EasingFunction = ease });
        front.BeginAnimation(OpacityProperty, new DoubleAnimation(0, d) { EasingFunction = ease });
        if (back.RenderTransform is ScaleTransform bs)
        {
            var zoom = new DoubleAnimation(1.06, 1.0, new Duration(TimeSpan.FromMilliseconds(1100))) { EasingFunction = ease };
            bs.BeginAnimation(ScaleTransform.ScaleXProperty, zoom);
            bs.BeginAnimation(ScaleTransform.ScaleYProperty, zoom);
        }
        // A gentle "breath" of the whole artwork block on song change.
        ArtBlock.RenderTransformOrigin = new Point(0.5, 0.5);
        var pop = new ScaleTransform(0.97, 0.97);
        ArtBlock.RenderTransform = pop;
        var popAnim = new DoubleAnimation(0.97, 1.0, new Duration(TimeSpan.FromMilliseconds(900))) { EasingFunction = new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut } };
        pop.BeginAnimation(ScaleTransform.ScaleXProperty, popAnim);
        pop.BeginAnimation(ScaleTransform.ScaleYProperty, popAnim);
    }

    /// <summary>Two-layer artwork crossfade with a small settle "pop".</summary>
    private static void Crossfade(Image a, Image b, ref bool aFront, BitmapSource? art, FrameworkElement block)
    {
        var front = aFront ? a : b;
        var back = aFront ? b : a;
        if (ReferenceEquals(front.Source, art) && art != null) return;
        back.Source = art;
        aFront = !aFront;
        var d = new Duration(TimeSpan.FromMilliseconds(800));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        back.BeginAnimation(OpacityProperty, new DoubleAnimation(0, art is null ? 0 : 1, d) { EasingFunction = ease });
        front.BeginAnimation(OpacityProperty, new DoubleAnimation(0, d) { EasingFunction = ease });
        var pop = new ScaleTransform(0.95, 0.95);
        block.RenderTransform = pop;
        var popAnim = new DoubleAnimation(0.95, 1.0, new Duration(TimeSpan.FromMilliseconds(850))) { EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut } };
        pop.BeginAnimation(ScaleTransform.ScaleXProperty, popAnim);
        pop.BeginAnimation(ScaleTransform.ScaleYProperty, popAnim);
    }

    private void OnPlaybackChanged(object? sender, EventArgs e)
    {
        var m = _app.Media;
        CPlayIcon.Data = m.IsPlaying ? _pauseGeometry : _playGeometry;
        CPlay.IsEnabled = m.HasSession && m.CanPlayPause;
        CNext.IsEnabled = m.HasSession && m.CanNext;
        CPrev.IsEnabled = m.HasSession && m.CanPrevious;
        CShuffle.IsEnabled = m.HasSession && m.CanShuffle;
        CRepeat.IsEnabled = m.HasSession && m.CanRepeat;
        var accent = (Brush)FindResource("AccentBrush");
        var idle = new SolidColorBrush(Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF));
        CShuffleIcon.Stroke = m.IsShuffle ? accent : idle;
        CRepeatIcon.Stroke = m.RepeatMode != 0 ? accent : idle;
        CRepeatOne.Visibility = m.RepeatMode == 1 ? Visibility.Visible : Visibility.Collapsed;
        CSeek.IsEnabled = m.CanSeek;
        CSeek.ToolTip = m.CanSeek ? null : (m.HasTimeline ? "This app does not allow seeking" : "This app does not report playback position");
        PlayIcon.Data = m.IsPlaying ? _pauseGeometry : _playGeometry;
        PlayButton.IsEnabled = m.HasSession && m.CanPlayPause;
        NextButton.IsEnabled = m.HasSession && m.CanNext;
        PrevButton.IsEnabled = m.HasSession && m.CanPrevious;
        SeekBar.IsEnabled = m.CanSeek;
        SeekBar.Cursor = m.CanSeek ? Cursors.Hand : Cursors.Arrow;
        SeekBar.ToolTip = m.CanSeek ? null : (m.HasTimeline ? "This app does not allow seeking" : "This app does not report playback position");
    }

    // ------------------------------------------------------------------ per frame

    private void OnFrame(object? sender, EventArgs e)
    {
        var m = _app.Media;
        var duration = m.Duration;
        var position = m.Position;
        var dragging = SeekBar.IsDragging || CSeek.IsDragging;
        if (!dragging && DateTime.UtcNow > _seekPendingUntil)
        {
            var v = duration > TimeSpan.Zero ? position.TotalSeconds / duration.TotalSeconds : 0;
            SeekBar.Value = v;
            CSeek.Value = v;
        }

        var second = (int)position.TotalSeconds;
        if (second != _lastShownSecond && !dragging)
        {
            _lastShownSecond = second;
            PositionText.Text = CPos.Text = Format(position);
            DurationText.Text = CDur.Text = duration > TimeSpan.Zero ? Format(duration) : "--:--";
        }

        var g = ThemeManager.Instance.GlowLevel;
        ArtGlowHost.Opacity = Math.Clamp(0.35 + g * 0.55, 0, 1);
        ArtOutline.Opacity = Math.Clamp(0.5 + g * 0.5, 0, 1);
        CArtGlowHost.Opacity = Math.Clamp(0.3 + g * 0.5, 0, 1);

        // Volume can be changed elsewhere (keyboard media keys, mixer); re-read occasionally.
        if (DateTime.UtcNow - _volumeRefresh > TimeSpan.FromSeconds(3) && !VolumeBar.IsDragging && !CVolume.IsDragging)
            RefreshVolume();
    }

    private void RefreshVolume()
    {
        _volumeRefresh = DateTime.UtcNow;
        var v = _app.Volume.GetVolume(_app.Media.SourceAppId);
        VolumeBar.Value = v;
        CVolume.Value = v;
        VolumeText.Text = CVolumeText.Text = $"{v * 100:0}%";
        VolumeBar.ToolTip = CVolume.ToolTip = _app.Volume.Mode == "App" ? "Application volume" : "System volume";
    }

    public void SetVolume(double v)
    {
        v = Math.Clamp(v, 0, 1);
        _app.Volume.SetVolume(_app.Media.SourceAppId, (float)v);
        VolumeBar.Value = v;
        CVolume.Value = v;
        VolumeText.Text = CVolumeText.Text = $"{v * 100:0}%";
        _volumeRefresh = DateTime.UtcNow;
    }

    public double CurrentVolume => VolumeBar.Value;

    private void FlashHint()
    {
        HintText.BeginAnimation(OpacityProperty, new DoubleAnimationUsingKeyFrames
        {
            KeyFrames =
            {
                new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(250))),
                new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2500))),
                new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(3200))),
            },
        });
    }

    internal static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    internal static string Spaced(string s) => string.Join(" ", s.ToCharArray());
}
