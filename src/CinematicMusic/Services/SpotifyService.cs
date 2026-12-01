using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using CinematicMusic.Core.Media;
using CinematicMusic.Core.Spotify;

namespace CinematicMusic.Services;

public enum LikeState
{
    /// <summary>Not connected to Spotify (button prompts to connect).</summary>
    NotConnected,
    Unknown,
    Liked,
    NotLiked,
    /// <summary>The playing song couldn't be found on Spotify.</summary>
    NotOnSpotify,
}

/// <summary>
/// Spotify account connection for the like button: browser sign-in (PKCE, loopback redirect),
/// tokens encrypted with Windows DPAPI, and the liked state of the current song.
/// All public members are used from the UI thread.
/// </summary>
public sealed class SpotifyService
{
    private readonly Dispatcher _ui;
    private readonly string _tokenFile;
    private SpotifyClient? _client;
    private CancellationTokenSource? _trackCts;
    private string _trackIdentity = string.Empty;
    private SpotifyTrack? _resolved;
    private string _clientId = string.Empty;

    public SpotifyService(Dispatcher ui, string dataDirectory)
    {
        _ui = ui;
        _tokenFile = Path.Combine(dataDirectory, "spotify.token");
    }

    public bool IsConnected => _client?.IsConnected == true;

    /// <summary>Signed in with the playlist/playback permissions (added in 1.3).</summary>
    public bool HasLibraryAccess => _client?.Tokens?.HasScopes(SpotifyAuth.LibraryScopes) == true;

    public SpotifyClient? Client => IsConnected ? _client : null;
    public string? AccountName { get; private set; }
    public LikeState State { get; private set; } = LikeState.NotConnected;
    public bool IsBusy { get; private set; }

    /// <summary>Raised (UI thread) when connection or like state changes.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Uses the saved Client ID and restores a previous sign-in, if any.</summary>
    public void Initialize(string clientId)
    {
        _clientId = clientId.Trim();
        if (_clientId.Length == 0) return;
        var tokens = LoadTokens();
        if (tokens is null) return;
        _client = CreateClient(_clientId);
        _client.Tokens = tokens;
        State = LikeState.Unknown;
        _ = RefreshAccountNameAsync();
    }

    private SpotifyClient CreateClient(string clientId)
    {
        var client = new SpotifyClient(clientId);
        client.TokensChanged += SaveTokens;
        return client;
    }

    // ------------------------------------------------------------------ connect / disconnect

    /// <summary>Opens Spotify's sign-in page and waits for the redirect back to the app.</summary>
    public async Task ConnectAsync(string clientId)
    {
        clientId = clientId.Trim();
        if (clientId.Length == 0) throw new InvalidOperationException("Enter your Spotify Client ID first.");

        var verifier = SpotifyAuth.CreateVerifier();
        var state = SpotifyAuth.CreateState();
        var url = SpotifyAuth.AuthorizeUrl(clientId, SpotifyAuth.Challenge(verifier), state);

        // A tiny loopback listener (TcpListener needs no admin rights, unlike HttpListener URL ACLs).
        var listener = new TcpListener(IPAddress.Loopback, SpotifyAuth.RedirectPort);
        try
        {
            listener.Start();
        }
        catch (SocketException)
        {
            throw new InvalidOperationException($"Port {SpotifyAuth.RedirectPort} is in use by another program; close it and try again.");
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var (code, returnedState, error) = await WaitForRedirectAsync(listener, timeout.Token);
            if (error != null) throw new InvalidOperationException(error == "access_denied" ? "Spotify sign-in was cancelled." : $"Spotify sign-in failed: {error}");
            if (code is null || returnedState != state) throw new InvalidOperationException("Spotify sign-in returned an unexpected response; please try again.");

            var client = CreateClient(clientId);
            await client.ExchangeCodeAsync(code, verifier, SpotifyAuth.RedirectUri, CancellationToken.None);
            _client = client;
            _clientId = clientId;
            AccountName = await client.GetDisplayNameAsync(CancellationToken.None);
            Log.Info($"Spotify connected as {AccountName}");
            State = LikeState.Unknown;
            _trackIdentity = string.Empty; // re-check the current song
            Raise();
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException("Spotify sign-in timed out (3 minutes). Please try again.");
        }
        finally
        {
            listener.Stop();
        }
    }

    private static async Task<(string? Code, string? State, string? Error)> WaitForRedirectAsync(TcpListener listener, CancellationToken ct)
    {
        while (true)
        {
            using var socket = await listener.AcceptTcpClientAsync(ct);
            await using var stream = socket.GetStream();
            var buffer = new byte[8192];
            var read = await stream.ReadAsync(buffer, ct);
            var request = Encoding.ASCII.GetString(buffer, 0, read);
            var firstLine = request.Split("\r\n")[0]; // GET /callback?code=... HTTP/1.1
            var parts = firstLine.Split(' ');
            var target = parts.Length >= 2 ? parts[1] : string.Empty;

            if (!target.StartsWith("/callback", StringComparison.Ordinal))
            {
                await RespondAsync(stream, 404, "Not found", ct); // e.g. the browser asking for /favicon.ico
                continue;
            }

            var result = SpotifyAuth.ParseCallback(target);
            var ok = result.Code != null;
            await RespondAsync(stream, 200, ok
                ? "<h2>Spotify connected ✓</h2><p>You can close this tab and go back to Cinematic Music.</p>"
                : "<h2>Spotify sign-in didn't complete</h2><p>Close this tab and try again from Cinematic Music's settings.</p>", ct);
            return result;
        }
    }

    private static async Task RespondAsync(Stream stream, int status, string bodyHtml, CancellationToken ct)
    {
        var html = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>Cinematic Music</title>" +
                   "<style>body{background:#000;color:#fff;font-family:Segoe UI,sans-serif;display:flex;flex-direction:column;align-items:center;justify-content:center;height:100vh;margin:0}h2{color:#ff2db4}</style>" +
                   "</head><body>" + bodyHtml + "</body></html>";
        var body = Encoding.UTF8.GetBytes(html);
        var header = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {(status == 200 ? "OK" : "Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header, ct);
        await stream.WriteAsync(body, ct);
    }

    public void Disconnect()
    {
        _trackCts?.Cancel();
        _client = null;
        AccountName = null;
        _resolved = null;
        State = LikeState.NotConnected;
        try { if (File.Exists(_tokenFile)) File.Delete(_tokenFile); } catch { }
        Log.Info("Spotify disconnected");
        Raise();
    }

    private async Task RefreshAccountNameAsync()
    {
        try
        {
            AccountName = await _client!.GetDisplayNameAsync(CancellationToken.None);
        }
        catch (SpotifyApiException ex) when (ex.Status is 400 or 401)
        {
            Log.Error("Saved Spotify sign-in is no longer valid", ex);
            Disconnect();
            return;
        }
        catch (Exception ex)
        {
            Log.Error("Spotify account check failed", ex);
        }
        Raise();
    }

    // ------------------------------------------------------------------ like state

    /// <summary>Looks up the current song on Spotify and whether it is in Liked Songs.</summary>
    public async Task OnTrackChangedAsync(TrackInfo track)
    {
        if (track.Identity == _trackIdentity && State != LikeState.Unknown) return;
        _trackIdentity = track.Identity;
        _trackCts?.Cancel();
        _resolved = null;

        if (!IsConnected)
        {
            SetState(LikeState.NotConnected);
            return;
        }
        if (track.IsEmpty)
        {
            SetState(LikeState.Unknown);
            return;
        }

        SetState(LikeState.Unknown);
        var cts = _trackCts = new CancellationTokenSource();
        try
        {
            // Give Spotify a moment to report the new song as "currently playing".
            await Task.Delay(700, cts.Token);
            _ = SyncNowAsync();
            var resolved = await _client!.ResolveAsync(track, cts.Token);
            if (cts.IsCancellationRequested) return;
            if (resolved is null)
            {
                SetState(LikeState.NotOnSpotify);
                return;
            }
            var saved = await _client.IsSavedAsync(resolved.Id, cts.Token);
            if (cts.IsCancellationRequested) return;
            _resolved = resolved;
            SetState(saved ? LikeState.Liked : LikeState.NotLiked);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Error("Spotify like-state lookup failed", ex);
            SetState(LikeState.Unknown);
        }
    }

    /// <summary>Like ⇄ unlike the current song. Returns a short message for the UI.</summary>
    public async Task<string> ToggleLikeAsync(TrackInfo track)
    {
        if (!IsConnected) return "Connect Spotify in Settings to like songs";
        if (track.IsEmpty) return "Nothing is playing";
        if (IsBusy) return string.Empty;

        IsBusy = true;
        Raise();
        try
        {
            if (_resolved is null || track.Identity != _trackIdentity)
            {
                _trackIdentity = track.Identity;
                _resolved = await _client!.ResolveAsync(track, CancellationToken.None);
                if (_resolved is null)
                {
                    SetState(LikeState.NotOnSpotify);
                    return "Couldn't find this song on Spotify";
                }
                State = await _client.IsSavedAsync(_resolved.Id, CancellationToken.None) ? LikeState.Liked : LikeState.NotLiked;
            }

            if (State == LikeState.Liked)
            {
                await _client!.RemoveAsync(_resolved.Id, CancellationToken.None);
                SetState(LikeState.NotLiked);
                Log.Info($"Spotify: removed {_resolved.Artists} - {_resolved.Name} from Liked Songs");
                return "Removed from Liked Songs";
            }

            await _client!.SaveAsync(_resolved.Id, CancellationToken.None);
            SetState(LikeState.Liked);
            Log.Info($"Spotify: added {_resolved.Artists} - {_resolved.Name} to Liked Songs");
            return "♥  Added to Liked Songs";
        }
        catch (SpotifyApiException ex)
        {
            Log.Error("Spotify like failed", ex);
            if (ex.Status == 401) Disconnect();
            return ex.Status == 403
                ? "Spotify refused it — see Settings → Spotify"
                : ex.Message.Split(':')[0];
        }
        catch (Exception ex)
        {
            Log.Error("Spotify like failed", ex);
            return "Couldn't reach Spotify";
        }
        finally
        {
            IsBusy = false;
            Raise();
        }
    }

    private void SetState(LikeState s)
    {
        State = s;
        Raise();
    }

    private void Raise() => _ui.BeginInvoke(() => StateChanged?.Invoke(this, EventArgs.Empty));

    // ------------------------------------------------------------------ precise lyrics sync

    private System.Threading.Timer? _syncTimer;
    private MediaService? _media;
    private int _syncBusy;
    private DateTime _syncBackoffUntil;

    /// <summary>
    /// While Spotify is the source, read the exact playback position from Spotify every few
    /// seconds and hand it to the media clock (Windows' media session reports it only coarsely).
    /// </summary>
    public void StartPreciseSync(MediaService media)
    {
        _media = media;
        _syncTimer = new System.Threading.Timer(_ => _ = SyncNowAsync(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3));
    }

    public async Task SyncNowAsync()
    {
        var client = _client;
        var media = _media;
        if (client is null || media is null || !client.IsConnected || DateTime.UtcNow < _syncBackoffUntil) return;
        if (Interlocked.Exchange(ref _syncBusy, 1) == 1) return;
        try
        {
            var track = await _ui.InvokeAsync(() => media.Track);
            if (track.IsEmpty || track.SourceAppName != "Spotify") return;

            var sw = Stopwatch.StartNew();
            var playback = await client.GetPlaybackAsync(CancellationToken.None);
            sw.Stop();
            var receivedAt = Stopwatch.GetTimestamp();
            if (playback?.Track is null) return;
            // Ignore readings that don't belong to the song on screen (e.g. right at a song change).
            if (Core.Lyrics.TrackQueryNormalizer.Similarity(Core.Lyrics.TrackQueryNormalizer.CleanTitle(playback.Track.Name),
                    Core.Lyrics.TrackQueryNormalizer.CleanTitle(track.Title)) < 0.6) return;

            // The progress was measured roughly half a round-trip before we received it.
            var halfRtt = TimeSpan.FromTicks(sw.Elapsed.Ticks / 2);
            await _ui.InvokeAsync(() =>
            {
                var sinceReceived = Stopwatch.GetElapsedTime(receivedAt);
                var position = playback.Progress + (playback.IsPlaying ? halfRtt + sinceReceived : TimeSpan.Zero);
                media.ApplyExternalPosition(position, playback.IsPlaying, playback.Track.Duration);
            });
        }
        catch (SpotifyApiException ex) when (ex.Status == 429)
        {
            _syncBackoffUntil = DateTime.UtcNow.AddSeconds(30);
        }
        catch (Exception ex)
        {
            Log.Error("Spotify position sync failed", ex);
            _syncBackoffUntil = DateTime.UtcNow.AddSeconds(15);
        }
        finally
        {
            Interlocked.Exchange(ref _syncBusy, 0);
        }
    }

    // ------------------------------------------------------------------ token storage (DPAPI)

    private void SaveTokens(SpotifyTokens tokens)
    {
        try
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(tokens);
            var protectedBytes = ProtectedData.Protect(json, Entropy, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(_tokenFile)!);
            File.WriteAllBytes(_tokenFile, protectedBytes);
        }
        catch (Exception ex)
        {
            Log.Error("Saving Spotify sign-in failed", ex);
        }
    }

    private SpotifyTokens? LoadTokens()
    {
        try
        {
            if (!File.Exists(_tokenFile)) return null;
            var json = ProtectedData.Unprotect(File.ReadAllBytes(_tokenFile), Entropy, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<SpotifyTokens>(json);
        }
        catch (Exception ex)
        {
            Log.Error("Reading saved Spotify sign-in failed", ex);
            return null;
        }
    }

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("CinematicMusic.Spotify.v1");
}
