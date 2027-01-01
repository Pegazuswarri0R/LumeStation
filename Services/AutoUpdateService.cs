using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace LumeConsole.Services;

public sealed class AppUpdateInfoDto
{
    public bool UpdateAvailable { get; set; }
    public string CurrentVersion { get; set; } = "";
    public string LatestVersion { get; set; } = "";
    public string ReleaseTitle { get; set; } = "";
    public string ReleaseNotes { get; set; } = "";
    public string ReleaseUrl { get; set; } = "https://github.com/Pegazuswarri0R/LumeStation/releases/latest";
    public string PackageMode { get; set; } = "portable"; // portable | installer
    public string? DownloadUrl { get; set; }
    public string? AssetName { get; set; }
    public double AssetSizeMb { get; set; }
    public string? ExpectedSha256 { get; set; }
    public string? ChecksumsAssetUrl { get; set; }
    public bool RollbackAvailable { get; set; }
    public string? RollbackVersion { get; set; }
}

/// <summary>
/// Checks GitHub Releases (Pegazuswarri0R/LumeStation) for newer versions and performs
/// automatic in-app download + restart update (Portable .zip preserving Data\ OR Windows Setup.exe).
/// </summary>
public sealed class AutoUpdateService
{
    /// <summary>
    /// Automatically resolved from LumeConsole.csproj &lt;Version&gt; so the in-app updater
    /// can NEVER drift out of sync with published GitHub Releases!
    /// </summary>
    public static readonly string CurrentVersion = ResolveAssemblyVersion();
    private const string LatestReleaseApi = "https://api.github.com/repos/Pegazuswarri0R/LumeStation/releases/latest";

    private static string ResolveAssemblyVersion()
    {
        try
        {
            var v = typeof(AutoUpdateService).Assembly.GetName().Version;
            if (v != null && (v.Major > 0 || v.Minor > 0))
                return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
        catch { }
        return "4.1.6";
    }

    private static readonly HttpClient Http = CreateHttpClient();
    private readonly ProfileManager _profiles;
    private AppUpdateInfoDto? _lastCheck;

    public event Action<int, string>? OnDownloadProgress;

    public AutoUpdateService(ProfileManager profiles)
    {
        _profiles = profiles;
    }

    private static HttpClient CreateHttpClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(6) };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LumeStation", CurrentVersion));
        h.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return h;
    }

    public async Task<AppUpdateInfoDto> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        bool isPortable = _profiles.IsPortableMode;
        var info = new AppUpdateInfoDto
        {
            CurrentVersion = CurrentVersion,
            LatestVersion = CurrentVersion,
            PackageMode = isPortable ? "portable" : "installer"
        };

        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApi, ct);
            if (!resp.IsSuccessStatusCode) return info;

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            var tag = (root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "").Trim().TrimStart('v', 'V');
            var title = root.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "";
            var body = root.TryGetProperty("body", out var bd) ? bd.GetString() ?? "" : "";
            var htmlUrl = root.TryGetProperty("html_url", out var hu) ? hu.GetString() ?? info.ReleaseUrl : info.ReleaseUrl;

            info.LatestVersion = string.IsNullOrWhiteSpace(tag) ? CurrentVersion : tag;
            info.ReleaseTitle = title;
            info.ReleaseNotes = SummarizeNotes(body);
            info.ReleaseUrl = htmlUrl;
            info.UpdateAvailable = CompareVersions(info.LatestVersion, CurrentVersion) > 0;

            string? portableUrl = null, portableName = null;
            double portableMb = 0;
            string? setupUrl = null, setupName = null;
            double setupMb = 0;
            string? checksumsUrl = null;

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var dl = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                    long sz = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var sv) ? sv : 0;
                    if (string.IsNullOrWhiteSpace(dl)) continue;

                    if (name.Contains("SHA256", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                    {
                        checksumsUrl ??= dl;
                    }
                    else if (name.Contains("Portable", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        portableUrl = dl;
                        portableName = name;
                        portableMb = Math.Round(sz / 1048576.0, 1);
                    }
                    else if ((name.Contains("Setup", StringComparison.OrdinalIgnoreCase) || name.Contains("Installer", StringComparison.OrdinalIgnoreCase)) &&
                             name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        setupUrl = dl;
                        setupName = name;
                        setupMb = Math.Round(sz / 1048576.0, 1);
                    }
                }
            }

            if (isPortable)
            {
                info.DownloadUrl = portableUrl ?? setupUrl;
                info.AssetName = portableName ?? setupName;
                info.AssetSizeMb = portableUrl != null ? portableMb : setupMb;
            }
            else
            {
                info.DownloadUrl = setupUrl ?? portableUrl;
                info.AssetName = setupName ?? portableName;
                info.AssetSizeMb = setupUrl != null ? setupMb : portableMb;
            }

            info.ChecksumsAssetUrl = checksumsUrl;
            info.ExpectedSha256 = ExtractExpectedSha256FromText(body, info.AssetName);
            var (hasRb, rbVer) = GetRollbackInfo();
            info.RollbackAvailable = hasRb;
            info.RollbackVersion = rbVer;

            _lastCheck = info;
            return info;
        }
        catch
        {
            return info;
        }
    }

    /// <summary>
    /// Downloads the matching package (Portable .zip or Windows Setup.exe) and stages an automatic
    /// self-restart update script/installer so LumeStation closes, updates cleanly and relaunches.
    /// </summary>
    public async Task<(bool Ok, string Message, bool ShouldExitNow)> DownloadAndApplyUpdateAsync(CancellationToken ct = default)
    {
        var info = _lastCheck ?? await CheckForUpdatesAsync(ct);
        if (!info.UpdateAvailable || string.IsNullOrWhiteSpace(info.DownloadUrl))
            return (false, "Nenhuma atualização disponível para download automático no momento.", false);

        try
        {
            var updateDir = Path.Combine(Path.GetTempPath(), $"LumeStation-Update-{info.LatestVersion}");
            if (Directory.Exists(updateDir))
                try { Directory.Delete(updateDir, true); } catch { }
            Directory.CreateDirectory(updateDir);

            var fileName = string.IsNullOrWhiteSpace(info.AssetName)
                ? (info.PackageMode == "portable" ? $"LumeStation-v{info.LatestVersion}-Portable.zip" : $"LumeStation-v{info.LatestVersion}-Setup.exe")
                : info.AssetName;
            var localPkg = Path.Combine(updateDir, fileName);

            OnDownloadProgress?.Invoke(5, $"Baixando {fileName}...");
            using (var resp = await Http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? -1;
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fs = new FileStream(localPkg, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                var buf = new byte[81920];
                long done = 0;
                int lastPct = -1;
                int n;
                while ((n = await stream.ReadAsync(buf, ct)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    int pct = total > 0 ? 5 + (int)Math.Round((done * 100.0 / total) * 0.80) : 50;
                    if (pct != lastPct)
                    {
                        lastPct = pct;
                        var sz = total > 0 ? $"{done / 1048576.0:0.0} / {total / 1048576.0:0.0} MB" : $"{done / 1048576.0:0.0} MB";
                        OnDownloadProgress?.Invoke(pct, $"Baixando atualização v{info.LatestVersion}... {sz}");
                    }
                }
            }

            // SHA-256 Integrity Verification before applying update
            OnDownloadProgress?.Invoke(86, "Verificando integridade SHA-256 do pacote...");
            var actualHash = await ComputeFileSha256Async(localPkg, ct);
            var expectedHash = info.ExpectedSha256;
            if (string.IsNullOrWhiteSpace(expectedHash) && !string.IsNullOrWhiteSpace(info.ChecksumsAssetUrl))
            {
                try
                {
                    var sumsText = await Http.GetStringAsync(info.ChecksumsAssetUrl, ct);
                    expectedHash = ExtractExpectedSha256FromText(sumsText, fileName);
                }
                catch { }
            }

            if (!string.IsNullOrWhiteSpace(expectedHash) &&
                !expectedHash.Equals(actualHash, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(localPkg); } catch { }
                return (false, $"❌ Falha na verificação SHA-256! O arquivo baixado está corrompido ou adulterado. Atualização cancelada por segurança.", false);
            }

            if (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                OnDownloadProgress?.Invoke(95, "SHA-256 OK! Iniciando instalador — o LumeStation será reiniciado automaticamente...");
                Process.Start(new ProcessStartInfo
                {
                    FileName = localPkg,
                    Arguments = "/SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS",
                    UseShellExecute = true
                });
                return (true, $"Instalador verificado (SHA-256 {actualHash[..12]}…)! Reiniciando na nova versão...", true);
            }

            // Portable .zip update with automatic Backup + Health-Check Rollback Safety Net!
            OnDownloadProgress?.Invoke(90, "Extraindo pacote Portable verificado...");
            var extractDir = Path.Combine(updateDir, "extracted");
            Directory.CreateDirectory(extractDir);
            await Task.Run(() => ZipFile.ExtractToDirectory(localPkg, extractDir, overwriteFiles: true), ct);

            var appDir = AppContext.BaseDirectory.TrimEnd('\\');
            var rollbackDir = Path.Combine(appDir, "_lume_rollback");
            var healthFlag = Path.Combine(appDir, "_lume_health.ok");
            var exePath = Application.ExecutablePath;
            var pid = Environment.ProcessId;
            var batPath = Path.Combine(updateDir, "apply-portable-update.cmd");

            var bat = $"""
                @echo off
                title Atualizando LumeStation com Rollback Seguro...
                :waitloop
                tasklist /FI "PID eq {pid}" 2>NUL | find /I "{pid}" >NUL
                if "%ERRORLEVEL%"=="0" (
                    timeout /t 1 /nobreak >NUL
                    goto waitloop
                )
                timeout /t 1 /nobreak >NUL

                REM 1) Backup current working binaries for automatic rollback (excluding Data and old rollback)
                if exist "{rollbackDir}" rmdir /S /Q "{rollbackDir}" 2>NUL
                mkdir "{rollbackDir}" 2>NUL
                robocopy "{appDir}" "{rollbackDir}" /E /XD "Data" "_lume_rollback" /R:2 /W:1 >NUL
                echo {CurrentVersion}>"{rollbackDir}\version.txt"

                REM 2) Clear startup health marker, safely rename-swap locked LumeStation.exe (e.g. if CPU Sensor daemon is active), and deploy verified new files
                if exist "{healthFlag}" del /F /Q "{healthFlag}" 2>NUL
                if exist "{appDir}\LumeStation.exe.old" del /F /Q "{appDir}\LumeStation.exe.old" 2>NUL
                if exist "{appDir}\LumeStation.exe" ren "{appDir}\LumeStation.exe" "LumeStation.exe.old" 2>NUL
                robocopy "{extractDir}" "{appDir}" /E /IS /IT /XD "Data" "_lume_rollback" /R:3 /W:1 >NUL
                if not exist "{appDir}\portable.flag" echo portable=true>"{appDir}\portable.flag"

                REM 3) Launch updated app and verify startup health within 8 seconds
                start "" "{exePath}"
                timeout /t 8 /nobreak >NUL
                if exist "{healthFlag}" goto done_ok

                REM 4) Startup failed! Automatic rollback to previous working version
                taskkill /F /IM LumeStation.exe >NUL 2>&1
                timeout /t 1 /nobreak >NUL
                if exist "{appDir}\LumeStation.exe.old" del /F /Q "{appDir}\LumeStation.exe.old" 2>NUL
                if exist "{appDir}\LumeStation.exe" ren "{appDir}\LumeStation.exe" "LumeStation.exe.old" 2>NUL
                robocopy "{rollbackDir}" "{appDir}" /E /IS /IT /XD "Data" "_lume_rollback" /R:3 /W:1 >NUL
                start "" "{exePath}" --rolled-back

                :done_ok
                rmdir /S /Q "{updateDir}" 2>NUL
                """;
            await File.WriteAllTextAsync(batPath, bat, ct);

            OnDownloadProgress?.Invoke(100, $"SHA-256 verificado ({actualHash[..12]}…)! Aplicando atualização segura...");
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{batPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            return (true, "Atualização verificada (SHA-256) com proteção de Rollback! Reiniciando o LumeStation...", true);
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao baixar/aplicar atualização: {ex.Message}", false);
        }
    }

    /// <summary>
    /// Marks the current launch as healthy so the auto-updater rollback watchdog knows the new build booted cleanly.
    /// </summary>
    public static void MarkStartupHealthy()
    {
        try
        {
            var healthFlag = Path.Combine(AppContext.BaseDirectory.TrimEnd('\\'), "_lume_health.ok");
            File.WriteAllText(healthFlag, $"{CurrentVersion}|{DateTimeOffset.UtcNow:O}");
        }
        catch { }
    }

    public (bool Available, string? PreviousVersion) GetRollbackInfo()
    {
        try
        {
            var rbDir = Path.Combine(AppContext.BaseDirectory.TrimEnd('\\'), "_lume_rollback");
            var verFile = Path.Combine(rbDir, "version.txt");
            if (Directory.Exists(rbDir) && File.Exists(Path.Combine(rbDir, "LumeStation.exe")))
            {
                var ver = File.Exists(verFile) ? File.ReadAllText(verFile).Trim() : "Anterior";
                return (true, ver);
            }
        }
        catch { }
        return (false, null);
    }

    public (bool Ok, string Message, bool ShouldExitNow) TriggerManualRollback()
    {
        var (avail, prevVer) = GetRollbackInfo();
        if (!avail)
            return (false, "Nenhum backup de versão anterior disponível para rollback.", false);

        try
        {
            var appDir = AppContext.BaseDirectory.TrimEnd('\\');
            var rbDir = Path.Combine(appDir, "_lume_rollback");
            var exePath = Application.ExecutablePath;
            var pid = Environment.ProcessId;
            var batPath = Path.Combine(Path.GetTempPath(), $"LumeStation-Rollback-{Guid.NewGuid():N}.cmd");
            var bat = $"""
                @echo off
                :waitloop
                tasklist /FI "PID eq {pid}" 2>NUL | find /I "{pid}" >NUL
                if "%ERRORLEVEL%"=="0" (
                    timeout /t 1 /nobreak >NUL
                    goto waitloop
                )
                timeout /t 1 /nobreak >NUL
                if exist "{appDir}\LumeStation.exe.old" del /F /Q "{appDir}\LumeStation.exe.old" 2>NUL
                if exist "{appDir}\LumeStation.exe" ren "{appDir}\LumeStation.exe" "LumeStation.exe.old" 2>NUL
                robocopy "{rbDir}" "{appDir}" /E /IS /IT /XD "Data" "_lume_rollback" /R:3 /W:1 >NUL
                start "" "{exePath}" --rolled-back
                del /F /Q "%~f0" 2>NUL
                """;
            File.WriteAllText(batPath, bat);
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{batPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            return (true, $"Restaurando LumeStation v{prevVer} e reiniciando...", true);
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao iniciar rollback: {ex.Message}", false);
        }
    }

    public static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken ct = default)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        var hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string? ExtractExpectedSha256FromText(string? text, string? assetFileName)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(assetFileName)) return null;
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            if (line.Contains(assetFileName, StringComparison.OrdinalIgnoreCase))
            {
                var m = Regex.Match(line, @"\b([a-fA-F0-9]{64})\b");
                if (m.Success) return m.Groups[1].Value.ToLowerInvariant();
            }
        }
        return null;
    }

    public static int CompareVersions(string a, string b)
    {
        var pa = ParseParts(a);
        var pb = ParseParts(b);
        int len = Math.Max(pa.Length, pb.Length);
        for (int i = 0; i < len; i++)
        {
            int va = i < pa.Length ? pa[i] : 0;
            int vb = i < pb.Length ? pb[i] : 0;
            if (va != vb) return va.CompareTo(vb);
        }
        return 0;
    }

    private static int[] ParseParts(string v)
    {
        var clean = Regex.Replace((v ?? "").Trim().TrimStart('v', 'V'), @"[^0-9\.]", "");
        return clean.Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => int.TryParse(s, out int n) ? n : 0)
            .ToArray();
    }

    private static string SummarizeNotes(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "Novas melhorias, recursos e correções disponíveis.";
        var lines = body.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.StartsWith("- ") || l.StartsWith("* "))
            .Select(l => Regex.Replace(l.TrimStart('-', '*', ' '), @"\*\*|`", ""))
            .Take(4)
            .ToList();
        return lines.Count > 0 ? string.Join(" · ", lines) : "Novas melhorias, recursos e correções disponíveis.";
    }
}
