using Microsoft.Win32;

namespace LumeConsole.Services;

public sealed class DiagnosticCheckDto
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Status { get; set; } = "ok"; // ok | warn | error
    public string Detail { get; set; } = "";
    public string? ActionLabel { get; set; }
    public string? ActionUrl { get; set; }
}

public sealed class BrokenGameEntryDto
{
    public string GameId { get; set; } = "";
    public string Name { get; set; } = "";
    public string PlatformLabel { get; set; } = "";
    public string MissingPath { get; set; } = "";
}

public sealed class CrashDoctorReportDto
{
    public string OverallStatus { get; set; } = "ok"; // ok | warn | error
    public string Summary { get; set; } = "";
    public int OkCount { get; set; }
    public int WarnCount { get; set; }
    public int ErrorCount { get; set; }
    public long CheckedAt { get; set; }
    public bool RollbackAvailable { get; set; }
    public string? RollbackVersion { get; set; }
    public List<DiagnosticCheckDto> Checks { get; set; } = new();
    public List<BrokenGameEntryDto> BrokenGames { get; set; } = new();
}

/// <summary>
/// Crash Doctor: scans critical PC gaming prerequisites (VC++ x64/x86, DirectX, Vulkan, WebView2),
/// installed emulator BIOS readiness, broken game executables, and Auto-Updater rollback status.
/// </summary>
public sealed class CrashDoctorService
{
    public CrashDoctorReportDto RunDiagnostics(
        EmulatorService emulators,
        EmulatorInstallerService emuInstaller,
        IReadOnlyList<GameItem> catalog,
        AutoUpdateService updater)
    {
        var checks = new List<DiagnosticCheckDto>();

        // 1. Visual C++ Redistributable 2015-2022 (x64)
        var (vc64Ok, vc64Ver) = CheckVcRedist("x64");
        checks.Add(new DiagnosticCheckDto
        {
            Id = "vc_x64",
            Title = "Microsoft Visual C++ 2015–2022 (x64)",
            Status = vc64Ok ? "ok" : "error",
            Detail = vc64Ok
                ? $"Instalado (v{vc64Ver}) — essencial para jogos modernos, emuladores e Recomps."
                : "Não encontrado! Muitos jogos e emuladores (PCSX2, RPCS3, Dolphin) fecham sem abrir sem ele.",
            ActionLabel = vc64Ok ? null : "⬇ Baixar VC++ x64 Oficial",
            ActionUrl = vc64Ok ? null : "https://aka.ms/vs/17/release/vc_redist.x64.exe"
        });

        // 2. Visual C++ Redistributable 2015-2022 (x86)
        var (vc86Ok, vc86Ver) = CheckVcRedist("x86");
        checks.Add(new DiagnosticCheckDto
        {
            Id = "vc_x86",
            Title = "Microsoft Visual C++ 2015–2022 (x86)",
            Status = vc86Ok ? "ok" : "warn",
            Detail = vc86Ok
                ? $"Instalado (v{vc86Ver}) — garante compatibilidade com jogos PC clássicos 32-bit."
                : "Ausente — jogos antigos 32-bit (Steam/GOG clássicos) podem exigir este pacote.",
            ActionLabel = vc86Ok ? null : "⬇ Baixar VC++ x86 Oficial",
            ActionUrl = vc86Ok ? null : "https://aka.ms/vs/17/release/vc_redist.x86.exe"
        });

        // 3. DirectX Runtime (DX11 + DX9 Legacy D3DX + XInput)
        var sys32 = Environment.SystemDirectory;
        bool hasDx11 = File.Exists(Path.Combine(sys32, "d3d11.dll"));
        bool hasDx9Legacy = File.Exists(Path.Combine(sys32, "d3dx9_43.dll")) ||
                            File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "d3dx9_43.dll"));
        bool hasXInput = File.Exists(Path.Combine(sys32, "xinput1_4.dll")) || File.Exists(Path.Combine(sys32, "xinput1_3.dll"));
        checks.Add(new DiagnosticCheckDto
        {
            Id = "directx",
            Title = "DirectX Runtime (DX11 / DX9 Legacy / XInput)",
            Status = (hasDx11 && hasDx9Legacy && hasXInput) ? "ok" : (hasDx11 ? "warn" : "error"),
            Detail = (hasDx11 && hasDx9Legacy && hasXInput)
                ? "DirectX 11, DLLs clássicas D3DX9 e XInput detectados corretamente."
                : $"DX11: {(hasDx11 ? "OK" : "Ausente")} · D3DX9 (jogos 2005–2015): {(hasDx9Legacy ? "OK" : "Ausente")} · XInput: {(hasXInput ? "OK" : "Ausente")}.",
            ActionLabel = hasDx9Legacy ? null : "⬇ Baixar DirectX Web Runtime",
            ActionUrl = hasDx9Legacy ? null : "https://www.microsoft.com/en-us/download/details.aspx?id=35"
        });

        // 4. Vulkan Runtime (critical for PCSX2, RPCS3, Dolphin, Cemu, Switch, Vita3K, Recomps)
        bool hasVulkan = File.Exists(Path.Combine(sys32, "vulkan-1.dll"));
        checks.Add(new DiagnosticCheckDto
        {
            Id = "vulkan",
            Title = "Vulkan Graphics Loader (vulkan-1.dll)",
            Status = hasVulkan ? "ok" : "warn",
            Detail = hasVulkan
                ? "Driver Vulkan detectado — aceleração gráfica pronta para emuladores HD e Recomps."
                : "vulkan-1.dll não localizado em System32. Atualize o driver da sua GPU (NVIDIA/AMD/Intel) para usar Vulkan.",
            ActionLabel = hasVulkan ? null : "🌐 Baixar Vulkan Runtime",
            ActionUrl = hasVulkan ? null : "https://vulkan.lunarg.com/sdk/home#windows"
        });

        // 5. WebView2 Runtime
        var (wvOk, wvVer) = CheckWebView2();
        checks.Add(new DiagnosticCheckDto
        {
            Id = "webview2",
            Title = "Microsoft Edge WebView2 Runtime",
            Status = wvOk ? "ok" : "error",
            Detail = wvOk
                ? $"Instalado (v{wvVer}) — motor de interface do LumeStation saudável."
                : "WebView2 não detectado no Registro.",
            ActionLabel = wvOk ? null : "⬇ Baixar WebView2",
            ActionUrl = wvOk ? null : "https://developer.microsoft.com/en-us/microsoft-edge/webview2/"
        });

        // 6. Installed Emulators BIOS Health
        var installedEmus = emulators.GetAll().Where(e => e.Installed).ToList();
        var missingBiosEmus = new List<string>();
        foreach (var emu in installedEmus)
        {
            var bst = emuInstaller.CheckBiosStatus(emu);
            if (bst.RequiresBios && bst.Status == "missing")
                missingBiosEmus.Add($"{emu.Name} ({emu.ShortTag})");
        }
        checks.Add(new DiagnosticCheckDto
        {
            Id = "emu_bios",
            Title = "BIOS / Firmware dos Emuladores Instalados",
            Status = missingBiosEmus.Count == 0 ? "ok" : "warn",
            Detail = installedEmus.Count == 0
                ? "Nenhum emulador instalado ainda. Você pode instalar em 1 clique na aba Consoles."
                : (missingBiosEmus.Count == 0
                    ? $"{installedEmus.Count} emulador(es) verificado(s) — nenhuma BIOS obrigatória ausente."
                    : $"BIOS / Firmware ausente em: {string.Join(", ", missingBiosEmus)}. Abra a aba Consoles → 📂 BIOS para adicionar.")
        });

        // 7. Library Broken Executables / ROMs check
        var broken = new List<BrokenGameEntryDto>();
        foreach (var g in catalog)
        {
            if (!g.Installed) continue;
            if (!string.IsNullOrWhiteSpace(g.LaunchUri)) continue; // Store URI-managed games
            if (!string.IsNullOrWhiteSpace(g.ExePath) && !File.Exists(g.ExePath))
            {
                broken.Add(new BrokenGameEntryDto
                {
                    GameId = g.Id,
                    Name = g.Name,
                    PlatformLabel = g.PlatformLabel,
                    MissingPath = g.ExePath
                });
            }
        }
        checks.Add(new DiagnosticCheckDto
        {
            Id = "broken_exes",
            Title = "Integridade dos Executáveis & ROMs da Biblioteca",
            Status = broken.Count == 0 ? "ok" : "warn",
            Detail = broken.Count == 0
                ? $"Todos os jogos locais e ROMs instalados ({catalog.Count(c => c.Installed)} títulos) estão com arquivos íntegros."
                : $"{broken.Count} título(s) apontam para arquivo/ROM movido ou apagado do disco."
        });

        int okCnt = checks.Count(c => c.Status == "ok");
        int warnCnt = checks.Count(c => c.Status == "warn");
        int errCnt = checks.Count(c => c.Status == "error");
        string overall = errCnt > 0 ? "error" : (warnCnt > 0 ? "warn" : "ok");
        string summary = overall switch
        {
            "ok" => $"Sistema 100% saudável! Todas as {okCnt} verificações de jogos, drivers e emuladores passaram.",
            "warn" => $"{okCnt} OK · {warnCnt} ponto(s) de atenção encontrados — veja as recomendações abaixo.",
            _ => $"{errCnt} componente(s) crítico(s) ausente(s)! Instale os itens em vermelho para evitar crashes nos jogos."
        };

        var (hasRb, rbVer) = updater.GetRollbackInfo();
        return new CrashDoctorReportDto
        {
            OverallStatus = overall,
            Summary = summary,
            OkCount = okCnt,
            WarnCount = warnCnt,
            ErrorCount = errCnt,
            CheckedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            RollbackAvailable = hasRb,
            RollbackVersion = rbVer,
            Checks = checks,
            BrokenGames = broken.Take(12).ToList()
        };
    }

    private static (bool Installed, string Version) CheckVcRedist(string arch)
    {
        string[] paths = arch == "x64"
            ? [@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64", @"SOFTWARE\WOW6432Node\Microsoft\VisualStudio\14.0\VC\Runtimes\x64"]
            : [@"SOFTWARE\WOW6432Node\Microsoft\VisualStudio\14.0\VC\Runtimes\x86", @"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x86"];

        foreach (var p in paths)
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(p);
                if (k?.GetValue("Installed") is int inst && inst == 1)
                {
                    var ver = k.GetValue("Version")?.ToString()?.TrimStart('v', 'V') ?? "14.x";
                    return (true, ver);
                }
            }
            catch { }
        }
        return (false, "");
    }

    private static (bool Installed, string Version) CheckWebView2()
    {
        string[] paths =
        [
            @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}",
            @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"
        ];
        foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            foreach (var p in paths)
            {
                try
                {
                    using var k = root.OpenSubKey(p);
                    var pv = k?.GetValue("pv")?.ToString();
                    if (!string.IsNullOrWhiteSpace(pv) && pv != "0.0.0.0")
                        return (true, pv);
                }
                catch { }
            }
        }
        return (false, "");
    }
}
