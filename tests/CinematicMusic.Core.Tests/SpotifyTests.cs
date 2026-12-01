using System.Net;
using System.Security.Cryptography;
using System.Text;
using CinematicMusic.Core.Media;
using CinematicMusic.Core.Spotify;

namespace CinematicMusic.Core.Tests;

public class SpotifyAuthTests
{
    [Fact]
    public void PkceChallengeIsBase64UrlSha256()
    {
        var verifier = SpotifyAuth.CreateVerifier();
        Assert.InRange(verifier.Length, 43, 128);
        Assert.DoesNotContain('=', verifier);
        var expected = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(expected, SpotifyAuth.Challenge(verifier));
    }

    [Fact]
    public void AuthorizeUrlHasPkceAndScopes()
    {
        var url = SpotifyAuth.AuthorizeUrl("abc123", "CHAL", "STATE");
        Assert.StartsWith("https://accounts.spotify.com/authorize?client_id=abc123&response_type=code", url);
        Assert.Contains("code_challenge_method=S256", url);
        Assert.Contains("redirect_uri=" + Uri.EscapeDataString("http://127.0.0.1:43827/callback"), url);
        Assert.Contains("user-library-modify", Uri.UnescapeDataString(url));
    }

    [Fact]
    public void ParsesCallback()
    {
        Assert.Equal(("CODE-1", "st", (string?)null), SpotifyAuth.ParseCallback("/callback?code=CODE-1&state=st"));
        Assert.Equal(((string?)null, "st", "access_denied"), SpotifyAuth.ParseCallback("/callback?error=access_denied&state=st"));
    }
}

public class SpotifyClientTests
{
    private sealed class FakeSpotify : HttpMessageHandler
    {
        public List<string> Calls { get; } = new();
        public HashSet<string> Liked { get; } = new();
        public int TokenRequests;
        public string ValidToken = "tok-1";
        public string? PlayingId = "sp1";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var path = r.RequestUri!.AbsolutePath;
            Calls.Add($"{r.Method} {r.RequestUri.PathAndQuery}");
            if (path == "/api/token")
            {
                TokenRequests++;
                var form = await r.Content!.ReadAsStringAsync(ct);
                ValidToken = "tok-" + (TokenRequests + 1);
                var refresh = form.Contains("grant_type=authorization_code") ? "\"refresh_token\":\"ref-1\"," : "";
                return Json($"{{\"access_token\":\"{ValidToken}\",{refresh}\"expires_in\":3600}}");
            }
            if (r.Headers.Authorization?.Parameter != ValidToken) return new HttpResponseMessage(HttpStatusCode.Unauthorized);

            var qs = System.Web.HttpUtility.ParseQueryString(r.RequestUri.Query);
            var id = qs["uris"]?.Replace("spotify:track:", "") ?? qs["ids"];
            return (r.Method.Method, path) switch
            {
                ("GET", "/v1/me") => Json("""{"display_name":"Tester","id":"t1"}"""),
                ("GET", "/v1/me/player/currently-playing") => PlayingId is null ? new HttpResponseMessage(HttpStatusCode.NoContent)
                    : Json("{\"item\":{\"id\":\"" + PlayingId + "\",\"name\":\"Praise (feat. Someone)\",\"duration_ms\":300000,\"artists\":[{\"name\":\"Elevation Worship\"}]}}"),
                ("GET", "/v1/search") => Json(
                    "{\"tracks\":{\"items\":[" +
                    "{\"id\":\"wrong\",\"name\":\"Blinding Lights\",\"duration_ms\":400000,\"artists\":[{\"name\":\"The Weeknd\"}]}," +
                    "{\"id\":\"right\",\"name\":\"Blinding Lights\",\"duration_ms\":200000,\"artists\":[{\"name\":\"The Weeknd\"}]}]}}"),
                ("GET", "/v1/me/library/contains") => Json(Liked.Contains(id!) ? "[true]" : "[false]"),
                ("PUT", "/v1/me/library") => Ok(() => Liked.Add(id!)),
                ("DELETE", "/v1/me/library") => Ok(() => Liked.Remove(id!)),
                // Removed for Development Mode apps in Spotify's February 2026 change.
                (_, "/v1/me/tracks") or (_, "/v1/me/tracks/contains") => new HttpResponseMessage(HttpStatusCode.Forbidden),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        }

        private static HttpResponseMessage Ok(Func<bool> act) { act(); return new HttpResponseMessage(HttpStatusCode.OK); }
        private static HttpResponseMessage Json(string s) => new(HttpStatusCode.OK) { Content = new StringContent(s, Encoding.UTF8, "application/json") };
    }

    private static (SpotifyClient, FakeSpotify) Create()
    {
        var fake = new FakeSpotify();
        var client = new SpotifyClient("cid", new HttpClient(fake), "https://api.test/v1/", "https://accounts.test/");
        return (client, fake);
    }

    [Fact]
    public async Task ExchangeLikeUnlikeRoundTrip()
    {
        var (client, fake) = Create();
        SpotifyTokens? saved = null;
        client.TokensChanged += t => saved = t;
        await client.ExchangeCodeAsync("CODE", "VERIFIER", SpotifyAuth.RedirectUri, default);
        Assert.Equal("ref-1", saved!.RefreshToken);
        Assert.Equal("Tester", await client.GetDisplayNameAsync(default));

        Assert.False(await client.IsSavedAsync("abc", default));
        await client.SaveAsync("abc", default);
        Assert.True(await client.IsSavedAsync("abc", default));
        await client.RemoveAsync("abc", default);
        Assert.False(await client.IsSavedAsync("abc", default));
        Assert.Contains("PUT /v1/me/library?uris=spotify%3Atrack%3Aabc", fake.Calls);
        Assert.DoesNotContain(fake.Calls, c => c.Contains("/me/tracks"));
    }

    [Fact]
    public async Task RefreshesOnUnauthorizedAndKeepsRefreshToken()
    {
        var (client, fake) = Create();
        client.Tokens = new SpotifyTokens { AccessToken = "stale", RefreshToken = "ref-9", ExpiresAtUtc = DateTime.UtcNow.AddHours(1) };
        Assert.Equal("Tester", await client.GetDisplayNameAsync(default));
        Assert.Equal(1, fake.TokenRequests);
        Assert.Equal("ref-9", client.Tokens.RefreshToken); // not rotated → kept
    }

    [Fact]
    public async Task ResolvesSpotifyPlaybackExactlyAndOthersBySearch()
    {
        var (client, _) = Create();
        client.Tokens = new SpotifyTokens { AccessToken = "tok-1", RefreshToken = "r", ExpiresAtUtc = DateTime.UtcNow.AddHours(1) };

        var spotifyTrack = new TrackInfo("Praise (feat. Someone)", "Elevation Worship", "", TimeSpan.FromMinutes(5), "Spotify.exe");
        Assert.Equal("sp1", (await client.ResolveAsync(spotifyTrack, default))!.Id);

        // YouTube Music in a browser: search, pick the version with the right duration.
        var ytm = new TrackInfo("The Weeknd - Blinding Lights (Official Video)", "TheWeekndVEVO", "", TimeSpan.FromSeconds(202), "chrome");
        Assert.Equal("right", (await client.ResolveAsync(ytm, default))!.Id);
    }

    [Fact]
    public async Task NotConnectedThrowsUnauthorized()
    {
        var (client, _) = Create();
        var ex = await Assert.ThrowsAsync<SpotifyApiException>(() => client.SaveAsync("x", default));
        Assert.Equal(401, ex.Status);
    }
}

public class SpotifyRestrictedTests
{
    private sealed class CurrentlyPlayingBlocked : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var path = r.RequestUri!.AbsolutePath;
            if (path == "/v1/me/player/currently-playing") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            if (path == "/v1/search")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"tracks\":{\"items\":[{\"id\":\"s1\",\"name\":\"Ghost Town\",\"duration_ms\":271000,\"artists\":[{\"name\":\"Kanye West\"}]}]}}", Encoding.UTF8, "application/json"),
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    [Fact]
    public async Task FallsBackToSearchWhenCurrentlyPlayingIsForbidden()
    {
        var client = new SpotifyClient("cid", new HttpClient(new CurrentlyPlayingBlocked()), "https://api.test/v1/", "https://accounts.test/")
        {
            Tokens = new SpotifyTokens { AccessToken = "t", RefreshToken = "r", ExpiresAtUtc = DateTime.UtcNow.AddHours(1) },
        };
        var track = new TrackInfo("Ghost Town", "Kanye West", "", TimeSpan.FromSeconds(271), "Spotify.exe");
        Assert.Equal("s1", (await client.ResolveAsync(track, default))!.Id);
    }
}
