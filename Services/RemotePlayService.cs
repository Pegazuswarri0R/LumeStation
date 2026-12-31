using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;

namespace LumeConsole.Services;

public sealed class RemoteAppStatusDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Installed { get; set; }
    public bool Running { get; set; }
    public string? ExePath { get; set; }
    public string? ConfigDir { get; set; }
    public string OfficialUrl { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Recommended { get; set; }
}

public sealed class RemoteNetworkDiagDto
{
    public string Gpu { get; set; } = "";
    public string GpuVendor { get; set; } = "cpu"; // nvidia | amd | intel | cpu
    public string Encoder { get; set; } = "software"; // nvenc | amdvce | quicksync | software
    public string EncoderLabel { get; set; } = "Software (CPU)";
    public string Codec { get; set; } = "H.264";
    public bool SupportsAv1 { get; set; }
    public int ScreenWidth { get; set; } = 1920;
    public int ScreenHeight { get; set; } = 1080;
    public string LanIp { get; set; } = "127.0.0.1";
    public string HostName { get; set; } = Environment.MachineName;
    public double UploadMbps { get; set; }
    public int LatencyMs { get; set; }
    public int RecommendedLanMbps { get; set; } = 60;
    public int RecommendedWanMbps { get; set; } = 15;
    public int RecommendedLiveKbps { get; set; } = 6000;
    public string RecommendedLiveRes { get; set; } = "1920x1080";
    public int RecommendedLiveFps { get; set; } = 60;
    public string Summary { get; set; } = "";
    public long TestedAt { get; set; }
}

public sealed class RemotePlayStatusDto
{
    public RemoteAppStatusDto Apollo { get; set; } = new();
    public RemoteAppStatusDto Sunshine { get; set; } = new();
    public RemoteAppStatusDto Parsec { get; set; } = new();
    public string? ActiveHostId { get; set; }
    public string LanIp { get; set; } = "127.0.0.1";
    public string HostName { get; set; } = Environment.MachineName;
    public string PinUrl { get; set; } = "https://localhost:47990/pin";
    public string WebUiUrl { get; set; } = "https://localhost:47990/";
    public bool LumeRegisteredInHost { get; set; }
    public RemoteNetworkDiagDto? LastDiag { get; set; }
}

public sealed class RemotePlayService
{
    private static readonly HttpClient Http = CreateHttpClient();
    private readonly SettingsStore _store;
    private readonly SystemInfoService _sysInfo;
    private RemoteNetworkDiagDto? _lastDiag;

    public event Action<string, int, string>? OnInstallProgress;

    public RemotePlayService(SettingsStore store, SystemInfoService sysInfo)
    {
        _store = store;
        _sysInfo = sysInfo;
    }

    private static HttpClient CreateHttpClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(6) };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LumeStation", "2.6.0"));
        h.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return h;
    }

    public RemotePlayStatusDto GetStatus()
    {
        var apollo = DetectApollo();
        var sunshine = DetectSunshine(apollo.ExePath);
        var parsec = DetectParsec();
        var lanIp = GetLocalLanIp();

        string? activeHost = null;
        if (apollo.Installed) activeHost = "apollo";
        else if (sunshine.Installed) activeHost = "sunshine";

        bool lumeRegistered = false;
        var cfgDir = apollo.Installed ? apollo.ConfigDir : sunshine.ConfigDir;
        if (!string.IsNullOrWhiteSpace(cfgDir))
        {
            var appsFile = Path.Combine(cfgDir, "apps.json");
            try
            {
                if (File.Exists(appsFile))
                    lumeRegistered = File.ReadAllText(appsFile).Contains("LumeStation", StringComparison.OrdinalIgnoreCase);
            }
            catch { }
        }

        return new RemotePlayStatusDto
        {
            Apollo = apollo,
            Sunshine = sunshine,
            Parsec = parsec,
            ActiveHostId = activeHost,
            LanIp = lanIp,
            HostName = Environment.MachineName,
            PinUrl = "https://localhost:47990/pin",
            WebUiUrl = "https://localhost:47990/",
            LumeRegisteredInHost = lumeRegistered,
            LastDiag = _lastDiag ?? BuildQuickDiag()
        };
    }

    private static string? FindAcrossFixedDrives(params string[] relativePaths)
    {
        try
        {
            foreach (var drv in DriveInfo.GetDrives())
            {
                if (!drv.IsReady || drv.DriveType != DriveType.Fixed) continue;
                var root = drv.RootDirectory.FullName;
                foreach (var rel in relativePaths)
                {
                    var cand = Path.Combine(root, rel);
                    if (File.Exists(cand)) return cand;
                }
            }
        }
        catch { }
        return null;
    }

    private RemoteAppStatusDto DetectApollo()
    {
        string[] candidates =
        {
            @"C:\Program Files\Apollo\apollo.exe",
            @"C:\Program Files\Apollo\sunshine.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Apollo", "apollo.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Apollo", "apollo.exe")
        };

        var exe = candidates.FirstOrDefault(File.Exists)
            ?? FindAcrossFixedDrives(@"Program Files\Apollo\apollo.exe", @"Program Files\Apollo\sunshine.exe");
        string? cfgDir = null;
        if (!string.IsNullOrWhiteSpace(exe))
        {
            var installDir = Path.GetDirectoryName(exe)!;
            var localCfg = Path.Combine(installDir, "config");
            cfgDir = Directory.Exists(localCfg) ? localCfg : localCfg;
        }

        bool running = IsProcessRunning("apollo") ||
                       (exe != null && IsProcessRunningFrom("sunshine", "Apollo"));

        return new RemoteAppStatusDto
        {
            Id = "apollo",
            Name = "Apollo (Moonlight + Monitor Virtual)",
            Installed = exe != null,
            Running = running,
            ExePath = exe,
            ConfigDir = cfgDir,
            OfficialUrl = "https://github.com/ClassicOldSong/Apollo/releases/latest",
            Publisher = "ClassicOldSong (Open Source / Fork oficial do Sunshine)",
            Description = "Host de baixíssima latência compatível com Moonlight (TV, Xbox, Switch, Android, iOS, PC). Cria tela virtual automática na resolução exata do dispositivo remoto!",
            Recommended = true
        };
    }

    private RemoteAppStatusDto DetectSunshine(string? apolloExe)
    {
        string[] candidates =
        {
            @"C:\Program Files\Sunshine\sunshine.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Sunshine", "sunshine.exe")
        };

        var exe = candidates.FirstOrDefault(f => File.Exists(f) && !string.Equals(f, apolloExe, StringComparison.OrdinalIgnoreCase))
            ?? FindAcrossFixedDrives(@"Program Files\Sunshine\sunshine.exe");
        if (string.Equals(exe, apolloExe, StringComparison.OrdinalIgnoreCase)) exe = null;
        string? cfgDir = exe != null ? Path.Combine(Path.GetDirectoryName(exe)!, "config") : null;
        bool running = exe != null && IsProcessRunningFrom("sunshine", "Sunshine");

        return new RemoteAppStatusDto
        {
            Id = "sunshine",
            Name = "Sunshine (Host Moonlight Clássico)",
            Installed = exe != null,
            Running = running,
            ExePath = exe,
            ConfigDir = cfgDir,
            OfficialUrl = "https://github.com/LizardByte/Sunshine/releases/latest",
            Publisher = "LizardByte (Open Source)",
            Description = "Host oficial para clientes Moonlight em redes locais e remotas.",
            Recommended = false
        };
    }

    private RemoteAppStatusDto DetectParsec()
    {
        string[] candidates =
        {
            @"C:\Program Files\Parsec\parsecd.exe",
            @"C:\Program Files (x86)\Parsec\parsecd.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Parsec", "parsecd.exe")
        };

        var exe = candidates.FirstOrDefault(File.Exists)
            ?? FindAcrossFixedDrives(@"Program Files\Parsec\parsecd.exe", @"Program Files (x86)\Parsec\parsecd.exe");
        var cfgDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Parsec");
        bool running = IsProcessRunning("parsecd") || IsProcessRunning("pservice");

        return new RemoteAppStatusDto
        {
            Id = "parsec",
            Name = "Parsec (Versão Oficial)",
            Installed = exe != null,
            Running = running,
            ExePath = exe,
            ConfigDir = Directory.Exists(cfgDir) ? cfgDir : null,
            OfficialUrl = "https://builds.parsec.app/package/parsec-windows.exe",
            Publisher = "Parsec Cloud, Inc. (Unity)",
            Description = "Acesso remoto pela internet sem precisar abrir portas no roteador — ideal para jogar fora de casa ou co-op local online com amigos.",
            Recommended = true
        };
    }

    public RemoteNetworkDiagDto BuildQuickDiag()
    {
        var sys = _sysInfo.LoadCachedOrQuick();
        var (vendor, encoder, encLabel, codec, av1) = ClassifyGpu(sys.Gpu);
        var bounds = Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);

        return new RemoteNetworkDiagDto
        {
            Gpu = sys.Gpu,
            GpuVendor = vendor,
            Encoder = encoder,
            EncoderLabel = encLabel,
            Codec = codec,
            SupportsAv1 = av1,
            ScreenWidth = bounds.Width,
            ScreenHeight = bounds.Height,
            LanIp = GetLocalLanIp(),
            HostName = Environment.MachineName,
            UploadMbps = _lastDiag?.UploadMbps ?? 0,
            LatencyMs = _lastDiag?.LatencyMs ?? 0,
            RecommendedLanMbps = _lastDiag?.RecommendedLanMbps ?? (av1 ? 80 : 60),
            RecommendedWanMbps = _lastDiag?.RecommendedWanMbps ?? 20,
            RecommendedLiveKbps = _lastDiag?.RecommendedLiveKbps ?? 6000,
            RecommendedLiveRes = _lastDiag?.RecommendedLiveRes ?? "1920x1080",
            RecommendedLiveFps = _lastDiag?.RecommendedLiveFps ?? 60,
            Summary = _lastDiag?.Summary ?? $"GPU detectada: {sys.Gpu} → Encoder {encLabel} ({codec}). Clique em Testar Rede para calibrar o bitrate exato da sua internet.",
            TestedAt = _lastDiag?.TestedAt ?? 0
        };
    }

    /// <summary>
    /// Profiles GPU encoder + live internet upload speed &amp; latency so Apollo, Parsec, FFmpeg and OBS
    /// receive the highest quality settings that the user's machine + internet can sustain smoothly.
    /// </summary>
    public async Task<RemoteNetworkDiagDto> RunDiagnosticsAsync(CancellationToken ct = default)
    {
        var sys = _sysInfo.LoadCachedOrQuick();
        if (sys.Gpu.Contains("Detectando", StringComparison.OrdinalIgnoreCase))
            sys = await _sysInfo.RefreshAsync();

        var (vendor, encoder, encLabel, codec, av1) = ClassifyGpu(sys.Gpu);
        var bounds = Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
        var lanIp = GetLocalLanIp();

        int latencyMs = await MeasureLatencyMsAsync(ct);
        double uploadMbps = await MeasureUploadMbpsAsync(ct);

        int lanMbps = av1 ? 80 : (vendor == "cpu" ? 25 : 60);
        int wanMbps = uploadMbps > 0
            ? Math.Clamp((int)Math.Floor(uploadMbps * 0.72), 6, 45)
            : 15;

        // Calculate optimal live broadcast bitrate/res/fps based on measured upload + GPU
        int liveKbps;
        string liveRes;
        int liveFps;
        if (uploadMbps >= 14 && vendor != "cpu")
        {
            liveKbps = 6000;
            liveRes = "1920x1080";
            liveFps = 60;
        }
        else if (uploadMbps >= 8 && vendor != "cpu")
        {
            liveKbps = 4500;
            liveRes = "1280x720";
            liveFps = 60;
        }
        else if (uploadMbps >= 5)
        {
            liveKbps = 3200;
            liveRes = "1280x720";
            liveFps = 30;
        }
        else if (uploadMbps > 0)
        {
            liveKbps = Math.Clamp((int)(uploadMbps * 650), 1800, 2800);
            liveRes = "1280x720";
            liveFps = 30;
        }
        else
        {
            // Offline or upload probe blocked -> safe GPU defaults
            liveKbps = vendor != "cpu" ? 6000 : 3500;
            liveRes = vendor != "cpu" ? "1920x1080" : "1280x720";
            liveFps = vendor != "cpu" ? 60 : 30;
        }

        var uploadTxt = uploadMbps > 0 ? $"{uploadMbps:0.0} Mbps" : "não medido (usando padrão seguro)";
        var pingTxt = latencyMs > 0 ? $"{latencyMs} ms" : "--";
        var summary =
            $"GPU: {sys.Gpu} → {encLabel} ({codec}{(av1 ? " / AV1" : "")}) · " +
            $"Upload: {uploadTxt} · Ping: {pingTxt} · " +
            $"Remoto LAN: {lanMbps} Mbps / Internet: {wanMbps} Mbps · Live: {liveRes}@{liveFps}fps ({liveKbps} kbps).";

        _lastDiag = new RemoteNetworkDiagDto
        {
            Gpu = sys.Gpu,
            GpuVendor = vendor,
            Encoder = encoder,
            EncoderLabel = encLabel,
            Codec = codec,
            SupportsAv1 = av1,
            ScreenWidth = bounds.Width,
            ScreenHeight = bounds.Height,
            LanIp = lanIp,
            HostName = Environment.MachineName,
            UploadMbps = Math.Round(uploadMbps, 1),
            LatencyMs = latencyMs,
            RecommendedLanMbps = lanMbps,
            RecommendedWanMbps = wanMbps,
            RecommendedLiveKbps = liveKbps,
            RecommendedLiveRes = liveRes,
            RecommendedLiveFps = liveFps,
            Summary = summary,
            TestedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        return _lastDiag;
    }

    public async Task<(bool Ok, string Message)> InstallAppAsync(string appId, CancellationToken ct = default)
    {
        appId = (appId ?? "").Trim().ToLowerInvariant();
        try
        {
            string downloadUrl;
            string fileName;
            string displayName;

            if (appId == "apollo")
            {
                displayName = "Apollo";
                OnInstallProgress?.Invoke(appId, 8, "Consultando versão oficial mais recente do Apollo no GitHub...");
                (downloadUrl, fileName) = await ResolveGitHubInstallerAsync(
                    "https://api.github.com/repos/ClassicOldSong/Apollo/releases/latest",
                    name => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !name.Contains("portable", StringComparison.OrdinalIgnoreCase),
                    ct);
            }
            else if (appId == "sunshine")
            {
                displayName = "Sunshine";
                OnInstallProgress?.Invoke(appId, 8, "Consultando versão oficial mais recente do Sunshine no GitHub...");
                (downloadUrl, fileName) = await ResolveGitHubInstallerAsync(
                    "https://api.github.com/repos/LizardByte/Sunshine/releases/latest",
                    name => name.Contains("windows-installer", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase),
                    ct);
            }
            else if (appId == "parsec")
            {
                displayName = "Parsec (Oficial)";
                downloadUrl = "https://builds.parsec.app/package/parsec-windows.exe";
                fileName = "parsec-windows.exe";
            }
            else
            {
                return (false, "Aplicativo desconhecido.");
            }

            if (string.IsNullOrWhiteSpace(downloadUrl))
                return (false, $"Não foi possível localizar o instalador oficial de {displayName}. Verifique sua conexão.");

            var tempDir = Path.Combine(Path.GetTempPath(), "LumeStation-Installers");
            Directory.CreateDirectory(tempDir);
            var localPath = Path.Combine(tempDir, fileName);

            OnInstallProgress?.Invoke(appId, 15, $"Baixando instalador oficial de {displayName}...");
            await DownloadFileWithProgressAsync(downloadUrl, localPath, (pct, mbDone, mbTotal) =>
            {
                int mapped = 15 + (int)Math.Round(pct * 0.65);
                var sizeInfo = mbTotal > 0 ? $"{mbDone:0.0} / {mbTotal:0.0} MB" : $"{mbDone:0.0} MB";
                OnInstallProgress?.Invoke(appId, mapped, $"Baixando {displayName}... {sizeInfo}");
            }, ct);

            OnInstallProgress?.Invoke(appId, 85, $"Executando instalador oficial de {displayName} (confirme o UAC se solicitado)...");
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = localPath,
                UseShellExecute = true
            });

            if (proc != null)
                await proc.WaitForExitAsync(ct);

            OnInstallProgress?.Invoke(appId, 100, $"{displayName} finalizado!");
            var st = GetStatus();
            bool nowInstalled = appId switch
            {
                "apollo" => st.Apollo.Installed,
                "sunshine" => st.Sunshine.Installed,
                "parsec" => st.Parsec.Installed,
                _ => false
            };

            if (nowInstalled && (appId == "apollo" || appId == "sunshine"))
            {
                var cfgRes = await AutoConfigureHostAsync(appId, ct);
                return (true, $"{displayName} instalado! {cfgRes.Message}");
            }

            return nowInstalled
                ? (true, $"{displayName} instalado e pronto para uso no LumeStation!")
                : (true, $"Instalador de {displayName} concluído. Clique em Atualizar Status se o instalador ainda estiver terminando em segundo plano.");
        }
        catch (OperationCanceledException)
        {
            return (false, "Instalação cancelada.");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao instalar {appId}: {ex.Message}");
        }
    }

    /// <summary>
    /// Writes optimal hardware/network settings into Apollo/Sunshine's sunshine.conf + registers LumeStation in apps.json
    /// so Moonlight clients (TV, Xbox, Switch, Tablet, Phone) open straight into LumeStation.
    /// </summary>
    public async Task<(bool Ok, string Message)> AutoConfigureHostAsync(string? targetHost = null, CancellationToken ct = default)
    {
        var status = GetStatus();
        var host = (targetHost ?? status.ActiveHostId ?? "apollo").ToLowerInvariant() == "sunshine" && status.Sunshine.Installed
            ? status.Sunshine
            : (status.Apollo.Installed ? status.Apollo : status.Sunshine);

        if (!host.Installed || string.IsNullOrWhiteSpace(host.ConfigDir))
            return (false, "Instale o Apollo (ou Sunshine) antes de aplicar a auto-configuração.");

        var diag = _lastDiag ?? await RunDiagnosticsAsync(ct);
        var isApollo = host.Id == "apollo";

        var desiredConf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sunshine_name"] = $"LumeStation-{Environment.MachineName}",
            ["encoder"] = diag.Encoder,
            ["hevc_mode"] = diag.GpuVendor == "cpu" ? "0" : "2",
            ["av1_mode"] = diag.SupportsAv1 ? "2" : "0",
            ["min_threads"] = "2",
            ["fec_percentage"] = "20",
            ["upnp"] = "enabled",
            ["gamepad"] = "x360",
            ["channels"] = "2"
        };

        if (diag.Encoder == "nvenc")
        {
            desiredConf["nvenc_preset"] = "4";
            desiredConf["nvenc_twopass"] = "quarter_res";
            desiredConf["nvenc_spatial_aq"] = "enabled";
        }

        // Merge into existing sunshine.conf safely
        var confPath = Path.Combine(host.ConfigDir, "sunshine.conf");
        var mergedConf = BuildMergedSunshineConf(confPath, desiredConf);

        // Merge LumeStation entry into apps.json
        var appsPath = Path.Combine(host.ConfigDir, "apps.json");
        var mergedApps = BuildMergedAppsJson(appsPath, isApollo);

        // Also tune Parsec config.txt if Parsec is installed (AppData is user-writable!)
        string parsecNote = "";
        if (status.Parsec.Installed && !string.IsNullOrWhiteSpace(status.Parsec.ConfigDir))
        {
            try
            {
                ConfigureParsecOptimal(status.Parsec.ConfigDir, diag);
                parsecNote = " + Parsec calibrado";
            }
            catch { }
        }

        // Write files (use temp + elevated copy fallback if ConfigDir is in Program Files)
        var (wrote, err) = await WriteProtectedConfigFilesAsync(host.ConfigDir, new Dictionary<string, string>
        {
            ["sunshine.conf"] = mergedConf,
            ["apps.json"] = mergedApps
        }, ct);

        if (!wrote)
            return (false, $"Não foi possível gravar a configuração em {host.ConfigDir}: {err}");

        return (true, $"Auto-configurado ({diag.EncoderLabel} · {diag.Codec}{(diag.SupportsAv1 ? "/AV1" : "")} · LAN {diag.RecommendedLanMbps} Mbps / Internet {diag.RecommendedWanMbps} Mbps) + LumeStation registrado no Moonlight{parsecNote}!");
    }

    public async Task<(bool Ok, string Message)> StartHostAsync(string? targetHost = null)
    {
        var st = GetStatus();
        var host = (targetHost ?? st.ActiveHostId ?? "apollo").ToLowerInvariant() == "sunshine" && st.Sunshine.Installed
            ? st.Sunshine
            : (st.Apollo.Installed ? st.Apollo : st.Sunshine);

        if (!host.Installed || string.IsNullOrWhiteSpace(host.ExePath))
            return (false, "Apollo/Sunshine não encontrado.");

        if (host.Running)
            return (true, $"{host.Name} já está ativo e pronto para conexões Moonlight!");

        try
        {
            // Try Windows service first (ApolloService or SunshineService), fallback to direct executable launch
            var svcName = host.Id == "apollo" ? "ApolloService" : "SunshineService";
            bool startedSvc = await TryServiceCommandAsync("start", svcName);
            if (!startedSvc && host.Id == "apollo")
                startedSvc = await TryServiceCommandAsync("start", "SunshineService");

            if (!startedSvc)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = host.ExePath,
                    WorkingDirectory = Path.GetDirectoryName(host.ExePath) ?? "",
                    UseShellExecute = true
                });
            }

            await Task.Delay(900);
            return (true, $"{host.Name} iniciado! Abra o Moonlight na TV/Console/Celular e conecte em {st.LanIp}.");
        }
        catch (Exception ex)
        {
            return (false, $"Falha ao iniciar {host.Name}: {ex.Message}");
        }
    }

    public async Task<(bool Ok, string Message)> StopHostAsync(string? targetHost = null)
    {
        try
        {
            await TryServiceCommandAsync("stop", "ApolloService");
            await TryServiceCommandAsync("stop", "SunshineService");
            foreach (var name in new[] { "apollo", "sunshine" })
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try { p.Kill(); } catch { }
                    finally { p.Dispose(); }
                }
            }
            return (true, "Serviço de transmissão remota parado.");
        }
        catch (Exception ex)
        {
            return (false, $"Não foi possível parar o serviço: {ex.Message}");
        }
    }

    public (bool Ok, string Message) LaunchParsec()
    {
        var p = DetectParsec();
        if (!p.Installed || string.IsNullOrWhiteSpace(p.ExePath))
            return (false, "Parsec não está instalado.");

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = p.ExePath,
                WorkingDirectory = Path.GetDirectoryName(p.ExePath) ?? "",
                UseShellExecute = true
            });
            return (true, "Parsec aberto!");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao abrir Parsec: {ex.Message}");
        }
    }

    private static void ConfigureParsecOptimal(string parsecDir, RemoteNetworkDiagDto diag)
    {
        Directory.CreateDirectory(parsecDir);
        var cfgPath = Path.Combine(parsecDir, "config.txt");
        var lines = File.Exists(cfgPath) ? File.ReadAllLines(cfgPath).ToList() : new List<string>();
        var desired = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["encoder_bitrate"] = Math.Clamp(diag.RecommendedWanMbps, 10, 50).ToString(),
            ["encoder_h265"] = diag.GpuVendor != "cpu" ? "1" : "0",
            ["encoder_fps"] = "60",
            ["host_resolution_x"] = "0",
            ["host_resolution_y"] = "0",
            ["host_virtual_monitors"] = "0"
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < lines.Count; i++)
        {
            var t = lines[i].Trim();
            var eq = t.IndexOf('=');
            if (eq <= 0) continue;
            var key = t[..eq].Trim();
            if (desired.TryGetValue(key, out var val))
            {
                lines[i] = $"{key} = {val}";
                seen.Add(key);
            }
        }
        foreach (var kv in desired)
        {
            if (!seen.Contains(kv.Key))
                lines.Add($"{kv.Key} = {kv.Value}");
        }
        File.WriteAllLines(cfgPath, lines, Encoding.UTF8);
    }

    private static string BuildMergedSunshineConf(string confPath, Dictionary<string, string> desired)
    {
        var lines = new List<string>();
        try
        {
            if (File.Exists(confPath))
                lines.AddRange(File.ReadAllLines(confPath));
        }
        catch { }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < lines.Count; i++)
        {
            var t = lines[i].Trim();
            if (string.IsNullOrEmpty(t) || t.StartsWith('#')) continue;
            var eq = t.IndexOf('=');
            if (eq <= 0) continue;
            var key = t[..eq].Trim();
            if (desired.TryGetValue(key, out var val))
            {
                lines[i] = $"{key} = {val}";
                seen.Add(key);
            }
        }

        foreach (var kv in desired)
        {
            if (!seen.Contains(kv.Key))
                lines.Add($"{kv.Key} = {kv.Value}");
        }
        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    private static string BuildMergedAppsJson(string appsPath, bool isApollo)
    {
        JsonObject root;
        try
        {
            root = File.Exists(appsPath)
                ? (JsonNode.Parse(File.ReadAllText(appsPath)) as JsonObject ?? new JsonObject())
                : new JsonObject();
        }
        catch
        {
            root = new JsonObject();
        }

        if (root["env"] == null)
            root["env"] = new JsonObject { ["PATH"] = "$(PATH);$(HOME)\\.local\\bin" };

        var apps = root["apps"] as JsonArray ?? new JsonArray();
        root["apps"] = apps;

        // Remove older LumeStation entry so we refresh path cleanly
        for (int i = apps.Count - 1; i >= 0; i--)
        {
            var n = apps[i]?["name"]?.GetValue<string>() ?? "";
            if (n.Contains("LumeStation", StringComparison.OrdinalIgnoreCase))
                apps.RemoveAt(i);
        }

        var exePath = Application.ExecutablePath;
        var lumeApp = new JsonObject
        {
            ["name"] = "LumeStation (Console Mode)",
            ["detached"] = new JsonArray { $"\"{exePath}\"" },
            ["working-dir"] = Path.GetDirectoryName(exePath) ?? "",
            ["auto-detach"] = true,
            ["wait-all"] = false,
            ["exit-timeout"] = 5
        };

        if (isApollo)
        {
            // Apollo native virtual display match!
            lumeApp["always-use-virtual-display"] = true;
        }

        apps.Insert(0, lumeApp);
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static async Task<(bool Ok, string? Error)> WriteProtectedConfigFilesAsync(
        string targetDir,
        Dictionary<string, string> files,
        CancellationToken ct)
    {
        try
        {
            Directory.CreateDirectory(targetDir);
            foreach (var kv in files)
            {
                var dest = Path.Combine(targetDir, kv.Key);
                if (File.Exists(dest) && !File.Exists(dest + ".lume-backup"))
                    File.Copy(dest, dest + ".lume-backup", false);
                await File.WriteAllTextAsync(dest, kv.Value, Encoding.UTF8, ct);
            }
            return (true, null);
        }
        catch (UnauthorizedAccessException)
        {
            // Program Files requires UAC elevation -> stage to temp and copy cleanly via elevated PowerShell
            try
            {
                var stageDir = Path.Combine(Path.GetTempPath(), $"lume-cfg-{Guid.NewGuid():N}");
                Directory.CreateDirectory(stageDir);
                var copyCmds = new StringBuilder();
                copyCmds.AppendLine($"New-Item -ItemType Directory -Path '{targetDir.Replace("'", "''")}' -Force | Out-Null");
                foreach (var kv in files)
                {
                    var src = Path.Combine(stageDir, kv.Key);
                    var dst = Path.Combine(targetDir, kv.Key);
                    await File.WriteAllTextAsync(src, kv.Value, Encoding.UTF8, ct);
                    copyCmds.AppendLine($"Copy-Item -Path '{src.Replace("'", "''")}' -Destination '{dst.Replace("'", "''")}' -Force");
                }
                var scriptPath = Path.Combine(stageDir, "apply.ps1");
                await File.WriteAllTextAsync(scriptPath, copyCmds.ToString(), Encoding.UTF8, ct);

                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                });
                if (proc != null)
                {
                    await proc.WaitForExitAsync(ct);
                    try { Directory.Delete(stageDir, true); } catch { }
                    return proc.ExitCode == 0 ? (true, null) : (false, "Permissão de administrador recusada.");
                }
                return (false, "Não foi possível elevar permissão.");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static async Task<(string Url, string FileName)> ResolveGitHubInstallerAsync(
        string apiUrl,
        Func<string, bool> assetMatch,
        CancellationToken ct)
    {
        using var resp = await Http.GetAsync(apiUrl, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                if (!string.IsNullOrWhiteSpace(url) && assetMatch(name))
                    return (url, name);
            }
        }
        return ("", "");
    }

    private static async Task DownloadFileWithProgressAsync(
        string url,
        string destinationPath,
        Action<int, double, double> onProgress,
        CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long totalBytes = resp.Content.Headers.ContentLength ?? -1;
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        await using var fs = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

        var buffer = new byte[81920];
        long downloaded = 0;
        int lastPct = -1;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            await fs.WriteAsync(buffer.AsMemory(0, read), ct);
            downloaded += read;
            int pct = totalBytes > 0 ? (int)Math.Clamp(downloaded * 100L / totalBytes, 0, 100) : 50;
            if (pct != lastPct)
            {
                lastPct = pct;
                onProgress(pct, downloaded / 1048576.0, totalBytes > 0 ? totalBytes / 1048576.0 : 0);
            }
        }
    }

    private static async Task<int> MeasureLatencyMsAsync(CancellationToken ct)
    {
        try
        {
            using var quick = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
            var sw = Stopwatch.StartNew();
            using var r = await quick.GetAsync("https://www.gstatic.com/generate_204", ct);
            sw.Stop();
            return (int)Math.Max(1, sw.ElapsedMilliseconds);
        }
        catch { return 0; }
    }

    private static async Task<double> MeasureUploadMbpsAsync(CancellationToken ct)
    {
        try
        {
            using var quick = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            // 1.5 MB upload probe to Cloudflare's public speed-test endpoint
            var payload = new byte[1536 * 1024];
            new Random(42).NextBytes(payload);
            using var content = new ByteArrayContent(payload);
            var sw = Stopwatch.StartNew();
            using var resp = await quick.PostAsync("https://speed.cloudflare.com/__up", content, ct);
            sw.Stop();
            if (resp.IsSuccessStatusCode && sw.Elapsed.TotalSeconds > 0.02)
            {
                double bits = payload.Length * 8.0;
                return (bits / sw.Elapsed.TotalSeconds) / 1_000_000.0;
            }
        }
        catch { }
        return 0;
    }

    public static (string Vendor, string Encoder, string Label, string Codec, bool SupportsAv1) ClassifyGpu(string? gpuName)
    {
        var g = (gpuName ?? "").ToUpperInvariant();
        if (g.Contains("NVIDIA") || g.Contains("GEFORCE") || g.Contains("RTX") || g.Contains("GTX"))
        {
            bool av1 = g.Contains("RTX 40") || g.Contains("RTX 50");
            return ("nvidia", "nvenc", "NVIDIA NVENC (Hardware)", "HEVC H.265", av1);
        }
        if (g.Contains("AMD") || g.Contains("RADEON"))
        {
            bool av1 = g.Contains("RX 7") || g.Contains("RX 8") || g.Contains("RX 9");
            return ("amd", "amdvce", "AMD AMF / VCE (Hardware)", "HEVC H.265", av1);
        }
        if (g.Contains("INTEL") || g.Contains("ARC") || g.Contains("UHD") || g.Contains("IRIS"))
        {
            bool av1 = g.Contains("ARC");
            return ("intel", "quicksync", "Intel QuickSync (Hardware)", "HEVC H.265", av1);
        }
        return ("cpu", "software", "Software (CPU x264)", "H.264", false);
    }

    public static string GetLocalLanIp()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var desc = (ni.Description + " " + ni.Name).ToLowerInvariant();
                if (desc.Contains("virtual") || desc.Contains("vmware") || desc.Contains("vbox") || desc.Contains("hyper-v") || desc.Contains("wsl"))
                    continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        return ua.Address.ToString();
                }
            }
        }
        catch { }
        return "127.0.0.1";
    }

    private static bool IsProcessRunning(string name)
    {
        var procs = Process.GetProcessesByName(name);
        bool any = procs.Length > 0;
        foreach (var p in procs) p.Dispose();
        return any;
    }

    private static bool IsProcessRunningFrom(string name, string folderMatch)
    {
        var procs = Process.GetProcessesByName(name);
        bool match = false;
        foreach (var p in procs)
        {
            try
            {
                var path = p.MainModule?.FileName ?? "";
                if (path.Contains(folderMatch, StringComparison.OrdinalIgnoreCase))
                    match = true;
            }
            catch { match = true; }
            finally { p.Dispose(); }
        }
        return match;
    }

    private static async Task<bool> TryServiceCommandAsync(string action, string serviceName)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "sc.exe",
                Arguments = $"{action} \"{serviceName}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (p == null) return false;
            await p.WaitForExitAsync();
            return p.ExitCode == 0;
        }
        catch { return false; }
    }
}
