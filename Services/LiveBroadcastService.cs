using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LumeConsole.Services;

public sealed class BroadcastConfigDto
{
    public string Mode { get; set; } = "console"; // console | obs
    public string Platform { get; set; } = "twitch"; // twitch | youtube | instagram | facebook | kick | custom
    public string CustomServerUrl { get; set; } = "";
    public string StreamKey { get; set; } = "";
    public string Resolution { get; set; } = "1920x1080";
    public int Fps { get; set; } = 60;
    public int BitrateKbps { get; set; } = 6000;
    public string Encoder { get; set; } = "auto"; // auto | nvenc | amf | qsv | x264
    public bool VerticalMode { get; set; } = false; // 9:16 for Instagram / Shorts / TikTok
    public string AudioDevice { get; set; } = "";
    public string ObsHost { get; set; } = "127.0.0.1";
    public int ObsPort { get; set; } = 4455;
    public string ObsPassword { get; set; } = "";
}

public sealed class BroadcastStatsDto
{
    public bool IsLive { get; set; }
    public bool IsRecording { get; set; }
    public string Mode { get; set; } = "console";
    public string Platform { get; set; } = "twitch";
    public string EncoderUsed { get; set; } = "";
    public double Fps { get; set; }
    public double BitrateKbps { get; set; }
    public long ElapsedSeconds { get; set; }
    public string StatusText { get; set; } = "Pronto para transmitir";
    public string? LastError { get; set; }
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

public sealed class BroadcastOverviewDto
{
    public BroadcastConfigDto Config { get; set; } = new();
    public BroadcastStatsDto Stats { get; set; } = new();
    public ObsStateDto Obs { get; set; } = new();
    public bool FfmpegInstalled { get; set; }
    public string? FfmpegPath { get; set; }
    public List<string> AudioDevices { get; set; } = new();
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
    private BroadcastStatsDto _stats = new();

    // Mode 1: Integrated Console FFmpeg Engine
    private Process? _ffmpegProc;
    private DateTimeOffset _streamStartedAt;
    private readonly object _procLock = new();

    // Mode 2: Native OBS WebSocket v5 Client
    private ClientWebSocket? _obsWs;
    private CancellationTokenSource? _obsCts;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _obsPending = new();
    private ObsStateDto _obsState = new();

    public event Action<BroadcastStatsDto>? OnStatsChanged;
    public event Action<ObsStateDto>? OnObsStateChanged;
    public event Action<string, int, string>? OnInstallProgress;

    public LiveBroadcastService(SettingsStore store, RemotePlayService remote)
    {
        _store = store;
        _remote = remote;
        ReloadForActiveProfile();
    }

    private static HttpClient CreateHttpClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(8) };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LumeStation", "2.6.0"));
        h.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return h;
    }

    public void ReloadForActiveProfile()
    {
        try
        {
            if (File.Exists(_store.BroadcastConfigPath))
            {
                var loaded = JsonSerializer.Deserialize<BroadcastConfigDto>(
                    File.ReadAllText(_store.BroadcastConfigPath), JsonOpts);
                if (loaded != null) { _config = loaded; return; }
            }
        }
        catch { }
        _config = new BroadcastConfigDto();
    }

    public BroadcastConfigDto SaveConfig(BroadcastConfigDto incoming)
    {
        _config = incoming ?? new BroadcastConfigDto();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_store.BroadcastConfigPath)!);
            File.WriteAllText(_store.BroadcastConfigPath, JsonSerializer.Serialize(_config, JsonOpts));
        }
        catch { }
        return _config;
    }

    public BroadcastOverviewDto GetOverview(List<string>? cachedAudioDevices = null)
    {
        var ffmpeg = FindFfmpegPath();
        var obsExe = FindObsPath();
        _obsState.Installed = obsExe != null;
        _obsState.ExePath = obsExe;
        _obsState.Running = IsProcessRunning("obs64") || IsProcessRunning("obs32");

        return new BroadcastOverviewDto
        {
            Config = _config,
            Stats = _stats,
            Obs = _obsState,
            FfmpegInstalled = ffmpeg != null,
            FfmpegPath = ffmpeg,
            AudioDevices = cachedAudioDevices ?? new List<string>()
        };
    }

    public async Task<BroadcastConfigDto> AutoOptimizeConfigAsync(CancellationToken ct = default)
    {
        var diag = await _remote.RunDiagnosticsAsync(ct);
        _config.Resolution = diag.RecommendedLiveRes;
        _config.Fps = diag.RecommendedLiveFps;
        _config.BitrateKbps = diag.RecommendedLiveKbps;
        _config.Encoder = diag.GpuVendor switch
        {
            "nvidia" => "nvenc",
            "amd" => "amf",
            "intel" => "qsv",
            _ => "x264"
        };
        if (_config.Platform.Equals("instagram", StringComparison.OrdinalIgnoreCase))
        {
            _config.VerticalMode = true;
            _config.BitrateKbps = Math.Min(_config.BitrateKbps, 4000);
            _config.Fps = 30;
        }
        return SaveConfig(_config);
    }

    // ═══════════════════════ MODE 1: INTEGRATED CONSOLE ENGINE (FFMPEG + GPU) ═══════════════════════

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

        // Check PATH quickly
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

    public async Task<(bool Ok, string Message)> StartConsoleStreamAsync(BroadcastConfigDto? overrideConfig = null)
    {
        if (overrideConfig != null) SaveConfig(overrideConfig);

        var ffmpeg = FindFfmpegPath();
        if (ffmpeg == null)
            return (false, "Motor FFmpeg não instalado. Autorize a instalação na tela de Live para transmitir pelo Modo Console.");

        if (string.IsNullOrWhiteSpace(_config.StreamKey) && !_config.Platform.Equals("custom", StringComparison.OrdinalIgnoreCase))
            return (false, "Cole a Chave de Transmissão (Stream Key) da sua plataforma antes de iniciar a live.");

        var rtmpUrl = BuildRtmpDestination(_config);
        if (string.IsNullOrWhiteSpace(rtmpUrl))
            return (false, "Servidor RTMP inválido. Verifique a URL do servidor e a chave.");

        await StopConsoleStreamAsync();

        var diag = _remote.BuildQuickDiag();
        var encChoice = _config.Encoder.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? (diag.GpuVendor switch { "nvidia" => "nvenc", "amd" => "amf", "intel" => "qsv", _ => "x264" })
            : _config.Encoder.ToLowerInvariant();

        var (w, h) = ParseResolution(_config.Resolution);
        int fps = Math.Clamp(_config.Fps, 24, 60);
        int kbps = Math.Clamp(_config.BitrateKbps, 1200, 15000);
        int gop = fps * 2;

        var vf = _config.VerticalMode
            ? "crop=ih*9/16:ih,scale=720:1280:flags=lanczos"
            : $"scale={w}:{h}:flags=fast_bilinear";

        string videoArgs = encChoice switch
        {
            "nvenc" => $"-c:v h264_nvenc -preset p4 -tune ll -rc cbr -b:v {kbps}k -maxrate {kbps}k -bufsize {kbps * 2}k -pix_fmt yuv420p -g {gop}",
            "amf" => $"-c:v h264_amf -usage ultralowlatency -quality balanced -rc cbr -b:v {kbps}k -maxrate {kbps}k -bufsize {kbps * 2}k -pix_fmt yuv420p -g {gop}",
            "qsv" => $"-c:v h264_qsv -preset veryfast -b:v {kbps}k -maxrate {kbps}k -bufsize {kbps * 2}k -pix_fmt yuv420p -g {gop}",
            _ => $"-c:v libx264 -preset veryfast -tune zerolatency -b:v {kbps}k -maxrate {kbps}k -bufsize {kbps * 2}k -pix_fmt yuv420p -g {gop}"
        };

        string audioInput = !string.IsNullOrWhiteSpace(_config.AudioDevice)
            ? $"-f dshow -i audio=\"{_config.AudioDevice.Replace("\"", "\\\"")}\""
            : "-f lavfi -i anullsrc=channel_layout=stereo:sample_rate=44100";

        string args =
            $"-hide_banner -loglevel warning -stats " +
            $"-f gdigrab -framerate {fps} -draw_mouse 1 -i desktop " +
            $"{audioInput} " +
            $"-vf \"{vf}\" {videoArgs} " +
            $"-c:a aac -b:a 160k -ar 44100 " +
            $"-f flv \"{rtmpUrl}\"";

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                StandardErrorEncoding = Encoding.UTF8
            };

            var proc = Process.Start(psi);
            if (proc == null) return (false, "Falha ao iniciar o processo FFmpeg.");

            lock (_procLock)
            {
                _ffmpegProc = proc;
                _streamStartedAt = DateTimeOffset.UtcNow;
            }

            _stats = new BroadcastStatsDto
            {
                IsLive = true,
                Mode = "console",
                Platform = _config.Platform,
                EncoderUsed = encChoice.ToUpperInvariant(),
                StatusText = $"AO VIVO em {PlatformDisplayName(_config.Platform)} ({encChoice.ToUpperInvariant()})"
            };
            OnStatsChanged?.Invoke(_stats);

            _ = Task.Run(() => MonitorFfmpegProcessAsync(proc));

            // Wait briefly to catch immediate auth/connection errors
            await Task.Delay(1200);
            if (proc.HasExited)
            {
                return (false, _stats.LastError ?? "A transmissão foi encerrada imediatamente. Verifique sua Chave de Transmissão e conexão.");
            }

            return (true, $"Transmissão iniciada em {PlatformDisplayName(_config.Platform)} via {encChoice.ToUpperInvariant()}!");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao iniciar live: {ex.Message}");
        }
    }

    public async Task<(bool Ok, string Message)> StopConsoleStreamAsync()
    {
        Process? proc;
        lock (_procLock)
        {
            proc = _ffmpegProc;
            _ffmpegProc = null;
        }

        if (proc != null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    try { await proc.StandardInput.WriteAsync("q"); await proc.StandardInput.FlushAsync(); } catch { }
                    if (!proc.WaitForExit(2200))
                        proc.Kill(true);
                }
            }
            catch { }
            finally { proc.Dispose(); }
        }

        _stats = new BroadcastStatsDto
        {
            IsLive = false,
            Mode = _config.Mode,
            Platform = _config.Platform,
            StatusText = "Transmissão encerrada"
        };
        OnStatsChanged?.Invoke(_stats);
        return (true, "Transmissão encerrada.");
    }

    private async Task MonitorFfmpegProcessAsync(Process proc)
    {
        string? lastErrLine = null;
        var lastPush = DateTimeOffset.MinValue;
        try
        {
            var buf = new char[512];
            var sb = new StringBuilder();
            while (!proc.HasExited)
            {
                int n = await proc.StandardError.ReadAsync(buf, 0, buf.Length);
                if (n <= 0) break;
                sb.Append(buf, 0, n);
                var text = sb.ToString();
                if (text.Contains('\r') || text.Contains('\n'))
                {
                    var parts = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    sb.Clear();
                    foreach (var line in parts)
                    {
                        if (line.Contains("fps=", StringComparison.OrdinalIgnoreCase))
                        {
                            var now = DateTimeOffset.UtcNow;
                            if ((now - lastPush).TotalMilliseconds >= 1400)
                            {
                                lastPush = now;
                                var fpsM = Regex.Match(line, @"fps=\s*([\d\.]+)");
                                var brM = Regex.Match(line, @"bitrate=\s*([\d\.]+)kbits");
                                if (fpsM.Success && double.TryParse(fpsM.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var fpsVal))
                                    _stats.Fps = Math.Round(fpsVal, 1);
                                if (brM.Success && double.TryParse(brM.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var brVal))
                                    _stats.BitrateKbps = Math.Round(brVal, 0);
                                _stats.ElapsedSeconds = (long)(now - _streamStartedAt).TotalSeconds;
                                OnStatsChanged?.Invoke(_stats);
                            }
                        }
                        else if (!string.IsNullOrWhiteSpace(line) &&
                                 (line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                                  line.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
                                  line.Contains("Input/output", StringComparison.OrdinalIgnoreCase)))
                        {
                            lastErrLine = line.Trim();
                        }
                    }
                }
            }
        }
        catch { }

        bool wasCurrent;
        lock (_procLock)
        {
            wasCurrent = _ffmpegProc == proc;
            if (wasCurrent) _ffmpegProc = null;
        }
        if (wasCurrent)
        {
            _stats.IsLive = false;
            _stats.LastError = lastErrLine;
            _stats.StatusText = lastErrLine != null ? $"Erro: {lastErrLine}" : "Transmissão finalizada";
            OnStatsChanged?.Invoke(_stats);
        }
    }

    // ═══════════════════════ MODE 2: STUDIO MODE (OBS STUDIO + WEBSOCKET v5) ═══════════════════════

    public string? FindObsPath()
    {
        string[] candidates =
        {
            @"C:\Program Files\obs-studio\bin\64bit\obs64.exe",
            @"C:\Program Files (x86)\obs-studio\bin\64bit\obs64.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "obs-studio", "bin", "64bit", "obs64.exe")
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    public async Task<(bool Ok, string Message)> InstallObsAsync(CancellationToken ct = default)
    {
        try
        {
            OnInstallProgress?.Invoke("obs", 8, "Consultando versão oficial mais recente do OBS Studio no GitHub...");
            using var resp = await Http.GetAsync("https://api.github.com/repos/obsproject/obs-studio/releases/latest", ct);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));

            string url = "";
            string fileName = "OBS-Studio-Windows-Installer.exe";
            if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var dl = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                    if (name.Contains("Windows-x64-Installer", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        url = dl;
                        fileName = name;
                        break;
                    }
                    if (string.IsNullOrEmpty(url) && name.EndsWith("Installer.exe", StringComparison.OrdinalIgnoreCase) && !name.Contains("arm64", StringComparison.OrdinalIgnoreCase))
                    {
                        url = dl;
                        fileName = name;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(url))
                return (false, "Não foi possível localizar o instalador oficial do OBS Studio.");

            var localPath = Path.Combine(Path.GetTempPath(), "LumeStation-Installers", fileName);
            Directory.CreateDirectory(Path.GetDirectoryName(localPath)!);

            await DownloadWithProgressAsync(url, localPath, (pct, mbDone, mbTotal) =>
            {
                int mapped = 12 + (int)Math.Round(pct * 0.72);
                var sz = mbTotal > 0 ? $"{mbDone:0.0} / {mbTotal:0.0} MB" : $"{mbDone:0.0} MB";
                OnInstallProgress?.Invoke("obs", mapped, $"Baixando OBS Studio oficial... {sz}");
            }, ct);

            OnInstallProgress?.Invoke("obs", 88, "Executando instalador oficial do OBS Studio...");
            using var proc = Process.Start(new ProcessStartInfo { FileName = localPath, UseShellExecute = true });
            if (proc != null) await proc.WaitForExitAsync(ct);

            OnInstallProgress?.Invoke("obs", 100, "OBS Studio finalizado!");
            if (FindObsPath() != null)
            {
                var cfg = await AutoConfigureObsAsync(ct);
                return (true, $"OBS Studio instalado! {cfg.Message}");
            }
            return (true, "Instalador do OBS Studio concluído.");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao instalar OBS Studio: {ex.Message}");
        }
    }

    /// <summary>
    /// Creates an optimized OBS Studio profile ("LumeStation") calibrated for the PC's GPU + upload speed
    /// and enables OBS WebSocket v5 (port 4455) so LumeStation can control OBS with 1 click!
    /// </summary>
    public async Task<(bool Ok, string Message)> AutoConfigureObsAsync(CancellationToken ct = default)
    {
        try
        {
            var diag = await _remote.RunDiagnosticsAsync(ct);
            var obsRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "obs-studio");
            var profileDir = Path.Combine(obsRoot, "basic", "profiles", "LumeStation");
            var wsDir = Path.Combine(obsRoot, "plugin_config", "obs-websocket");
            Directory.CreateDirectory(profileDir);
            Directory.CreateDirectory(wsDir);

            var (outW, outH) = _config.VerticalMode ? (720, 1280) : ParseResolution(diag.RecommendedLiveRes);
            string obsEnc = diag.GpuVendor switch
            {
                "nvidia" => "nvenc",
                "amd" => "amd",
                "intel" => "qsv",
                _ => "x264"
            };

            var basicIni = $"""
                [General]
                Name=LumeStation

                [Output]
                Mode=Simple

                [SimpleOutput]
                VBitrate={diag.RecommendedLiveKbps}
                ABitrate=160
                StreamEncoder={obsEnc}
                Preset=p4
                RecQuality=Stream

                [Video]
                BaseCX={diag.ScreenWidth}
                BaseCY={diag.ScreenHeight}
                OutputCX={outW}
                OutputCY={outH}
                FPSCommon={diag.RecommendedLiveFps}
                """;
            await File.WriteAllTextAsync(Path.Combine(profileDir, "basic.ini"), basicIni, Encoding.UTF8, ct);

            // Configure platform RTMP target if stream key is already filled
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

            // Enable OBS WebSocket v5 server (localhost only)
            var wsCfgPath = Path.Combine(wsDir, "config.json");
            if (!File.Exists(wsCfgPath))
            {
                var wsCfg = new
                {
                    server_enabled = true,
                    server_port = _config.ObsPort > 0 ? _config.ObsPort : 4455,
                    auth_required = !string.IsNullOrWhiteSpace(_config.ObsPassword),
                    server_password = _config.ObsPassword ?? "",
                    alerts_enabled = false
                };
                await File.WriteAllTextAsync(wsCfgPath, JsonSerializer.Serialize(wsCfg, JsonOpts), Encoding.UTF8, ct);
            }

            return (true, $"Perfil 'LumeStation' criado no OBS ({diag.EncoderLabel}, {outW}x{outH}@{diag.RecommendedLiveFps}fps, {diag.RecommendedLiveKbps} kbps) e OBS WebSocket ativado!");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao configurar perfil do OBS: {ex.Message}");
        }
    }

    public (bool Ok, string Message) LaunchObs(bool minimized = false)
    {
        var exe = FindObsPath();
        if (exe == null) return (false, "OBS Studio não encontrado.");
        try
        {
            var args = "--profile \"LumeStation\"" + (minimized ? " --minimize-to-tray" : "");
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
                UseShellExecute = true
            });
            return (true, "OBS Studio iniciado com o perfil LumeStation!");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao iniciar OBS Studio: {ex.Message}");
        }
    }

    public async Task<(bool Ok, string Message, ObsStateDto State)> ConnectObsAsync(string? host = null, int? port = null, string? password = null)
    {
        await DisconnectObsAsync();

        var h = string.IsNullOrWhiteSpace(host) ? (_config.ObsHost ?? "127.0.0.1") : host.Trim();
        var p = port is > 0 ? port.Value : (_config.ObsPort > 0 ? _config.ObsPort : 4455);
        var pwd = password ?? _config.ObsPassword ?? "";

        _config.ObsHost = h;
        _config.ObsPort = p;
        _config.ObsPassword = pwd;
        SaveConfig(_config);

        try
        {
            _obsCts = new CancellationTokenSource();
            _obsWs = new ClientWebSocket();
            using var connectTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _obsWs.ConnectAsync(new Uri($"ws://{h}:{p}"), connectTimeout.Token);

            // Step 1: Receive Hello (op 0)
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

            // Step 2: Send Identify (op 1)
            object identifyPayload = authString != null
                ? new { op = 1, d = new { rpcVersion = 1, authentication = authString } }
                : new { op = 1, d = new { rpcVersion = 1 } };
            await SendObsJsonAsync(_obsWs, identifyPayload, connectTimeout.Token);

            // Step 3: Expect Identified (op 2)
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

            // Start background listener loop (event-driven, 0% idle CPU)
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
        try
        {
            return await tcs.Task;
        }
        finally
        {
            _obsPending.TryRemove(reqId, out _);
        }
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
                if (op == 7 && root.TryGetProperty("d", out var d7)) // RequestResponse
                {
                    var reqId = d7.TryGetProperty("requestId", out var idEl) ? idEl.GetString() ?? "" : "";
                    if (_obsPending.TryRemove(reqId, out var tcs))
                    {
                        var data = d7.TryGetProperty("responseData", out var rd) ? rd.Clone() : default;
                        tcs.TrySetResult(data);
                    }
                }
                else if (op == 5 && root.TryGetProperty("d", out var d5)) // Event
                {
                    var evType = d5.TryGetProperty("eventType", out var et) ? et.GetString() ?? "" : "";
                    var evData = d5.TryGetProperty("eventData", out var ed) ? ed : default;
                    bool changed = false;
                    if (evType == "StreamStateChanged" && evData.ValueKind == JsonValueKind.Object &&
                        evData.TryGetProperty("outputActive", out var sa))
                    {
                        _obsState.Streaming = sa.GetBoolean();
                        _stats.IsLive = _obsState.Streaming;
                        _stats.Mode = "obs";
                        _stats.StatusText = _obsState.Streaming ? "OBS AO VIVO" : "OBS Conectado";
                        OnStatsChanged?.Invoke(_stats);
                        changed = true;
                    }
                    else if (evType == "RecordStateChanged" && evData.ValueKind == JsonValueKind.Object &&
                             evData.TryGetProperty("outputActive", out var ra))
                    {
                        _obsState.Recording = ra.GetBoolean();
                        _stats.IsRecording = _obsState.Recording;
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

    // ═══════════════════════ HELPERS ═══════════════════════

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

    private static (int W, int H) ParseResolution(string? res)
    {
        var parts = (res ?? "1920x1080").Split('x', 'X');
        if (parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h))
            return (Math.Clamp(w, 640, 3840), Math.Clamp(h, 360, 2160));
        return (1920, 1080);
    }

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

    private static bool IsProcessRunning(string name)
    {
        var procs = Process.GetProcessesByName(name);
        bool any = procs.Length > 0;
        foreach (var p in procs) p.Dispose();
        return any;
    }

    public void Dispose()
    {
        try { _ = StopConsoleStreamAsync(); } catch { }
        try { _ = DisconnectObsAsync(); } catch { }
    }
}
