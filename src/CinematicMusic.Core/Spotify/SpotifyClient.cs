using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using CinematicMusic.Core.Lyrics;
using CinematicMusic.Core.Media;

namespace CinematicMusic.Core.Spotify;

public sealed record SpotifyTrack(string Id, string Name, string Artists, TimeSpan Duration, string Album = "", string? ImageUrl = null)
{
    public string Uri => "spotify:track:" + Id;
}

public sealed record SpotifyPlaylist(string Id, string Name, string Owner, int TrackCount, string? ImageUrl)
{
    public string Uri => "spotify:playlist:" + Id;
}

/// <summary>Playback position straight from Spotify (for precise lyrics sync).</summary>
public sealed record SpotifyPlayback(SpotifyTrack? Track, TimeSpan Progress, bool IsPlaying);

public sealed record SpotifyDevice(string Id, string Name, string Type, bool IsActive);

/// <summary>
/// The few Spotify Web API calls the like button needs: who am I, what is playing, search,
/// and the Liked Songs library (check / save / remove). Access tokens refresh automatically.
/// </summary>
public sealed class SpotifyClient
{
    private readonly HttpClient _http;
    private readonly string _api;
    private readonly string _accounts;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    public SpotifyClient(string clientId, HttpClient? http = null,
        string apiBase = "https://api.spotify.com/v1/", string accountsBase = "https://accounts.spotify.com/")
    {
        ClientId = clientId;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _api = apiBase.TrimEnd('/') + "/";
        _accounts = accountsBase.TrimEnd('/') + "/";
    }

    public string ClientId { get; }
    public SpotifyTokens? Tokens { get; set; }
    public bool IsConnected => Tokens?.RefreshToken is { Length: > 0 } || Tokens?.AccessToken is { Length: > 0 };

    /// <summary>Raised whenever tokens are obtained or refreshed (persist them).</summary>
    public event Action<SpotifyTokens>? TokensChanged;

    // ------------------------------------------------------------------ auth

    public async Task ExchangeCodeAsync(string code, string verifier, string redirectUri, CancellationToken ct)
    {
        var tokens = await PostTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["client_id"] = ClientId,
            ["code_verifier"] = verifier,
        }, ct).ConfigureAwait(false);
        SetTokens(tokens, previousRefresh: null);
    }

    public async Task RefreshAsync(CancellationToken ct)
    {
        var refresh = Tokens?.RefreshToken;
        if (string.IsNullOrEmpty(refresh)) throw new SpotifyApiException(401, "Not connected to Spotify");
        var tokens = await PostTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refresh,
            ["client_id"] = ClientId,
        }, ct).ConfigureAwait(false);
        tokens.Scope ??= Tokens?.Scope;
        SetTokens(tokens, refresh); // Spotify may or may not rotate the refresh token
    }

    private async Task<SpotifyTokens> PostTokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var resp = await _http.PostAsync(_accounts + "api/token", new FormUrlEncodedContent(form), ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new SpotifyApiException((int)resp.StatusCode, $"Spotify sign-in failed ({(int)resp.StatusCode}): {body}");
        return JsonSerializer.Deserialize<SpotifyTokens>(body) ?? throw new SpotifyApiException(500, "Empty token response");
    }

    private void SetTokens(SpotifyTokens tokens, string? previousRefresh)
    {
        tokens.RefreshToken ??= previousRefresh;
        tokens.ExpiresAtUtc = DateTime.UtcNow.AddSeconds(Math.Max(60, tokens.ExpiresIn));
        Tokens = tokens;
        TokensChanged?.Invoke(tokens);
    }

    // ------------------------------------------------------------------ API

    public async Task<string> GetDisplayNameAsync(CancellationToken ct)
    {
        using var doc = await GetJsonAsync("me", ct).ConfigureAwait(false);
        var root = doc!.RootElement;
        return root.TryGetProperty("display_name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! :
               root.TryGetProperty("id", out var id) ? id.GetString() ?? "Spotify user" : "Spotify user";
    }

    /// <summary>The track playing in Spotify right now (any device), or null.</summary>
    public async Task<SpotifyTrack?> GetCurrentlyPlayingAsync(CancellationToken ct)
    {
        using var doc = await GetJsonAsync("me/player/currently-playing", ct).ConfigureAwait(false);
        if (doc is null) return null; // 204: nothing playing
        return doc.RootElement.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Object
            ? ParseTrack(item)
            : null;
    }

    /// <summary>Current playback with progress; null when nothing is playing.</summary>
    public async Task<SpotifyPlayback?> GetPlaybackAsync(CancellationToken ct)
    {
        using var doc = await GetJsonAsync("me/player/currently-playing", ct).ConfigureAwait(false);
        if (doc is null) return null;
        var root = doc.RootElement;
        var track = root.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Object ? ParseTrack(item) : null;
        var progress = root.TryGetProperty("progress_ms", out var p) && p.TryGetInt64(out var ms) ? ms : 0;
        var playing = root.TryGetProperty("is_playing", out var ip) && ip.ValueKind == JsonValueKind.True;
        return new SpotifyPlayback(track, TimeSpan.FromMilliseconds(progress), playing);
    }

    /// <summary>Free-text song search (Development Mode apps may request at most 10 results).</summary>
    public async Task<IReadOnlyList<SpotifyTrack>> SearchAsync(string query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<SpotifyTrack>();
        using var doc = await GetJsonAsync($"search?type=track&limit=10&q={Uri.EscapeDataString(query.Trim())}", ct).ConfigureAwait(false);
        var list = new List<SpotifyTrack>();
        if (doc != null && doc.RootElement.TryGetProperty("tracks", out var tracks) && tracks.TryGetProperty("items", out var items))
            foreach (var it in items.EnumerateArray())
                if (ParseTrack(it) is { } t) list.Add(t);
        return list;
    }

    /// <summary>All of the user's playlists (paged, up to 500).</summary>
    public async Task<IReadOnlyList<SpotifyPlaylist>> GetPlaylistsAsync(CancellationToken ct)
    {
        var list = new List<SpotifyPlaylist>();
        for (var offset = 0; offset < 500; offset += 50)
        {
            using var doc = await GetJsonAsync($"me/playlists?limit=50&offset={offset}", ct).ConfigureAwait(false);
            if (doc is null || !doc.RootElement.TryGetProperty("items", out var items)) break;
            var count = 0;
            foreach (var p in items.EnumerateArray())
            {
                count++;
                if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty("id", out var id)) continue;
                // After Spotify's 2026 change the track total moved from "tracks" to "items".
                var total = 0;
                foreach (var key in new[] { "items", "tracks" })
                    if (p.TryGetProperty(key, out var t) && t.ValueKind == JsonValueKind.Object && t.TryGetProperty("total", out var tt) && tt.TryGetInt32(out total))
                        break;
                var owner = p.TryGetProperty("owner", out var o) && o.TryGetProperty("display_name", out var dn) ? dn.GetString() ?? "" : "";
                list.Add(new SpotifyPlaylist(id.GetString()!, p.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "", owner, total, FirstImage(p)));
            }
            if (count < 50 || !(doc.RootElement.TryGetProperty("next", out var next) && next.ValueKind == JsonValueKind.String)) break;
        }
        return list;
    }

    /// <summary>Songs of a playlist (paged, up to 1000). Uses /items (2026) with /tracks as fallback.</summary>
    public async Task<IReadOnlyList<SpotifyTrack>> GetPlaylistTracksAsync(string playlistId, CancellationToken ct)
    {
        var list = new List<SpotifyTrack>();
        var route = "items";
        for (var offset = 0; offset < 1000; offset += 50)
        {
            JsonDocument? doc;
            try
            {
                doc = await GetJsonAsync($"playlists/{Uri.EscapeDataString(playlistId)}/{route}?limit=50&offset={offset}", ct).ConfigureAwait(false);
            }
            catch (SpotifyApiException ex) when (ex.Status == 404 && route == "items" && offset == 0)
            {
                route = "tracks";
                doc = await GetJsonAsync($"playlists/{Uri.EscapeDataString(playlistId)}/{route}?limit=50&offset={offset}", ct).ConfigureAwait(false);
            }
            using (doc)
            {
                if (doc is null || !doc.RootElement.TryGetProperty("items", out var items)) break;
                var count = 0;
                foreach (var entry in items.EnumerateArray())
                {
                    count++;
                    // Entry holds the track under "item" (2026) or "track" (older).
                    JsonElement t = default;
                    var found = entry.TryGetProperty("item", out t) && t.ValueKind == JsonValueKind.Object ||
                                entry.TryGetProperty("track", out t) && t.ValueKind == JsonValueKind.Object;
                    if (found && ParseTrack(t) is { } track) list.Add(track);
                }
                if (count < 50) break;
            }
        }
        return list;
    }

    /// <summary>
    /// Starts playback in Spotify: a list of track URIs, or a playlist/album context starting at a track.
    /// If no device is active, Spotify on this PC (or any available device) is used.
    /// </summary>
    public async Task PlayAsync(IReadOnlyList<string>? trackUris, string? contextUri, string? offsetUri, CancellationToken ct)
    {
        var body = new Dictionary<string, object>();
        if (contextUri != null) body["context_uri"] = contextUri;
        else if (trackUris is { Count: > 0 }) body["uris"] = trackUris;
        if (offsetUri != null && contextUri != null) body["offset"] = new Dictionary<string, string> { ["uri"] = offsetUri };
        var json = JsonSerializer.Serialize(body);

        try
        {
            await SendAsync(HttpMethod.Put, "me/player/play", ct, json).ConfigureAwait(false);
        }
        catch (SpotifyApiException ex) when (ex.Status == 404)
        {
            // NO_ACTIVE_DEVICE: wake a device, preferring the Spotify app on a computer.
            var devices = await GetDevicesAsync(ct).ConfigureAwait(false);
            var device = devices.FirstOrDefault(d => d.Type.Equals("Computer", StringComparison.OrdinalIgnoreCase)) ?? devices.FirstOrDefault();
            if (device is null) throw new SpotifyApiException(404, "Open the Spotify app first, then try again");
            await SendAsync(HttpMethod.Put, $"me/player/play?device_id={Uri.EscapeDataString(device.Id)}", ct, json).ConfigureAwait(false);
        }
    }

    public Task QueueAsync(string trackUri, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"me/player/queue?uri={Uri.EscapeDataString(trackUri)}", ct);

    public async Task<IReadOnlyList<SpotifyDevice>> GetDevicesAsync(CancellationToken ct)
    {
        using var doc = await GetJsonAsync("me/player/devices", ct).ConfigureAwait(false);
        var list = new List<SpotifyDevice>();
        if (doc != null && doc.RootElement.TryGetProperty("devices", out var devs))
            foreach (var d in devs.EnumerateArray())
                if (d.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                    list.Add(new SpotifyDevice(id.GetString()!, d.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                        d.TryGetProperty("type", out var ty) ? ty.GetString() ?? "" : "", d.TryGetProperty("is_active", out var a) && a.ValueKind == JsonValueKind.True));
        return list;
    }

    private static string? FirstImage(JsonElement obj)
    {
        if (!obj.TryGetProperty("images", out var imgs) || imgs.ValueKind != JsonValueKind.Array) return null;
        string? best = null;
        var bestWidth = int.MaxValue;
        foreach (var img in imgs.EnumerateArray())
        {
            if (!img.TryGetProperty("url", out var u) || u.ValueKind != JsonValueKind.String) continue;
            var w = img.TryGetProperty("width", out var wv) && wv.TryGetInt32(out var wi) ? wi : 300;
            // Smallest image that is still >= 64 px keeps lists light.
            if (best is null || (w >= 64 && w < bestWidth)) { best = u.GetString(); bestWidth = w; }
        }
        return best;
    }

    public async Task<IReadOnlyList<SpotifyTrack>> SearchTracksAsync(string title, string artist, CancellationToken ct)
    {
        var q = string.IsNullOrWhiteSpace(artist) ? $"track:{title}" : $"track:{title} artist:{artist}";
        using var doc = await GetJsonAsync($"search?type=track&limit=10&q={Uri.EscapeDataString(q)}", ct).ConfigureAwait(false);
        var list = new List<SpotifyTrack>();
        if (doc != null && doc.RootElement.TryGetProperty("tracks", out var tracks) && tracks.TryGetProperty("items", out var items))
            foreach (var item in items.EnumerateArray())
                if (ParseTrack(item) is { } t) list.Add(t);
        return list;
    }

    // Library endpoints. Since Spotify's February 2026 Web API change, Development Mode apps (every
    // personal app) must use /me/library with spotify:track: URIs; the older /me/tracks endpoints
    // answer 403 for them. The old form is kept only as a fallback for apps that still support it.

    public async Task<bool> IsSavedAsync(string trackId, CancellationToken ct)
    {
        var uri = Uri.EscapeDataString("spotify:track:" + trackId);
        JsonDocument? doc;
        try
        {
            doc = await GetJsonAsync($"me/library/contains?uris={uri}", ct).ConfigureAwait(false);
        }
        catch (SpotifyApiException ex) when (ex.Status == 404)
        {
            doc = await GetJsonAsync($"me/tracks/contains?ids={Uri.EscapeDataString(trackId)}", ct).ConfigureAwait(false);
        }
        using (doc)
            return doc != null && doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0 &&
                   doc.RootElement[0].ValueKind == JsonValueKind.True;
    }

    /// <summary>Adds the track to the user's Liked Songs.</summary>
    public Task SaveAsync(string trackId, CancellationToken ct) => LibraryAsync(HttpMethod.Put, trackId, ct);

    /// <summary>Removes the track from the user's Liked Songs.</summary>
    public Task RemoveAsync(string trackId, CancellationToken ct) => LibraryAsync(HttpMethod.Delete, trackId, ct);

    private async Task LibraryAsync(HttpMethod method, string trackId, CancellationToken ct)
    {
        try
        {
            await SendAsync(method, $"me/library?uris={Uri.EscapeDataString("spotify:track:" + trackId)}", ct).ConfigureAwait(false);
        }
        catch (SpotifyApiException ex) when (ex.Status == 404)
        {
            await SendAsync(method, $"me/tracks?ids={Uri.EscapeDataString(trackId)}", ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Finds the Spotify track for what is playing: the exact track when Spotify itself is the
    /// source, otherwise the best search match by title, artist and duration (or null).
    /// </summary>
    public async Task<SpotifyTrack?> ResolveAsync(TrackInfo track, CancellationToken ct)
    {
        if (track.IsEmpty) return null;

        if (track.SourceAppName == "Spotify")
        {
            SpotifyTrack? playing = null;
            try { playing = await GetCurrentlyPlayingAsync(ct).ConfigureAwait(false); }
            catch (SpotifyApiException ex) when (ex.Status is 403 or 404) { /* not available: use search */ }
            if (playing != null && TrackQueryNormalizer.Similarity(TrackQueryNormalizer.CleanTitle(playing.Name), TrackQueryNormalizer.CleanTitle(track.Title)) >= 0.6)
                return playing;
        }

        foreach (var q in TrackQueryNormalizer.BuildQueries(track))
        {
            var results = await SearchTracksAsync(q.Title, q.Artist, ct).ConfigureAwait(false);
            if (PickBest(results, q.Title, q.Artist, track.Duration) is { } best) return best;
        }
        return null;
    }

    public static SpotifyTrack? PickBest(IEnumerable<SpotifyTrack> results, string title, string artist, TimeSpan duration)
    {
        SpotifyTrack? best = null;
        double bestScore = double.MinValue;
        foreach (var r in results)
        {
            var titleSim = TrackQueryNormalizer.Similarity(TrackQueryNormalizer.CleanTitle(r.Name), title);
            var artistSim = string.IsNullOrWhiteSpace(artist) ? 0.6 : TrackQueryNormalizer.Similarity(r.Artists, artist);
            if (titleSim < 0.6 || artistSim < 0.4) continue;
            double durScore = 0.5;
            if (duration > TimeSpan.Zero && r.Duration > TimeSpan.Zero)
            {
                var diff = Math.Abs((r.Duration - duration).TotalSeconds);
                if (diff > 20) continue; // different version
                durScore = 1 - diff / 20;
            }
            var score = titleSim * 0.5 + artistSim * 0.35 + durScore * 0.25;
            if (score > bestScore)
            {
                bestScore = score;
                best = r;
            }
        }
        return best;
    }

    private static SpotifyTrack? ParseTrack(JsonElement item)
    {
        if (!item.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String) return null; // local files have no id
        var name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
        var artists = item.TryGetProperty("artists", out var a) && a.ValueKind == JsonValueKind.Array
            ? string.Join(", ", a.EnumerateArray().Select(x => x.TryGetProperty("name", out var an) ? an.GetString() : null).Where(x => x != null))
            : "";
        var ms = item.TryGetProperty("duration_ms", out var d) && d.TryGetInt64(out var v) ? v : 0;
        var album = item.TryGetProperty("album", out var al) && al.ValueKind == JsonValueKind.Object ? al : default;
        var albumName = album.ValueKind == JsonValueKind.Object && album.TryGetProperty("name", out var an2) ? an2.GetString() ?? "" : "";
        var image = album.ValueKind == JsonValueKind.Object ? FirstImage(album) : null;
        return new SpotifyTrack(id.GetString()!, name, artists, TimeSpan.FromMilliseconds(ms), albumName, image);
    }

    // ------------------------------------------------------------------ HTTP

    private async Task<JsonDocument?> GetJsonAsync(string path, CancellationToken ct)
    {
        using var resp = await SendCoreAsync(HttpMethod.Get, path, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NoContent) return null;
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(body) ? null : JsonDocument.Parse(body);
    }

    private async Task SendAsync(HttpMethod method, string path, CancellationToken ct, string? jsonBody = null)
    {
        using var _ = await SendCoreAsync(method, path, ct, jsonBody).ConfigureAwait(false);
    }

    /// <summary>Authorized request; refreshes the token once on 401.</summary>
    private async Task<HttpResponseMessage> SendCoreAsync(HttpMethod method, string path, CancellationToken ct, string? jsonBody = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            await EnsureFreshTokenAsync(force: attempt > 0, ct).ConfigureAwait(false);
            var req = new HttpRequestMessage(method, _api + path);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Tokens!.AccessToken);
            if (jsonBody != null) req.Content = new StringContent(jsonBody, System.Text.Encoding.UTF8, "application/json");
            else if (method == HttpMethod.Put || method == HttpMethod.Post) req.Content = new ByteArrayContent(Array.Empty<byte>());
            var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);

            if (resp.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                resp.Dispose();
                continue;
            }
            if (resp.IsSuccessStatusCode) return resp;

            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var status = (int)resp.StatusCode;
            resp.Dispose();
            var request = $"{method.Method} /{path.Split('?')[0]}";
            var hint = status switch
            {
                401 => "Spotify sign-in expired — reconnect in Settings",
                403 => "Spotify refused the request",
                429 => "Spotify rate limit — try again in a moment",
                _ => $"Spotify error {status}",
            };
            throw new SpotifyApiException(status, $"{hint}: {request} → {body}");
        }
    }

    private async Task EnsureFreshTokenAsync(bool force, CancellationToken ct)
    {
        if (Tokens is null) throw new SpotifyApiException(401, "Not connected to Spotify");
        if (!force && !Tokens.IsExpired) return;
        await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (force || Tokens.IsExpired) await RefreshAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _refreshLock.Release();
        }
    }
}
