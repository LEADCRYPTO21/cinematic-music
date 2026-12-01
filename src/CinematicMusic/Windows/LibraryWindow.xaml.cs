using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CinematicMusic.Core.Spotify;
using CinematicMusic.Services;

namespace CinematicMusic.Windows;

public sealed class TrackRow
{
    public TrackRow(SpotifyTrack track, string? contextUri = null)
    {
        Track = track;
        ContextUri = contextUri;
    }

    public SpotifyTrack Track { get; }
    /// <summary>Playlist the row belongs to (play continues through the playlist).</summary>
    public string? ContextUri { get; }
    public string Title => Track.Name;
    public string Subtitle => string.IsNullOrEmpty(Track.Album) ? Track.Artists : $"{Track.Artists}  ·  {Track.Album}";
    public string DurationText => $"{(int)Track.Duration.TotalMinutes}:{Track.Duration.Seconds:00}";
    public string? ImageUrl => Track.ImageUrl;
}

public sealed class PlaylistRow
{
    public PlaylistRow(SpotifyPlaylist playlist) => Playlist = playlist;
    public SpotifyPlaylist Playlist { get; }
    public string Name => Playlist.Name;
    public string Subtitle => $"{Playlist.TrackCount} songs{(string.IsNullOrEmpty(Playlist.Owner) ? "" : $"  ·  by {Playlist.Owner}")}";
    public string? ImageUrl => Playlist.ImageUrl;
}

/// <summary>Search Spotify and browse/play your playlists.</summary>
public partial class LibraryWindow : Window
{
    private readonly AppController _app;
    private readonly DispatcherTimer _searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private int _searchTicket;
    private bool _playlistsLoaded;
    private PlaylistRow? _openPlaylist;

    public LibraryWindow(AppController app)
    {
        ThemeManager.Instance.Register(Resources);
        InitializeComponent();
        _app = app;

        SearchBox.TextChanged += (_, _) =>
        {
            SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _searchDebounce.Stop();
            _searchDebounce.Start();
        };
        _searchDebounce.Tick += async (_, _) =>
        {
            _searchDebounce.Stop();
            await SearchAsync();
        };
        SearchBox.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            _searchDebounce.Stop();
            await SearchAsync();
            if (SearchResults.Items.Count > 0 && SearchResults.Items[0] is TrackRow first) await PlayAsync(first);
        };

        SearchResults.MouseDoubleClick += async (_, _) => { if (SearchResults.SelectedItem is TrackRow r) await PlayAsync(r); };
        PlaylistTracks.MouseDoubleClick += async (_, _) => { if (PlaylistTracks.SelectedItem is TrackRow r) await PlayAsync(r); };
        PlaylistList.MouseDoubleClick += async (_, _) => { if (PlaylistList.SelectedItem is PlaylistRow p) await OpenPlaylistAsync(p); };
        PlaylistList.KeyDown += async (_, e) => { if (e.Key == Key.Enter && PlaylistList.SelectedItem is PlaylistRow p) await OpenPlaylistAsync(p); };
        BackButton.Click += (_, _) => ClosePlaylist();
        PlayPlaylistButton.Click += async (_, _) => { if (_openPlaylist != null) await PlayPlaylistAsync(_openPlaylist); };

        Tabs.SelectionChanged += async (_, e) =>
        {
            if (e.Source == Tabs && Tabs.SelectedIndex == 1 && !_playlistsLoaded) await LoadPlaylistsAsync();
        };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                if (PlaylistDetail.Visibility == Visibility.Visible) ClosePlaylist();
                else Close();
                e.Handled = true;
            }
        };

        _app.Spotify.StateChanged += OnSpotifyChanged;
        Closed += (_, _) => _app.Spotify.StateChanged -= OnSpotifyChanged;
        Loaded += (_, _) =>
        {
            UpdateBanner();
            SearchBox.Focus();
        };
    }

    public void ShowPlaylists() => Tabs.SelectedIndex = 1;

    private void OnSpotifyChanged(object? sender, EventArgs e) => UpdateBanner();

    // ------------------------------------------------------------------ connection banner

    private void UpdateBanner()
    {
        var sp = _app.Spotify;
        if (!sp.IsConnected)
        {
            Banner.Visibility = Visibility.Visible;
            BannerText.Text = "Connect your Spotify account first (one-time setup in Settings → Spotify).";
            BannerButton.Content = "Open Settings";
            BannerButton.Tag = "settings";
        }
        else if (!sp.HasLibraryAccess)
        {
            Banner.Visibility = Visibility.Visible;
            BannerText.Text = "Reconnect once to let Cinematic Music read your playlists and start playback in Spotify.";
            BannerButton.Content = "Reconnect Spotify";
            BannerButton.Tag = "reconnect";
        }
        else
        {
            Banner.Visibility = Visibility.Collapsed;
        }
        BannerButton.Click -= OnBannerClick;
        BannerButton.Click += OnBannerClick;
    }

    private async void OnBannerClick(object sender, RoutedEventArgs e)
    {
        if ((string?)BannerButton.Tag == "settings")
        {
            _app.OpenSettings();
            return;
        }
        BannerButton.IsEnabled = false;
        StatusText.Text = "Waiting for you to approve in your browser…";
        try
        {
            await _app.Spotify.ConnectAsync(_app.Settings.SpotifyClientId);
            StatusText.Text = "Connected. Your playlists and playback are ready.";
            _playlistsLoaded = false;
            if (Tabs.SelectedIndex == 1) await LoadPlaylistsAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
        finally
        {
            BannerButton.IsEnabled = true;
            UpdateBanner();
        }
    }

    // ------------------------------------------------------------------ search

    private async Task SearchAsync()
    {
        var client = _app.Spotify.Client;
        var query = SearchBox.Text.Trim();
        var ticket = ++_searchTicket;
        if (query.Length == 0)
        {
            SearchResults.ItemsSource = null;
            return;
        }
        if (client is null)
        {
            StatusText.Text = "Connect Spotify in Settings to search.";
            return;
        }
        try
        {
            StatusText.Text = "Searching…";
            var results = await client.SearchAsync(query, CancellationToken.None);
            if (ticket != _searchTicket) return; // a newer search is on its way
            SearchResults.ItemsSource = results.Select(t => new TrackRow(t)).ToList();
            StatusText.Text = results.Count == 0 ? "No songs found." : "Double-click a song (or click ▶ Play) to play it in Spotify.";
        }
        catch (Exception ex)
        {
            if (ticket == _searchTicket) StatusText.Text = Friendly(ex);
        }
    }

    // ------------------------------------------------------------------ playlists

    private async Task LoadPlaylistsAsync()
    {
        var client = _app.Spotify.Client;
        if (client is null)
        {
            StatusText.Text = "Connect Spotify in Settings to see your playlists.";
            return;
        }
        try
        {
            StatusText.Text = "Loading your playlists…";
            var lists = await client.GetPlaylistsAsync(CancellationToken.None);
            PlaylistList.ItemsSource = lists.Select(p => new PlaylistRow(p)).ToList();
            _playlistsLoaded = true;
            StatusText.Text = lists.Count == 0 ? "No playlists found." : $"{lists.Count} playlists. Double-click one to open it.";
        }
        catch (Exception ex)
        {
            StatusText.Text = Friendly(ex);
        }
    }

    private async Task OpenPlaylistAsync(PlaylistRow row)
    {
        var client = _app.Spotify.Client;
        if (client is null) return;
        _openPlaylist = row;
        PlaylistTitle.Text = row.Name;
        PlaylistTracks.ItemsSource = null;
        PlaylistList.Visibility = Visibility.Collapsed;
        PlaylistDetail.Visibility = Visibility.Visible;
        try
        {
            StatusText.Text = "Loading songs…";
            var tracks = await client.GetPlaylistTracksAsync(row.Playlist.Id, CancellationToken.None);
            if (_openPlaylist != row) return;
            PlaylistTracks.ItemsSource = tracks.Select(t => new TrackRow(t, row.Playlist.Uri)).ToList();
            StatusText.Text = $"{tracks.Count} songs. Double-click one to play the playlist from there.";
        }
        catch (Exception ex)
        {
            StatusText.Text = Friendly(ex);
        }
    }

    private void ClosePlaylist()
    {
        _openPlaylist = null;
        PlaylistDetail.Visibility = Visibility.Collapsed;
        PlaylistList.Visibility = Visibility.Visible;
    }

    // ------------------------------------------------------------------ playback

    private async void OnPlayClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is TrackRow row) await PlayAsync(row);
    }

    private async void OnQueueClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not TrackRow row || _app.Spotify.Client is not { } client) return;
        try
        {
            await client.QueueAsync(row.Track.Uri, CancellationToken.None);
            StatusText.Text = $"Added to queue: {row.Title}";
        }
        catch (Exception ex)
        {
            StatusText.Text = Friendly(ex);
        }
    }

    private async void OnPlayPlaylistRowClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is PlaylistRow row) await PlayPlaylistAsync(row);
    }

    private async Task PlayAsync(TrackRow row)
    {
        if (_app.Spotify.Client is not { } client) return;
        try
        {
            if (row.ContextUri != null) await client.PlayAsync(null, row.ContextUri, row.Track.Uri, CancellationToken.None);
            else await client.PlayAsync(new[] { row.Track.Uri }, null, null, CancellationToken.None);
            StatusText.Text = $"Playing: {row.Title} — {row.Track.Artists}";
            Log.Info($"Library: play {row.Track.Artists} - {row.Title}");
        }
        catch (Exception ex)
        {
            StatusText.Text = Friendly(ex);
        }
    }

    private async Task PlayPlaylistAsync(PlaylistRow row)
    {
        if (_app.Spotify.Client is not { } client) return;
        try
        {
            await client.PlayAsync(null, row.Playlist.Uri, null, CancellationToken.None);
            StatusText.Text = $"Playing playlist: {row.Name}";
        }
        catch (Exception ex)
        {
            StatusText.Text = Friendly(ex);
        }
    }

    private string Friendly(Exception ex)
    {
        Log.Error("Library action failed", ex);
        if (ex is SpotifyApiException s)
        {
            if (s.Status == 403 && !_app.Spotify.HasLibraryAccess) return "Spotify needs the new permissions — click Reconnect Spotify above.";
            if (s.Status == 403) return "Spotify refused this request. (Starting playback requires Spotify Premium.)";
            if (s.Status == 404) return s.Message.Contains("Open the Spotify app") ? s.Message : "Spotify couldn't find an active device — open the Spotify app and try again.";
            if (s.Status == 429) return "Spotify is rate-limiting requests — wait a moment and try again.";
            return s.Message.Split(':')[0];
        }
        return "Couldn't reach Spotify. Check your internet connection.";
    }
}
