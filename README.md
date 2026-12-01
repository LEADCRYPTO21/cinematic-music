# Cinematic Music

A native Windows 11 dual-monitor music experience. One screen shows a minimal, glowing **music player**. The other shows **synchronized cinematic lyrics** floating in a dark space with neon edge lighting.

It works with the music you already play. Spotify, YouTube Music (in a browser), and any other app that shows up in the Windows media flyout are picked up automatically. Play/pause, next/previous, seek and volume control the real app.

```
┌──────────── Monitor 1 ────────────┐  ┌──────────── Monitor 2 ────────────┐
│╭─────────────────────────────────╮│  │╭─────────────────────────────────╮│
││  ┌────────┐  NOW PLAYING·SPOTIFY ││  ││        and the night is young    ││
││  │ album  │  Song Title          ││  ││                                  ││
││  │  art   │  Artist              ││  ││   ✦ we were dancing in the ✦     ││
││  │ (glow) │  ━━━━━━━━━○──── 2:41 ││  ││        neon light                ││
││  └────────┘    ⏮    ( ⏸ )   ⏭    ││  ││                                  ││
││              🔈 ━━━━━━━──  72%   ││  ││     under purple skies tonight   ││
│╰─────────────────────────────────╯│  │╰─────────────────────────────────╯│
└───────────────────────────────────┘  └───────────────────────────────────┘
```

---

## Features

**The default look** is modeled on the reference setup: pure black screens, each framed by a thick hot-pink neon line with violet tails. The lyrics show as an iPhone-style Messages conversation, and the player is small and centered.

**Music player (monitor 1)**
- **Compact layout (default):** small centered artwork, two-line bold title, artist, a thin seek bar, round **shuffle / previous / play-pause pill / next / repeat** buttons, a **Lyrics** pill that switches the lyrics display, and a bottom dock with volume, **Settings** and hide.
- **Large layout:** big artwork beside large type (Settings → Displays → Player layout)
- Album artwork with a soft ambient glow made from the artwork itself
- Title, artist, album and source app ("NOW PLAYING · SPOTIFY")
- Play/pause, previous and next buttons that control the real app
- Seek bar with current time and total duration (drag to seek)
- Volume control: the music app's own volume when it can be matched (Spotify, Chrome, Edge, Firefox…), otherwise the system volume. Mouse wheel works anywhere on the screen.
- Crossfade, zoom and slide animations on song changes
- Automatic portrait layout for vertical monitors

**Cinematic lyrics (monitor 2)**
- Lyrics download automatically from [LRCLIB](https://lrclib.net) when a song starts. Synced lyrics are always preferred over plain text.
- Lines float upward with a staggered glide. The active line glows in the accent color, and nearby lines recede with depth blur and fade.
- A soft light sweeps through the words as they're sung. Real word timing (enhanced LRC) is used when available; otherwise the sweep is estimated (can be turned off).
- Instrumental gaps show breathing "• • •" dots
- Lyrics display modes (Settings → Lyrics → Display, or press **L**):
  - **Standard**: glowing lines drift upward, as described above. Lyrics can be centered or left/off-center.
  - **Messages (iPhone style, default)**: a small dark-mode iMessage conversation floats in the middle of the screen, with grey received bubbles and blue sent bubbles. Each line pops in with a springy bounce and the conversation slides up. Each line lands on a random side: grey (received) or blue (sent), never more than 4 in a row. The pattern stays the same for a given song. Consecutive bubbles on one side group together, with the tail only on the last. The bubble being sung gets a glowing outline, and its words blur and pop in one by one as they're sung. A "typing…" bubble with bouncing dots appears just before the next line. The first message of each song is a card with the album art and a "♫ song · artist" caption. Only the last few messages stay visible.
  - **Standard, single line**: one large line floats in the middle, with a faint preview of the next.
- Tasteful messages for loading, not found, instrumental, offline and idle states
- Lyrics are cached on disk, so a replayed song loads instantly
- Load your own `.lrc` file with **Ctrl+O**; it's remembered for that song
- Fix timing per song with **[** and **]**; the correction is remembered

**Lighting**
- Neon outline around each screen, a soft halo, and light spilling inward from the edges
- Pure black background, slowly drifting pools of colored light, and an optional blurred artwork backdrop
- Gentle pulse, plus **audio-reactive** breathing that follows the music's loudness
- Presets: Purple Dream, Neon Pink, Electric Blue, Cyberpunk, Album Artwork Colors (taken from each cover), Minimal White, Custom (any two hex colors)
- Colors crossfade smoothly between songs and presets, in sync on both monitors

**Like songs on Spotify ♥**
- A heart button on the player (or press **H**) adds the current song to your Spotify **Liked Songs**, or removes it. The heart fills in when the song is already liked.
- Spotify songs are matched exactly (the app asks Spotify what's playing). Songs from YouTube Music and other apps are found on Spotify by title, artist and length.
- One-time setup: see [Spotify setup](#spotify-setup-for-the-like-button) below.

**Search & your playlists**
- **Search & Playlists** window: open it with the *Search* pill on the player, **Ctrl+F** or **/**, the tray menu, or the one-screen switcher.
- **Search:** results appear as you type. Double-click or press **▶ Play** to play a song in Spotify, or **+ Queue** to add it to Spotify's queue. Enter plays the first result.
- **Playlists:** all your playlists with covers. Open one to see its songs, play the whole playlist, or start from any song.
- Playback happens in your Spotify app. If no device is active, the app starts it on Spotify on this PC. Spotify Premium is required for playback control.

**Precise lyrics sync with Spotify**
- When Spotify is connected and playing, the app reads the exact playback position from Spotify every 3 seconds, compensates for network delay, and blends corrections in smoothly. Windows' media session reports Spotify's position only coarsely.

**Only one monitor? One-screen mode**
- Switches on automatically when only one monitor is connected, and back to two screens when you plug the second monitor in. You can also force it in Settings → Displays → Screens.
- Shows **player + lyrics side by side** (stacked when the window is tall), **lyrics only**, or **player only**. Press **Tab**, or use the switcher that appears at the top when you move the mouse.
- Runs as a **movable, resizable window** next to your other apps, or **fullscreen**. Press **F11** or double-click to toggle. Drag anywhere to move it and drag the edges to resize; the size and position are remembered.
- Appears in the taskbar. Closing the window hides it to the tray; use the tray icon → Exit to quit.

**Windows integration**
- Detects all monitors, with real names like "DELL U2723QE", resolution and scaling
- Choose a monitor for the player and for the lyrics, or turn either off. Picking the same monitor for both gives a split layout.
- Borderless fullscreen with exact, DPI-correct placement on mixed-scaling setups (Per-Monitor V2)
- Handles monitors being unplugged and plugged back in. Your saved layout comes back automatically.
- Settings, layout and lighting are remembered
- Optional launch with Windows, starting hidden in the system tray
- Displays appear automatically when music starts, and can hide after a period of silence
- Settings panel on **Ctrl+Alt+S** from anywhere

---

## Requirements

- Windows 11 (Windows 10 version 2004 or later also works)
- To **run the prebuilt exe**: nothing else. It's self-contained.
- To **build from source**: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (current LTS). Visual Studio 2026 or VS Code with C# Dev Kit is optional.

No API keys are needed. LRCLIB is a free, open lyrics database with no sign-up.

---

## Install / run

### Option A: prebuilt exe
**Download:** https://github.com/LEADCRYPTO21/cinematic-music/releases/latest → `CinematicMusic-Windows.zip`. Extract it first (right-click → Extract All…).

1. Put `CinematicMusic.exe` anywhere, e.g. `C:\Apps\CinematicMusic\`.
2. Double-click it. Windows SmartScreen may warn because the exe isn't code-signed. Click **More info → Run anyway**.
3. Play a song in Spotify or YouTube Music. Both monitors light up.

### Option B: build from source
```powershell
git clone https://github.com/LEADCRYPTO21/cinematic-music
cd cinematic-music
.\build.ps1             # runs the tests, builds Release and launches the app
.\build.ps1 -Publish    # creates publish\CinematicMusic.exe (self-contained, single file)
```
Or manually:
```powershell
dotnet test  tests/CinematicMusic.Core.Tests
dotnet run   --project src/CinematicMusic -c Release
```
If PowerShell blocks the script, run `powershell -ExecutionPolicy Bypass -File .\build.ps1`.

You can also open `CinematicMusic.slnx` in Visual Studio and press F5.

---

## Spotify setup (for the like button)

Spotify only lets apps change your library after you sign in through Spotify, and every app needs its own free **Client ID**:

1. Open Settings (Ctrl+Alt+S) → **Spotify**, and click **Open Spotify Developer Dashboard**. Log in with your Spotify account.
2. Click **Create app**. Any name and description work, e.g. "Cinematic Music".
3. Under **Redirect URIs**, add exactly `http://127.0.0.1:43827/callback` (also shown in Settings, ready to copy).
4. Under *Which API/SDKs are you planning to use?*, tick **Web API**. Accept the terms and save.
5. Open the app's settings on the dashboard, copy the **Client ID**, paste it in Cinematic Music's Settings → Spotify, and click **Connect Spotify**. Your browser opens; approve, then close the tab.

Since Spotify's February 2026 Web API change, personal (Development Mode) apps require the app owner to have **Spotify Premium**, and liking uses Spotify's new library endpoint (`/me/library`), which the app handles automatically.

That's it. The app stays connected. The sign-in is stored encrypted for your Windows account (`%APPDATA%\CinematicMusic\spotify.token`), and no password or client secret is kept. Permissions requested: read/modify Liked Songs, see what's playing (for the like button and precise lyrics sync), read your playlists, and control playback (Search & Playlists). Connected before version 1.3? Click **Reconnect Spotify** once in the Search & Playlists window to grant the new permissions. To use the same Spotify app for other people's accounts, add them under the app's **User Management** on the dashboard (Spotify's development-mode rule).

## First-time setup

1. Press **Ctrl+Alt+S** (or right-click the tray icon → Settings).
2. Under **Displays**, choose a monitor for the player and one for the lyrics. **Identify monitors** flashes a big number on each screen.
3. Pick a lighting preset. *Album Artwork Colors* re-tints everything for every song.
4. Under **Behavior**, enable **Launch with Windows**. Leave *Start minimized to tray* and *Show displays automatically when music starts* on.

That gives you the goal setup: turn on the PC, press play in Spotify, and both monitors transform.

---

> **Upgrading from an earlier build?** The first launch switches your look to the reference style: Messages lyrics, compact player, Purple Dream neon (hot pink with violet), and pure black. Monitor assignments and behavior settings are kept. Everything can be changed back in Settings.

## Keyboard shortcuts

| Key | Action |
|---|---|
| **Ctrl+Alt+S** | Open settings (works everywhere) |
| **Ctrl+Alt+M** | Show / hide the displays (works everywhere) |
| Space | Play / pause (shuffle and repeat: use the round buttons on the compact player) |
| N / P | Next / previous track |
| ← / → | Seek 5 s (Shift: 15 s) |
| ↑ / ↓ | Volume |
| ] / [ | Lyrics earlier / later by 100 ms (Shift: 500 ms), saved per song |
| Ctrl+0 | Reset lyrics timing for this song |
| Ctrl+O | Load an `.lrc` lyrics file for the current song |
| F5 | Re-download lyrics |
| H | Like / unlike the current song on Spotify |
| Ctrl+F or / | Search songs and browse your playlists |
| L | Switch lyrics display (Standard / Messages / single line) |
| C | Cycle lighting preset |
| F10 | Settings |
| Tab | One-screen mode: Player + Lyrics / Lyrics / Player |
| F11 / double-click | One-screen mode: window ⇄ fullscreen |
| Esc | Hide displays to the tray (the app keeps running). Bring them back with **Ctrl+Alt+M**, by clicking the tray icon (under **^** on the taskbar), or by launching the app again. |

The display shortcuts work when a Cinematic Music screen has focus (click it once).

---

## How it works

| Piece | Technology |
|---|---|
| UI | C# / .NET 10 / WPF, GPU-composited with no WebView |
| Media detection & control | Windows **Global System Media Transport Controls** (`Windows.Media.Control`) |
| Lyrics | **LRCLIB** REST API (`/api/get` exact match, then `/api/search` fuzzy match) |
| Volume | Windows Core Audio per-app session volume, falling back to the endpoint volume (NAudio) |
| Audio-reactive glow | WASAPI loopback level meter (measures loudness only; nothing is recorded) |
| Monitors | `Screen.AllScreens` + `QueryDisplayConfig` for friendly names, `SetWindowPos` in physical pixels |
| Settings & tray | JSON settings file, WinForms `NotifyIcon`, `RegisterHotKey`, HKCU `Run` key |

```
src/CinematicMusic.Core/     platform-neutral logic (unit-tested)
  Lyrics/    LrcParser (LRC + enhanced word timing), LrcLibClient, LyricsCache, LyricsService, TrackQueryNormalizer
  Media/     TrackInfo, PlaybackClock (smooth position interpolation)
  Imaging/   PaletteExtractor (neon accent colors from artwork)
  Settings/  AppSettings + JSON store
src/CinematicMusic/          the WPF app
  Services/  MediaService (GSMTC), AppController, ThemeManager, MonitorService, VolumeService, AudioLevelMonitor, Tray, Hotkeys…
  Controls/  LyricsView, NeonFrame, AmbientBackdrop, NeonSlider
  Windows/   PlayerWindow, LyricsWindow, SettingsWindow, IdentifyWindow
tests/CinematicMusic.Core.Tests/   xUnit tests (parser, matching, clock, palette, cache, service flow)
```

**Getting YouTube Music titles right:** browsers often report titles like *"Artist - Song (Official Video)"* under a channel name like *"ArtistVEVO"*. The query normalizer strips video junk, splits "Artist - Title", drops "feat." credits and "- Topic" suffixes, and tries progressively looser queries. Search results are filtered by title/artist similarity and duration (±25 s) so a wrong version isn't picked.

**Smooth sync:** apps only report the playback position every few seconds. `PlaybackClock` extrapolates from the last report and blends small corrections in over 0.6 s, so lyrics never stutter. Seeks snap immediately.

---

## Files & privacy

| What | Where |
|---|---|
| Settings | `%APPDATA%\CinematicMusic\settings.json` |
| Lyrics cache, your `.lrc` files, timing offsets | `%LOCALAPPDATA%\CinematicMusic\lyrics\` |
| Log | `%LOCALAPPDATA%\CinematicMusic\logs\app.log` |

The only network traffic is to `lrclib.net`, sending the song title, artist, album and duration. Requests identify the app with a descriptive User-Agent, as LRCLIB asks. Audio-reactive lighting reads only the loudness of the output; no audio is stored or sent anywhere.

---

## Limitations (and what the app does instead)

| Limitation | Why | What happens instead |
|---|---|---|
| **No lyrics for some songs** | LRCLIB is community-run; Spotify's and Apple's lyrics are DRM/licensed and not used | Shows "Lyrics unavailable". Press Ctrl+O to load any `.lrc` file, and it's remembered for that song. |
| **Word-by-word timing** is rare | Most LRCLIB lyrics are line-synced | Word sweep is estimated from line timing (toggle in Settings). Enhanced LRC files with `<mm:ss.xx>` word tags are used exactly. |
| **The Windows media session can lag** behind Spotify (e.g. when the next song starts by itself) | It's a Windows service; some apps update it late | The app also watches Spotify's own window title ("Artist - Song") and switches songs the moment Spotify does, then fills in artwork when Windows catches up. |
| **Seeking may be disabled** for some apps | The app must allow it via GSMTC. Browsers and Spotify usually do, but some players don't. | The seek bar is greyed out with a tooltip. Keyboard seek is ignored. |
| **No position from some apps** | A few players publish no timeline | Position is estimated from when the song started (pause-aware), so lyrics still roughly follow. |
| **Volume isn't part of GSMTC** | Windows media controls have no volume API | Uses the app's own Windows mixer volume when it can be matched, otherwise the system volume. The tooltip shows which. |
| **Firefox / multiple tabs** | Windows exposes one session per app, chosen by the browser | Use Settings → Music source to prefer a specific app if several are open. |
| **Messages bubbles feel early or late** | The pop/blur-in animation needs a moment to become readable | Messages mode starts animations 150 ms early by default. Adjust in Settings → Lyrics → Messages timing. |
| **Bluetooth audio latency** | Headphones play audio ~100–300 ms behind what the app reports | Settings → Lyrics → Global timing, or **]** / **[** per song. |
| **Lyrics timing differs between versions** | Radio edits, remasters and live versions vary | Duration-filtered matching, plus per-song offsets. |

---

## Troubleshooting

- **Nothing is detected:** make sure the song appears in the Windows media flyout (press a volume key, or use Quick Settings). If Windows doesn't see it, no app can. Restart the music app if it was started before Windows finished signing in.
- **The displays are on the wrong monitors:** use Ctrl+Alt+S → Displays. Assignments are stored by Windows display name (`\\.\DISPLAY2`). If Windows renumbers your displays after a driver update, choose them again.
- **The taskbar shows over the player:** enable *Keep displays above other windows*.
- **A hotkey does nothing:** if another app already owns Ctrl+Alt+S or Ctrl+Alt+M, Cinematic Music silently uses Ctrl+Alt+Shift+(S/M) or Win+Alt+(S/M) instead. The tray menu and Settings → Keyboard shortcuts show the ones in use. You can always bring the displays back by clicking the tray icon or double-clicking `CinematicMusic.exe` again.
- **"It closed when I pressed Esc":** Esc only hides the displays; the app stays in the tray. Windows 11 hides new tray icons under the **^** arrow. Drag it onto the taskbar to keep it visible.
- **Something looks wrong:** Settings → *Open log*, and check `app.log`.

---

## Publishing a new version

Releases are built automatically by GitHub Actions (`.github/workflows/release.yml`) on GitHub's Windows runners. Push a version tag:
```bash
git tag v1.0.1
```
```bash
git push origin v1.0.1
```
Or run the **Release** workflow manually from the Actions tab and enter a tag. The zip appears under Releases a few minutes later.
