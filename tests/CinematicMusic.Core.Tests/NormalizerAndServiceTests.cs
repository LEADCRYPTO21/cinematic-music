using System.Net;
using System.Text;
using CinematicMusic.Core.Imaging;
using CinematicMusic.Core.Lyrics;
using CinematicMusic.Core.Media;
using CinematicMusic.Core.Settings;

namespace CinematicMusic.Core.Tests;

public class NormalizerTests
{
    [Theory]
    [InlineData("Blinding Lights (Official Video)", "Blinding Lights")]
    [InlineData("Levitating [Lyric Video]", "Levitating")]
    [InlineData("Starboy (feat. Daft Punk)", "Starboy")]
    [InlineData("Here Comes The Sun - Remastered 2009", "Here Comes The Sun")]
    [InlineData("Song ft. Somebody", "Song")]
    [InlineData("Intro (Interlude)", "Intro (Interlude)")]
    public void CleansTitles(string raw, string expected) =>
        Assert.Equal(expected, TrackQueryNormalizer.CleanTitle(raw));

    [Fact]
    public void SplitsYouTubeStyleTitles()
    {
        var track = new TrackInfo("The Weeknd - Save Your Tears (Official Music Video)", "TheWeekndVEVO", "", TimeSpan.Zero, "chrome");
        var queries = TrackQueryNormalizer.BuildQueries(track);
        Assert.Contains(queries, q => q.Title == "Save Your Tears" && q.Artist == "The Weeknd");
    }

    [Fact]
    public void PrimaryArtistDropsFeatures()
    {
        Assert.Equal("Calvin Harris", TrackQueryNormalizer.PrimaryArtist("Calvin Harris, Dua Lipa"));
        Assert.Equal("Drake", TrackQueryNormalizer.PrimaryArtist("Drake feat. Rihanna"));
        Assert.Equal("Artist", TrackQueryNormalizer.PrimaryArtist("Artist - Topic"));
    }

    [Theory]
    [InlineData("Spotify.exe", "Spotify")]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify")]
    [InlineData("MSEdge", "Edge")]
    [InlineData("308046B0AF4A39CB", "Firefox")]
    public void FriendlyAppNames(string id, string expected) =>
        Assert.Equal(expected, TrackInfo.FriendlyAppName(id));
}

public class PlaybackClockTests
{
    [Fact]
    public void ExtrapolatesWhilePlayingAndFreezesWhenPaused()
    {
        var t0 = DateTimeOffset.UtcNow;
        var clock = new PlaybackClock { Duration = TimeSpan.FromMinutes(4) };
        clock.Sync(TimeSpan.FromSeconds(10), t0, playing: true, rate: 1, now: t0);
        Assert.Equal(12, clock.GetPosition(t0.AddSeconds(2)).TotalSeconds, 2);

        clock.SetPlaying(false, t0.AddSeconds(3));
        Assert.Equal(13, clock.GetPosition(t0.AddSeconds(30)).TotalSeconds, 2);
    }

    [Fact]
    public void BlendsSmallCorrectionsButSnapsSeeks()
    {
        var t0 = DateTimeOffset.UtcNow;
        var clock = new PlaybackClock();
        clock.Sync(TimeSpan.FromSeconds(10), t0, true, 1, t0);

        // App reports 0.3 s behind our prediction: no visible jump right away.
        var t1 = t0.AddSeconds(5);
        clock.Sync(TimeSpan.FromSeconds(14.7), t1, true, 1, t1);
        Assert.Equal(15, clock.GetPosition(t1).TotalSeconds, 2);
        Assert.Equal(15.7 + 0.0, clock.GetPosition(t1.AddSeconds(1)).TotalSeconds, 2);

        // Seek to 100 s snaps immediately.
        var t2 = t1.AddSeconds(2);
        clock.Sync(TimeSpan.FromSeconds(100), t2, true, 1, t2);
        Assert.Equal(100, clock.GetPosition(t2).TotalSeconds, 2);
    }
}

public class PaletteTests
{
    [Fact]
    public void FindsDominantHues()
    {
        // Left half red, right half blue.
        const int w = 64, h = 64;
        var px = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var i = (y * w + x) * 4;
            if (x < 40) { px[i + 2] = 230; px[i + 1] = 20; px[i] = 30; }
            else { px[i + 2] = 20; px[i + 1] = 40; px[i] = 220; }
            px[i + 3] = 255;
        }
        var (p, s) = PaletteExtractor.Extract(px, w, h, w * 4);
        Assert.True(p.R > 200 && p.B < 120, $"primary {p.ToHex()}");
        Assert.True(s.B > 200 && s.R < 150, $"secondary {s.ToHex()}");
    }

    [Fact]
    public void HexRoundTrip()
    {
        Assert.True(Rgb.TryParse("#FF4FD8", out var c));
        Assert.Equal("#FF4FD8", c.ToHex());
        Assert.False(Rgb.TryParse("nope", out _));
    }
}

public class SettingsTests
{
    [Fact]
    public void SaveAndLoadRoundTrip()
    {
        var path = Path.Combine(Path.GetTempPath(), "cm-test-" + Guid.NewGuid() + ".json");
        var store = new SettingsStore(path);
        var s = new AppSettings { Lighting = LightingPreset.Cyberpunk, LyricsMonitor = @"\\.\DISPLAY2", GlowIntensity = 0.4 };
        store.Save(s);
        var loaded = store.Load();
        Assert.Equal(LightingPreset.Cyberpunk, loaded.Lighting);
        Assert.Equal(@"\\.\DISPLAY2", loaded.LyricsMonitor);
        Assert.Equal(0.4, loaded.GlowIntensity);
        Assert.Contains("Cyberpunk", File.ReadAllText(path));
        File.Delete(path);
    }
}

public class LyricsServiceTests
{
    private sealed class FakeLrcLib : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();
        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.NotFound);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!.PathAndQuery);
            return Task.FromResult(Respond(request));
        }
    }

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static (LyricsService, FakeLrcLib, string) Create()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cm-lyrics-" + Guid.NewGuid());
        var fake = new FakeLrcLib();
        var http = new HttpClient(fake) { BaseAddress = new Uri("https://lrclib.test/") };
        return (new LyricsService(new LyricsCache(dir), new LrcLibClient(http)), fake, dir);
    }

    [Fact]
    public async Task PrefersSyncedFromSearchAndCachesResult()
    {
        var (svc, fake, dir) = Create();
        fake.Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/api/get" => Json("""{"id":1,"trackName":"Song","artistName":"Band","duration":200,"plainLyrics":"plain only"}"""),
            "/api/search" => Json("""[{"id":2,"trackName":"Song","artistName":"Band","duration":201,"syncedLyrics":"[00:01.00]Synced line"}]"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        var track = new TrackInfo("Song", "Band", "Album", TimeSpan.FromSeconds(200), "Spotify.exe");

        var result = await svc.GetLyricsAsync(track, CancellationToken.None);
        Assert.Equal(LyricsStatus.Found, result.Status);
        Assert.True(result.Document!.IsSynced);
        Assert.Equal("Synced line", result.Document.Lines[0].Text);
        Assert.Contains(fake.Requests, r => r.StartsWith("/api/get?track_name=Song&artist_name=Band&album_name=Album&duration=200"));

        var count = fake.Requests.Count;
        var again = await svc.GetLyricsAsync(track, CancellationToken.None);
        Assert.True(again.FromCache);
        Assert.Equal(count, fake.Requests.Count);
        Directory.Delete(dir, true);
    }

    [Fact]
    public async Task NotFoundIsCachedAndErrorsAreNot()
    {
        var (svc, fake, dir) = Create();
        var track = new TrackInfo("Nothing", "Nobody", "", TimeSpan.Zero, "Spotify.exe");

        fake.Respond = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        var err = await svc.GetLyricsAsync(track, CancellationToken.None);
        Assert.Equal(LyricsStatus.Error, err.Status);

        fake.Respond = req => req.RequestUri!.AbsolutePath == "/api/search" ? Json("[]") : new HttpResponseMessage(HttpStatusCode.NotFound);
        var nf = await svc.GetLyricsAsync(track, CancellationToken.None);
        Assert.Equal(LyricsStatus.NotFound, nf.Status);
        Assert.False(nf.FromCache);

        var cached = await svc.GetLyricsAsync(track, CancellationToken.None);
        Assert.Equal(LyricsStatus.NotFound, cached.Status);
        Assert.True(cached.FromCache);
        Directory.Delete(dir, true);
    }

    [Fact]
    public async Task OverrideWinsAndOffsetsPersist()
    {
        var (svc, fake, dir) = Create();
        var track = new TrackInfo("Mine", "Me", "", TimeSpan.Zero, "x");
        var key = LyricsCache.KeyFor(track);
        svc.Cache.SetOverride(key, "[00:02.00]From my file");
        svc.Cache.SetOffset(key, -300);

        var result = await svc.GetLyricsAsync(track, CancellationToken.None);
        Assert.Equal(LyricsSource.LocalFile, result.Document!.Source);
        Assert.Empty(fake.Requests);
        Assert.Equal(-300, new LyricsCache(dir).GetOffset(key));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void PickBestRejectsWrongDuration()
    {
        var q = new LyricsQuery("Song", "Band", null, TimeSpan.FromSeconds(200));
        var records = new[]
        {
            new LrcLibRecord { TrackName = "Song", ArtistName = "Band", Duration = 320, SyncedLyrics = "[00:01.00]x" },
            new LrcLibRecord { TrackName = "Song", ArtistName = "Band", Duration = 199, PlainLyrics = "y" },
        };
        Assert.Equal(199, LrcLibClient.PickBest(records, q)!.Duration);
    }
}

public class SettingsMigrationTests
{
    [Fact]
    public void OldFilesMoveToReferenceLookButKeepMonitors()
    {
        var path = Path.Combine(Path.GetTempPath(), "cm-mig-" + Guid.NewGuid() + ".json");
        File.WriteAllText(path, """{ "LyricsMonitor": "\\\\.\\DISPLAY3", "LyricsStyle": "Flow", "AlbumBackdrop": true, "Lighting": "Cyberpunk" }""");
        var s = new SettingsStore(path).Load();
        Assert.Equal(@"\\.\DISPLAY3", s.LyricsMonitor);
        Assert.Equal(LyricsStyle.Messages, s.LyricsStyle);
        Assert.Equal(PlayerLayout.Compact, s.PlayerLayout);
        Assert.False(s.AlbumBackdrop);
        Assert.False(s.AmbientLight);
        Assert.Equal(250, s.MessagesLeadMs);
        Assert.Equal(AppSettings.CurrentVersion, s.SettingsVersion);

        // Once migrated, the user's later choices stick.
        s.LyricsStyle = LyricsStyle.Flow;
        new SettingsStore(path).Save(s);
        Assert.Equal(LyricsStyle.Flow, new SettingsStore(path).Load().LyricsStyle);
        File.Delete(path);
    }
}

public class SettingsMigrationV3Tests
{
    [Fact]
    public void V2FilesBecomePureBlackButKeepLyricsChoices()
    {
        var path = Path.Combine(Path.GetTempPath(), "cm-mig3-" + Guid.NewGuid() + ".json");
        File.WriteAllText(path, """{ "SettingsVersion": 2, "LyricsStyle": "Flow", "AlbumBackdrop": true, "AmbientLight": true }""");
        var s = new SettingsStore(path).Load();
        Assert.False(s.AlbumBackdrop);
        Assert.False(s.AmbientLight);
        Assert.Equal(LyricsStyle.Flow, s.LyricsStyle); // v2 users keep their display choice
        File.Delete(path);
    }
}
