using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace CinematicMusic.Core.Spotify;

/// <summary>
/// Spotify sign-in with the Authorization Code + PKCE flow: no client secret is needed or stored,
/// the user signs in on accounts.spotify.com and Spotify redirects back to a loopback address.
/// </summary>
public static class SpotifyAuth
{
    /// <summary>Must be registered exactly like this in the Spotify app's settings (loopback IP, explicit port).</summary>
    public const string RedirectUri = "http://127.0.0.1:43827/callback";
    public const int RedirectPort = 43827;

    /// <summary>Like button, precise lyrics sync, playlists, search playback.</summary>
    public const string Scopes = "user-library-read user-library-modify user-read-currently-playing " +
                                 "user-read-playback-state user-modify-playback-state playlist-read-private playlist-read-collaborative";

    /// <summary>Permissions added in 1.3 (playlists/playback); older sign-ins lack them and must reconnect.</summary>
    public static readonly string[] LibraryScopes = { "playlist-read-private", "user-modify-playback-state", "user-read-playback-state" };

    public static string CreateVerifier() => Base64Url(RandomNumberGenerator.GetBytes(64));

    public static string CreateState() => Base64Url(RandomNumberGenerator.GetBytes(16));

    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static string AuthorizeUrl(string clientId, string challenge, string state, string redirectUri = RedirectUri) =>
        "https://accounts.spotify.com/authorize" +
        "?client_id=" + Uri.EscapeDataString(clientId) +
        "&response_type=code" +
        "&redirect_uri=" + Uri.EscapeDataString(redirectUri) +
        "&code_challenge_method=S256" +
        "&code_challenge=" + Uri.EscapeDataString(challenge) +
        "&state=" + Uri.EscapeDataString(state) +
        "&scope=" + Uri.EscapeDataString(Scopes);

    /// <summary>Parses "/callback?code=…&amp;state=…" (or "?error=access_denied&amp;state=…").</summary>
    public static (string? Code, string? State, string? Error) ParseCallback(string pathAndQuery)
    {
        var q = pathAndQuery.IndexOf('?');
        if (q < 0) return (null, null, "missing_query");
        string? code = null, state = null, error = null;
        foreach (var pair in pathAndQuery[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = eq < 0 ? pair : pair[..eq];
            var value = eq < 0 ? string.Empty : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
            switch (key)
            {
                case "code": code = value; break;
                case "state": state = value; break;
                case "error": error = value; break;
            }
        }
        return (code, state, error);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

public sealed class SpotifyTokens
{
    [JsonPropertyName("access_token")] public string AccessToken { get; set; } = string.Empty;
    [JsonPropertyName("refresh_token")] public string? RefreshToken { get; set; }
    [JsonPropertyName("expires_in")] public int ExpiresIn { get; set; }
    [JsonPropertyName("scope")] public string? Scope { get; set; }

    public bool HasScopes(IEnumerable<string> required)
    {
        var granted = (Scope ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return required.All(r => granted.Contains(r));
    }
    public DateTime ExpiresAtUtc { get; set; }

    [JsonIgnore] public bool IsExpired => DateTime.UtcNow >= ExpiresAtUtc - TimeSpan.FromSeconds(60);
}

public sealed class SpotifyApiException : Exception
{
    public SpotifyApiException(int status, string message) : base(message) => Status = status;
    public int Status { get; }
}
