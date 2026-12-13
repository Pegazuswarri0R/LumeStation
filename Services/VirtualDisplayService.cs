using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

namespace LumeConsole.Services;

public sealed class DisplayMonitorInfoDto
{
    public string DeviceName { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public bool IsPrimary { get; set; }
}

public sealed class VirtualDisplayStatusDto
{
    public int ActiveScreenCount { get; set; }
    public List<DisplayMonitorInfoDto> Screens { get; set; } = new();
    public bool VirtualDriverDetected { get; set; }
    public string VirtualDriverName { get; set; } = "Não detectado";
    public bool ApolloVirtualCapable { get; set; }
    public string TopologyMode { get; set; } = "default"; // clone | extend | external | internal | default
    public bool PcMonitorPoweredOff { get; set; }
    public string Summary { get; set; } = "";
}

/// <summary>
/// Manages Windows display topologies (Duplicate/Clone, Extend, Secondary/Virtual Only, Primary Only),
/// Virtual Display Driver detection/installation (Apollo SudoVDA &amp; Virtual-Display-Driver),
/// and safe physical monitor power-off / wake while streaming to TV/Xbox/Handheld.
/// </summary>
public sealed class VirtualDisplayService
{
    private const uint SDC_APPLY = 0x00000080;
    private const uint SDC_TOPOLOGY_INTERNAL = 0x00000001;
    private const uint SDC_TOPOLOGY_CLONE = 0x00000002;
    private const uint SDC_TOPOLOGY_EXTEND = 0x00000004;
    private const uint SDC_TOPOLOGY_EXTERNAL = 0x00000008;

    private const int HWND_BROADCAST = 0xFFFF;
    private const uint WM_SYSCOMMAND = 0x0112;
    private const int SC_MONITORPOWER = 0xF170;

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(
        uint numPathArrayElements,
        IntPtr pathArray,
        uint numModeInfoArrayElements,
        IntPtr modeInfoArray,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd,
        uint msg,
        IntPtr wParam,
        IntPtr lParam,
        uint fuFlags,
        uint uTimeout,
        out IntPtr lpdwResult);

    private static readonly HttpClient Http = CreateHttpClient();

    private string _lastTopology = "default";
    private bool _monitorOff;

    public event Action<string, int, string>? OnInstallProgress;

    private static HttpClient CreateHttpClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(6) };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LumeStation", "2.7.02"));
        h.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return h;
    }

    public VirtualDisplayStatusDto GetStatus()
    {
        var screens = new List<DisplayMonitorInfoDto>();
        try
        {
            foreach (var s in Screen.AllScreens)
            {
                screens.Add(new DisplayMonitorInfoDto
                {
                    DeviceName = s.DeviceName,
                    Width = s.Bounds.Width,
                    Height = s.Bounds.Height,
                    IsPrimary = s.Primary
                });
            }
        }
        catch { }

        bool apolloPresent = File.Exists(@"C:\Program Files\Apollo\apollo.exe") ||
                             File.Exists(@"C:\Program Files\Apollo\sunshine.exe");
        var (vddFound, vddName) = DetectVirtualDisplayDriver(apolloPresent);

        string summary = screens.Count >= 2
            ? $"{screens.Count} telas ativas · Pronto para Duplicar Telas ou alternar para Somente Tela Virtual e desligar o monitor do PC."
            : (vddFound
                ? $"Driver virtual ({vddName}) disponível · Conecte via Apollo/Moonlight ou ative a tela virtual para duplicar/desligar o monitor do PC."
                : "1 tela física detectada. Instale o Virtual Display Driver (ou use o Apollo) para criar uma tela virtual e poder desligar o monitor do PC.");

        return new VirtualDisplayStatusDto
        {
            ActiveScreenCount = screens.Count,
            Screens = screens,
            VirtualDriverDetected = vddFound,
            VirtualDriverName = vddName,
            ApolloVirtualCapable = apolloPresent,
            TopologyMode = _lastTopology,
            PcMonitorPoweredOff = _monitorOff,
            Summary = summary
        };
    }

    private static (bool Found, string Name) DetectVirtualDisplayDriver(bool apolloPresent)
    {
        try
        {
            // Fast check for Virtual Display Driver install folders or Windows driver store
            if (Directory.Exists(@"C:\VirtualDisplayDriver") ||
                Directory.Exists(@"C:\IddSampleDriver") ||
                Directory.Exists(@"C:\Program Files\Virtual Display Driver"))
                return (true, "Virtual Display Driver (VDD)");

            if (File.Exists(@"C:\Program Files\Apollo\tools\sudovda.inf") ||
                Directory.Exists(@"C:\Program Files\Apollo\tools") ||
                apolloPresent)
                return (true, "Apollo Virtual Display (SudoVDA)");
        }
        catch { }
        return (false, "Não detectado");
    }

    /// <summary>
    /// Automatically configures Windows display topology:
    ///   - "clone"    -> Duplicate screens (Monitor + Virtual/TV)
    ///   - "extend"   -> Extend desktop across monitors
    ///   - "external" -> Virtual/Secondary screen only (turns off PC monitor cleanly!)
    ///   - "internal" -> Restore primary PC monitor only
    /// </summary>
    public async Task<(bool Ok, string Message, VirtualDisplayStatusDto Status)> SetTopologyAsync(string mode)
    {
        mode = (mode ?? "clone").Trim().ToLowerInvariant();
        uint flag;
        string switchArg;
        string friendly;

        switch (mode)
        {
            case "clone":
            case "duplicate":
                flag = SDC_APPLY | SDC_TOPOLOGY_CLONE;
                switchArg = "/clone";
                friendly = "Telas duplicadas automaticamente (Windows Clone)!";
                _monitorOff = false;
                break;
            case "extend":
                flag = SDC_APPLY | SDC_TOPOLOGY_EXTEND;
                switchArg = "/extend";
                friendly = "Telas configuradas em modo Estender.";
                _monitorOff = false;
                break;
            case "external":
            case "virtual-only":
                flag = SDC_APPLY | SDC_TOPOLOGY_EXTERNAL;
                switchArg = "/external";
                friendly = "Somente Tela Virtual / Segunda Tela ativa (Monitor principal desligado)!";
                _monitorOff = true;
                break;
            case "internal":
            case "pc-only":
                flag = SDC_APPLY | SDC_TOPOLOGY_INTERNAL;
                switchArg = "/internal";
                friendly = "Monitor principal do PC restaurado!";
                _monitorOff = false;
                break;
            default:
                return (false, "Modo de tela desconhecido.", GetStatus());
        }

        try
        {
            int hr = SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, flag);
            if (hr != 0)
            {
                // Fallback to native Windows DisplaySwitch.exe
                await RunDisplaySwitchAsync(switchArg);
            }
            _lastTopology = mode;
            await Task.Delay(500);
            return (true, friendly, GetStatus());
        }
        catch (Exception ex)
        {
            return (false, $"Não foi possível alterar o modo de tela: {ex.Message}", GetStatus());
        }
    }

    /// <summary>
    /// Turns off the physical PC monitor while keeping GPU rendering / streaming active:
    ///  - If a 2nd/virtual display is present, switches Windows to External (Virtual Only) + powers off physical monitor.
    ///  - If only 1 display is active, sends SC_MONITORPOWER standby signal so the physical panel turns off immediately.
    /// </summary>
    public async Task<(bool Ok, string Message, VirtualDisplayStatusDto Status)> TurnOffPcMonitorAsync()
    {
        try
        {
            var st = GetStatus();
            if (st.ActiveScreenCount >= 2)
            {
                await SetTopologyAsync("external");
            }
            else
            {
                // Wait brief moment so mouse/keyboard click release doesn't immediately wake monitor
                await Task.Delay(450);
                SendMessageTimeout(new IntPtr(HWND_BROADCAST), WM_SYSCOMMAND, new IntPtr(SC_MONITORPOWER), new IntPtr(2), 0x0002, 1000, out _);
                _monitorOff = true;
            }
            return (true, st.ActiveScreenCount >= 2
                ? "Monitor físico do PC desligado — transmissão ativa somente na Tela Virtual! Mova o mouse ou clique em Restaurar Monitor para religar."
                : "Sinal de desligamento enviado ao monitor do PC (para manter o vídeo ativo em 100% dos jogos com monitor desligado, ative uma Tela Virtual ou o Apollo).",
                GetStatus());
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao desligar monitor: {ex.Message}", GetStatus());
        }
    }

    public async Task<(bool Ok, string Message, VirtualDisplayStatusDto Status)> RestorePcMonitorAsync()
    {
        try
        {
            _monitorOff = false;
            SendMessageTimeout(new IntPtr(HWND_BROADCAST), WM_SYSCOMMAND, new IntPtr(SC_MONITORPOWER), new IntPtr(-1), 0x0002, 1000, out _);
            if (_lastTopology is "external" or "virtual-only")
                await SetTopologyAsync("clone");
            else
                await SetTopologyAsync("internal");
            return (true, "Monitor do PC restaurado!", GetStatus());
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao restaurar monitor: {ex.Message}", GetStatus());
        }
    }

    /// <summary>
    /// Consent-gated official download &amp; launch of Virtual Display Driver (MikeTheTech/Virtual-Display-Driver)
    /// so users can have a dedicated virtual monitor on Windows 10/11 even outside Apollo and duplicate or turn off the PC monitor.
    /// </summary>
    public async Task<(bool Ok, string Message, VirtualDisplayStatusDto Status)> InstallVirtualDisplayDriverAsync(CancellationToken ct = default)
    {
        try
        {
            OnInstallProgress?.Invoke("vdd", 8, "Consultando versão oficial mais recente do Virtual Display Driver no GitHub...");
            using var resp = await Http.GetAsync("https://api.github.com/repos/VirtualDrivers/Virtual-Display-Driver/releases/latest", ct);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));

            string url = "";
            string fileName = "VirtualDisplayDriver-Setup.exe";
            if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var dl = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        (name.Contains("x64", StringComparison.OrdinalIgnoreCase) || name.Contains("Setup", StringComparison.OrdinalIgnoreCase) || name.Contains("VDD", StringComparison.OrdinalIgnoreCase)))
                    {
                        url = dl;
                        fileName = name;
                        break;
                    }
                    if (string.IsNullOrEmpty(url) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        url = dl;
                        fileName = name;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(url))
                return (false, "Não foi possível localizar o instalador .exe oficial do Virtual Display Driver.", GetStatus());

            var tempDir = Path.Combine(Path.GetTempPath(), "LumeStation-Installers");
            Directory.CreateDirectory(tempDir);
            var localPath = Path.Combine(tempDir, fileName);

            using var dlResp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            dlResp.EnsureSuccessStatusCode();
            long total = dlResp.Content.Headers.ContentLength ?? -1;
            await using (var s = await dlResp.Content.ReadAsStreamAsync(ct))
            await using (var fs = new FileStream(localPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buf = new byte[81920];
                long done = 0;
                int lastPct = -1;
                int n;
                while ((n = await s.ReadAsync(buf, ct)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    int pct = total > 0 ? 15 + (int)Math.Round((done * 100.0 / total) * 0.65) : 50;
                    if (pct != lastPct)
                    {
                        lastPct = pct;
                        OnInstallProgress?.Invoke("vdd", pct, $"Baixando Virtual Display Driver... {done / 1048576.0:0.0} MB");
                    }
                }
            }

            OnInstallProgress?.Invoke("vdd", 85, "Executando instalador oficial do Virtual Display Driver (confirme o UAC se solicitado)...");
            using var proc = Process.Start(new ProcessStartInfo { FileName = localPath, UseShellExecute = true });
            if (proc != null) await proc.WaitForExitAsync(ct);

            OnInstallProgress?.Invoke("vdd", 96, "Configurando Windows para duplicar telas automaticamente...");
            await SetTopologyAsync("clone");
            OnInstallProgress?.Invoke("vdd", 100, "Tela Virtual instalada e telas duplicadas!");
            return (true, "Virtual Display Driver instalado e Windows configurado para duplicar telas automaticamente!", GetStatus());
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao instalar Virtual Display Driver: {ex.Message}", GetStatus());
        }
    }

    private static async Task RunDisplaySwitchAsync(string arg)
    {
        try
        {
            var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "DisplaySwitch.exe");
            if (!File.Exists(exe)) exe = "DisplaySwitch.exe";
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arg,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (p != null) await p.WaitForExitAsync();
        }
        catch { }
    }
}
