using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace LumeConsole.Services;

public sealed class MediaSessionSnapshot
{
    public bool HasSession { get; set; }
    public bool IsPlaying { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string SourceAppId { get; set; } = "";
    public string SourceName { get; set; } = "Mídia";
    public string SourceKind { get; set; } = "app"; // spotify | ytmusic | browser | app
    public string? ThumbnailDataUrl { get; set; }
    public int SessionCount { get; set; }
    public double PositionSec { get; set; }
    public double DurationSec { get; set; }
    public bool CanSeek { get; set; }
    public int VolumePercent { get; set; } = 100;
    public bool IsMuted { get; set; }
}

/// <summary>
/// Native Windows SMTC (GlobalSystemMediaTransportControls) live media session bridge +
/// SMTC timeline/seek + CoreAudio Master Volume COM interop + Win32 media-key fallback.
/// </summary>
public sealed class MediaControlService : IDisposable
{
    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const byte VK_VOLUME_MUTE = 0xAD;
    private const byte VK_VOLUME_DOWN = 0xAE;
    private const byte VK_VOLUME_UP = 0xAF;
    private const byte VK_MEDIA_NEXT_TRACK = 0xB0;
    private const byte VK_MEDIA_PREV_TRACK = 0xB1;
    private const byte VK_MEDIA_PLAY_PAUSE = 0xB3;

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _activeSession;
    private string? _preferredSessionId;
    private string? _embeddedAudioService; // spotify | ytmusic | bandcamp | qobuz | youtube | ...
    private string _lastThumbKey = "";

    public void SetEmbeddedAudioService(string? serviceId)
    {
        _embeddedAudioService = string.IsNullOrWhiteSpace(serviceId) ? null : serviceId.Trim().ToLowerInvariant();
        _ = RefreshAsync();
    }
    private string? _lastThumbDataUrl;
    private MediaSessionSnapshot _lastSnapshot = new();
    private readonly System.Threading.Timer _pollTimer;
    private int _refreshing;
    private bool _disposed;
    private volatile bool _suspended;

    public void SetSuspended(bool suspended)
    {
        if (_disposed || _suspended == suspended) return;
        _suspended = suspended;
        if (suspended)
        {
            _pollTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }
        else if (_manager != null)
        {
            _pollTimer.Change(400, 4000);
        }
    }

    public event Action<MediaSessionSnapshot>? OnMediaChanged;

    public MediaSessionSnapshot CurrentSnapshot => _lastSnapshot;

    public MediaControlService()
    {
        _pollTimer = new System.Threading.Timer(_ => _ = RefreshAsync(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public async Task StartAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (_disposed || _manager == null) return;

            _manager.CurrentSessionChanged += (_, _) => _ = RefreshAsync();
            _manager.SessionsChanged += (_, _) => _ = RefreshAsync();

            await RefreshAsync();
            if (!_suspended)
                _pollTimer.Change(2500, 4000);
        }
        catch
        {
            // Fallback gracefully if SMTC is unavailable
        }
    }

    public async Task<MediaSessionSnapshot> RefreshAsync()
    {
        if (_disposed || _suspended) return _lastSnapshot;
        if (Interlocked.Exchange(ref _refreshing, 1) == 1) return _lastSnapshot;

        try
        {
            if (_manager == null)
            {
                var currentAppId = _lastSnapshot.SourceAppId ?? "";
                var (volPct, isMuted) = WindowsAppAudioMixer.GetAppVolumeState(currentAppId);
                var fallback = new MediaSessionSnapshot { HasSession = false, VolumePercent = volPct, IsMuted = isMuted };
                PublishIfChanged(fallback);
                return fallback;
            }

            var sessions = _manager.GetSessions();
            var session = PickBestSession(sessions);
            AttachSessionEvents(session);

            if (session == null)
            {
                var empty = new MediaSessionSnapshot
                {
                    HasSession = false,
                    SessionCount = 0,
                    VolumePercent = 100,
                    IsMuted = false
                };
                PublishIfChanged(empty);
                return empty;
            }

            var playback = session.GetPlaybackInfo();
            bool isPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            string appId = session.SourceAppUserModelId ?? "";
            var (appVolPct, appIsMuted) = WindowsAppAudioMixer.GetAppVolumeState(appId);

            double posSec = 0;
            double durSec = 0;
            bool canSeek = false;
            try
            {
                var tl = session.GetTimelineProperties();
                if (tl != null && tl.EndTime > tl.StartTime)
                {
                    durSec = (tl.EndTime - tl.StartTime).TotalSeconds;
                    var rawPos = (tl.Position - tl.StartTime).TotalSeconds;
                    if (isPlaying && tl.LastUpdatedTime != DateTimeOffset.MinValue)
                    {
                        var elapsed = (DateTimeOffset.UtcNow - tl.LastUpdatedTime).TotalSeconds;
                        if (elapsed > 0 && elapsed < 3600) rawPos += elapsed;
                    }
                    posSec = Math.Clamp(rawPos, 0, durSec);
                    canSeek = durSec > 1 && (playback?.Controls?.IsPlaybackPositionEnabled ?? true);
                }
            }
            catch { }

            string title = "";
            string artist = "";
            string album = "";
            string? thumbUrl = null;

            try
            {
                var props = await session.TryGetMediaPropertiesAsync();
                if (props != null)
                {
                    title = (props.Title ?? "").Trim();
                    artist = (props.Artist ?? "").Trim();
                    album = (props.AlbumTitle ?? "").Trim();

                    var thumbKey = $"{appId}|{title}|{artist}|{album}";
                    if (thumbKey == _lastThumbKey && _lastThumbDataUrl != null)
                    {
                        thumbUrl = _lastThumbDataUrl;
                    }
                    else if (props.Thumbnail != null)
                    {
                        thumbUrl = await ReadThumbnailAsDataUrlAsync(props.Thumbnail);
                        _lastThumbKey = thumbKey;
                        _lastThumbDataUrl = thumbUrl;
                    }
                    else
                    {
                        _lastThumbKey = thumbKey;
                        _lastThumbDataUrl = null;
                    }
                }
            }
            catch { }

            var (sourceName, sourceKind) = ClassifyMediaSource(appId, title, artist, album);

            var snap = new MediaSessionSnapshot
            {
                HasSession = !string.IsNullOrWhiteSpace(title) || isPlaying,
                IsPlaying = isPlaying,
                Title = string.IsNullOrWhiteSpace(title) ? sourceName : title,
                Artist = artist,
                Album = album,
                SourceAppId = appId,
                SourceName = sourceName,
                SourceKind = sourceKind,
                ThumbnailDataUrl = thumbUrl,
                SessionCount = sessions.Count,
                PositionSec = Math.Round(posSec, 1),
                DurationSec = Math.Round(durSec, 1),
                CanSeek = canSeek,
                VolumePercent = appVolPct,
                IsMuted = appIsMuted
            };

            PublishIfChanged(snap);
            return snap;
        }
        catch
        {
            return _lastSnapshot;
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    private GlobalSystemMediaTransportControlsSession? PickBestSession(
        IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions)
    {
        if (sessions == null || sessions.Count == 0) return null;

        if (!string.IsNullOrWhiteSpace(_preferredSessionId))
        {
            var pref = sessions.FirstOrDefault(s => string.Equals(s.SourceAppUserModelId, _preferredSessionId, StringComparison.OrdinalIgnoreCase));
            if (pref != null) return pref;
            _preferredSessionId = null;
        }

        var playing = sessions.FirstOrDefault(s =>
        {
            try { return s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
            catch { return false; }
        });
        if (playing != null) return playing;

        var current = _manager?.GetCurrentSession();
        if (current != null) return current;

        return sessions.FirstOrDefault(s =>
            (s.SourceAppUserModelId ?? "").Contains("spotify", StringComparison.OrdinalIgnoreCase) ||
            (s.SourceAppUserModelId ?? "").Contains("music", StringComparison.OrdinalIgnoreCase))
            ?? sessions[0];
    }

    private void AttachSessionEvents(GlobalSystemMediaTransportControlsSession? session)
    {
        if (ReferenceEquals(_activeSession, session)) return;
        if (_activeSession != null)
        {
            try
            {
                _activeSession.MediaPropertiesChanged -= OnSessionChanged;
                _activeSession.PlaybackInfoChanged -= OnSessionChanged;
                _activeSession.TimelinePropertiesChanged -= OnSessionChanged;
            }
            catch { }
        }

        _activeSession = session;
        if (_activeSession != null)
        {
            try
            {
                _activeSession.MediaPropertiesChanged += OnSessionChanged;
                _activeSession.PlaybackInfoChanged += OnSessionChanged;
                _activeSession.TimelinePropertiesChanged += OnSessionChanged;
            }
            catch { }
        }
    }

    private void OnSessionChanged(GlobalSystemMediaTransportControlsSession sender, object args)
    {
        _ = RefreshAsync();
    }

    private void PublishIfChanged(MediaSessionSnapshot snap)
    {
        bool changed =
            snap.HasSession != _lastSnapshot.HasSession ||
            snap.IsPlaying != _lastSnapshot.IsPlaying ||
            snap.Title != _lastSnapshot.Title ||
            snap.Artist != _lastSnapshot.Artist ||
            snap.SourceName != _lastSnapshot.SourceName ||
            snap.SessionCount != _lastSnapshot.SessionCount ||
            snap.VolumePercent != _lastSnapshot.VolumePercent ||
            snap.IsMuted != _lastSnapshot.IsMuted ||
            Math.Abs(snap.PositionSec - _lastSnapshot.PositionSec) >= 0.8 ||
            Math.Abs(snap.DurationSec - _lastSnapshot.DurationSec) >= 0.5 ||
            snap.ThumbnailDataUrl != _lastSnapshot.ThumbnailDataUrl;

        _lastSnapshot = snap;
        if (changed) OnMediaChanged?.Invoke(snap);
    }

    public async Task<MediaSessionSnapshot> CycleSessionAsync()
    {
        if (_manager == null) return _lastSnapshot;
        try
        {
            var sessions = _manager.GetSessions();
            if (sessions.Count <= 1) return await RefreshAsync();

            var curId = _activeSession?.SourceAppUserModelId ?? "";
            int idx = -1;
            for (int i = 0; i < sessions.Count; i++)
            {
                if (string.Equals(sessions[i].SourceAppUserModelId, curId, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }
            var next = sessions[(idx + 1) % sessions.Count];
            _preferredSessionId = next.SourceAppUserModelId;
            return await RefreshAsync();
        }
        catch
        {
            return _lastSnapshot;
        }
    }

    public async Task<bool> SeekAsync(double positionSeconds)
    {
        var session = _activeSession ?? _manager?.GetCurrentSession();
        if (session == null) return false;
        try
        {
            var tl = session.GetTimelineProperties();
            var startTicks = tl?.StartTime.Ticks ?? 0;
            var targetTicks = startTicks + TimeSpan.FromSeconds(Math.Max(0, positionSeconds)).Ticks;
            bool ok = await session.TryChangePlaybackPositionAsync(targetTicks);
            if (ok) _ = Task.Delay(200).ContinueWith(_ => RefreshAsync());
            return ok;
        }
        catch
        {
            return false;
        }
    }

    public MediaSessionSnapshot SetVolume(int percent)
    {
        var appId = _activeSession?.SourceAppUserModelId ?? _lastSnapshot.SourceAppId ?? "";
        WindowsAppAudioMixer.SetAppVolumePercent(appId, percent);
        var (v, m) = WindowsAppAudioMixer.GetAppVolumeState(appId);
        _lastSnapshot.VolumePercent = v;
        _lastSnapshot.IsMuted = m;
        return _lastSnapshot;
    }

    public MediaSessionSnapshot ToggleMute()
    {
        var appId = _activeSession?.SourceAppUserModelId ?? _lastSnapshot.SourceAppId ?? "";
        var (_, muted) = WindowsAppAudioMixer.GetAppVolumeState(appId);
        WindowsAppAudioMixer.SetAppMuted(appId, !muted);
        var (v, m) = WindowsAppAudioMixer.GetAppVolumeState(appId);
        _lastSnapshot.VolumePercent = v;
        _lastSnapshot.IsMuted = m;
        return _lastSnapshot;
    }

    public async Task<bool> ControlAsync(string action)
    {
        var act = (action ?? "").ToLowerInvariant();
        if (act == "mute")
        {
            ToggleMute();
            OnMediaChanged?.Invoke(_lastSnapshot);
            return true;
        }

        var session = _activeSession ?? _manager?.GetCurrentSession();
        if (session != null)
        {
            try
            {
                bool handled = act switch
                {
                    "playpause" => await session.TryTogglePlayPauseAsync(),
                    "play" => await session.TryPlayAsync(),
                    "pause" => await session.TryPauseAsync(),
                    "next" => await session.TrySkipNextAsync(),
                    "prev" => await session.TrySkipPreviousAsync(),
                    _ => false
                };
                if (handled)
                {
                    _ = Task.Delay(250).ContinueWith(_ => RefreshAsync());
                    return true;
                }
            }
            catch { }
        }

        bool sent = SendCommand(act);
        if (sent) _ = Task.Delay(300).ContinueWith(_ => RefreshAsync());
        return sent;
    }

    public static bool SendCommand(string action)
    {
        byte vk = action.ToLowerInvariant() switch
        {
            "playpause" => VK_MEDIA_PLAY_PAUSE,
            "next" => VK_MEDIA_NEXT_TRACK,
            "prev" => VK_MEDIA_PREV_TRACK,
            "mute" => VK_VOLUME_MUTE,
            "volup" => VK_VOLUME_UP,
            "voldown" => VK_VOLUME_DOWN,
            _ => 0
        };
        if (vk == 0) return false;
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        return true;
    }

    public static bool OpenMusicApp(string app)
    {
        try
        {
            var key = (app ?? "").ToLowerInvariant();
            if (key == "spotify")
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = "spotify:", UseShellExecute = true });
                    return true;
                }
                catch
                {
                    Process.Start(new ProcessStartInfo { FileName = "https://open.spotify.com/", UseShellExecute = true });
                    return true;
                }
            }
            if (key == "ytmusic")
            {
                Process.Start(new ProcessStartInfo { FileName = "https://music.youtube.com/", UseShellExecute = true });
                return true;
            }
            if (key == "bandcamp")
            {
                Process.Start(new ProcessStartInfo { FileName = "https://bandcamp.com/", UseShellExecute = true });
                return true;
            }
            if (key == "qobuz")
            {
                Process.Start(new ProcessStartInfo { FileName = "https://play.qobuz.com/", UseShellExecute = true });
                return true;
            }
        }
        catch { }
        return false;
    }

    private (string Name, string Kind) ClassifyMediaSource(string appId, string title, string artist, string album)
    {
        var id = (appId ?? "").ToLowerInvariant();
        if (id.Contains("spotify")) return ("Spotify", "spotify");
        if (id.Contains("music.youtube") || id.Contains("youtubemusic") || id.Contains("ytmusic") || id.Contains("crx_cinhimbnkkaeohfgghhklpknlkffjgod"))
            return ("YT Music", "ytmusic");
        if (id.Contains("bandcamp") || album.Contains("Bandcamp", StringComparison.OrdinalIgnoreCase) || title.Contains("Bandcamp", StringComparison.OrdinalIgnoreCase))
            return ("Bandcamp", "bandcamp");
        if (id.Contains("qobuz") || album.Contains("Qobuz", StringComparison.OrdinalIgnoreCase) || title.Contains("Qobuz", StringComparison.OrdinalIgnoreCase))
            return ("Qobuz", "qobuz");
        if (id.Contains("applemusic") || id.Contains("apple.music")) return ("Apple Music", "app");
        if (id.Contains("deezer")) return ("Deezer", "app");
        if (id.Contains("tidal")) return ("TIDAL", "app");
        if (id.Contains("vlc")) return ("VLC", "app");
        if (id.Contains("zunemusic") || id.Contains("mediaplayer")) return ("Media Player", "app");
        if (id.Contains("lumestation") || id.Contains("msedgewebview"))
        {
            if (_embeddedAudioService == "spotify") return ("Spotify", "spotify");
            if (_embeddedAudioService == "ytmusic") return ("YT Music", "ytmusic");
            if (_embeddedAudioService == "bandcamp") return ("Bandcamp", "bandcamp");
            if (_embeddedAudioService == "qobuz") return ("Qobuz", "qobuz");
            if (_embeddedAudioService == "youtube") return ("YouTube", "ytmusic");
            if (!string.IsNullOrWhiteSpace(_embeddedAudioService)) return (_embeddedAudioService, "app");
            if (title.Contains("YouTube", StringComparison.OrdinalIgnoreCase) || artist.Contains(" - Topic", StringComparison.OrdinalIgnoreCase))
                return ("YT Music", "ytmusic");
            return ("Áudio", "app");
        }
        if (id.Contains("msedge") || id.Contains("edge"))
        {
            if (title.Contains("YouTube", StringComparison.OrdinalIgnoreCase) || artist.Contains(" - Topic", StringComparison.OrdinalIgnoreCase))
                return ("YT Music", "ytmusic");
            return ("Edge", "browser");
        }
        if (id.Contains("chrome"))
        {
            if (title.Contains("YouTube", StringComparison.OrdinalIgnoreCase) || artist.Contains(" - Topic", StringComparison.OrdinalIgnoreCase))
                return ("YT Music", "ytmusic");
            return ("Chrome", "browser");
        }
        if (id.Contains("firefox")) return ("Firefox", "browser");
        if (id.Contains("opera")) return ("Opera", "browser");
        if (id.Contains("brave")) return ("Brave", "browser");
        return ("Áudio", "app");
    }

    private static async Task<string?> ReadThumbnailAsDataUrlAsync(IRandomAccessStreamReference thumbRef)
    {
        try
        {
            using var stream = await thumbRef.OpenReadAsync();
            if (stream == null || stream.Size == 0 || stream.Size > 2_500_000) return null;
            var bytes = new byte[stream.Size];
            await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
            var ct = string.IsNullOrWhiteSpace(stream.ContentType) ? "image/jpeg" : stream.ContentType;
            return $"data:{ct};base64,{Convert.ToBase64String(bytes)}";
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pollTimer.Dispose();
        AttachSessionEvents(null);
    }

    /// <summary>
    /// Per-application Windows CoreAudio Volume Mixer (IAudioSessionManager2 + ISimpleAudioVolume).
    /// Adjusts ONLY the active music player app (Spotify, Chrome/Edge/Firefox, VLC, etc.)
    /// without ever touching Windows Master Volume or running PC games!
    /// </summary>
    private static class WindowsAppAudioMixer
    {
        private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid IID_IAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

        public static (int Percent, bool Muted) GetAppVolumeState(string sourceAppId)
        {
            if (string.IsNullOrWhiteSpace(sourceAppId)) return (100, false);
            var keys = ExtractProcessKeywords(sourceAppId);
            int foundVol = 100;
            bool foundMute = false;
            bool matched = false;

            ForEachMatchingSession(keys, (_, vol) =>
            {
                if (!matched)
                {
                    vol.GetMasterVolume(out float level);
                    vol.GetMute(out bool muted);
                    foundVol = (int)Math.Round(Math.Clamp(level, 0f, 1f) * 100f);
                    foundMute = muted;
                    matched = true;
                }
            });

            return (foundVol, foundMute);
        }

        public static bool SetAppVolumePercent(string sourceAppId, int percent)
        {
            if (string.IsNullOrWhiteSpace(sourceAppId)) return false;
            var keys = ExtractProcessKeywords(sourceAppId);
            float scalar = Math.Clamp(percent, 0, 100) / 100f;
            var ctx = Guid.Empty;
            bool any = false;

            ForEachMatchingSession(keys, (_, vol) =>
            {
                vol.SetMasterVolume(scalar, ref ctx);
                if (percent > 0) vol.SetMute(false, ref ctx);
                any = true;
            });

            return any;
        }

        public static bool SetAppMuted(string sourceAppId, bool muted)
        {
            if (string.IsNullOrWhiteSpace(sourceAppId)) return false;
            var keys = ExtractProcessKeywords(sourceAppId);
            var ctx = Guid.Empty;
            bool any = false;

            ForEachMatchingSession(keys, (_, vol) =>
            {
                vol.SetMute(muted, ref ctx);
                any = true;
            });

            return any;
        }

        private static List<string> ExtractProcessKeywords(string appId)
        {
            var id = (appId ?? "").ToLowerInvariant();
            var list = new List<string>();
            if (id.Contains("spotify")) list.Add("spotify");
            if (id.Contains("msedge") || id.Contains("edge")) list.Add("msedge");
            if (id.Contains("chrome") || id.Contains("crx_")) list.Add("chrome");
            if (id.Contains("firefox") || id.Contains("308046b0af4a39cb")) list.Add("firefox");
            if (id.Contains("brave")) list.Add("brave");
            if (id.Contains("opera")) list.Add("opera");
            if (id.Contains("vlc")) list.Add("vlc");
            if (id.Contains("applemusic") || id.Contains("apple.music")) { list.Add("applemusic"); list.Add("itunes"); }
            if (id.Contains("deezer")) list.Add("deezer");
            if (id.Contains("tidal")) list.Add("tidal");
            if (id.Contains("zunemusic") || id.Contains("mediaplayer")) { list.Add("microsoft.media.player"); list.Add("music.ui"); }

            // Also include stem of .exe if present
            var exeName = Path.GetFileNameWithoutExtension(id.Split('!')[0]);
            if (!string.IsNullOrWhiteSpace(exeName) && exeName.Length >= 3 && !list.Contains(exeName))
                list.Add(exeName);

            return list;
        }

        private static void ForEachMatchingSession(List<string> keywords, Action<uint, ISimpleAudioVolume> callback)
        {
            if (keywords.Count == 0) return;
            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? device = null;
            IAudioSessionManager2? mgr = null;
            IAudioSessionEnumerator? sessionEnum = null;

            try
            {
                var type = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
                if (type == null) return;
                enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(type);
                if (enumerator == null) return;
                enumerator.GetDefaultAudioEndpoint(0, 1, out device);
                if (device == null) return;

                var iid = IID_IAudioSessionManager2;
                device.Activate(ref iid, 23, IntPtr.Zero, out var obj);
                mgr = obj as IAudioSessionManager2;
                if (mgr == null) return;

                mgr.GetSessionEnumerator(out sessionEnum);
                if (sessionEnum == null) return;

                sessionEnum.GetCount(out int count);
                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl? ctl = null;
                    try
                    {
                        sessionEnum.GetSession(i, out ctl);
                        if (ctl is not IAudioSessionControl2 ctl2 || ctl is not ISimpleAudioVolume vol) continue;

                        ctl2.GetProcessId(out uint pid);
                        if (pid == 0) continue; // system sounds session

                        string procName = "";
                        try { using var p = Process.GetProcessById((int)pid); procName = p.ProcessName.ToLowerInvariant(); } catch { }

                        string sid = "";
                        try { ctl2.GetSessionIdentifier(out sid); sid = (sid ?? "").ToLowerInvariant(); } catch { }

                        bool matches = keywords.Any(k =>
                            (!string.IsNullOrEmpty(procName) && procName.Contains(k, StringComparison.OrdinalIgnoreCase)) ||
                            (!string.IsNullOrEmpty(sid) && sid.Contains(k, StringComparison.OrdinalIgnoreCase)));

                        if (matches)
                            callback(pid, vol);
                    }
                    catch { }
                    finally
                    {
                        if (ctl != null) Marshal.ReleaseComObject(ctl);
                    }
                }
            }
            catch { }
            finally
            {
                if (sessionEnum != null) Marshal.ReleaseComObject(sessionEnum);
                if (mgr != null) Marshal.ReleaseComObject(mgr);
                if (device != null) Marshal.ReleaseComObject(device);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int NotImpl1();
            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            int NotImpl1();
            int NotImpl2();
            [PreserveSig]
            int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig]
            int GetCount(out int sessionCount);
            [PreserveSig]
            int GetSession(int sessionCount, out IAudioSessionControl session);
        }

        [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl
        {
            int NotImpl1(); int NotImpl2(); int NotImpl3(); int NotImpl4(); int NotImpl5();
            int NotImpl6(); int NotImpl7(); int NotImpl8(); int NotImpl9();
        }

        [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            int NotImpl1(); int NotImpl2(); int NotImpl3(); int NotImpl4(); int NotImpl5();
            int NotImpl6(); int NotImpl7(); int NotImpl8(); int NotImpl9();
            [PreserveSig]
            int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig]
            int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig]
            int GetProcessId(out uint pRetVal);
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            [PreserveSig]
            int SetMasterVolume(float fLevel, ref Guid eventContext);
            [PreserveSig]
            int GetMasterVolume(out float pfLevel);
            [PreserveSig]
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid eventContext);
            [PreserveSig]
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }
    }
}
