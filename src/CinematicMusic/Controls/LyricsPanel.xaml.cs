using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using CinematicMusic.Core.Lyrics;
using CinematicMusic.Core.Settings;
using CinematicMusic.Services;
using CinematicMusic.Windows;

namespace CinematicMusic.Controls;

public partial class LyricsPanel : UserControl
{
    private readonly AppController _app;
    private readonly CursorHider _cursor;

    public LyricsPanel(AppController app)
    {
        ThemeManager.Instance.Register(Resources);
        InitializeComponent();
        _app = app;
        _cursor = new CursorHider(Root);

        Loaded += (_, _) =>
        {
            ThemeManager.Instance.Frame += OnFrame;
            _app.LyricsChanged += OnLyricsChanged;
            _app.Media.TrackChanged += OnTrackChanged;
            _app.Media.ArtworkChanged += OnArtworkChanged;
            ApplySettings();
            OnArtworkChanged(null, EventArgs.Empty);
            OnTrackChanged(null, EventArgs.Empty);
            OnLyricsChanged(null, EventArgs.Empty);
        };
        Unloaded += (_, _) => Detach();
    }

    /// <summary>True when sharing a monitor with the player (split layout).</summary>
    public bool Compact { get; set; }

    /// <summary>False when the host window draws one neon frame around several panels.</summary>
    public bool ShowFrame
    {
        get => Frame.Visibility == Visibility.Visible;
        set => Frame.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool _messagesMode;

    public void ApplySettings()
    {
        var s = _app.Settings;
        var modeChanged = _messagesMode != (s.LyricsStyle == LyricsStyle.Messages);
        _messagesMode = s.LyricsStyle == LyricsStyle.Messages;
        Lyrics.Configure(s);
        Messages.Configure(s);
        if (modeChanged && IsLoaded) OnLyricsChanged(null, EventArgs.Empty);
        Backdrop.Configure(s.AlbumBackdrop, s.BackdropOpacity, s.AmbientLight);
        _cursor.Enabled = s.HideCursor;
        Frame.Strength = Compact ? 0.7 : 1.0;
        UpdateCaptionVisibility();
    }

    private void Detach()
    {
        ThemeManager.Instance.Frame -= OnFrame;
        _app.LyricsChanged -= OnLyricsChanged;
        _app.Media.TrackChanged -= OnTrackChanged;
        _app.Media.ArtworkChanged -= OnArtworkChanged;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (Messages.Visibility == Visibility.Visible)
            Messages.Update(_app.LyricsPosition, _app.Media.Duration);
        else
            Lyrics.Update(_app.LyricsPosition, _app.Media.Duration);
    }

    private void OnTrackChanged(object? sender, EventArgs e)
    {
        var t = _app.Media.Track;
        CaptionTitle.Text = t.Title;
        CaptionArtist.Text = t.Artist;
        UpdateCaptionVisibility();
    }

    private void OnArtworkChanged(object? sender, EventArgs e)
    {
        Backdrop.SetArtwork(_app.Media.Artwork);
        CaptionArt.Source = _app.Media.Artwork;
        CaptionArtFrame.Visibility = _app.Media.Artwork is null ? Visibility.Collapsed : Visibility.Visible;
        var t = _app.Media.Track;
        Messages.SetNowPlaying(t.Title, t.Artist, _app.Media.Artwork);
    }

    private void UpdateCaptionVisibility()
    {
        // The caption is redundant when the player is visible on the same screen.
        // In Messages mode the first bubble is a card with the song, so the corner caption is redundant.
        var show = _app.Settings.ShowTrackCaption && !_app.Media.Track.IsEmpty && !Compact &&
                   Lyrics.HasLyrics && Messages.Visibility != Visibility.Visible;
        Caption.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, new Duration(TimeSpan.FromMilliseconds(800))));
    }

    private void OnLyricsChanged(object? sender, EventArgs e)
    {
        var track = _app.Media.Track;

        // Messages mode only replaces the lyrics themselves; status screens stay cinematic.
        var useMessages = _messagesMode && _app.LyricsState == LyricsState.Ready && _app.Lyrics is { IsInstrumental: false, IsEmpty: false };
        if (useMessages)
        {
            Messages.SetNowPlaying(track.Title, track.Artist, _app.Media.Artwork);
            Lyrics.SetDocument(null);
            Messages.Visibility = Visibility.Visible;
            Messages.SetDocument(_app.Lyrics);
            UpdateCaptionVisibility();
            return;
        }
        Messages.SetDocument(null);
        Messages.Visibility = Visibility.Collapsed;

        switch (_app.LyricsState)
        {
            case LyricsState.Idle:
                Lyrics.ShowStatus("Waiting for music", "Cinematic Music", "Start playing in Spotify, YouTube Music or any app with media controls");
                break;
            case LyricsState.Loading:
                Lyrics.ShowStatus(track.Title, "Finding lyrics…");
                break;
            case LyricsState.Ready when _app.Lyrics is { IsInstrumental: true }:
                Lyrics.ShowStatus(track.Title, "♪  Instrumental  ♪");
                break;
            case LyricsState.Ready when _app.Lyrics is { } doc:
                Lyrics.SetDocument(doc);
                break;
            case LyricsState.NotFound:
                Lyrics.ShowStatus(track.Title, "Lyrics unavailable", "Press Ctrl+O to load an .lrc file for this song");
                break;
            case LyricsState.Offline:
                Lyrics.ShowStatus(track.Title, "Lyrics service unreachable", "Will retry on the next song · Ctrl+O loads a local .lrc file");
                break;
        }
        UpdateCaptionVisibility();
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
}
