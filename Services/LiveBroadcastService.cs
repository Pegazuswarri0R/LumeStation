using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace LumeConsole.Services;

public sealed class BroadcastConfigDto
{
    public string Mode { get; set; } = "console"; // console | obs
    public string Platform { get; set; } = "twitch"; // twitch | youtube | instagram | facebook | kick | custom
    public string CustomServerUrl { get; set; } = "";
    public string StreamKey { get; set; } = "";
    public string Resolution { get; set; } = "native"; // native | 3440x1440 | 2560x1080 | 3840x2160 | 2560x1440 | 1920x1080 | 1600x900 | 1280x720 | 854x480
    public string AspectRatio { get; set; } = "16:9"; // 16:9 | 21:9 | 9:16
    public string OutputQuality { get; set; } = "high"; // ultra | high | medium | low
    public int Fps { get; set; } = 60; // 30 | 60 default (supports 24..120)
    public int BitrateKbps { get; set; } = 6000;
    public string Encoder { get; set; } = "auto"; // auto | nvenc | amf | qsv | x264
    public string CaptureEngine { get; set; } = "obs"; // obs (Zero-Copy GPU invisível — 60 FPS lisos!) | wgc | dxgi | gdi
    public bool VerticalMode { get; set; } = false; // legacy compat -> synced with AspectRatio == "9:16"
    public bool UltrawideTo16x9Letterbox { get; set; } = false; // Converts 21:9 ultrawide into 16:9 YouTube/Twitch standard with black letterbox bars (no squashing)

    // Saved per-platform credentials (switching platform automatically restores its saved Stream Key & Server URL!)
    public Dictionary<string, string> PlatformStreamKeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> PlatformServerUrls { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> ConnectedPlatforms { get; set; } = new();

    // Multistream (simultaneous RTMP/RTMPS broadcast to 2+ pre-configured platforms with 1 GPU encode / 0% extra GPU!)
    public bool MultistreamEnabled { get; set; } = false;
    public List<string> MultistreamTargets { get; set; } = new();

    // Automatic Live Metadata (updates stream Title, Game & Description with PC specs + LumeStation GitHub link)
    public bool AutoUpdateLiveMetadata { get; set; } = true;
    public string LiveTitleTemplate { get; set; } = "{jogo} | Ao vivo no LumeStation!";
    public bool IncludeSpecsInDescription { get; set; } = true;
    public string CustomDescriptionExtra { get; set; } = "";

    // Live Audio Mixer
    public string AudioMode { get; set; } = "system_mic"; // system_mic | system | mic | none
    public string AudioDevice { get; set; } = ""; // DirectShow microphone name
    public int SystemAudioVolume { get; set; } = 100; // 0..200%
    public int MicVolume { get; set; } = 100; // 0..200%

    // Local Recording (100% independent settings from Live!) & HandBrake Video Compression
    public string RecordingDir { get; set; } = "";
    public string RecordingQuality { get; set; } = "max"; // max | lossless_near | high
    public string RecResolution { get; set; } = "native";
    public string RecAspectRatio { get; set; } = "auto"; // auto | 21:9 | 16:9 | 9:16
    public int RecFps { get; set; } = 60;
    public string RecEncoder { get; set; } = "auto";
    public string RecCaptureEngine { get; set; } = "obs"; // obs | wgc | dxgi | gdi
    public string RecAudioMode { get; set; } = "system_mic"; // system_mic | system | mic | none
    public string RecAudioDevice { get; set; } = "";
    public int RecSystemAudioVolume { get; set; } = 100;
    public int RecMicVolume { get; set; } = 100;
    public string HandBrakePreset { get; set; } = "hevc_gpu"; // hevc_gpu | h264_compat | av1_gpu
    public int HandBrakeRf { get; set; } = 22; // 18..28

    // OBS Studio WebSocket v5
    public string ObsHost { get; set; } = "127.0.0.1";
    public int ObsPort { get; set; } = 4455;
    public string ObsPassword { get; set; } = "";
}

public sealed class LiveMetadataDto
{
    public string GameName { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
}

public sealed class BroadcastStatsDto
{
    public bool IsLive { get; set; }
    public bool IsRecording { get; set; }
    public string Mode { get; set; } = "console";
    public string Platform { get; set; } = "twitch";
    public List<string> ActivePlatforms { get; set; } = new();
    public List<string> ActivePlatformIds { get; set; } = new();
    public string EncoderUsed { get; set; } = "";
    public double Fps { get; set; }
    public double BitrateKbps { get; set; }
    public long ElapsedSeconds { get; set; }
    public long RecordingElapsedSeconds { get; set; }
    public string? RecordingFilePath { get; set; }
    public string StatusText { get; set; } = "Pronto para transmitir";
    public string? LastError { get; set; }
}

public sealed class RecordedVideoDto
{
    public string Name { get; set; } = "";
    public string FullPath { get; set; } = "";
    public double SizeMb { get; set; }
    public string ModifiedLabel { get; set; } = "";
    public bool IsCompressed { get; set; }
}

public sealed class HandBrakeProgressDto
{
    public bool Running { get; set; }
    public bool Done { get; set; }
    public bool Ok { get; set; }
    public double Percent { get; set; }
    public string Eta { get; set; } = "";
    public string StatusText { get; set; } = "";
    public string? InputPath { get; set; }
    public string? OutputPath { get; set; }
    public double InputMb { get; set; }
    public double OutputMb { get; set; }
    public double SavedPercent { get; set; }
}

public sealed class ObsStateDto
{
    public bool Installed { get; set; }
    public bool Running { get; set; }
    public bool Connected { get; set; }
    public string? ExePath { get; set; }
    public bool Streaming { get; set; }
    public bool Recording { get; set; }
    public string CurrentScene { get; set; } = "";
    public List<string> Scenes { get; set; } = new();
    public List<string> AudioInputs { get; set; } = new();
    public string StatusText { get; set; } = "Desconectado";
}

public sealed class BroadcastRecommendationDto
{
    public string Platform { get; set; } = "youtube";
    public string GpuName { get; set; } = "";
    public string Encoder { get; set; } = "nvenc";
    public string EncoderLabel { get; set; } = "NVIDIA NVENC";
    public string Resolution { get; set; } = "1920x1080";
    public string AspectRatio { get; set; } = "16:9";
    public bool UltrawideDetected { get; set; }
    public bool UltrawideTo16x9 { get; set; }
    public int Fps { get; set; } = 60;
    public int BitrateKbps { get; set; } = 6000;
    public string Quality { get; set; } = "high";
    public double UploadMbps { get; set; }
    public string Reason { get; set; } = "";
}

public sealed class BroadcastOverviewDto
{
    public BroadcastConfigDto Config { get; set; } = new();
    public BroadcastStatsDto Stats { get; set; } = new();
    public ObsStateDto Obs { get; set; } = new();
    public BroadcastRecommendationDto Recommendation { get; set; } = new();
    public bool FfmpegInstalled { get; set; }
    public string? FfmpegPath { get; set; }
    public bool HandBrakeInstalled { get; set; }
    public string? HandBrakePath { get; set; }
    public int MonitorWidth { get; set; } = 1920;
    public int MonitorHeight { get; set; } = 1080;
    public string MonitorLabel { get; set; } = "1920x1080";
    public bool IsUltrawideMonitor { get; set; }
    public string EffectiveRecordingDir { get; set; } = "";
    public List<string> AudioDevices { get; set; } = new();
    public List<RecordedVideoDto> Recordings { get; set; } = new();
}

public sealed class LiveBroadcastService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private static readonly HttpClient Http = CreateHttpClient();

    private readonly SettingsStore _store;
    private readonly RemotePlayService _remote;
    private BroadcastConfigDto _config = new();
    public BroadcastConfigDto Config => _config;
    private BroadcastStatsDto _stats = new();

    // Mode 1: Integrated Console FFmpeg Engine (Live)
    private Process? _ffmpegProc;
    private WasapiLoopbackCapture? _liveLoopback;
    private WgcScreenCapture? _liveWgc;
    private DateTimeOffset _streamStartedAt;
    private readonly object _procLock = new();

    // Local Maximum-Quality Recording Engine (FFmpeg)
    private Process? _recProc;
    private WasapiLoopbackCapture? _recLoopback;
    private WgcScreenCapture? _recWgc;
    private DateTimeOffset _recStartedAt;
    private string? _recCurrentFile;
    private readonly object _recLock = new();

    // HandBrakeCLI Video Compression Engine
    private Process? _hbProc;
    private readonly object _hbLock = new();

    // Mode 2 & Embedded Zero-Copy Studio Engine: Native OBS WebSocket v5 Client
    private ClientWebSocket? _obsWs;
    private CancellationTokenSource? _obsCts;
    private CancellationTokenSource? _obsPollCts;
    private Process? _managedObsProc;
    private Process? _relayProc;
    private readonly object _relayLock = new();
    private bool _liveUsingObs;
    private bool _recUsingObs;
    private string? _lastObsVideoSig;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _obsPending = new();
    private ObsStateDto _obsState = new();

    public event Action<BroadcastStatsDto>? OnStatsChanged;
    public event Action<ObsStateDto>? OnObsStateChanged;
    public event Action<string, int, string>? OnInstallProgress;
    public event Action<HandBrakeProgressDto>? OnHandBrakeProgress;

    public LiveBroadcastService(SettingsStore store, RemotePlayService remote)
    {
        _store = store;
        _remote = remote;
        ReloadForActiveProfile();
    }

    private static HttpClient CreateHttpClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LumeStation", "3.0.0"));
        h.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return h;
    }

    public static (int W, int H) GetPrimaryMonitorResolution()
    {
        try
        {
            var b = Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            int w = b.Width > 0 ? (b.Width & ~1) : 1920;
            int h = b.Height > 0 ? (b.Height & ~1) : 1080;
            return (w, h);
        }
        catch
        {
            return (1920, 1080);
        }
    }

    public string GetEffectiveRecordingDir()
    {
        if (!string.IsNullOrWhiteSpace(_config.RecordingDir))
        {
            // If migrated from another Windows account (e.g. C:\Users\PCGAMER\Videos\LumeStation inside LumeStation OS LumeGamer),
            // automatically remap to the current user's Videos\LumeStation folder!
            var dir = _config.RecordingDir.Trim();
            var myProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (dir.StartsWith(@"C:\Users\", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(myProfile) &&
                !dir.StartsWith(myProfile, StringComparison.OrdinalIgnoreCase))
            {
                var myVids = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
                if (!string.IsNullOrWhiteSpace(myVids))
                    return Path.Combine(myVids, "LumeStation");
            }
            return dir;
        }
        var vids = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (string.IsNullOrWhiteSpace(vids)) vids = _store.DataDir;
        return Path.Combine(vids, "LumeStation");
    }

    public void ReloadForActiveProfile()
    {
        try
        {
            if (File.Exists(_store.BroadcastConfigPath))
            {
                var loaded = JsonSerializer.Deserialize<BroadcastConfigDto>(
                    File.ReadAllText(_store.BroadcastConfigPath), JsonOpts);
                if (loaded != null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.AudioMode)) loaded.AudioMode = "system_mic";
                    if (string.IsNullOrWhiteSpace(loaded.OutputQuality)) loaded.OutputQuality = "high";
                    if (string.IsNullOrWhiteSpace(loaded.AspectRatio))
                        loaded.AspectRatio = loaded.VerticalMode ? "9:16" : GetDefaultMonitorAspect();
                    if (string.IsNullOrWhiteSpace(loaded.RecResolution)) loaded.RecResolution = "native";
                    if (string.IsNullOrWhiteSpace(loaded.RecAspectRatio) || loaded.RecAspectRatio == "auto")
                        loaded.RecAspectRatio = GetDefaultMonitorAspect();
                    if (loaded.RecFps <= 0) loaded.RecFps = 60;
                    if (string.IsNullOrWhiteSpace(loaded.RecEncoder)) loaded.RecEncoder = "auto";
                    if (string.IsNullOrWhiteSpace(loaded.CaptureEngine) || loaded.CaptureEngine == "wgc") loaded.CaptureEngine = "obs";
                    if (string.IsNullOrWhiteSpace(loaded.RecCaptureEngine) || loaded.RecCaptureEngine == "wgc" ||
                        (loaded.RecCaptureEngine == "gdi" && FindObsPath() != null))
                        loaded.RecCaptureEngine = "obs";
                    loaded.PlatformStreamKeys ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    loaded.PlatformServerUrls ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    loaded.ConnectedPlatforms ??= new List<string>();
                    loaded.MultistreamTargets ??= new List<string>();
                    // Migrate legacy single StreamKey into PlatformStreamKeys so nothing is ever lost
                    var platKey = (loaded.Platform ?? "twitch").Trim().ToLowerInvariant();
                    if (!string.IsNullOrWhiteSpace(loaded.StreamKey) && !loaded.PlatformStreamKeys.ContainsKey(platKey))
                        loaded.PlatformStreamKeys[platKey] = loaded.StreamKey.Trim();
                    if (!string.IsNullOrWhiteSpace(loaded.CustomServerUrl) && !loaded.PlatformServerUrls.ContainsKey(platKey))
                        loaded.PlatformServerUrls[platKey] = loaded.CustomServerUrl.Trim();
                    if (string.IsNullOrWhiteSpace(loaded.RecAudioMode)) loaded.RecAudioMode = "system_mic";
                    if (string.IsNullOrWhiteSpace(loaded.RecordingDir)) loaded.RecordingDir = GetDefaultVideosDir();
                    _config = loaded;
                    return;
                }
            }
        }
        catch { }
        var defAspect = GetDefaultMonitorAspect();
        bool isUw = defAspect == "21:9";
        _config = new BroadcastConfigDto
        {
            RecordingDir = GetDefaultVideosDir(),
            AspectRatio = "16:9",
            UltrawideTo16x9Letterbox = isUw,
            Resolution = isUw ? "1920x1080" : "native",
            RecAspectRatio = defAspect
        };
    }

    private static string GetDefaultMonitorAspect()
    {
        var (w, h) = GetPrimaryMonitorResolution();
        return (h > 0 && ((double)w / h) >= 2.05) ? "21:9" : "16:9";
    }

    private string GetDefaultVideosDir()
    {
        var vids = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        return Path.Combine(string.IsNullOrWhiteSpace(vids) ? _store.DataDir : vids, "LumeStation");
    }

    public BroadcastConfigDto SaveConfig(BroadcastConfigDto incoming)
    {
        var prevKeys = _config.PlatformStreamKeys ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var prevUrls = _config.PlatformServerUrls ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var prevConn = _config.ConnectedPlatforms ?? new List<string>();

        _config = incoming ?? new BroadcastConfigDto();
        _config.PlatformStreamKeys = new Dictionary<string, string>(prevKeys, StringComparer.OrdinalIgnoreCase);
        if (incoming?.PlatformStreamKeys != null)
            foreach (var kv in incoming.PlatformStreamKeys)
                if (!string.IsNullOrWhiteSpace(kv.Value)) _config.PlatformStreamKeys[kv.Key] = kv.Value.Trim();

        _config.PlatformServerUrls = new Dictionary<string, string>(prevUrls, StringComparer.OrdinalIgnoreCase);
        if (incoming?.PlatformServerUrls != null)
            foreach (var kv in incoming.PlatformServerUrls)
                if (!string.IsNullOrWhiteSpace(kv.Value)) _config.PlatformServerUrls[kv.Key] = kv.Value.Trim();

        var mergedConn = new HashSet<string>(prevConn, StringComparer.OrdinalIgnoreCase);
        if (incoming?.ConnectedPlatforms != null)
            foreach (var c in incoming.ConnectedPlatforms)
                if (!string.IsNullOrWhiteSpace(c)) mergedConn.Add(c.Trim().ToLowerInvariant());

        var plat = (_config.Platform ?? "twitch").Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(_config.StreamKey))
        {
            _config.PlatformStreamKeys[plat] = _config.StreamKey.Trim();
            mergedConn.Add(plat);
        }
        if (!string.IsNullOrWhiteSpace(_config.CustomServerUrl))
            _config.PlatformServerUrls[plat] = _config.CustomServerUrl.Trim();

        _config.ConnectedPlatforms = mergedConn.ToList();
        _config.MultistreamTargets = (incoming?.MultistreamTargets ?? _config.MultistreamTargets ?? new List<string>())
            .Select(x => (x ?? "").Trim().ToLowerInvariant())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (string.IsNullOrWhiteSpace(_config.CaptureEngine)) _config.CaptureEngine = "obs";
        if (string.IsNullOrWhiteSpace(_config.RecCaptureEngine)) _config.RecCaptureEngine = "obs";

        if (string.IsNullOrWhiteSpace(_config.RecordingDir))
            _config.RecordingDir = GetDefaultVideosDir();
        if (string.IsNullOrWhiteSpace(_config.AspectRatio))
            _config.AspectRatio = _config.VerticalMode ? "9:16" : GetDefaultMonitorAspect();
        _config.VerticalMode = _config.AspectRatio.Equals("9:16", StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(_config.RecAspectRatio) || _config.RecAspectRatio == "auto")
            _config.RecAspectRatio = GetDefaultMonitorAspect();
        _config.SystemAudioVolume = Math.Clamp(_config.SystemAudioVolume, 0, 200);
        _config.MicVolume = Math.Clamp(_config.MicVolume, 0, 200);
        _config.RecSystemAudioVolume = Math.Clamp(_config.RecSystemAudioVolume, 0, 200);
        _config.RecMicVolume = Math.Clamp(_config.RecMicVolume, 0, 200);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_store.BroadcastConfigPath)!);
            File.WriteAllText(_store.BroadcastConfigPath, JsonSerializer.Serialize(_config, JsonOpts));
        }
        catch { }

        if (_liveUsingObs || _recUsingObs)
        {
            bool recOnly = _recUsingObs && !_liveUsingObs;
            _ = ApplyObsAudioMixerAsync(
                recOnly ? _config.RecAudioMode : _config.AudioMode,
                recOnly ? _config.RecSystemAudioVolume : _config.SystemAudioVolume,
                recOnly ? _config.RecMicVolume : _config.MicVolume);
        }
        return _config;
    }

    /// <summary>
    /// Called by BroadcastAccountForm when a platform account login & stream key capture succeeds:
    /// stores the platform's key/server, marks it connected, and applies the optimal broadcast preset for this PC + platform!
    /// </summary>
    public BroadcastConfigDto ApplyCapturedPlatformCredentials(string platform, string? streamKey, string? serverUrl, bool autoConfigure = true)
    {
        var plat = (platform ?? _config.Platform ?? "youtube").Trim().ToLowerInvariant();
        _config.Platform = plat;
        if (!string.IsNullOrWhiteSpace(streamKey))
        {
            _config.StreamKey = streamKey.Trim();
            _config.PlatformStreamKeys[plat] = streamKey.Trim();
        }
        else if (_config.PlatformStreamKeys.TryGetValue(plat, out var existingKey))
        {
            _config.StreamKey = existingKey;
        }

        if (!string.IsNullOrWhiteSpace(serverUrl))
        {
            var cleanUrl = serverUrl.Trim();
            if (plat is "custom" or "kick" or "instagram" or "facebook" || cleanUrl.StartsWith("rtmp", StringComparison.OrdinalIgnoreCase))
            {
                _config.PlatformServerUrls[plat] = cleanUrl;
                if (plat is "custom" or "kick")
                    _config.CustomServerUrl = cleanUrl;
            }
        }

        if (!_config.ConnectedPlatforms.Contains(plat, StringComparer.OrdinalIgnoreCase))
            _config.ConnectedPlatforms.Add(plat);

        if (autoConfigure)
        {
            var rec = BuildBestRecommendation(plat);
            _config.Resolution = rec.Resolution;
            _config.AspectRatio = rec.AspectRatio;
            _config.VerticalMode = rec.AspectRatio == "9:16";
            _config.UltrawideTo16x9Letterbox = rec.UltrawideTo16x9;
            _config.Fps = rec.Fps;
            _config.BitrateKbps = rec.BitrateKbps;
            _config.OutputQuality = rec.Quality;
            _config.Encoder = rec.Encoder;
        }

        return SaveConfig(_config);
    }

    /// <summary>
    /// Fast 2.5s RTMP handshake test so the user immediately knows if YouTube/Twitch/Kick accepted their key and server.
    /// </summary>
    public async Task<(bool Ok, string Message)> TestRtmpConnectionAsync(BroadcastConfigDto? overrideConfig = null)
    {
        if (overrideConfig != null) SaveConfig(overrideConfig);
        var ffmpeg = FindFfmpegPath();
        if (ffmpeg == null) return (false, "FFmpeg não instalado.");

        var rtmpUrl = BuildRtmpDestination(_config);
        if (string.IsNullOrWhiteSpace(rtmpUrl) ||
            (string.IsNullOrWhiteSpace(_config.StreamKey) && !_config.Platform.Equals("custom", StringComparison.OrdinalIgnoreCase)))
            return (false, "Informe ou capture a Chave de Transmissão antes de testar.");

        string args =
            $"-hide_banner -loglevel warning -f lavfi -i \"color=c=black:s=640x360:r=30\" " +
            $"-f lavfi -i \"anullsrc=channel_layout=stereo:sample_rate=48000\" " +
            $"-c:v libx264 -preset ultrafast -b:v 800k -pix_fmt yuv420p -g 60 " +
            $"-c:a aac -b:a 128k -ar 48000 -t 2 -flvflags no_duration_filesize -f flv \"{rtmpUrl}\"";

        try
        {
            using var proc = StartFfmpegHidden(ffmpeg, args);
            if (proc == null) return (false, "Falha ao iniciar teste FFmpeg.");
            var stderrTask = proc.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try { await proc.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { proc.Kill(true); } catch { } return (false, "Tempo limite atingido ao conectar ao servidor RTMP."); }
            var stderr = (await stderrTask).Trim();
            if (proc.ExitCode == 0)
            {
                string extra = _config.Platform.Equals("youtube", StringComparison.OrdinalIgnoreCase)
                    ? " Dica YouTube: abra o YouTube Studio ao vivo para acompanhar o preview e ativar a transmissão."
                    : "";
                return (true, $"✅ Conexão RTMP aceita por {PlatformDisplayName(_config.Platform)}! Chave válida e pronta para transmitir.{extra}");
            }
            var errLine = stderr.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "Conexão recusada pelo servidor RTMP.";
            return (false, $"❌ {PlatformDisplayName(_config.Platform)} recusou a conexão: {errLine}");
        }
        catch (Exception ex)
        {
            return (false, $"Erro no teste RTMP: {ex.Message}");
        }
    }

    public BroadcastOverviewDto GetOverview(List<string>? cachedAudioDevices = null)
    {
        var ffmpeg = FindFfmpegPath();
        var hb = FindHandBrakePath();
        var obsExe = FindObsPath();
        var (mw, mh) = GetPrimaryMonitorResolution();
        bool isUltrawide = mh > 0 && ((double)mw / mh) >= 2.05;
        _obsState.Installed = obsExe != null;
        _obsState.ExePath = obsExe;
        _obsState.Running = IsProcessRunning("obs64") || IsProcessRunning("obs32");

        return new BroadcastOverviewDto
        {
            Config = _config,
            Stats = _stats,
            Obs = _obsState,
            Recommendation = BuildBestRecommendation(_config.Platform),
            FfmpegInstalled = ffmpeg != null,
            FfmpegPath = ffmpeg,
            HandBrakeInstalled = hb != null,
            HandBrakePath = hb,
            MonitorWidth = mw,
            MonitorHeight = mh,
            MonitorLabel = $"{mw}x{mh}",
            IsUltrawideMonitor = isUltrawide,
            EffectiveRecordingDir = GetEffectiveRecordingDir(),
            AudioDevices = cachedAudioDevices ?? new List<string>(),
            Recordings = ListRecordings()
        };
    }

    public BroadcastRecommendationDto BuildBestRecommendation(string? platform = null, RemoteNetworkDiagDto? diagOverride = null)
    {
        var diag = diagOverride ?? _remote.BuildQuickDiag();
        var plat = (platform ?? _config.Platform ?? "youtube").Trim().ToLowerInvariant();
        var (mw, mh) = GetPrimaryMonitorResolution();
        bool isUw = mh > 0 && ((double)mw / mh) >= 2.05;
        string enc = diag.GpuVendor switch
        {
            "nvidia" => "nvenc",
            "amd" => "amf",
            "intel" => "qsv",
            _ => "x264"
        };
        bool hasHwEnc = enc != "x264";
        double up = diag.UploadMbps; // 0 when not speed-tested yet

        string res = "1920x1080";
        string aspect = "16:9";
        bool uw169 = isUw;
        int fps = 60;
        int kbps = 6000;
        string qual = "high";

        if (plat == "instagram")
        {
            res = "1280x720";
            aspect = "9:16";
            uw169 = false;
            fps = 30;
            kbps = up > 0 ? Math.Clamp((int)(up * 550), 2500, 4000) : 3500;
            qual = "high";
        }
        else if (!hasHwEnc)
        {
            res = (up > 0 && up < 5) ? "1280x720" : "1280x720";
            fps = (up > 0 && up < 5) ? 30 : 60;
            kbps = (up > 0 && up < 5) ? 3000 : 4500;
            qual = "medium";
        }
        else if (up > 0 && up < 5.5)
        {
            res = "1280x720";
            fps = 30;
            kbps = Math.Clamp((int)(up * 650), 2200, 3500);
            qual = "medium";
        }
        else if (up > 0 && up < 9.0)
        {
            res = "1600x900";
            fps = 60;
            kbps = Math.Clamp((int)(up * 680), 4000, 5500);
            qual = "high";
        }
        else if (plat == "youtube" && (up >= 18.0 || (up == 0 && diag.SupportsAv1 && mh >= 1440)))
        {
            // YouTube supports high-bitrate 1440p60 (VP9 transcoder unlocked!) or crisp 1080p60
            res = mh >= 1440 && up >= 18.0 ? "2560x1440" : "1920x1080";
            fps = 60;
            kbps = res == "2560x1440" ? 12000 : 8500;
            qual = "ultra";
        }
        else
        {
            // Twitch / Kick / Facebook / YouTube standard gold sweet-spot: 1080p 60fps
            res = "1920x1080";
            fps = 60;
            kbps = plat == "twitch" ? 6000 : (plat == "youtube" ? 8000 : 6000);
            qual = (up == 0 || up >= 11.0) ? (diag.SupportsAv1 ? "ultra" : "high") : "high";
        }

        string platName = PlatformDisplayName(plat);
        string uwNote = uw169
            ? $" · Monitor Ultrawide {mw}×{mh} convertido para 16:9 com bordas pretas (sem achatar no {platName})"
            : (plat == "instagram" ? " · Formato Vertical 9:16 nativo do Instagram" : "");
        string netNote = up > 0 ? $" · Upload medido: {up:0.0} Mbps" : " · Baseado na sua GPU (clique em Auto-Configurar para medir upload)";

        return new BroadcastRecommendationDto
        {
            Platform = plat,
            GpuName = string.IsNullOrWhiteSpace(diag.Gpu) ? "GPU Detectada" : diag.Gpu,
            Encoder = enc,
            EncoderLabel = string.IsNullOrWhiteSpace(diag.EncoderLabel) ? enc.ToUpperInvariant() : diag.EncoderLabel,
            Resolution = res,
            AspectRatio = aspect,
            UltrawideDetected = isUw,
            UltrawideTo16x9 = uw169,
            Fps = fps,
            BitrateKbps = kbps,
            Quality = qual,
            UploadMbps = up,
            Reason = $"Ideal para {platName}: {res} @ {fps}fps · {kbps} kbps ({enc.ToUpperInvariant()}){uwNote}{netNote}."
        };
    }

    public List<RecordedVideoDto> ListRecordings()
    {
        var list = new List<RecordedVideoDto>();
        var dir = GetEffectiveRecordingDir();
        if (!Directory.Exists(dir)) return list;
        string[] exts = { ".mp4", ".mkv", ".mov", ".webm" };
        try
        {
            foreach (var f in new DirectoryInfo(dir).GetFiles()
                         .Where(x => exts.Contains(x.Extension.ToLowerInvariant()))
                         .OrderByDescending(x => x.LastWriteTimeUtc)
                         .Take(25))
            {
                list.Add(new RecordedVideoDto
                {
                    Name = f.Name,
                    FullPath = f.FullName,
                    SizeMb = Math.Round(f.Length / 1048576.0, 1),
                    ModifiedLabel = f.LastWriteTime.ToString("dd/MM HH:mm"),
                    IsCompressed = f.Name.Contains("_compacto", StringComparison.OrdinalIgnoreCase) ||
                                   f.Name.Contains("_handbrake", StringComparison.OrdinalIgnoreCase)
                });
            }
        }
        catch { }
        return list;
    }

    public async Task<BroadcastConfigDto> AutoOptimizeConfigAsync(CancellationToken ct = default)
    {
        var diag = await _remote.RunDiagnosticsAsync(ct);
        var rec = BuildBestRecommendation(_config.Platform, diag);
        _config.Resolution = rec.Resolution;
        _config.AspectRatio = rec.AspectRatio;
        _config.VerticalMode = rec.AspectRatio == "9:16";
        _config.UltrawideTo16x9Letterbox = rec.UltrawideTo16x9;
        _config.Fps = rec.Fps;
        _config.BitrateKbps = rec.BitrateKbps;
        _config.OutputQuality = rec.Quality;
        _config.Encoder = rec.Encoder;
        return SaveConfig(_config);
    }

    // ═══════════════════════ MODE 1: INTEGRATED CONSOLE ENGINE (FFMPEG + GPU + WASAPI MIXER) ═══════════════════════

    public string? FindFfmpegPath()
    {
        var local = Path.Combine(_store.ToolsDir, "ffmpeg", "ffmpeg.exe");
        if (File.Exists(local)) return local;

        string[] common =
        {
            @"C:\ffmpeg\bin\ffmpeg.exe",
            @"C:\Program Files\ffmpeg\bin\ffmpeg.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links", "ffmpeg.exe")
        };
        var hit = common.FirstOrDefault(File.Exists);
        if (hit != null) return hit;

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), "ffmpeg.exe");
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return null;
    }

    public async Task<(bool Ok, string Message)> InstallFfmpegAsync(CancellationToken ct = default)
    {
        try
        {
            var existing = FindFfmpegPath();
            if (existing != null) return (true, $"FFmpeg já disponível em {existing}.");

            var targetDir = Path.Combine(_store.ToolsDir, "ffmpeg");
            Directory.CreateDirectory(targetDir);
            var targetExe = Path.Combine(targetDir, "ffmpeg.exe");
            var zipPath = Path.Combine(Path.GetTempPath(), "LumeStation-Installers", "ffmpeg-essentials.zip");
            Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);

            string[] urls =
            {
                "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip",
                "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip"
            };

            bool downloaded = false;
            Exception? lastEx = null;
            foreach (var url in urls)
            {
                try
                {
                    OnInstallProgress?.Invoke("ffmpeg", 10, "Baixando motor FFmpeg oficial (otimizado GPU)...");
                    await DownloadWithProgressAsync(url, zipPath, (pct, mbDone, mbTotal) =>
                    {
                        int mapped = 10 + (int)Math.Round(pct * 0.75);
                        var sz = mbTotal > 0 ? $"{mbDone:0.0} / {mbTotal:0.0} MB" : $"{mbDone:0.0} MB";
                        OnInstallProgress?.Invoke("ffmpeg", mapped, $"Baixando FFmpeg oficial... {sz}");
                    }, ct);
                    downloaded = true;
                    break;
                }
                catch (Exception ex) { lastEx = ex; }
            }

            if (!downloaded)
                return (false, $"Falha ao baixar FFmpeg oficial: {lastEx?.Message}");

            OnInstallProgress?.Invoke("ffmpeg", 88, "Extraindo ffmpeg.exe para a pasta de ferramentas do LumeStation...");
            await Task.Run(() =>
            {
                using var archive = ZipFile.OpenRead(zipPath);
                var entry = archive.Entries.FirstOrDefault(e =>
                    e.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase));
                if (entry == null) throw new FileNotFoundException("ffmpeg.exe não encontrado no pacote.");
                entry.ExtractToFile(targetExe, overwrite: true);
            }, ct);

            try { File.Delete(zipPath); } catch { }
            OnInstallProgress?.Invoke("ffmpeg", 100, "Motor FFmpeg instalado!");
            return (true, "Motor FFmpeg (NVENC/AMF/QSV) instalado com sucesso!");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao instalar FFmpeg: {ex.Message}");
        }
    }

    public async Task<List<string>> ListAudioDevicesAsync()
    {
        var devices = new List<string>();
        var ffmpeg = FindFfmpegPath();
        if (ffmpeg == null) return devices;

        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = "-hide_banner -list_devices true -f dshow -i dummy",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                StandardErrorEncoding = Encoding.UTF8
            });
            if (p == null) return devices;
            var stderr = await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();

            foreach (var line in stderr.Split('\n'))
            {
                if (!line.Contains("(audio)", StringComparison.OrdinalIgnoreCase)) continue;
                var m = Regex.Match(line, "\"([^\"]+)\"");
                if (m.Success)
                {
                    var name = m.Groups[1].Value.Trim();
                    if (!string.IsNullOrWhiteSpace(name) && !devices.Contains(name))
                        devices.Add(name);
                }
            }
        }
        catch { }
        return devices;
    }

    /// <summary>
    /// Builds the audio inputs + filter_complex for FFmpeg supporting:
    ///   - system_mic (WASAPI Loopback + DirectShow Mic with independent 0..200% volume sliders)
    ///   - system     (WASAPI Loopback with 0..200% volume slider)
    ///   - mic        (DirectShow Mic with 0..200% volume slider)
    ///   - none       (Clean silent stereo AAC track)
    /// </summary>
    private static (string InputArgs, string FilterAndMapArgs, WasapiLoopbackCapture? Loopback) BuildAudioPipeline(
        string? audioMode,
        string? audioDevice,
        int systemVolPct,
        int micVolPct,
        string videoFilterExpr)
    {
        var mode = (audioMode ?? "system_mic").ToLowerInvariant();
        bool wantSys = mode is "system" or "system_mic";
        bool wantMic = (mode is "mic" or "system_mic") && !string.IsNullOrWhiteSpace(audioDevice);

        double sysVol = Math.Clamp(systemVolPct, 0, 200) / 100.0;
        double micVol = Math.Clamp(micVolPct, 0, 200) / 100.0;
        var sysVolStr = sysVol.ToString("0.00", CultureInfo.InvariantCulture);
        var micVolStr = micVol.ToString("0.00", CultureInfo.InvariantCulture);

        WasapiLoopbackCapture? loopback = null;
        if (wantSys)
        {
            loopback = new WasapiLoopbackCapture();
            if (!loopback.Start())
            {
                loopback.Dispose();
                loopback = null;
                wantSys = false;
            }
        }

        if (wantSys && wantMic && loopback != null)
        {
            string inputs =
                $"-f f32le -ar {loopback.SampleRate} -ac {loopback.Channels} -i \"{loopback.PipePath}\" " +
                $"-f dshow -i audio=\"{audioDevice!.Replace("\"", "\\\"")}\"";

            string fc =
                $"-filter_complex \"[0:v]{videoFilterExpr}[vout];" +
                $"[1:a]volume={sysVolStr},aresample=async=1000:min_hard_comp=0.100:first_pts=0[sys];" +
                $"[2:a]volume={micVolStr},aresample=async=1000:min_hard_comp=0.100:first_pts=0[mic];" +
                $"[sys][mic]amix=inputs=2:duration=longest:dropout_transition=0:normalize=0[aout]\" " +
                $"-map \"[vout]\" -map \"[aout]\"";

            return (inputs, fc, loopback);
        }

        if (wantSys && loopback != null)
        {
            string inputs = $"-f f32le -ar {loopback.SampleRate} -ac {loopback.Channels} -i \"{loopback.PipePath}\"";
            string fc = $"-filter_complex \"[0:v]{videoFilterExpr}[vout];[1:a]volume={sysVolStr},aresample=async=1000:min_hard_comp=0.100:first_pts=0[aout]\" -map \"[vout]\" -map \"[aout]\"";
            return (inputs, fc, loopback);
        }

        if (wantMic)
        {
            string inputs = $"-f dshow -i audio=\"{audioDevice!.Replace("\"", "\\\"")}\"";
            string fc = $"-filter_complex \"[0:v]{videoFilterExpr}[vout];[1:a]volume={micVolStr},aresample=async=1000:min_hard_comp=0.100:first_pts=0[aout]\" -map \"[vout]\" -map \"[aout]\"";
            return (inputs, fc, null);
        }

        string silentIn = "-f lavfi -i anullsrc=channel_layout=stereo:sample_rate=48000";
        string silentMap = $"-filter_complex \"[0:v]{videoFilterExpr}[vout]\" -map \"[vout]\" -map 1:a";
        return (silentIn, silentMap, null);
    }

    /// <summary>
    /// Computes the exact FFmpeg video filter + output dimensions for 16:9, 21:9 Ultrawide, or 9:16 Vertical
    /// without stretching or distorting gameplay on ultrawide monitors (e.g. 3440x1440).
    /// </summary>
    private static (string VideoFilter, int OutW, int OutH) BuildVideoFilterForAspect(
        string? resolution,
        string? aspectRatio,
        bool isHighQualityRecord,
        bool ultrawideLetterbox16x9 = false)
    {
        var aspect = (aspectRatio ?? "16:9").Trim();
        var scaleAlgo = isHighQualityRecord ? "lanczos" : "fast_bilinear";

        if (aspect == "9:16")
        {
            int vw = isHighQualityRecord ? 1080 : 720;
            int vh = isHighQualityRecord ? 1920 : 1280;
            return ($"crop=ih*9/16:ih,scale={vw}:{vh}:flags=lanczos,setsar=1", vw, vh);
        }

        var (w, h) = ResolveOutputResolution(resolution);
        var (mw, mh) = GetPrimaryMonitorResolution();

        // Explicit Ultrawide -> Standard 16:9 YouTube/Twitch/Kick conversion with black letterbox bars (ZERO squashing/stretching!)
        if (ultrawideLetterbox16x9)
        {
            double curRatio = (double)w / Math.Max(1, h);
            if (curRatio >= 2.0 || string.Equals(resolution, "native", StringComparison.OrdinalIgnoreCase))
            {
                // Pick clean standard 16:9 frame matching user's chosen height (e.g. 1440 -> 2560x1440, 1080 -> 1920x1080)
                if (h >= 2160) { w = 3840; h = 2160; }
                else if (h >= 1440) { w = 2560; h = 1440; }
                else if (h >= 1080) { w = 1920; h = 1080; }
                else if (h >= 900) { w = 1600; h = 900; }
                else { w = 1280; h = 720; }
            }
            return ($"scale={w}:{h}:flags={scaleAlgo}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2:black,setsar=1", w, h);
        }

        if (aspect == "21:9")
        {
            // Keep true 21:9 ultrawide aspect (if user selected a 16:9 preset height like 1080 or 1440, widen cleanly to 21:9)
            double curRatio = (double)w / Math.Max(1, h);
            if (curRatio < 2.05)
            {
                w = ((int)Math.Round(h * (21.0 / 9.0))) & ~1;
                w = Math.Clamp(w, 1280, 3840);
            }
            if (w == mw && h == mh)
                return ("format=yuv420p,setsar=1", w, h);
            return ($"scale={w}:{h}:flags={scaleAlgo}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2:black,setsar=1", w, h);
        }

        // Standard 16:9 (preserves aspect cleanly with black letterbox padding if capturing a 21:9 monitor into 16:9)
        double monRatio = (double)mw / Math.Max(1, mh);
        if (monRatio >= 2.05 && (((double)w / Math.Max(1, h)) >= 2.0 || string.Equals(resolution, "native", StringComparison.OrdinalIgnoreCase)))
        {
            // User explicitly asked for 16:9 output while on a 21:9 monitor -> true 16:9 canvas with black bars (no squashing!)
            w = ((int)Math.Round(h * (16.0 / 9.0))) & ~1;
            w = Math.Clamp(w, 854, 3840);
        }
        if (w == mw && h == mh)
            return ("format=yuv420p,setsar=1", w, h);
        return ($"scale={w}:{h}:flags={scaleAlgo}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2:black,setsar=1", w, h);
    }

    public bool IsLive => _stats.IsLive;
    public List<string> ActivePlatformIds => _stats.ActivePlatformIds.ToList();

    public LiveMetadataDto BuildLiveMetadata(string? runningGameName, SystemInfoDto? sysInfo = null)
    {
        var game = string.IsNullOrWhiteSpace(runningGameName) ? "LumeStation PC Console" : runningGameName.Trim();
        var tpl = string.IsNullOrWhiteSpace(_config.LiveTitleTemplate)
            ? "{jogo} | Ao vivo no LumeStation!"
            : _config.LiveTitleTemplate.Trim();

        string title = tpl.Contains("{jogo}", StringComparison.OrdinalIgnoreCase)
            ? Regex.Replace(tpl, @"\{jogo\}", game, RegexOptions.IgnoreCase)
            : $"{game} — {tpl}";
        if (title.Length > 100) title = title[..97] + "...";

        var sb = new StringBuilder();
        sb.AppendLine($"🎮 Jogando: {game}");

        if (_config.IncludeSpecsInDescription && sysInfo != null)
        {
            sb.AppendLine();
            sb.AppendLine("🖥 Configuração do PC:");
            if (!string.IsNullOrWhiteSpace(sysInfo.Cpu)) sb.AppendLine($"• CPU: {sysInfo.Cpu}");
            if (!string.IsNullOrWhiteSpace(sysInfo.Gpu)) sb.AppendLine($"• GPU: {sysInfo.Gpu}");
            if (sysInfo.RamGb > 0) sb.AppendLine($"• RAM: {sysInfo.RamGb} GB");
            if (!string.IsNullOrWhiteSpace(sysInfo.Os)) sb.AppendLine($"• Sistema: {sysInfo.Os}");
        }

        if (!string.IsNullOrWhiteSpace(_config.CustomDescriptionExtra))
        {
            sb.AppendLine();
            sb.AppendLine(_config.CustomDescriptionExtra.Trim());
        }

        sb.AppendLine();
        sb.AppendLine("🚀 Transmissão feita com LumeStation");
        sb.Append("🔗 GitHub do Projeto: https://github.com/Pegazuswarri0R/LumeStation");

        return new LiveMetadataDto
        {
            GameName = game,
            Title = title,
            Description = sb.ToString()
        };
    }

    public async Task<(bool Ok, string Message)> StartConsoleStreamAsync(BroadcastConfigDto? overrideConfig = null)
    {
        if (overrideConfig != null) SaveConfig(overrideConfig);

        var targets = ResolveEffectiveStreamTargets(_config);
        if (targets.Count == 0)
        {
            return _config.MultistreamEnabled
                ? (false, "No Multistream, selecione ao menos 1 plataforma que já tenha Chave de Transmissão salva.")
                : (false, "Cole ou capture a Chave de Transmissão (Stream Key) da sua plataforma antes de iniciar a live.");
        }

        var rtmpUrl = targets[0].Url;
        if (string.IsNullOrWhiteSpace(rtmpUrl))
            return (false, "Servidor RTMP inválido. Verifique a URL do servidor e a chave.");

        var capMode = (_config.CaptureEngine ?? "obs").Trim().ToLowerInvariant();
        if (capMode == "obs")
            return await StartObsManagedStreamAsync(targets);

        var ffmpeg = FindFfmpegPath();
        if (ffmpeg == null)
            return (false, "Motor FFmpeg não instalado. Autorize a instalação ou selecione o Motor Estúdio OBS Zero-Copy.");

        await StopConsoleStreamAsync();

        var encChoice = ResolveEncoderChoice(_config.Encoder);
        int fps = Math.Clamp(_config.Fps, 24, 120);
        int kbps = Math.Clamp(_config.BitrateKbps, 1200, 20000);
        int gop = fps * 2;
        var quality = (_config.OutputQuality ?? "high").ToLowerInvariant();
        var aspect = string.IsNullOrWhiteSpace(_config.AspectRatio)
            ? (_config.VerticalMode ? "9:16" : "16:9")
            : _config.AspectRatio;

        var (vf, w, h) = BuildVideoFilterForAspect(
            _config.Resolution, aspect, isHighQualityRecord: false, ultrawideLetterbox16x9: _config.UltrawideTo16x9Letterbox);
        if (capMode is not ("wgc" or "dxgi" or "gdi")) capMode = "wgc";
        return await StartConsoleStreamInternalAsync(
            ffmpeg, targets, encChoice, quality, fps, kbps, gop, vf, w, h, aspect == "9:16",
            captureMode: capMode, allowSoftwareFallback: encChoice != "x264");
    }

    public static List<(string Platform, string DisplayName, string Url)> ResolveEffectiveStreamTargets(BroadcastConfigDto cfg)
    {
        var list = new List<(string Platform, string DisplayName, string Url)>();

        if (cfg.MultistreamEnabled && cfg.MultistreamTargets is { Count: > 0 })
        {
            foreach (var rawPlat in cfg.MultistreamTargets.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var p = (rawPlat ?? "").Trim().ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(p)) continue;

                string key = "";
                if (cfg.PlatformStreamKeys != null && cfg.PlatformStreamKeys.TryGetValue(p, out var sk) && !string.IsNullOrWhiteSpace(sk))
                    key = sk.Trim();
                else if (p.Equals(cfg.Platform, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(cfg.StreamKey))
                    key = cfg.StreamKey.Trim();

                string customUrl = "";
                if (cfg.PlatformServerUrls != null && cfg.PlatformServerUrls.TryGetValue(p, out var su) && !string.IsNullOrWhiteSpace(su))
                    customUrl = su.Trim();
                else if (p.Equals(cfg.Platform, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(cfg.CustomServerUrl))
                    customUrl = cfg.CustomServerUrl.Trim();

                if (string.IsNullOrWhiteSpace(key) && p != "custom") continue;
                var baseSrv = GetPlatformBaseServer(p, customUrl);
                if (string.IsNullOrWhiteSpace(baseSrv)) continue;
                var full = string.IsNullOrWhiteSpace(key)
                    ? baseSrv
                    : (baseSrv.EndsWith('/') ? baseSrv + key : $"{baseSrv}/{key}");
                list.Add((p, PlatformDisplayName(p), full));
            }
            if (list.Count > 0) return list;
        }

        // Single platform mode
        if (!string.IsNullOrWhiteSpace(cfg.StreamKey) || cfg.Platform.Equals("custom", StringComparison.OrdinalIgnoreCase))
        {
            var url = BuildRtmpDestination(cfg);
            if (!string.IsNullOrWhiteSpace(url))
                list.Add((cfg.Platform, PlatformDisplayName(cfg.Platform), url));
        }
        return list;
    }

    private (bool Ok, string Message) StartMultistreamRelay(List<(string Platform, string DisplayName, string Url)> targets)
    {
        StopMultistreamRelay();
        var ffmpeg = FindFfmpegPath();
        if (ffmpeg == null)
            return (false, "Para Multistream simultâneo (2+ plataformas), instale o motor auxiliar FFmpeg em Transmitir → Live (leva 5 segundos, 0% de GPU extra).");

        try
        {
            var teeParts = targets.Select(t => $"[f=flv:flvflags=no_duration_filesize:onfail=ignore]{t.Url}");
            var teeSpec = string.Join("|", teeParts);
            var args = $"-hide_banner -loglevel warning -listen 1 -f flv -i rtmp://127.0.0.1:19360/live/lume -c copy -map 0 -f tee \"{teeSpec}\"";
            var proc = StartFfmpegHidden(ffmpeg, args);
            if (proc == null)
                return (false, "Não foi possível iniciar o relay local de Multistream.");
            // Drain stderr asynchronously so long multistreams never block on pipe buffer
            _ = Task.Run(async () =>
            {
                try
                {
                    while (await proc.StandardError.ReadLineAsync() is { } line)
                    {
                        if (line.Contains("error", StringComparison.OrdinalIgnoreCase))
                            _stats.LastError = line;
                    }
                }
                catch { }
            });
            lock (_relayLock) { _relayProc = proc; }
            return (true, "Relay Multistream pronto");
        }
        catch (Exception ex)
        {
            return (false, $"Erro no relay Multistream: {ex.Message}");
        }
    }

    private void StopMultistreamRelay()
    {
        Process? p;
        lock (_relayLock)
        {
            p = _relayProc;
            _relayProc = null;
        }
        if (p != null)
        {
            try
            {
                if (!p.HasExited)
                {
                    try { p.StandardInput.Write("q"); p.StandardInput.Flush(); } catch { }
                    if (!p.WaitForExit(1500)) p.Kill(true);
                }
            }
            catch { }
            finally { try { p.Dispose(); } catch { } }
        }
    }

    private async Task<(bool Ok, string Message)> StartConsoleStreamInternalAsync(
        string ffmpeg, List<(string Platform, string DisplayName, string Url)> targets, string encChoice, string quality, int fps, int kbps, int gop,
        string vf, int w, int h, bool cropVertical, string captureMode, bool allowSoftwareFallback)
    {
        string videoArgs = BuildLiveVideoEncoderArgs(encChoice, quality, kbps, gop);
        WgcScreenCapture? wgc = null;
        string actualMode = captureMode;

        // Windows.Graphics.Capture (CreateForMonitor) fails with 0x80070057 in Console OS Shell Mode (no explorer.exe).
        // Automatically use DXGI Desktop Duplication (ddagrab) which talks directly to the GPU without Explorer!
        if (actualMode == "wgc" && !ConsoleOsService.IsDesktopShellRunning())
            actualMode = "dxgi";

        if (actualMode == "wgc")
        {
            wgc = new WgcScreenCapture(w, h, fps, cropToFill: cropVertical);
            if (!wgc.Start())
            {
                wgc.Dispose();
                wgc = null;
                actualMode = "gdi";
            }
        }

        string effectiveVf = actualMode switch
        {
            "wgc" => "setsar=1",
            "dxgi" => $"hwdownload,format=bgra,{vf}",
            _ => vf
        };

        var (audioInputs, filterAndMap, loopback) = BuildAudioPipeline(
            _config.AudioMode, _config.AudioDevice, _config.SystemAudioVolume, _config.MicVolume, effectiveVf);

        string captureInput = actualMode switch
        {
            "wgc" => $"-f rawvideo -pix_fmt nv12 -s {w}x{h} -r {fps} -i \"{wgc!.PipePath}\"",
            "dxgi" => $"-init_hw_device d3d11va=d3d -filter_hw_device d3d -f lavfi -i \"ddagrab=framerate={fps}:draw_mouse=1:output_fmt=bgra:dup_frames=1\"",
            _ => $"-probesize 42M -f gdigrab -framerate {fps} -draw_mouse 1 -i desktop"
        };

        bool isMulti = targets.Count >= 2;
        string outputClause = isMulti
            ? $"-flags +global_header -max_muxing_queue_size 2048 -f tee \"{string.Join("|", targets.Select(t => $"[f=flv:flvflags=no_duration_filesize:onfail=ignore]{t.Url}"))}\""
            : $"-max_muxing_queue_size 2048 -flvflags no_duration_filesize -f flv \"{targets[0].Url}\"";

        string args =
            $"-hide_banner -loglevel warning -stats " +
            $"{captureInput} " +
            $"{audioInputs} " +
            $"{filterAndMap} " +
            $"{videoArgs} " +
            $"-fps_mode cfr -r {fps} " +
            $"-c:a aac -b:a 160k -ar 48000 " +
            outputClause;

        try
        {
            var proc = StartFfmpegHidden(ffmpeg, args);
            if (proc == null)
            {
                loopback?.Dispose();
                wgc?.Dispose();
                return (false, "Falha ao iniciar o processo FFmpeg.");
            }

            lock (_procLock)
            {
                _ffmpegProc = proc;
                _liveLoopback = loopback;
                _liveWgc = wgc;
                _streamStartedAt = DateTimeOffset.UtcNow;
            }

            string capTag = actualMode switch { "wgc" => "WGC GPU 60fps", "dxgi" => "DXGI GPU", _ => "GDI" };
            string platNames = string.Join(" + ", targets.Select(t => t.DisplayName));
            _stats.IsLive = true;
            _stats.Mode = "console";
            _stats.Platform = isMulti ? "multistream" : targets[0].Platform;
            _stats.ActivePlatforms = targets.Select(t => t.DisplayName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _stats.ActivePlatformIds = targets.Select(t => t.Platform).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _stats.EncoderUsed = $"{encChoice.ToUpperInvariant()} · {capTag}" + (isMulti ? " Multistream" : "");
            _stats.LastError = null;
            _stats.StatusText = $"AO VIVO em {platNames} ({w}x{h}@{fps} · {encChoice.ToUpperInvariant()} · {capTag})";
            OnStatsChanged?.Invoke(_stats);

            var monitorTask = Task.Run(() => MonitorFfmpegProcessAsync(proc, isRecording: false));

            await Task.Delay(1400);
            if (proc.HasExited)
            {
                await Task.WhenAny(monitorTask, Task.Delay(700));
                loopback?.Dispose();
                wgc?.Dispose();
                var err = _stats.LastError;
                if (actualMode == "dxgi" && IsDdaGrabError(err))
                {
                    return await StartConsoleStreamInternalAsync(
                        ffmpeg, targets, encChoice, quality, fps, kbps, gop, vf, w, h, cropVertical,
                        captureMode: "gdi", allowSoftwareFallback: allowSoftwareFallback);
                }
                if (allowSoftwareFallback && IsHardwareEncoderError(err))
                {
                    return await StartConsoleStreamInternalAsync(
                        ffmpeg, targets, "x264", quality, fps, kbps, gop, vf, w, h, cropVertical,
                        captureMode: actualMode, allowSoftwareFallback: false);
                }
                return (false, err ?? "A transmissão foi encerrada imediatamente. Verifique sua Chave de Transmissão e conexão.");
            }

            return (true, $"Transmissão iniciada em {platNames} ({w}x{h}@{fps}fps · {encChoice.ToUpperInvariant()} · {capTag})!");
        }
        catch (Exception ex)
        {
            loopback?.Dispose();
            wgc?.Dispose();
            return (false, $"Erro ao iniciar live: {ex.Message}");
        }
    }

    public async Task<(bool Ok, string Message)> StopConsoleStreamAsync()
    {
        if (_liveUsingObs)
            return await StopObsManagedStreamAsync();

        Process? proc;
        WasapiLoopbackCapture? lb;
        WgcScreenCapture? wgc;
        lock (_procLock)
        {
            proc = _ffmpegProc;
            _ffmpegProc = null;
            lb = _liveLoopback;
            _liveLoopback = null;
            wgc = _liveWgc;
            _liveWgc = null;
        }

        await StopFfmpegGracefullyAsync(proc, lb, wgc);

        _stats.IsLive = false;
        _stats.ActivePlatforms = new();
        _stats.ActivePlatformIds = new();
        _stats.ElapsedSeconds = 0;
        _stats.StatusText = _stats.IsRecording ? "Gravando localmente (Qualidade Máxima)" : "Transmissão encerrada";
        OnStatsChanged?.Invoke(_stats);
        return (true, "Transmissão encerrada.");
    }

    // ═══════════════════════ LOCAL MAXIMUM-QUALITY RECORDING ENGINE ═══════════════════════

    public async Task<(bool Ok, string Message, string? FilePath)> StartLocalRecordingAsync(BroadcastConfigDto? overrideConfig = null)
    {
        if (overrideConfig != null) SaveConfig(overrideConfig);

        var capMode = (_config.RecCaptureEngine ?? "obs").Trim().ToLowerInvariant();
        if (capMode == "obs")
            return await StartObsManagedRecordingAsync();

        var ffmpeg = FindFfmpegPath();
        if (ffmpeg == null)
            return (false, "Motor FFmpeg não instalado. Autorize a instalação ou selecione o Motor Estúdio OBS Zero-Copy.", null);

        await StopLocalRecordingAsync();

        var dir = GetEffectiveRecordingDir();
        Directory.CreateDirectory(dir);
        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        var outFile = Path.Combine(dir, $"LumeStation_{stamp}.mp4");

        var encChoice = ResolveEncoderChoice(_config.RecEncoder);
        int fps = Math.Clamp(_config.RecFps > 0 ? _config.RecFps : 60, 24, 120);
        int gop = fps * 2;
        var recAspect = string.IsNullOrWhiteSpace(_config.RecAspectRatio) || _config.RecAspectRatio == "auto"
            ? GetDefaultMonitorAspect()
            : _config.RecAspectRatio;

        var (vf, w, h) = BuildVideoFilterForAspect(_config.RecResolution, recAspect, isHighQualityRecord: true);
        if (capMode is not ("wgc" or "dxgi" or "gdi")) capMode = "wgc";
        return await StartLocalRecordingInternalAsync(
            ffmpeg, outFile, encChoice, fps, gop, vf, w, h, recAspect == "9:16",
            captureMode: capMode, allowSoftwareFallback: encChoice != "x264");
    }

    private async Task<(bool Ok, string Message, string? FilePath)> StartLocalRecordingInternalAsync(
        string ffmpeg, string outFile, string encChoice, int fps, int gop,
        string vf, int w, int h, bool cropVertical, string captureMode, bool allowSoftwareFallback)
    {
        // Maximum quality GPU CQP / CRF capture (near-lossless visual fidelity for later HandBrake compression!)
        string videoArgs = BuildMaxQualityRecordEncoderArgs(encChoice, _config.RecordingQuality, gop);
        WgcScreenCapture? wgc = null;
        string actualMode = captureMode;

        if (actualMode == "wgc" && !ConsoleOsService.IsDesktopShellRunning())
            actualMode = "dxgi";

        if (actualMode == "wgc")
        {
            wgc = new WgcScreenCapture(w, h, fps, cropToFill: cropVertical);
            if (!wgc.Start())
            {
                wgc.Dispose();
                wgc = null;
                actualMode = "gdi";
            }
        }

        string effectiveVf = actualMode switch
        {
            "wgc" => "setsar=1",
            "dxgi" => $"hwdownload,format=bgra,{vf}",
            _ => vf
        };

        var (audioInputs, filterAndMap, loopback) = BuildAudioPipeline(
            _config.RecAudioMode, _config.RecAudioDevice, _config.RecSystemAudioVolume, _config.RecMicVolume, effectiveVf);

        string captureInput = actualMode switch
        {
            "wgc" => $"-f rawvideo -pix_fmt nv12 -s {w}x{h} -r {fps} -i \"{wgc!.PipePath}\"",
            "dxgi" => $"-init_hw_device d3d11va=d3d -filter_hw_device d3d -f lavfi -i \"ddagrab=framerate={fps}:draw_mouse=1:output_fmt=bgra:dup_frames=1\"",
            _ => $"-probesize 42M -f gdigrab -framerate {fps} -draw_mouse 1 -i desktop"
        };

        string args =
            $"-y -hide_banner -loglevel warning -stats " +
            $"{captureInput} " +
            $"{audioInputs} " +
            $"{filterAndMap} " +
            $"{videoArgs} " +
            $"-fps_mode cfr -r {fps} " +
            $"-c:a aac -b:a 256k -ar 48000 " +
            $"-max_muxing_queue_size 2048 -movflags +frag_keyframe+empty_moov+faststart " +
            $"\"{outFile}\"";

        try
        {
            var proc = StartFfmpegHidden(ffmpeg, args);
            if (proc == null)
            {
                loopback?.Dispose();
                wgc?.Dispose();
                return (false, "Falha ao iniciar o gravador FFmpeg.", null);
            }

            lock (_recLock)
            {
                _recProc = proc;
                _recLoopback = loopback;
                _recWgc = wgc;
                _recStartedAt = DateTimeOffset.UtcNow;
                _recCurrentFile = outFile;
            }

            string capTag = actualMode switch { "wgc" => "WGC GPU 60fps", "dxgi" => "DXGI GPU", _ => "GDI" };
            _stats.IsRecording = true;
            _stats.RecordingFilePath = outFile;
            _stats.RecordingElapsedSeconds = 0;
            _stats.EncoderUsed = $"{encChoice.ToUpperInvariant()} · {capTag}";
            _stats.LastError = null;
            if (!_stats.IsLive)
                _stats.StatusText = $"⏺ Gravando ({w}x{h}@{fps}fps · Máxima Qualidade · {encChoice.ToUpperInvariant()} · {capTag})";
            OnStatsChanged?.Invoke(_stats);

            var monitorTask = Task.Run(() => MonitorFfmpegProcessAsync(proc, isRecording: true));

            await Task.Delay(1100);
            if (proc.HasExited)
            {
                await Task.WhenAny(monitorTask, Task.Delay(700));
                loopback?.Dispose();
                wgc?.Dispose();
                var err = _stats.LastError;
                if (actualMode == "dxgi" && IsDdaGrabError(err))
                {
                    return await StartLocalRecordingInternalAsync(
                        ffmpeg, outFile, encChoice, fps, gop, vf, w, h, cropVertical,
                        captureMode: "gdi", allowSoftwareFallback: allowSoftwareFallback);
                }
                if (allowSoftwareFallback && IsHardwareEncoderError(err))
                {
                    return await StartLocalRecordingInternalAsync(
                        ffmpeg, outFile, "x264", fps, gop, vf, w, h, cropVertical,
                        captureMode: actualMode, allowSoftwareFallback: false);
                }
                return (false, err ?? "A gravação foi encerrada inesperadamente. Verifique a pasta e o encoder.", null);
            }

            return (true, $"Gravação iniciada em qualidade máxima ({w}x{h}@{fps}fps · {encChoice.ToUpperInvariant()} · {capTag})!", outFile);
        }
        catch (Exception ex)
        {
            loopback?.Dispose();
            wgc?.Dispose();
            return (false, $"Erro ao gravar: {ex.Message}", null);
        }
    }

    public async Task<(bool Ok, string Message, string? SavedFile)> StopLocalRecordingAsync()
    {
        if (_recUsingObs)
            return await StopObsManagedRecordingAsync();

        Process? proc;
        WasapiLoopbackCapture? lb;
        WgcScreenCapture? wgc;
        string? saved;
        lock (_recLock)
        {
            proc = _recProc;
            _recProc = null;
            lb = _recLoopback;
            _recLoopback = null;
            wgc = _recWgc;
            _recWgc = null;
            saved = _recCurrentFile;
            _recCurrentFile = null;
        }

        await StopFfmpegGracefullyAsync(proc, lb, wgc);

        _stats.IsRecording = false;
        _stats.RecordingElapsedSeconds = 0;
        if (!_stats.IsLive)
            _stats.StatusText = saved != null ? $"Gravação salva: {Path.GetFileName(saved)}" : "Pronto para transmitir";
        OnStatsChanged?.Invoke(_stats);
        return (true, saved != null ? $"Vídeo salvo em: {saved}" : "Gravação parada.", saved);
    }

    // ═══════════════════════ HANDBRAKE CLI — CONSENT-GATED INSTALL & VIDEO COMPRESSION ═══════════════════════

    public string? FindHandBrakePath()
    {
        var local = Path.Combine(_store.ToolsDir, "handbrake", "HandBrakeCLI.exe");
        if (File.Exists(local)) return local;

        string[] common =
        {
            @"C:\Program Files\HandBrake\HandBrakeCLI.exe",
            @"C:\Program Files (x86)\HandBrake\HandBrakeCLI.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "HandBrake", "HandBrakeCLI.exe")
        };
        var hit = common.FirstOrDefault(File.Exists);
        if (hit != null) return hit;

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), "HandBrakeCLI.exe");
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return null;
    }

    public async Task<(bool Ok, string Message)> InstallHandBrakeAsync(CancellationToken ct = default)
    {
        try
        {
            var existing = FindHandBrakePath();
            if (existing != null) return (true, $"HandBrakeCLI já disponível em {existing}.");

            OnInstallProgress?.Invoke("handbrake", 8, "Consultando versão oficial mais recente do HandBrakeCLI no GitHub...");
            using var resp = await Http.GetAsync("https://api.github.com/repos/HandBrake/HandBrake/releases/latest", ct);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));

            string url = "";
            if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var dl = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                    if (name.StartsWith("HandBrakeCLI", StringComparison.OrdinalIgnoreCase) &&
                        name.Contains("win-x86_64", StringComparison.OrdinalIgnoreCase) &&
                        name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        url = dl;
                        break;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(url))
                return (false, "Não foi possível localizar o pacote oficial HandBrakeCLI win-x86_64 no GitHub.");

            var targetDir = Path.Combine(_store.ToolsDir, "handbrake");
            Directory.CreateDirectory(targetDir);
            var targetExe = Path.Combine(targetDir, "HandBrakeCLI.exe");
            var zipPath = Path.Combine(Path.GetTempPath(), "LumeStation-Installers", "HandBrakeCLI-win-x86_64.zip");
            Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);

            await DownloadWithProgressAsync(url, zipPath, (pct, mbDone, mbTotal) =>
            {
                int mapped = 12 + (int)Math.Round(pct * 0.72);
                var sz = mbTotal > 0 ? $"{mbDone:0.0} / {mbTotal:0.0} MB" : $"{mbDone:0.0} MB";
                OnInstallProgress?.Invoke("handbrake", mapped, $"Baixando HandBrakeCLI oficial... {sz}");
            }, ct);

            OnInstallProgress?.Invoke("handbrake", 88, "Extraindo HandBrakeCLI.exe para Data\\tools\\handbrake...");
            await Task.Run(() =>
            {
                using var archive = ZipFile.OpenRead(zipPath);
                var entry = archive.Entries.FirstOrDefault(e =>
                    e.Name.Equals("HandBrakeCLI.exe", StringComparison.OrdinalIgnoreCase));
                if (entry == null) throw new FileNotFoundException("HandBrakeCLI.exe não encontrado no zip.");
                entry.ExtractToFile(targetExe, overwrite: true);
            }, ct);

            try { File.Delete(zipPath); } catch { }
            OnInstallProgress?.Invoke("handbrake", 100, "HandBrakeCLI instalado com sucesso!");
            return (true, "HandBrakeCLI oficial instalado e pronto para comprimir suas gravações!");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao instalar HandBrakeCLI: {ex.Message}");
        }
    }

    public async Task<(bool Ok, string Message, HandBrakeProgressDto Result)> ConvertVideoWithHandBrakeAsync(
        string inputPath,
        string? preset = null,
        int? rf = null,
        CancellationToken ct = default)
    {
        var hb = FindHandBrakePath();
        if (hb == null)
        {
            var err = new HandBrakeProgressDto { Done = true, Ok = false, StatusText = "HandBrakeCLI não instalado." };
            return (false, "HandBrake não instalado. Autorize a instalação oficial do HandBrakeCLI primeiro.", err);
        }

        if (string.IsNullOrWhiteSpace(inputPath) || !File.Exists(inputPath))
        {
            var err = new HandBrakeProgressDto { Done = true, Ok = false, StatusText = "Arquivo de vídeo não encontrado." };
            return (false, "Arquivo de vídeo não encontrado.", err);
        }

        CancelHandBrake();

        var dir = Path.GetDirectoryName(inputPath)!;
        var baseName = Path.GetFileNameWithoutExtension(inputPath);
        var outPath = Path.Combine(dir, $"{baseName}_compacto.mp4");
        double inMb = Math.Round(new FileInfo(inputPath).Length / 1048576.0, 1);

        var diag = _remote.BuildQuickDiag();
        var pr = (preset ?? _config.HandBrakePreset ?? "hevc_gpu").ToLowerInvariant();
        int qualityRf = Math.Clamp(rf ?? _config.HandBrakeRf, 16, 32);

        string hbEncoder = pr switch
        {
            "av1_gpu" => diag.GpuVendor switch
            {
                "nvidia" when diag.SupportsAv1 => "nvenc_av1",
                "amd" when diag.SupportsAv1 => "vce_av1",
                "intel" when diag.SupportsAv1 => "qsv_av1",
                _ => "svt_av1"
            },
            "h264_compat" => diag.GpuVendor switch
            {
                "nvidia" => "nvenc_h264",
                "amd" => "vce_h264",
                "intel" => "qsv_h264",
                _ => "x264"
            },
            _ => diag.GpuVendor switch // hevc_gpu (best size/quality ratio!)
            {
                "nvidia" => "nvenc_h265",
                "amd" => "vce_h265",
                "intel" => "qsv_h265",
                _ => "x265"
            }
        };

        string args =
            $"-i \"{inputPath}\" -o \"{outPath}\" " +
            $"--format av_mp4 --optimize " +
            $"-e {hbEncoder} -q {qualityRf} " +
            $"-E av_aac -B 160 --mixdown stereo";

        var progress = new HandBrakeProgressDto
        {
            Running = true,
            InputPath = inputPath,
            OutputPath = outPath,
            InputMb = inMb,
            StatusText = $"Comprimindo ({hbEncoder}, RF {qualityRf})..."
        };
        OnHandBrakeProgress?.Invoke(progress);

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = hb,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            var proc = Process.Start(psi);
            if (proc == null)
                return (false, "Falha ao iniciar HandBrakeCLI.", progress);

            lock (_hbLock) _hbProc = proc;

            // Drain stderr asynchronously so buffer never deadlocks
            _ = Task.Run(async () =>
            {
                try { await proc.StandardError.ReadToEndAsync(); } catch { }
            }, ct);

            var buf = new char[512];
            var sb = new StringBuilder();
            var lastEmit = DateTimeOffset.MinValue;
            while (!proc.HasExited && !ct.IsCancellationRequested)
            {
                int n = await proc.StandardOutput.ReadAsync(buf, 0, buf.Length);
                if (n <= 0) break;
                sb.Append(buf, 0, n);
                var txt = sb.ToString();
                if (txt.Contains('\r') || txt.Contains('\n'))
                {
                    var lines = txt.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    sb.Clear();
                    foreach (var line in lines)
                    {
                        var m = Regex.Match(line, @"(\d+(?:\.\d+)?)\s*%");
                        if (m.Success && double.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out var pct))
                        {
                            var now = DateTimeOffset.UtcNow;
                            if ((now - lastEmit).TotalMilliseconds >= 500 || pct >= 99.5)
                            {
                                lastEmit = now;
                                var etaM = Regex.Match(line, @"ETA\s+([0-9hms]+)");
                                progress.Percent = Math.Clamp(Math.Round(pct, 1), 0, 100);
                                progress.Eta = etaM.Success ? etaM.Groups[1].Value : "";
                                progress.StatusText = $"Comprimindo {Path.GetFileName(inputPath)} ({hbEncoder}) · {progress.Percent:0.0}%{(string.IsNullOrEmpty(progress.Eta) ? "" : $" · ETA {progress.Eta}")}";
                                OnHandBrakeProgress?.Invoke(progress);
                            }
                        }
                    }
                }
            }

            await proc.WaitForExitAsync(ct);
            lock (_hbLock) { if (_hbProc == proc) _hbProc = null; }

            if (proc.ExitCode == 0 && File.Exists(outPath))
            {
                double outMb = Math.Round(new FileInfo(outPath).Length / 1048576.0, 1);
                double savedPct = inMb > 0 ? Math.Round((1.0 - (outMb / inMb)) * 100.0, 1) : 0;
                progress.Running = false;
                progress.Done = true;
                progress.Ok = true;
                progress.Percent = 100;
                progress.OutputMb = outMb;
                progress.SavedPercent = savedPct;
                progress.StatusText = $"Concluído! {inMb:0.0} MB → {outMb:0.0} MB (economia de {savedPct:0.0}%)";
                OnHandBrakeProgress?.Invoke(progress);
                return (true, progress.StatusText, progress);
            }

            progress.Running = false;
            progress.Done = true;
            progress.Ok = false;
            progress.StatusText = "A compressão foi cancelada ou encontrou um erro no encoder.";
            OnHandBrakeProgress?.Invoke(progress);
            return (false, progress.StatusText, progress);
        }
        catch (Exception ex)
        {
            progress.Running = false;
            progress.Done = true;
            progress.Ok = false;
            progress.StatusText = $"Erro no HandBrake: {ex.Message}";
            OnHandBrakeProgress?.Invoke(progress);
            return (false, progress.StatusText, progress);
        }
    }

    public void CancelHandBrake()
    {
        Process? p;
        lock (_hbLock)
        {
            p = _hbProc;
            _hbProc = null;
        }
        if (p != null)
        {
            try { if (!p.HasExited) p.Kill(true); } catch { }
            finally { p.Dispose(); }
        }
    }

    // ═══════════════════════ PROCESS MONITORING & ENCODER HELPERS ═══════════════════════

    private static bool IsDdaGrabError(string? err)
    {
        if (string.IsNullOrWhiteSpace(err)) return true; // safe fallback if ddagrab exited immediately
        return err.Contains("ddagrab", StringComparison.OrdinalIgnoreCase)
            || err.Contains("d3d11", StringComparison.OrdinalIgnoreCase)
            || err.Contains("Desktop duplication", StringComparison.OrdinalIgnoreCase)
            || err.Contains("No such filter", StringComparison.OrdinalIgnoreCase)
            || err.Contains("Operation not permitted", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsHardwareEncoderError(string? err)
    {
        if (string.IsNullOrWhiteSpace(err)) return false;
        return err.Contains("nvenc", StringComparison.OrdinalIgnoreCase)
            || err.Contains("amf", StringComparison.OrdinalIgnoreCase)
            || err.Contains("qsv", StringComparison.OrdinalIgnoreCase)
            || err.Contains("cuda", StringComparison.OrdinalIgnoreCase)
            || err.Contains("nvcuda", StringComparison.OrdinalIgnoreCase)
            || err.Contains("Cannot load", StringComparison.OrdinalIgnoreCase)
            || err.Contains("No capable devices", StringComparison.OrdinalIgnoreCase);
    }

    private static Process? StartFfmpegHidden(string ffmpeg, string args)
    {
        var proc = Process.Start(new ProcessStartInfo
        {
            FileName = ffmpeg,
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            RedirectStandardOutput = false,
            StandardErrorEncoding = Encoding.UTF8
        });
        if (proc != null)
        {
            try { proc.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
        }
        return proc;
    }

    private static async Task StopFfmpegGracefullyAsync(Process? proc, WasapiLoopbackCapture? lb, WgcScreenCapture? wgc = null)
    {
        if (proc != null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    try { await proc.StandardInput.WriteAsync("q"); await proc.StandardInput.FlushAsync(); } catch { }
                    try { lb?.Dispose(); } catch { }
                    try { wgc?.Dispose(); } catch { }
                    if (!proc.WaitForExit(3500))
                        proc.Kill(true);
                }
            }
            catch { }
            finally { proc.Dispose(); }
        }
        try { lb?.Dispose(); } catch { }
        try { wgc?.Dispose(); } catch { }
    }

    private async Task MonitorFfmpegProcessAsync(Process proc, bool isRecording)
    {
        string? lastErrLine = null;
        string? lastAnyLine = null;
        var lastPush = DateTimeOffset.MinValue;
        try
        {
            var buf = new char[512];
            var sb = new StringBuilder();
            // Always drain StandardError until EOF (never exit early on proc.HasExited, which loses startup errors!)
            while (true)
            {
                int n = await proc.StandardError.ReadAsync(buf, 0, buf.Length);
                if (n <= 0) break;
                sb.Append(buf, 0, n);
                var text = sb.ToString();
                if (text.Contains('\r') || text.Contains('\n'))
                {
                    var parts = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    bool endsWithBreak = text.EndsWith('\r') || text.EndsWith('\n');
                    sb.Clear();
                    int limit = endsWithBreak ? parts.Length : Math.Max(0, parts.Length - 1);
                    if (!endsWithBreak && parts.Length > 0) sb.Append(parts[^1]);

                    for (int i = 0; i < limit; i++)
                    {
                        ProcessFfmpegStderrLine(parts[i], isRecording, ref lastPush, ref lastErrLine, ref lastAnyLine);
                    }
                }
            }
            if (sb.Length > 0)
            {
                ProcessFfmpegStderrLine(sb.ToString(), isRecording, ref lastPush, ref lastErrLine, ref lastAnyLine);
            }
            try { proc.WaitForExit(1000); } catch { }
            if (lastErrLine == null && proc.HasExited && proc.ExitCode != 0 && !string.IsNullOrWhiteSpace(lastAnyLine))
            {
                lastErrLine = lastAnyLine;
                _stats.LastError = lastErrLine;
            }
        }
        catch { }

        if (isRecording)
        {
            bool wasCur;
            WasapiLoopbackCapture? lb = null;
            WgcScreenCapture? wgc = null;
            lock (_recLock)
            {
                wasCur = _recProc == proc;
                if (wasCur) { _recProc = null; lb = _recLoopback; _recLoopback = null; wgc = _recWgc; _recWgc = null; }
            }
            lb?.Dispose();
            wgc?.Dispose();
            if (wasCur)
            {
                _stats.IsRecording = false;
                if (lastErrLine != null) _stats.LastError = lastErrLine;
                if (!_stats.IsLive)
                    _stats.StatusText = lastErrLine != null ? $"Erro na gravação: {lastErrLine}" : "Gravação finalizada";
                OnStatsChanged?.Invoke(_stats);
            }
        }
        else
        {
            bool wasCur;
            WasapiLoopbackCapture? lb = null;
            WgcScreenCapture? wgc = null;
            lock (_procLock)
            {
                wasCur = _ffmpegProc == proc;
                if (wasCur) { _ffmpegProc = null; lb = _liveLoopback; _liveLoopback = null; wgc = _liveWgc; _liveWgc = null; }
            }
            lb?.Dispose();
            wgc?.Dispose();
            if (wasCur)
            {
                _stats.IsLive = false;
                _stats.LastError = lastErrLine;
                _stats.StatusText = lastErrLine != null ? $"Erro: {lastErrLine}" : "Transmissão finalizada";
                OnStatsChanged?.Invoke(_stats);
            }
        }
    }

    private void ProcessFfmpegStderrLine(
        string rawLine,
        bool isRecording,
        ref DateTimeOffset lastPush,
        ref string? lastErrLine,
        ref string? lastAnyLine)
    {
        var line = rawLine.Trim();
        if (string.IsNullOrWhiteSpace(line)) return;

        if (line.Contains("fps=", StringComparison.OrdinalIgnoreCase))
        {
            var now = DateTimeOffset.UtcNow;
            if ((now - lastPush).TotalMilliseconds >= 1400)
            {
                lastPush = now;
                var fpsM = Regex.Match(line, @"fps=\s*([\d\.]+)");
                var brM = Regex.Match(line, @"bitrate=\s*([\d\.]+)kbits");
                if (fpsM.Success && double.TryParse(fpsM.Groups[1].Value, CultureInfo.InvariantCulture, out var fpsVal))
                    _stats.Fps = Math.Round(fpsVal, 1);
                if (brM.Success && double.TryParse(brM.Groups[1].Value, CultureInfo.InvariantCulture, out var brVal))
                    _stats.BitrateKbps = Math.Round(brVal, 0);
                if (isRecording)
                    _stats.RecordingElapsedSeconds = (long)(now - _recStartedAt).TotalSeconds;
                else
                    _stats.ElapsedSeconds = (long)(now - _streamStartedAt).TotalSeconds;
                OnStatsChanged?.Invoke(_stats);
            }
            return;
        }

        lastAnyLine = line;
        if (line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("invalid", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("cannot", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("unable", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("could not", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("refused", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("denied", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("no such", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("Input/output", StringComparison.OrdinalIgnoreCase))
        {
            lastErrLine = line;
            _stats.LastError = lastErrLine;
        }
    }

    private string ResolveEncoderChoice(string? pref)
    {
        if (!string.IsNullOrWhiteSpace(pref) && !pref.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return pref.ToLowerInvariant();
        var diag = _remote.BuildQuickDiag();
        return diag.GpuVendor switch { "nvidia" => "nvenc", "amd" => "amf", "intel" => "qsv", _ => "x264" };
    }

    private static (int W, int H) ResolveOutputResolution(string? res)
    {
        if (string.IsNullOrWhiteSpace(res) || res.Equals("native", StringComparison.OrdinalIgnoreCase))
            return GetPrimaryMonitorResolution();
        var parts = res.Split('x', 'X');
        if (parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h))
            return (Math.Clamp(w & ~1, 640, 3840), Math.Clamp(h & ~1, 360, 2160));
        return GetPrimaryMonitorResolution();
    }

    private static string BuildLiveVideoEncoderArgs(string enc, string quality, int kbps, int gop)
    {
        return enc switch
        {
            "nvenc" => quality switch
            {
                "ultra" => $"-c:v h264_nvenc -preset p5 -tune ll -rc cbr -rc-lookahead 0 -spatial-aq 1 -b:v {kbps}k -maxrate {kbps}k -bufsize {kbps}k -pix_fmt yuv420p -g {gop}",
                "medium" => $"-c:v h264_nvenc -preset p3 -tune ll -rc cbr -rc-lookahead 0 -b:v {kbps}k -maxrate {kbps}k -bufsize {kbps}k -pix_fmt yuv420p -g {gop}",
                "low" => $"-c:v h264_nvenc -preset p1 -tune ull -rc cbr -rc-lookahead 0 -b:v {kbps}k -maxrate {kbps}k -bufsize {kbps}k -pix_fmt yuv420p -g {gop}",
                _ => $"-c:v h264_nvenc -preset p4 -tune ll -rc cbr -rc-lookahead 0 -spatial-aq 1 -b:v {kbps}k -maxrate {kbps}k -bufsize {kbps}k -pix_fmt yuv420p -g {gop}"
            },
            "amf" => quality switch
            {
                "ultra" => $"-c:v h264_amf -usage ultralowlatency -quality quality -rc cbr -b:v {kbps}k -maxrate {kbps}k -bufsize {kbps}k -pix_fmt yuv420p -g {gop}",
                "low" => $"-c:v h264_amf -usage ultralowlatency -quality speed -rc cbr -b:v {kbps}k -maxrate {kbps}k -bufsize {kbps}k -pix_fmt yuv420p -g {gop}",
                _ => $"-c:v h264_amf -usage ultralowlatency -quality balanced -rc cbr -b:v {kbps}k -maxrate {kbps}k -bufsize {kbps}k -pix_fmt yuv420p -g {gop}"
            },
            "qsv" => quality switch
            {
                "ultra" => $"-c:v h264_qsv -preset slow -b:v {kbps}k -maxrate {kbps}k -bufsize {kbps}k -pix_fmt yuv420p -g {gop}",
                "low" => $"-c:v h264_qsv -preset veryfast -b:v {kbps}k -maxrate {kbps}k -bufsize {kbps}k -pix_fmt yuv420p -g {gop}",
                _ => $"-c:v h264_qsv -preset fast -b:v {kbps}k -maxrate {kbps}k -bufsize {kbps}k -pix_fmt yuv420p -g {gop}"
            },
            _ => quality switch
            {
                "ultra" => $"-c:v libx264 -preset fast -b:v {kbps}k -maxrate {kbps}k -bufsize {kbps}k -pix_fmt yuv420p -g {gop}",
                "medium" => $"-c:v libx264 -preset superfast -tune zerolatency -b:v {kbps}k -maxrate {kbps}k -bufsize {kbps}k -pix_fmt yuv420p -g {gop}",
                "low" => $"-c:v libx264 -preset ultrafast -tune zerolatency -b:v {kbps}k -maxrate {kbps}k -bufsize {kbps}k -pix_fmt yuv420p -g {gop}",
                _ => $"-c:v libx264 -preset veryfast -tune zerolatency -b:v {kbps}k -maxrate {kbps}k -bufsize {kbps}k -pix_fmt yuv420p -g {gop}"
            }
        };
    }

    private static string BuildMaxQualityRecordEncoderArgs(string enc, string? recQuality, int gop)
    {
        int qp = (recQuality ?? "max").ToLowerInvariant() switch
        {
            "lossless_near" => 12,
            "high" => 19,
            _ => 15 // max: visually lossless master recording ready for HandBrake compression
        };

        return enc switch
        {
            "nvenc" => $"-c:v h264_nvenc -preset p6 -tune hq -rc constqp -qp {qp} -pix_fmt yuv420p -g {gop}",
            "amf" => $"-c:v h264_amf -quality quality -rc cqp -qp_i {qp} -qp_p {qp} -pix_fmt yuv420p -g {gop}",
            "qsv" => $"-c:v h264_qsv -preset slow -global_quality {qp} -pix_fmt yuv420p -g {gop}",
            _ => $"-c:v libx264 -preset fast -crf {qp} -pix_fmt yuv420p -g {gop}"
        };
    }

    // ═══════════════════════ MODE 2 & EMBEDDED ZERO-COPY ENGINE (OBS STUDIO PORTABLE + WEBSOCKET v5) ═══════════════════════

    private const int EmbeddedObsWsPort = 4458;

    public string EmbeddedObsDir => Path.Combine(_store.ToolsDir, "obs");

    public bool IsEmbeddedObsInstalled() =>
        File.Exists(Path.Combine(EmbeddedObsDir, "bin", "64bit", "obs64.exe"));

    public string? FindObsPath()
    {
        var embedded = Path.Combine(EmbeddedObsDir, "bin", "64bit", "obs64.exe");
        if (File.Exists(embedded)) return embedded;

        string[] candidates =
        {
            @"C:\Program Files\obs-studio\bin\64bit\obs64.exe",
            @"C:\Program Files (x86)\obs-studio\bin\64bit\obs64.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "obs-studio", "bin", "64bit", "obs64.exe")
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private string GetObsConfigRoot(string? obsExePath = null)
    {
        var exe = obsExePath ?? FindObsPath();
        if (!string.IsNullOrWhiteSpace(exe) &&
            exe.StartsWith(EmbeddedObsDir, StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine(EmbeddedObsDir, "config", "obs-studio");
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "obs-studio");
    }

    private int GetEffectiveObsWsPort(string? obsExePath = null)
    {
        var exe = obsExePath ?? FindObsPath();
        if (!string.IsNullOrWhiteSpace(exe) &&
            exe.StartsWith(EmbeddedObsDir, StringComparison.OrdinalIgnoreCase))
            return EmbeddedObsWsPort;
        return _config.ObsPort > 0 ? _config.ObsPort : 4455;
    }

    public async Task<(bool Ok, string Message)> InstallObsAsync(CancellationToken ct = default)
    {
        try
        {
            if (IsEmbeddedObsInstalled())
            {
                var cfg = await AutoConfigureObsAsync(ct);
                return (true, $"Motor OBS Embutido já instalado! {cfg.Message}");
            }

            OnInstallProgress?.Invoke("obs", 5, "Consultando versão oficial mais recente do OBS Studio Portable no GitHub...");
            using var resp = await Http.GetAsync("https://api.github.com/repos/obsproject/obs-studio/releases/latest", ct);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));

            string url = "";
            string fileName = "OBS-Studio-Windows-x64.zip";
            if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var dl = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                    if (name.Contains("Windows-x64", StringComparison.OrdinalIgnoreCase) &&
                        name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                        !name.Contains("pdb", StringComparison.OrdinalIgnoreCase))
                    {
                        url = dl;
                        fileName = name;
                        break;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(url))
                return (false, "Não foi possível localizar o pacote OBS Studio Portable oficial (.zip) no GitHub.");

            var localZip = Path.Combine(Path.GetTempPath(), "LumeStation-Installers", fileName);
            Directory.CreateDirectory(Path.GetDirectoryName(localZip)!);

            await DownloadWithProgressAsync(url, localZip, (pct, mbDone, mbTotal) =>
            {
                int mapped = 8 + (int)Math.Round(pct * 0.72);
                var sz = mbTotal > 0 ? $"{mbDone:0.0} / {mbTotal:0.0} MB" : $"{mbDone:0.0} MB";
                OnInstallProgress?.Invoke("obs", mapped, $"Baixando Motor OBS Zero-Copy oficial... {sz}");
            }, ct);

            OnInstallProgress?.Invoke("obs", 84, "Extraindo Motor OBS Portable para Data\\tools\\obs...");
            await Task.Run(() =>
            {
                Directory.CreateDirectory(EmbeddedObsDir);
                ZipFile.ExtractToDirectory(localZip, EmbeddedObsDir, overwriteFiles: true);
                File.WriteAllText(Path.Combine(EmbeddedObsDir, "portable_mode.txt"), "LumeStation Embedded Zero-Copy OBS Mode");
            }, ct);

            try { File.Delete(localZip); } catch { }

            OnInstallProgress?.Invoke("obs", 95, "Configurando cenas Zero-Copy GPU, Ultrawide 16:9 e WebSocket...");
            var cfgRes = await AutoConfigureObsAsync(ct);
            OnInstallProgress?.Invoke("obs", 100, "Motor OBS Zero-Copy pronto!");
            return (true, $"Motor Estúdio OBS Zero-Copy instalado em Data\\tools\\obs! {cfgRes.Message}");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao instalar OBS Studio Portable: {ex.Message}");
        }
    }

    public async Task<(bool Ok, string Message)> AutoConfigureObsAsync(CancellationToken ct = default)
    {
        try
        {
            var diag = _remote.BuildQuickDiag();
            var (_, outW, outH) = BuildVideoFilterForAspect(
                _config.Resolution,
                _config.VerticalMode ? "9:16" : _config.AspectRatio,
                isHighQualityRecord: false,
                ultrawideLetterbox16x9: _config.UltrawideTo16x9Letterbox);
            await WriteObsFullConfigAsync(
                outW, outH, Math.Clamp(_config.Fps, 24, 120),
                Math.Clamp(_config.BitrateKbps, 1500, 20000),
                _config.Encoder, _config.RecordingQuality, _config.VerticalMode, diag, ct);

            return (true, $"OBS configurado ({diag.EncoderLabel}, {outW}x{outH}@{_config.Fps}fps, {_config.BitrateKbps} kbps, Cenas Zero-Copy + WebSocket prontos)!");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao configurar perfil do OBS: {ex.Message}");
        }
    }

    private async Task WriteObsFullConfigAsync(
        int outW, int outH, int fps, int kbps, string? encPref, string? recQuality,
        bool cropVertical, RemoteNetworkDiagDto diag, CancellationToken ct)
    {
        var obsExe = FindObsPath();
        bool isEmbedded = !string.IsNullOrWhiteSpace(obsExe) && obsExe.StartsWith(EmbeddedObsDir, StringComparison.OrdinalIgnoreCase);
        var obsRoot = GetObsConfigRoot(obsExe);
        var profileDir = Path.Combine(obsRoot, "basic", "profiles", "LumeStation");
        var scenesDir = Path.Combine(obsRoot, "basic", "scenes");
        var wsDir = Path.Combine(obsRoot, "plugin_config", "obs-websocket");
        Directory.CreateDirectory(profileDir);
        Directory.CreateDirectory(scenesDir);
        Directory.CreateDirectory(wsDir);

        var recDir = GetEffectiveRecordingDir();
        Directory.CreateDirectory(recDir);

        // 1. Suppress all first-run wizards, popups & update checks (and disable preview while minimized to save GPU!)
        // In Console OS Shell Mode (no explorer.exe / Shell_TrayWnd), disable SysTray so Qt never stalls waiting for tray icon.
        bool desktopShellActive = ConsoleOsService.IsDesktopShellRunning();
        string trayVal = desktopShellActive ? "true" : "false";
        if (isEmbedded || !File.Exists(Path.Combine(obsRoot, "user.ini")))
        {
            var userIni = $"""
                [General]
                FirstRun=true
                EnableAutoUpdates=false
                ConfirmOnExit=false
                Pre23Defaults=false
                SysTrayEnabled={trayVal}
                SysTrayWhenStarted={trayVal}
                SysTrayMinimizeToTray={trayVal}

                [BasicWindow]
                PreviewEnabled=false
                """;
            await File.WriteAllTextAsync(Path.Combine(obsRoot, "user.ini"), userIni, Encoding.UTF8, ct);
            await File.WriteAllTextAsync(Path.Combine(obsRoot, "global.ini"), userIni, Encoding.UTF8, ct);
        }

        // 2. Hardware Zero-Copy Encoder selection (NVIDIA NVENC / AMD AMF / Intel QSV / x264)
        var resolvedEnc = ResolveEncoderChoice(encPref);
        string obsEnc = resolvedEnc switch
        {
            "nvenc" => "nvenc",
            "amf" => "amd",
            "qsv" => "qsv",
            _ => "x264"
        };
        string recQualObs = (recQuality ?? "max").ToLowerInvariant() switch
        {
            "lossless_near" => "Lossless",
            "high" => "Small",
            _ => "HQ"
        };
        string presetObs = (_config.OutputQuality ?? "high").ToLowerInvariant() switch
        {
            "ultra" => "p5",
            "medium" => "p3",
            "low" => "p1",
            _ => "p4"
        };

        var basicIni = $"""
            [General]
            Name=LumeStation

            [Output]
            Mode=Simple

            [SimpleOutput]
            VBitrate={kbps}
            ABitrate=160
            StreamEncoder={obsEnc}
            Preset={presetObs}
            NVENCPreset2={presetObs}
            RecEncoder={obsEnc}
            FilePath={recDir.Replace('\\', '/')}
            RecFormat2=hybrid_mp4
            RecQuality={recQualObs}
            UseAdvanced=false
            EnforceBitrate=true

            [Video]
            BaseCX={outW}
            BaseCY={outH}
            OutputCX={outW}
            OutputCY={outH}
            FPSInt={fps}
            FPSType=1
            ScaleType=bicubic

            [Audio]
            SampleRate=48000
            ChannelSetup=Stereo
            DesktopAudioDevice1=disabled
            AuxAudioDevice1=disabled

            [AdvOut]
            TrackIndex=1
            """;
        await File.WriteAllTextAsync(Path.Combine(profileDir, "basic.ini"), basicIni, Encoding.UTF8, ct);

        // 3. RTMP Stream Service (uses per-platform saved key!)
        var server = GetPlatformBaseServer(_config.Platform, _config.CustomServerUrl);
        var serviceObj = new
        {
            type = "rtmp_custom",
            settings = new
            {
                server = server.TrimEnd('/'),
                key = _config.StreamKey ?? ""
            }
        };
        await File.WriteAllTextAsync(
            Path.Combine(profileDir, "service.json"),
            JsonSerializer.Serialize(serviceObj, JsonOpts),
            Encoding.UTF8,
            ct);

        // 4. WebSocket v5 configuration (always active on dedicated port 4458 for embedded OBS!)
        int wsPort = GetEffectiveObsWsPort(obsExe);
        var wsCfgPath = Path.Combine(wsDir, "config.json");
        if (isEmbedded || !File.Exists(wsCfgPath))
        {
            var wsCfg = new
            {
                first_load = false,
                server_enabled = true,
                server_port = wsPort,
                auth_required = !isEmbedded && !string.IsNullOrWhiteSpace(_config.ObsPassword),
                server_password = isEmbedded ? "" : (_config.ObsPassword ?? ""),
                alerts_enabled = false
            };
            await File.WriteAllTextAsync(wsCfgPath, JsonSerializer.Serialize(wsCfg, JsonOpts), Encoding.UTF8, ct);
        }

        // 5. Auto-generated Zero-Copy GPU Scene Collection ("LumeStation.json"):
        //    Layer 1: Display Capture (monitor_capture):
        //      - Shell Mode (no explorer.exe): MUST use method=1 (DXGI Desktop Duplication)! WGC (method=2) fails with
        //        CreateForMonitor (0x80070057) -> black screen whenever Explorer/Shell Broker is not running!
        //      - Normal Desktop Mode: method=2 (Windows Graphics Capture Zero-Copy GPU).
        //    Layer 2: Automatic Game Capture (game_capture, any_fullscreen) for Exclusive Fullscreen DirectX/Vulkan games!
        //    Audio:   Native WASAPI System Audio + Microphone (volumes synced live via WebSocket!)
        int captureMethod = ResolveObsMonitorCaptureMethod();
        int boundsType = cropVertical ? 1 : 2; // 2 = OBS_BOUNDS_SCALE_INNER (letterbox), 1 = OBS_BOUNDS_SCALE_OUTER (9:16 fill)
        var sceneCollection = new
        {
            current_scene = "LumeStation Gameplay",
            current_program_scene = "LumeStation Gameplay",
            scene_order = new[] { new { name = "LumeStation Gameplay" } },
            name = "LumeStation",
            sources = new object[]
            {
                new
                {
                    id = "monitor_capture",
                    versioned_id = "monitor_capture",
                    name = "Lume Tela WGC",
                    enabled = true,
                    settings = new
                    {
                        method = captureMethod, // 1 = DXGI Desktop Duplication (Shell Mode safe!), 2 = WGC (Desktop)
                        capture_cursor = true,
                        force_sdr = false
                    }
                },
                new
                {
                    id = "game_capture",
                    versioned_id = "game_capture",
                    name = "Lume Jogo DirectX",
                    enabled = true,
                    settings = new
                    {
                        capture_mode = "any_fullscreen",
                        capture_cursor = true,
                        allow_transparency = false,
                        anti_cheat_hook = true,
                        priority = 1
                    }
                },
                new
                {
                    id = "wasapi_output_capture",
                    versioned_id = "wasapi_output_capture",
                    name = "Lume Audio Sistema",
                    enabled = true,
                    settings = new { device_id = "default" }
                },
                new
                {
                    id = "wasapi_input_capture",
                    versioned_id = "wasapi_input_capture",
                    name = "Lume Microfone",
                    enabled = true,
                    settings = new { device_id = "default" }
                },
                new
                {
                    id = "scene",
                    versioned_id = "scene",
                    name = "LumeStation Gameplay",
                    enabled = true,
                    settings = new
                    {
                        id_counter = 4,
                        custom_size = false,
                        items = new object[]
                        {
                            new
                            {
                                name = "Lume Tela WGC",
                                id = 1,
                                visible = true,
                                locked = false,
                                pos = new { x = 0.0, y = 0.0 },
                                rot = 0.0,
                                scale = new { x = 1.0, y = 1.0 },
                                align = 5,
                                bounds_type = boundsType,
                                bounds_align = 0,
                                bounds = new { x = (double)outW, y = (double)outH }
                            },
                            new
                            {
                                name = "Lume Jogo DirectX",
                                id = 2,
                                visible = true,
                                locked = false,
                                pos = new { x = 0.0, y = 0.0 },
                                rot = 0.0,
                                scale = new { x = 1.0, y = 1.0 },
                                align = 5,
                                bounds_type = boundsType,
                                bounds_align = 0,
                                bounds = new { x = (double)outW, y = (double)outH }
                            },
                            new
                            {
                                name = "Lume Audio Sistema",
                                id = 3,
                                visible = true,
                                locked = false
                            },
                            new
                            {
                                name = "Lume Microfone",
                                id = 4,
                                visible = true,
                                locked = false
                            }
                        }
                    }
                }
            }
        };

        await File.WriteAllTextAsync(
            Path.Combine(scenesDir, "LumeStation.json"),
            JsonSerializer.Serialize(sceneCollection, new JsonSerializerOptions { WriteIndented = true }),
            Encoding.UTF8,
            ct);
    }

    private static int ResolveObsMonitorCaptureMethod() => ConsoleOsService.IsDesktopShellRunning() ? 2 : 1;

    private async Task<(bool Ok, string Message)> EnsureManagedObsConnectedAsync(
        int outW, int outH, int fps, int kbps, string? encPref, string? recQuality, bool cropVertical,
        string? audioMode, int sysVolPct, int micVolPct)
    {
        var obsExe = FindObsPath();
        if (obsExe == null)
            return (false, "OBS_NOT_INSTALLED");

        bool isEmbedded = obsExe.StartsWith(EmbeddedObsDir, StringComparison.OrdinalIgnoreCase);
        bool desktopShellActive = ConsoleOsService.IsDesktopShellRunning();
        int wsPort = GetEffectiveObsWsPort(obsExe);
        string pwd = isEmbedded ? "" : (_config.ObsPassword ?? "");
        string videoSig = $"{outW}x{outH}@{fps}:{kbps}:{encPref}:{recQuality}:{cropVertical}:{(desktopShellActive ? "desk" : "shell")}";

        bool needRestart = !_obsState.Connected || _obsWs == null || _obsWs.State != WebSocketState.Open ||
                           (!_liveUsingObs && !_recUsingObs && !string.Equals(_lastObsVideoSig, videoSig, StringComparison.Ordinal));

        if (needRestart)
        {
            if (!_liveUsingObs && !_recUsingObs)
                await ShutdownManagedObsIfIdleAsync(force: true);

            var diag = _remote.BuildQuickDiag();
            await WriteObsFullConfigAsync(outW, outH, fps, kbps, encPref, recQuality, cropVertical, diag, CancellationToken.None);
            _lastObsVideoSig = videoSig;

            // Launch OBS silently in tray (Desktop) or minimized without tray flag (Shell Mode, where no Shell_TrayWnd exists!)
            if (!_obsState.Connected || _managedObsProc == null || _managedObsProc.HasExited)
            {
                var portFlag = isEmbedded ? "--portable " : "";
                var trayFlag = desktopShellActive ? "--minimize-to-tray " : "";
                var args = $"{portFlag}--profile \"LumeStation\" --collection \"LumeStation\" {trayFlag}--disable-updater --disable-shutdown-check --multi";
                _managedObsProc = Process.Start(new ProcessStartInfo
                {
                    FileName = obsExe,
                    Arguments = args,
                    WorkingDirectory = Path.GetDirectoryName(obsExe) ?? "",
                    UseShellExecute = false,
                    CreateNoWindow = false,
                    WindowStyle = ProcessWindowStyle.Minimized
                });
            }

            // Wait smoothly for OBS WebSocket v5 to come online (up to 16s on cold first start)
            bool connected = false;
            string lastErr = "";
            for (int attempt = 0; attempt < 26; attempt++)
            {
                await Task.Delay(attempt < 4 ? 700 : 550);
                var (cOk, cMsg, _) = await ConnectObsAsync("127.0.0.1", wsPort, pwd, persistConfig: false);
                if (cOk) { connected = true; break; }
                lastErr = cMsg;
                if (_managedObsProc != null && _managedObsProc.HasExited) break;
            }
            if (!connected)
                return (false, $"O motor OBS não respondeu no WebSocket local (porta {wsPort}): {lastErr}");

            // Wait until OBS finishes loading the LumeStation scene collection & WASAPI audio devices (avoids startup race!)
            for (int w = 0; w < 24; w++)
            {
                await RefreshObsStateAsync();
                if (_obsState.Scenes.Count > 0) break;
                await Task.Delay(250);
            }

            // Auto-bind Lume Tela WGC to the real primary monitor via OBS's own monitor_id list (works on ANY monitor/PC!)
            await BindObsPrimaryMonitorAsync();

            // In Shell Mode (no explorer.exe / no system tray), hide the OBS Qt window cleanly after WebSocket connects
            // so OBS stays 100% invisible and never steals focus from LumeStation or games!
            if (!desktopShellActive && _managedObsProc != null && !_managedObsProc.HasExited)
            {
                try { HideProcessMainWindow(_managedObsProc.Id); } catch { }
            }
        }

        // Sync audio mixer volumes & mutes live via OBS WebSocket v5
        await ApplyObsAudioMixerAsync(audioMode, sysVolPct, micVolPct);
        StartObsStatsPoller();
        return (true, "Motor OBS Zero-Copy conectado!");
    }

    private async Task BindObsPrimaryMonitorAsync()
    {
        if (_obsWs == null || _obsWs.State != WebSocketState.Open) return;
        try
        {
            var props = await ObsRequestAsync("GetInputPropertiesListPropertyItems", new
            {
                inputName = "Lume Tela WGC",
                propertyName = "monitor_id"
            });
            if (props.ValueKind == JsonValueKind.Object &&
                props.TryGetProperty("propertyItems", out var items) &&
                items.ValueKind == JsonValueKind.Array)
            {
                string? chosenId = null;
                foreach (var it in items.EnumerateArray())
                {
                    var val = it.TryGetProperty("itemValue", out var v) ? v.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(val) && !val.Equals("DUMMY", StringComparison.OrdinalIgnoreCase))
                    {
                        chosenId = val;
                        break;
                    }
                }
                if (!string.IsNullOrWhiteSpace(chosenId))
                {
                    await ObsRequestAsync("SetInputSettings", new
                    {
                        inputName = "Lume Tela WGC",
                        inputSettings = new
                        {
                            monitor_id = chosenId,
                            method = ResolveObsMonitorCaptureMethod(),
                            capture_cursor = true,
                            force_sdr = false
                        },
                        overlay = true
                    });
                }
            }
        }
        catch { }
    }

    private async Task ApplyObsAudioMixerAsync(string? audioMode, int sysVolPct, int micVolPct)
    {
        if (_obsWs == null || _obsWs.State != WebSocketState.Open) return;
        var mode = (audioMode ?? "system_mic").ToLowerInvariant();
        bool wantSys = mode is "system" or "system_mic";
        bool wantMic = mode is "mic" or "system_mic";
        double sysMul = Math.Clamp(sysVolPct, 0, 200) / 100.0;
        double micMul = Math.Clamp(micVolPct, 0, 200) / 100.0;

        try { await ObsRequestAsync("SetInputMute", new { inputName = "Lume Audio Sistema", inputMuted = !wantSys }); } catch { }
        try { await ObsRequestAsync("SetInputVolume", new { inputName = "Lume Audio Sistema", inputVolumeMul = sysMul }); } catch { }
        try { await ObsRequestAsync("SetInputMute", new { inputName = "Lume Microfone", inputMuted = !wantMic }); } catch { }
        try { await ObsRequestAsync("SetInputVolume", new { inputName = "Lume Microfone", inputVolumeMul = micMul }); } catch { }
    }

    private async Task<(bool Ok, string Message)> StartObsManagedStreamAsync(List<(string Platform, string DisplayName, string Url)> targets)
    {
        var aspect = string.IsNullOrWhiteSpace(_config.AspectRatio)
            ? (_config.VerticalMode ? "9:16" : "16:9")
            : _config.AspectRatio;
        var (_, w, h) = BuildVideoFilterForAspect(
            _config.Resolution, aspect, isHighQualityRecord: false, ultrawideLetterbox16x9: _config.UltrawideTo16x9Letterbox);
        int fps = Math.Clamp(_config.Fps, 24, 120);
        int kbps = Math.Clamp(_config.BitrateKbps, 1500, 20000);

        var (ok, msg) = await EnsureManagedObsConnectedAsync(
            w, h, fps, kbps, _config.Encoder, _config.RecordingQuality, aspect == "9:16",
            _config.AudioMode, _config.SystemAudioVolume, _config.MicVolume);
        if (!ok) return (false, msg);

        bool isMulti = targets.Count >= 2;
        string obsServer;
        string obsKey;

        if (isMulti)
        {
            var (rOk, rMsg) = StartMultistreamRelay(targets);
            if (!rOk) return (false, rMsg);
            await Task.Delay(350);
            obsServer = "rtmp://127.0.0.1:19360/live";
            obsKey = "lume";
        }
        else
        {
            StopMultistreamRelay();
            var t0 = targets[0];
            var baseSrv = GetPlatformBaseServer(t0.Platform,
                _config.PlatformServerUrls.TryGetValue(t0.Platform, out var su) ? su : _config.CustomServerUrl).TrimEnd('/');
            var key0 = _config.PlatformStreamKeys.TryGetValue(t0.Platform, out var sk) && !string.IsNullOrWhiteSpace(sk)
                ? sk.Trim()
                : (_config.StreamKey ?? "");
            obsServer = baseSrv;
            obsKey = key0;
        }

        try
        {
            await ObsRequestAsync("SetStreamServiceSettings", new
            {
                streamServiceType = "rtmp_custom",
                streamServiceSettings = new { server = obsServer, key = obsKey }
            });
            await ObsRequestAsync("StartStream");
            await Task.Delay(950);
            var st = await ObsRequestAsync("GetStreamStatus");
            bool active = st.TryGetProperty("outputActive", out var oa) && oa.GetBoolean();
            bool reconnecting = st.TryGetProperty("outputReconnecting", out var or) && or.GetBoolean();
            if (!active && !reconnecting)
            {
                if (isMulti) StopMultistreamRelay();
                return (false, "O motor OBS não conseguiu conectar ao servidor RTMP. Verifique sua(s) Chave(s) de Transmissão e conexão.");
            }

            _liveUsingObs = true;
            _streamStartedAt = DateTimeOffset.UtcNow;
            var enc = ResolveEncoderChoice(_config.Encoder).ToUpperInvariant();
            var platNames = string.Join(" + ", targets.Select(t => t.DisplayName));
            var modeTag = isMulti ? "OBS Zero-Copy Multistream" : "OBS Zero-Copy GPU";
            _stats.IsLive = true;
            _stats.Mode = "console";
            _stats.Platform = isMulti ? "multistream" : targets[0].Platform;
            _stats.ActivePlatforms = targets.Select(t => t.DisplayName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _stats.ActivePlatformIds = targets.Select(t => t.Platform).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _stats.EncoderUsed = $"{enc} · {modeTag}";
            _stats.LastError = null;
            _stats.StatusText = $"AO VIVO em {platNames} ({w}x{h}@{fps}fps · {enc} · {modeTag})";
            OnStatsChanged?.Invoke(_stats);
            return (true, $"Transmissão iniciada em {platNames} ({w}x{h}@{fps}fps · {enc} · {modeTag})!");
        }
        catch (Exception ex)
        {
            if (isMulti) StopMultistreamRelay();
            return (false, $"Erro ao iniciar live no motor OBS: {ex.Message}");
        }
    }

    private async Task<(bool Ok, string Message)> StopObsManagedStreamAsync()
    {
        try
        {
            if (_obsWs != null && _obsWs.State == WebSocketState.Open)
                await ObsRequestAsync("StopStream");
        }
        catch { }

        StopMultistreamRelay();
        _liveUsingObs = false;
        _stats.IsLive = false;
        _stats.ActivePlatforms = new();
        _stats.ActivePlatformIds = new();
        _stats.ElapsedSeconds = 0;
        _stats.StatusText = _stats.IsRecording ? "Gravando localmente (OBS Zero-Copy)" : "Transmissão encerrada";
        OnStatsChanged?.Invoke(_stats);

        if (!_recUsingObs)
            await ShutdownManagedObsIfIdleAsync(force: false);

        return (true, "Transmissão encerrada.");
    }

    private async Task<(bool Ok, string Message, string? FilePath)> StartObsManagedRecordingAsync()
    {
        var recAspect = string.IsNullOrWhiteSpace(_config.RecAspectRatio) || _config.RecAspectRatio == "auto"
            ? GetDefaultMonitorAspect()
            : _config.RecAspectRatio;
        var (_, w, h) = BuildVideoFilterForAspect(_config.RecResolution, recAspect, isHighQualityRecord: true);
        int fps = Math.Clamp(_config.RecFps > 0 ? _config.RecFps : 60, 24, 120);
        int kbps = Math.Clamp(_config.BitrateKbps, 2500, 20000);

        var (ok, msg) = await EnsureManagedObsConnectedAsync(
            w, h, fps, kbps, _config.RecEncoder, _config.RecordingQuality, recAspect == "9:16",
            _config.RecAudioMode, _config.RecSystemAudioVolume, _config.RecMicVolume);
        if (!ok) return (false, msg, null);

        try
        {
            var recDir = GetEffectiveRecordingDir();
            Directory.CreateDirectory(recDir);
            try { await ObsRequestAsync("SetRecordDirectory", new { recordDirectory = recDir }); } catch { }
            await ObsRequestAsync("StartRecord");

            bool active = false;
            for (int chk = 0; chk < 8; chk++)
            {
                await Task.Delay(300);
                var st = await ObsRequestAsync("GetRecordStatus");
                if (st.ValueKind == JsonValueKind.Object && st.TryGetProperty("outputActive", out var oa) && oa.GetBoolean())
                {
                    active = true;
                    break;
                }
            }
            if (!active)
                return (false, "O motor OBS não conseguiu iniciar o gravador (verifique a pasta de destino e o encoder GPU).", null);

            _recUsingObs = true;
            _recStartedAt = DateTimeOffset.UtcNow;
            var enc = ResolveEncoderChoice(_config.RecEncoder).ToUpperInvariant();
            _stats.IsRecording = true;
            _stats.RecordingElapsedSeconds = 0;
            _stats.EncoderUsed = $"{enc} · OBS Zero-Copy";
            _stats.LastError = null;
            if (!_stats.IsLive)
                _stats.StatusText = $"⏺ Gravando ({w}x{h}@{fps}fps · {enc} · OBS Zero-Copy GPU)";
            OnStatsChanged?.Invoke(_stats);
            return (true, $"Gravação iniciada em qualidade máxima ({w}x{h}@{fps}fps · {enc} · OBS Zero-Copy GPU)!", recDir);
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao gravar no motor OBS: {ex.Message}", null);
        }
    }

    private async Task<(bool Ok, string Message, string? SavedFile)> StopObsManagedRecordingAsync()
    {
        string? savedPath = null;
        try
        {
            if (_obsWs != null && _obsWs.State == WebSocketState.Open)
            {
                var res = await ObsRequestAsync("StopRecord");
                if (res.ValueKind == JsonValueKind.Object && res.TryGetProperty("outputPath", out var op))
                    savedPath = op.GetString();
            }
        }
        catch { }

        _recUsingObs = false;
        _stats.IsRecording = false;
        _stats.RecordingElapsedSeconds = 0;
        if (!_stats.IsLive)
            _stats.StatusText = savedPath != null ? $"Gravação salva: {Path.GetFileName(savedPath)}" : "Pronto para transmitir";
        OnStatsChanged?.Invoke(_stats);

        if (!_liveUsingObs)
            await ShutdownManagedObsIfIdleAsync(force: false);

        return (true, savedPath != null ? $"Vídeo salvo em: {savedPath}" : "Gravação salva!", savedPath);
    }

    private void StartObsStatsPoller()
    {
        try { _obsPollCts?.Cancel(); } catch { }
        _obsPollCts = new CancellationTokenSource();
        var ct = _obsPollCts.Token;
        _ = Task.Run(async () =>
        {
            long prevBytes = 0;
            var prevAt = DateTimeOffset.UtcNow;
            while (!ct.IsCancellationRequested && _obsWs != null && _obsWs.State == WebSocketState.Open)
            {
                try
                {
                    await Task.Delay(1500, ct);
                    if (!_liveUsingObs && !_recUsingObs) continue;

                    var statsEl = await ObsRequestAsync("GetStats");
                    if (statsEl.ValueKind == JsonValueKind.Object && statsEl.TryGetProperty("activeFps", out var fpsEl))
                        _stats.Fps = Math.Round(fpsEl.GetDouble(), 1);

                    var now = DateTimeOffset.UtcNow;
                    if (_liveUsingObs)
                    {
                        var st = await ObsRequestAsync("GetStreamStatus");
                        if (st.ValueKind == JsonValueKind.Object)
                        {
                            if (st.TryGetProperty("outputDuration", out var durEl))
                                _stats.ElapsedSeconds = durEl.GetInt64() / 1000;
                            if (st.TryGetProperty("outputBytes", out var bytesEl))
                            {
                                long curBytes = bytesEl.GetInt64();
                                double dt = Math.Max(0.5, (now - prevAt).TotalSeconds);
                                if (prevBytes > 0 && curBytes >= prevBytes)
                                    _stats.BitrateKbps = Math.Round(((curBytes - prevBytes) * 8.0 / 1000.0) / dt, 0);
                                prevBytes = curBytes;
                                prevAt = now;
                            }
                        }
                    }
                    if (_recUsingObs)
                    {
                        var rt = await ObsRequestAsync("GetRecordStatus");
                        if (rt.ValueKind == JsonValueKind.Object && rt.TryGetProperty("outputDuration", out var rdur))
                            _stats.RecordingElapsedSeconds = rdur.GetInt64() / 1000;
                    }
                    OnStatsChanged?.Invoke(_stats);
                }
                catch { }
            }
        }, ct);
    }

    private async Task ShutdownManagedObsIfIdleAsync(bool force)
    {
        try { _obsPollCts?.Cancel(); } catch { }
        await DisconnectObsAsync();
        if (_managedObsProc != null)
        {
            try
            {
                if (!_managedObsProc.HasExited && (force || (!_liveUsingObs && !_recUsingObs)))
                {
                    _managedObsProc.CloseMainWindow();
                    if (!_managedObsProc.WaitForExit(2500))
                        _managedObsProc.Kill(true);
                }
            }
            catch { }
            finally
            {
                try { _managedObsProc.Dispose(); } catch { }
                _managedObsProc = null;
            }
        }
    }

    public (bool Ok, string Message) LaunchObs(bool minimized = false)
    {
        var exe = FindObsPath();
        if (exe == null) return (false, "OBS Studio não encontrado.");
        try
        {
            bool isEmbedded = exe.StartsWith(EmbeddedObsDir, StringComparison.OrdinalIgnoreCase);
            var portFlag = isEmbedded ? "--portable " : "";
            var args = $"{portFlag}--profile \"LumeStation\" --collection \"LumeStation\" --disable-updater" + (minimized ? " --minimize-to-tray" : "");
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
                UseShellExecute = true
            });
            return (true, "OBS Studio iniciado com o perfil e cenas do LumeStation!");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao iniciar OBS Studio: {ex.Message}");
        }
    }

    public async Task<(bool Ok, string Message, ObsStateDto State)> ConnectObsAsync(string? host = null, int? port = null, string? password = null, bool persistConfig = true)
    {
        await DisconnectObsAsync();

        var h = string.IsNullOrWhiteSpace(host) ? (_config.ObsHost ?? "127.0.0.1") : host.Trim();
        var p = port is > 0 ? port.Value : GetEffectiveObsWsPort();
        var pwd = password ?? _config.ObsPassword ?? "";

        if (persistConfig)
        {
            _config.ObsHost = h;
            _config.ObsPort = p;
            _config.ObsPassword = pwd;
            SaveConfig(_config);
        }

        try
        {
            _obsCts = new CancellationTokenSource();
            _obsWs = new ClientWebSocket();
            using var connectTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _obsWs.ConnectAsync(new Uri($"ws://{h}:{p}"), connectTimeout.Token);

            var helloText = await ReceiveObsMessageAsync(_obsWs, connectTimeout.Token);
            using var helloDoc = JsonDocument.Parse(helloText);
            string? authString = null;
            if (helloDoc.RootElement.TryGetProperty("d", out var d) &&
                d.TryGetProperty("authentication", out var auth) &&
                auth.ValueKind == JsonValueKind.Object)
            {
                var challenge = auth.GetProperty("challenge").GetString() ?? "";
                var salt = auth.GetProperty("salt").GetString() ?? "";
                authString = ComputeObsAuth(pwd, salt, challenge);
            }

            object identifyPayload = authString != null
                ? new { op = 1, d = new { rpcVersion = 1, authentication = authString } }
                : new { op = 1, d = new { rpcVersion = 1 } };
            await SendObsJsonAsync(_obsWs, identifyPayload, connectTimeout.Token);

            var idText = await ReceiveObsMessageAsync(_obsWs, connectTimeout.Token);
            using var idDoc = JsonDocument.Parse(idText);
            if (!idDoc.RootElement.TryGetProperty("op", out var opEl) || opEl.GetInt32() != 2)
            {
                await DisconnectObsAsync();
                return (false, "Autenticação recusada pelo OBS WebSocket. Verifique a senha em Ferramentas → Configurações do Servidor WebSocket no OBS.", _obsState);
            }

            _obsState.Connected = true;
            _obsState.Running = true;
            _obsState.StatusText = $"Conectado ao OBS ({h}:{p})";

            _ = Task.Run(() => ObsReceiveLoopAsync(_obsWs, _obsCts.Token));

            await RefreshObsStateAsync();
            OnObsStateChanged?.Invoke(_obsState);
            return (true, "Conectado ao OBS Studio com sucesso!", _obsState);
        }
        catch (Exception ex)
        {
            await DisconnectObsAsync();
            return (false, $"Não foi possível conectar ao OBS em ws://{h}:{p}. Verifique se o OBS está aberto com WebSocket ativado. ({ex.Message})", _obsState);
        }
    }

    public async Task DisconnectObsAsync()
    {
        try { _obsCts?.Cancel(); } catch { }
        if (_obsWs != null)
        {
            try
            {
                if (_obsWs.State == WebSocketState.Open)
                    await _obsWs.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
            }
            catch { }
            _obsWs.Dispose();
            _obsWs = null;
        }
        foreach (var kv in _obsPending)
            kv.Value.TrySetCanceled();
        _obsPending.Clear();

        _obsState.Connected = false;
        _obsState.Streaming = false;
        _obsState.Recording = false;
        _obsState.StatusText = "Desconectado";
        OnObsStateChanged?.Invoke(_obsState);
    }

    public async Task<(bool Ok, string Message, ObsStateDto State)> ObsActionAsync(string action, string? target = null)
    {
        if (!_obsState.Connected || _obsWs == null || _obsWs.State != WebSocketState.Open)
            return (false, "Conecte-se ao OBS Studio primeiro.", _obsState);

        try
        {
            switch (action.ToLowerInvariant())
            {
                case "start-stream":
                    await ObsRequestAsync("StartStream");
                    break;
                case "stop-stream":
                    await ObsRequestAsync("StopStream");
                    break;
                case "toggle-stream":
                    await ObsRequestAsync("ToggleStream");
                    break;
                case "toggle-record":
                    await ObsRequestAsync("ToggleRecord");
                    break;
                case "switch-scene":
                    if (string.IsNullOrWhiteSpace(target)) return (false, "Cena inválida.", _obsState);
                    await ObsRequestAsync("SetCurrentProgramScene", new { sceneName = target });
                    break;
                case "toggle-mute":
                    if (string.IsNullOrWhiteSpace(target)) return (false, "Entrada de áudio inválida.", _obsState);
                    await ObsRequestAsync("ToggleInputMute", new { inputName = target });
                    break;
                case "refresh":
                    break;
                default:
                    return (false, $"Ação OBS desconhecida: {action}", _obsState);
            }

            await Task.Delay(250);
            await RefreshObsStateAsync();
            OnObsStateChanged?.Invoke(_obsState);
            return (true, "Comando enviado ao OBS!", _obsState);
        }
        catch (Exception ex)
        {
            return (false, $"Erro no comando OBS: {ex.Message}", _obsState);
        }
    }

    private async Task RefreshObsStateAsync()
    {
        if (_obsWs == null || _obsWs.State != WebSocketState.Open) return;
        try
        {
            var streamRes = await ObsRequestAsync("GetStreamStatus");
            if (streamRes.TryGetProperty("outputActive", out var sa))
                _obsState.Streaming = sa.GetBoolean();

            var recRes = await ObsRequestAsync("GetRecordStatus");
            if (recRes.TryGetProperty("outputActive", out var ra))
                _obsState.Recording = ra.GetBoolean();

            var sceneRes = await ObsRequestAsync("GetSceneList");
            if (sceneRes.TryGetProperty("currentProgramSceneName", out var cs))
                _obsState.CurrentScene = cs.GetString() ?? "";
            var scenes = new List<string>();
            if (sceneRes.TryGetProperty("scenes", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var sc in arr.EnumerateArray())
                {
                    var sn = sc.TryGetProperty("sceneName", out var n) ? n.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(sn)) scenes.Add(sn);
                }
                scenes.Reverse();
            }
            _obsState.Scenes = scenes;

            var inpRes = await ObsRequestAsync("GetInputList");
            var audioInputs = new List<string>();
            if (inpRes.TryGetProperty("inputs", out var inps) && inps.ValueKind == JsonValueKind.Array)
            {
                foreach (var inp in inps.EnumerateArray())
                {
                    var kind = inp.TryGetProperty("inputKind", out var k) ? k.GetString() ?? "" : "";
                    var name = inp.TryGetProperty("inputName", out var n) ? n.GetString() ?? "" : "";
                    if (kind.Contains("wasapi", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(name))
                        audioInputs.Add(name);
                }
            }
            _obsState.AudioInputs = audioInputs;

            if (_config.Mode == "obs")
            {
                _stats.IsLive = _obsState.Streaming;
                _stats.IsRecording = _obsState.Recording;
                _stats.Mode = "obs";
                _stats.StatusText = _obsState.Streaming ? "OBS AO VIVO" : (_obsState.Recording ? "OBS Gravando" : "OBS Conectado");
                OnStatsChanged?.Invoke(_stats);
            }
        }
        catch { }
    }

    private async Task<JsonElement> ObsRequestAsync(string requestType, object? requestData = null)
    {
        if (_obsWs == null || _obsWs.State != WebSocketState.Open)
            throw new InvalidOperationException("OBS WebSocket desconectado.");

        var reqId = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _obsPending[reqId] = tcs;

        object msg = requestData != null
            ? new { op = 6, d = new { requestType, requestId = reqId, requestData } }
            : new { op = 6, d = new { requestType, requestId = reqId } };

        await SendObsJsonAsync(_obsWs, msg, CancellationToken.None);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var reg = timeout.Token.Register(() => tcs.TrySetCanceled());
        try { return await tcs.Task; }
        finally { _obsPending.TryRemove(reqId, out _); }
    }

    private async Task ObsReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                var txt = await ReceiveObsMessageAsync(ws, ct);
                if (string.IsNullOrWhiteSpace(txt)) break;
                using var doc = JsonDocument.Parse(txt);
                var root = doc.RootElement;
                int op = root.TryGetProperty("op", out var opEl) ? opEl.GetInt32() : -1;
                if (op == 7 && root.TryGetProperty("d", out var d7))
                {
                    var reqId = d7.TryGetProperty("requestId", out var idEl) ? idEl.GetString() ?? "" : "";
                    if (_obsPending.TryRemove(reqId, out var tcs))
                    {
                        bool okStatus = true;
                        string errComment = "";
                        if (d7.TryGetProperty("requestStatus", out var rs) && rs.ValueKind == JsonValueKind.Object)
                        {
                            if (rs.TryGetProperty("result", out var resEl) && resEl.ValueKind == JsonValueKind.False)
                                okStatus = false;
                            if (rs.TryGetProperty("comment", out var cEl))
                                errComment = cEl.GetString() ?? "";
                        }
                        if (!okStatus)
                        {
                            tcs.TrySetException(new InvalidOperationException(
                                string.IsNullOrWhiteSpace(errComment) ? "OBS WebSocket recusou o comando." : errComment));
                        }
                        else
                        {
                            var data = d7.TryGetProperty("responseData", out var rd) ? rd.Clone() : default;
                            tcs.TrySetResult(data);
                        }
                    }
                }
                else if (op == 5 && root.TryGetProperty("d", out var d5))
                {
                    var evType = d5.TryGetProperty("eventType", out var et) ? et.GetString() ?? "" : "";
                    var evData = d5.TryGetProperty("eventData", out var ed) ? ed : default;
                    bool changed = false;
                    if (evType == "StreamStateChanged" && evData.ValueKind == JsonValueKind.Object &&
                        evData.TryGetProperty("outputActive", out var sa))
                    {
                        _obsState.Streaming = sa.GetBoolean();
                        if (_liveUsingObs || _config.Mode != "obs")
                        {
                            _stats.Mode = "console";
                            _stats.IsLive = _obsState.Streaming;
                            if (!_obsState.Streaming && _liveUsingObs)
                            {
                                _liveUsingObs = false;
                                _stats.StatusText = _stats.IsRecording ? "Gravando localmente (OBS Zero-Copy)" : "Transmissão finalizada";
                            }
                        }
                        else
                        {
                            _stats.IsLive = _obsState.Streaming;
                            _stats.Mode = "obs";
                            _stats.StatusText = _obsState.Streaming ? "OBS AO VIVO" : "OBS Conectado";
                        }
                        OnStatsChanged?.Invoke(_stats);
                        changed = true;
                    }
                    else if (evType == "RecordStateChanged" && evData.ValueKind == JsonValueKind.Object &&
                             evData.TryGetProperty("outputActive", out var ra))
                    {
                        _obsState.Recording = ra.GetBoolean();
                        _stats.IsRecording = _obsState.Recording;
                        if (!_obsState.Recording && _recUsingObs)
                            _recUsingObs = false;
                        OnStatsChanged?.Invoke(_stats);
                        changed = true;
                    }
                    else if (evType == "CurrentProgramSceneChanged" && evData.ValueKind == JsonValueKind.Object &&
                             evData.TryGetProperty("sceneName", out var sn))
                    {
                        _obsState.CurrentScene = sn.GetString() ?? "";
                        changed = true;
                    }
                    if (changed) OnObsStateChanged?.Invoke(_obsState);
                }
            }
        }
        catch { }

        if (_obsWs == ws)
        {
            _obsState.Connected = false;
            _obsState.StatusText = "OBS desconectado";
            OnObsStateChanged?.Invoke(_obsState);
        }
    }

    private static async Task SendObsJsonAsync(ClientWebSocket ws, object payload, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
    }

    private static async Task<string> ReceiveObsMessageAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var ms = new MemoryStream();
        while (true)
        {
            var res = await ws.ReceiveAsync(buffer, ct);
            if (res.MessageType == WebSocketMessageType.Close) return "";
            ms.Write(buffer, 0, res.Count);
            if (res.EndOfMessage) break;
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string ComputeObsAuth(string password, string salt, string challenge)
    {
        var secretHash = SHA256.HashData(Encoding.UTF8.GetBytes(password + salt));
        var secretB64 = Convert.ToBase64String(secretHash);
        var authHash = SHA256.HashData(Encoding.UTF8.GetBytes(secretB64 + challenge));
        return Convert.ToBase64String(authHash);
    }

    private static string GetPlatformBaseServer(string platform, string? customUrl) => (platform ?? "").ToLowerInvariant() switch
    {
        "twitch" => "rtmp://live.twitch.tv/app/",
        "youtube" => "rtmp://a.rtmp.youtube.com/live2/",
        "instagram" => "rtmps://live-upload.instagram.com:443/rtmp/",
        "facebook" => "rtmps://live-api-s.facebook.com:443/rtmp/",
        "kick" => string.IsNullOrWhiteSpace(customUrl) ? "rtmps://fa723fc1b171.global-contribute.live-video.net/app/" : customUrl.Trim(),
        "custom" => (customUrl ?? "").Trim(),
        _ => "rtmp://live.twitch.tv/app/"
    };

    private static string BuildRtmpDestination(BroadcastConfigDto cfg)
    {
        var baseUrl = GetPlatformBaseServer(cfg.Platform, cfg.CustomServerUrl);
        if (string.IsNullOrWhiteSpace(baseUrl)) return "";
        var key = (cfg.StreamKey ?? "").Trim();
        if (string.IsNullOrWhiteSpace(key)) return baseUrl;
        return baseUrl.EndsWith('/') ? baseUrl + key : $"{baseUrl}/{key}";
    }

    private static string PlatformDisplayName(string platform) => (platform ?? "").ToLowerInvariant() switch
    {
        "twitch" => "Twitch",
        "youtube" => "YouTube Live",
        "instagram" => "Instagram Live",
        "facebook" => "Facebook Gaming",
        "kick" => "Kick",
        _ => "RTMP Personalizado"
    };

    private static async Task DownloadWithProgressAsync(string url, string dest, Action<int, double, double> onProgress, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? -1;
        await using var s = await resp.Content.ReadAsStreamAsync(ct);
        await using var fs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
        var buf = new byte[81920];
        long done = 0;
        int lastPct = -1;
        int n;
        while ((n = await s.ReadAsync(buf, ct)) > 0)
        {
            await fs.WriteAsync(buf.AsMemory(0, n), ct);
            done += n;
            int pct = total > 0 ? (int)Math.Clamp(done * 100L / total, 0, 100) : 50;
            if (pct != lastPct)
            {
                lastPct = pct;
                onProgress(pct, done / 1048576.0, total > 0 ? total / 1048576.0 : 0);
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool EnumWindows(ObsEnumWindowsProc lpEnumFunc, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    private delegate bool ObsEnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    private static void HideProcessMainWindow(int pid)
    {
        try
        {
            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint winPid);
                if (winPid == (uint)pid && IsWindowVisible(hwnd))
                    ShowWindow(hwnd, 0); // SW_HIDE
                return true;
            }, IntPtr.Zero);
        }
        catch { }
    }

    private static bool IsProcessRunning(string name)
    {
        var procs = Process.GetProcessesByName(name);
        bool any = procs.Length > 0;
        foreach (var p in procs) p.Dispose();
        return any;
    }

    public void Dispose()
    {
        try { CancelHandBrake(); } catch { }
        try { StopMultistreamRelay(); } catch { }
        try { StopConsoleStreamAsync().GetAwaiter().GetResult(); } catch { }
        try { StopLocalRecordingAsync().GetAwaiter().GetResult(); } catch { }
        try { ShutdownManagedObsIfIdleAsync(force: true).GetAwaiter().GetResult(); } catch { }
    }
}
