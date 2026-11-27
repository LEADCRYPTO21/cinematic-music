using System.Diagnostics;
using CinematicMusic.Core.Media;
using NAudio.CoreAudioApi;

namespace CinematicMusic.Services;

/// <summary>
/// Volume control. GSMTC has no volume API, so we use Windows Core Audio:
/// the per-application session volume of the music app when it can be matched
/// (Spotify, Chrome, Edge, Firefox...), otherwise the system master volume.
/// </summary>
public sealed class VolumeService : IDisposable
{
    private readonly MMDeviceEnumerator _enumerator = new();

    public string Mode { get; private set; } = "System";

    public float GetVolume(string? sourceAppId)
    {
        try
        {
            using var device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var sessions = MatchSessions(device, sourceAppId);
            if (sessions.Count > 0)
            {
                Mode = "App";
                var v = sessions.Max(s => s.SimpleAudioVolume.Volume);
                foreach (var s in sessions) s.Dispose();
                return v;
            }
            Mode = "System";
            return device.AudioEndpointVolume.MasterVolumeLevelScalar;
        }
        catch (Exception ex)
        {
            Log.Error("Get volume failed", ex);
            return 0.5f;
        }
    }

    public void SetVolume(string? sourceAppId, float value)
    {
        value = Math.Clamp(value, 0f, 1f);
        try
        {
            using var device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var sessions = MatchSessions(device, sourceAppId);
            if (sessions.Count > 0)
            {
                Mode = "App";
                foreach (var s in sessions)
                {
                    s.SimpleAudioVolume.Volume = value;
                    s.Dispose();
                }
            }
            else
            {
                Mode = "System";
                device.AudioEndpointVolume.MasterVolumeLevelScalar = value;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Set volume failed", ex);
        }
    }

    private static List<AudioSessionControl> MatchSessions(MMDevice device, string? sourceAppId)
    {
        var result = new List<AudioSessionControl>();
        var token = ProcessToken(sourceAppId);
        if (token.Length == 0) return result;

        var sessions = device.AudioSessionManager.Sessions;
        for (var i = 0; i < sessions.Count; i++)
        {
            var s = sessions[i];
            var keep = false;
            try
            {
                var pid = (int)s.GetProcessID;
                if (pid == 0) continue;
                using var p = Process.GetProcessById(pid);
                var name = p.ProcessName.ToLowerInvariant();
                if (name == token || name.StartsWith(token) || token.StartsWith(name))
                {
                    result.Add(s);
                    keep = true;
                }
            }
            catch
            {
                // process exited / access denied
            }
            finally
            {
                if (!keep) s.Dispose();
            }
        }
        return result;
    }

    /// <summary>Maps a GSMTC AppUserModelId to a likely process name.</summary>
    public static string ProcessToken(string? appId) => TrackInfo.FriendlyAppName(appId).ToLowerInvariant() switch
    {
        "" => "",
        "edge" => "msedge",
        "media player" => "microsoft.media.player",
        "apple music" => "applemusic",
        var other => other.Replace(" ", ""),
    };

    public void Dispose() => _enumerator.Dispose();
}
