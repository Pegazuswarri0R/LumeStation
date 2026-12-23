using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LumeConsole.Services;

public sealed class EmulatorBiosStatusDto
{
    public bool RequiresBios { get; set; }
    public string Status { get; set; } = "optional"; // ok | missing | optional
    public string Message { get; set; } = "";
    public string? BiosFolder { get; set; }
}

public sealed class EmulatorReleaseInfoDto
{
    public string EmulatorId { get; set; } = "";
    public string OfficialRepo { get; set; } = "";
    public string OfficialUrl { get; set; } = "";
    public string? LatestTag { get; set; }
    public string? AssetName { get; set; }
    public string? DownloadUrl { get; set; }
    public double AssetSizeMb { get; set; }
    public bool CanAutoInstall { get; set; }
    public string? Note { get; set; }
}

/// <summary>
/// Official 1-click Emulator Auto-Installer / Auto-Updater (with user consent) and BIOS Missing Checker
/// covering PCSX2, DuckStation, Dolphin, RPCS3, Cemu, PPSSPP, melonDS, Xenia, xemu, Vita3K, Azahar and RetroArch.
/// </summary>
public sealed class EmulatorInstallerService
{
    private static readonly HttpClient Http = CreateHttpClient();
    private readonly SettingsStore _store;
    private readonly EmulatorService _emulators;

    public string EmulatorsRootDir => Path.Combine(_store.DataDir, "emulators");

    public event Action<string, int, string>? OnInstallProgress;

    private sealed record EmuCatalogSource(
        string Id,
        string Repo,
        string OfficialUrl,
        string[] AssetKeywords,
        string[] ExeCandidates,
        bool RequiresBios,
        string BiosHint,
        string[] BiosSubDirs,
        string[] BiosFilePatterns,
        long MinBiosBytes = 1024
    );

    private static readonly Dictionary<string, EmuCatalogSource> Sources = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pcsx2"] = new(
            "pcsx2", "PCSX2/pcsx2", "https://github.com/PCSX2/pcsx2/releases",
            ["windows-x64-Qt.7z", "windows-x64-Qt.zip", "windows-x64"],
            ["pcsx2-qt.exe", "pcsx2.exe"],
            true, "Requer BIOS de PlayStation 2 (ex: scph39001.bin / PS2 BIOS ~4 MB) na pasta bios/.",
            ["bios"], ["*.bin", "*.rom", "*.nvm"], 512_000
        ),
        ["duckstation"] = new(
            "duckstation", "stenzek/duckstation", "https://github.com/stenzek/duckstation/releases",
            ["duckstation-windows-x64-release.zip", "windows-x64-release.zip", "windows-x64"],
            ["duckstation-qt-x64-ReleaseLTCG.exe", "duckstation-qt-x64.exe", "duckstation.exe"],
            true, "Requer BIOS de PlayStation 1 (scph1001.bin / scph5501.bin ~512 KB) na pasta bios/.",
            ["bios"], ["scph*.bin", "psx*.bin", "*.bin"], 256_000
        ),
        ["dolphin"] = new(
            "dolphin", "dolphin-emu/dolphin", "https://dolphin-emu.org/download/",
            ["x64.7z", "x64.zip", "win64"],
            ["Dolphin.exe"],
            false, "Não exige BIOS (emulação HLE nativa para GameCube e Wii).",
            [], []
        ),
        ["rpcs3"] = new(
            "rpcs3", "RPCS3/rpcs3-binaries-win", "https://github.com/RPCS3/rpcs3-binaries-win/releases",
            ["win64.7z", "win64.zip", ".7z", ".zip"],
            ["rpcs3.exe"],
            true, "Requer Firmware oficial do PS3 (PS3UPDAT.PUP instalado via Arquivo → Instalar Firmware no RPCS3).",
            ["dev_flash\\sys\\external", "dev_flash\\vsh\\module"], ["*.sprx", "*.self"], 1024
        ),
        ["cemu"] = new(
            "cemu", "cemu-project/Cemu", "https://github.com/cemu-project/Cemu/releases",
            ["windows-x64.zip", "win64.zip"],
            ["Cemu.exe"],
            false, "Não exige BIOS (para jogos criptografados WUD/WUX basta adicionar keys.txt se necessário).",
            [], []
        ),
        ["ppsspp"] = new(
            "ppsspp", "hrydgard/ppsspp", "https://www.ppsspp.org/download/",
            ["ppsspp_win.zip", "windows-x64.zip", "win64.zip"],
            ["PPSSPPWindows64.exe", "PPSSPPWindows.exe"],
            false, "Não exige BIOS (emulação HLE nativa de PSP).",
            [], []
        ),
        ["melonds"] = new(
            "melonds", "melonDS-emu/melonDS", "https://github.com/melonDS-emu/melonDS/releases",
            ["windows-x86_64.zip", "win64.zip", "windows-x64.zip"],
            ["melonDS.exe"],
            false, "Funciona sem BIOS (FreeBIOS embutida); BIOS opcional (bios7.bin, bios9.bin, firmware.bin) melhora compatibilidade.",
            ["bios", ""], ["bios7.bin", "bios9.bin", "firmware.bin"], 1024
        ),
        ["xenia"] = new(
            "xenia", "xenia-canary/xenia-canary-releases", "https://github.com/xenia-canary/xenia-canary-releases/releases",
            ["xenia_canary_windows.zip", "windows.zip", ".zip"],
            ["xenia_canary.exe", "xenia.exe"],
            false, "Não exige BIOS para jogos de Xbox 360.",
            [], []
        ),
        ["xemu"] = new(
            "xemu", "xemu-project/xemu", "https://github.com/xemu-project/xemu/releases",
            ["xemu-win-x86_64-release.zip", "win-x86_64", "windows"],
            ["xemu.exe"],
            true, "Requer MCPX Boot ROM, Flash BIOS (Complex 4627) e imagem HDD na pasta do xemu.",
            ["bios", ""], ["*mcpx*.bin", "*4627*.bin", "*bios*.bin", "*.qcow2"], 512
        ),
        ["vita3k"] = new(
            "vita3k", "Vita3K/Vita3K", "https://github.com/Vita3K/Vita3K/releases",
            ["windows-latest.zip", "windows", ".zip"],
            ["Vita3K.exe"],
            true, "Requer Firmware oficial do PS Vita (PSVUPDAT.PUP + Font Package instalados dentro do Vita3K).",
            ["vs0\\sys\\external", "pref\\vs0\\sys\\external"], ["*.suprx"], 1024
        ),
        ["azahar"] = new(
            "azahar", "azahar-emu/azahar", "https://github.com/azahar-emu/azahar/releases",
            ["windows-msvc.zip", "windows-msys2.zip", "windows", ".zip"],
            ["azahar.exe", "azahar-room.exe"],
            false, "Não exige BIOS (jogos 3DS descriptografados .cci/.3ds/.cia).",
            [], []
        ),
        ["retroarch"] = new(
            "retroarch", "libretro/RetroArch", "https://www.retroarch.com/?page=platforms",
            ["RetroArch.7z", "RetroArch.zip", "Win64"],
            ["retroarch.exe"],
            false, "Núcleos 8/16-bit não precisam de BIOS; sistemas de CD (Sega CD, Saturn, PS1) usam a pasta system/.",
            ["system"], ["*.bin", "*.rom"], 1024
        ),
        ["switch"] = new(
            "switch", "", "https://ryujinx.app/",
            [],
            ["Ryujinx.exe", "eden.exe", "suyu.exe"],
            true, "Requer prod.keys e firmware colocados na pasta system do emulador.",
            ["portable\\system", "system"], ["prod.keys"], 256
        )
    };

    public EmulatorInstallerService(SettingsStore store, EmulatorService emulators)
    {
        _store = store;
        _emulators = emulators;
        Directory.CreateDirectory(EmulatorsRootDir);
    }

    private static HttpClient CreateHttpClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(8) };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LumeStation", AutoUpdateService.CurrentVersion));
        h.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return h;
    }

    public EmulatorBiosStatusDto CheckBiosStatus(EmulatorConfigEntry emu)
    {
        if (!Sources.TryGetValue(emu.Id, out var src))
            return new EmulatorBiosStatusDto { RequiresBios = false, Status = "optional", Message = "Sem verificação de BIOS." };

        var baseDir = !string.IsNullOrWhiteSpace(emu.ExePath) && File.Exists(emu.ExePath)
            ? Path.GetDirectoryName(emu.ExePath)!
            : Path.Combine(EmulatorsRootDir, emu.Id);

        // Also check %APPDATA% / %USERPROFILE%\Documents default locations used by PCSX2 / DuckStation / Vita3K / Switch
        var extraRoots = new List<string> { baseDir };
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (emu.Id.Equals("pcsx2", StringComparison.OrdinalIgnoreCase))
            extraRoots.Add(Path.Combine(docs, "PCSX2"));
        else if (emu.Id.Equals("duckstation", StringComparison.OrdinalIgnoreCase))
            extraRoots.Add(Path.Combine(docs, "DuckStation"));
        else if (emu.Id.Equals("vita3k", StringComparison.OrdinalIgnoreCase))
            extraRoots.Add(Path.Combine(appData, "Vita3K", "Vita3K"));
        else if (emu.Id.Equals("switch", StringComparison.OrdinalIgnoreCase))
            extraRoots.Add(Path.Combine(appData, "Ryujinx"));
        else if (emu.Id.Equals("xemu", StringComparison.OrdinalIgnoreCase))
            extraRoots.Add(Path.Combine(appData, "xemu", "xemu"));

        string preferredBiosDir = src.BiosSubDirs.Length > 0 && !string.IsNullOrEmpty(src.BiosSubDirs[0])
            ? Path.Combine(baseDir, src.BiosSubDirs[0])
            : baseDir;

        if (!src.RequiresBios)
        {
            return new EmulatorBiosStatusDto
            {
                RequiresBios = false,
                Status = "optional",
                Message = src.BiosHint,
                BiosFolder = preferredBiosDir
            };
        }

        bool found = false;
        string? foundIn = null;
        foreach (var root in extraRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root)) continue;
            foreach (var sub in src.BiosSubDirs)
            {
                var dir = string.IsNullOrEmpty(sub) ? root : Path.Combine(root, sub);
                if (!Directory.Exists(dir)) continue;
                foreach (var pat in src.BiosFilePatterns)
                {
                    try
                    {
                        var hit = Directory.EnumerateFiles(dir, pat, SearchOption.TopDirectoryOnly)
                            .FirstOrDefault(f => { try { return new FileInfo(f).Length >= src.MinBiosBytes; } catch { return false; } });
                        if (hit != null)
                        {
                            found = true;
                            foundIn = dir;
                            break;
                        }
                    }
                    catch { }
                }
                if (found) break;
            }
            if (found) break;
        }

        if (found)
        {
            return new EmulatorBiosStatusDto
            {
                RequiresBios = true,
                Status = "ok",
                Message = "BIOS / Firmware detectada e pronta!",
                BiosFolder = foundIn ?? preferredBiosDir
            };
        }

        return new EmulatorBiosStatusDto
        {
            RequiresBios = true,
            Status = "missing",
            Message = src.BiosHint,
            BiosFolder = preferredBiosDir
        };
    }

    public bool OpenBiosFolder(string emuId)
    {
        var emu = _emulators.GetAll().FirstOrDefault(x => x.Id.Equals(emuId, StringComparison.OrdinalIgnoreCase));
        if (emu == null) return false;
        var st = CheckBiosStatus(emu);
        var folder = st.BiosFolder;
        if (string.IsNullOrWhiteSpace(folder)) return false;
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }

    public async Task<EmulatorReleaseInfoDto> GetLatestReleaseInfoAsync(string emuId, CancellationToken ct = default)
    {
        if (!Sources.TryGetValue(emuId, out var src))
            return new EmulatorReleaseInfoDto { EmulatorId = emuId, CanAutoInstall = false, Note = "Emulador não listado no instalador automático." };

        var info = new EmulatorReleaseInfoDto
        {
            EmulatorId = emuId,
            OfficialRepo = src.Repo,
            OfficialUrl = src.OfficialUrl,
            CanAutoInstall = false
        };

        // Direct official mirrors for emulators whose GitHub Releases don't host Windows binaries
        if (emuId.Equals("retroarch", StringComparison.OrdinalIgnoreCase))
        {
            info.LatestTag = "stable";
            info.AssetName = "RetroArch.7z";
            info.DownloadUrl = "https://buildbot.libretro.com/stable/1.20.0/windows/x86_64/RetroArch.7z";
            info.CanAutoInstall = true;
            info.Note = "Build oficial estável do buildbot.libretro.com";
            return info;
        }

        if (emuId.Equals("ppsspp", StringComparison.OrdinalIgnoreCase))
        {
            info.LatestTag = "1.18.1";
            info.AssetName = "ppsspp_win.zip";
            info.DownloadUrl = "https://www.ppsspp.org/files/1_18_1/ppsspp_win.zip";
            info.CanAutoInstall = true;
            info.Note = "Build oficial de ppsspp.org";
            return info;
        }

        if (string.IsNullOrWhiteSpace(src.Repo))
        {
            info.Note = "Baixe manualmente pelo site oficial e aponte o .exe na aba Consoles.";
            return info;
        }

        try
        {
            // Try /releases/latest first; fallback to /releases?per_page=5 (for nightly/canary repos like PCSX2, DuckStation, Xenia, RPCS3, Vita3K)
            JsonElement? releaseEl = await FetchReleaseJsonAsync($"https://api.github.com/repos/{src.Repo}/releases/latest", ct);
            if (releaseEl == null)
            {
                using var resp = await Http.GetAsync($"https://api.github.com/repos/{src.Repo}/releases?per_page=5", ct);
                if (resp.IsSuccessStatusCode)
                {
                    using var arrDoc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                    if (arrDoc.RootElement.ValueKind == JsonValueKind.Array && arrDoc.RootElement.GetArrayLength() > 0)
                    {
                        foreach (var item in arrDoc.RootElement.EnumerateArray())
                        {
                            if (PickBestAsset(item, src.AssetKeywords) != null)
                            {
                                releaseEl = item.Clone();
                                break;
                            }
                        }
                    }
                }
            }

            if (releaseEl is JsonElement rel)
            {
                info.LatestTag = rel.TryGetProperty("tag_name", out var t) ? t.GetString() : "latest";
                if (rel.TryGetProperty("html_url", out var hu) && !string.IsNullOrWhiteSpace(hu.GetString()))
                    info.OfficialUrl = hu.GetString()!;

                var asset = PickBestAsset(rel, src.AssetKeywords);
                if (asset != null)
                {
                    info.AssetName = asset.Value.Name;
                    info.DownloadUrl = asset.Value.Url;
                    info.AssetSizeMb = Math.Round(asset.Value.Size / 1048576.0, 1);
                    info.CanAutoInstall = true;
                    info.Note = $"Repositório oficial GitHub ({src.Repo})";
                }
                else
                {
                    info.Note = "Release encontrada, mas sem pacote Windows x64 .zip/.7z compatível — abra a página oficial.";
                }
            }
        }
        catch (Exception ex)
        {
            info.Note = $"Não foi possível consultar o GitHub agora: {ex.Message}";
        }

        return info;
    }

    public async Task<(bool Ok, string Message, string? ExePath, string? Version)> InstallOrUpdateAsync(string emuId, CancellationToken ct = default)
    {
        if (!Sources.TryGetValue(emuId, out var src))
            return (false, "Emulador não suportado pelo instalador automático.", null, null);

        OnInstallProgress?.Invoke(emuId, 5, $"Consultando build oficial de {emuId.ToUpperInvariant()}...");
        var rel = await GetLatestReleaseInfoAsync(emuId, ct);
        if (!rel.CanAutoInstall || string.IsNullOrWhiteSpace(rel.DownloadUrl))
            return (false, rel.Note ?? "Download automático indisponível; abra o site oficial.", null, null);

        var fileName = string.IsNullOrWhiteSpace(rel.AssetName) ? $"{emuId}.zip" : rel.AssetName;
        var tempArchive = Path.Combine(Path.GetTempPath(), $"LumeEmu_{emuId}_{Guid.NewGuid().ToString("N")[..6]}_{fileName}");
        var targetDir = Path.Combine(EmulatorsRootDir, emuId);

        try
        {
            Directory.CreateDirectory(targetDir);
            OnInstallProgress?.Invoke(emuId, 10, $"Baixando {fileName} ({rel.LatestTag})...");

            using (var resp = await Http.GetAsync(rel.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? -1;
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fs = new FileStream(tempArchive, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                var buf = new byte[81920];
                long done = 0;
                int lastPct = -1;
                int n;
                while ((n = await stream.ReadAsync(buf, ct)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    int pct = total > 0 ? 10 + (int)Math.Round((done * 100.0 / total) * 0.68) : 45;
                    if (pct != lastPct)
                    {
                        lastPct = pct;
                        var sz = total > 0 ? $"{done / 1048576.0:0.0} / {total / 1048576.0:0.0} MB" : $"{done / 1048576.0:0.0} MB";
                        OnInstallProgress?.Invoke(emuId, pct, $"Baixando {fileName}... {sz}");
                    }
                }
            }

            OnInstallProgress?.Invoke(emuId, 82, $"Extraindo {fileName} para {targetDir}...");
            var (exOk, exErr) = await ExtractArchiveAsync(tempArchive, targetDir, ct);
            if (!exOk)
                return (false, exErr ?? "Falha ao extrair pacote do emulador.", null, null);

            OnInstallProgress?.Invoke(emuId, 95, "Localizando executável principal...");
            var exe = FindInstalledExe(targetDir, src.ExeCandidates);
            if (string.IsNullOrWhiteSpace(exe))
                return (false, $"Arquivos extraídos em {targetDir}, mas o executável principal não foi encontrado automaticamente. Selecione o .exe manualmente.", null, null);

            _emulators.SetEmulatorExe(emuId, exe, rel.LatestTag);
            OnInstallProgress?.Invoke(emuId, 100, $"✅ Instalado ({rel.LatestTag})!");
            return (true, $"✅ {emuId.ToUpperInvariant()} ({rel.LatestTag}) instalado e configurado automaticamente!", exe, rel.LatestTag);
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao instalar {emuId}: {ex.Message}", null, null);
        }
        finally
        {
            try { if (File.Exists(tempArchive)) File.Delete(tempArchive); } catch { }
        }
    }

    private static async Task<(bool Ok, string? Error)> ExtractArchiveAsync(string archivePath, string destDir, CancellationToken ct)
    {
        if (archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            await Task.Run(() => ZipFile.ExtractToDirectory(archivePath, destDir, overwriteFiles: true), ct);
            return (true, null);
        }

        if (archivePath.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
        {
            // 1) Try 7-Zip if installed
            var sevenZip = new[]
            {
                @"C:\Program Files\7-Zip\7z.exe",
                @"C:\Program Files (x86)\7-Zip\7z.exe"
            }.FirstOrDefault(File.Exists);

            if (sevenZip != null)
            {
                var p = Process.Start(new ProcessStartInfo
                {
                    FileName = sevenZip,
                    Arguments = $"x -y -o\"{destDir}\" \"{archivePath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                if (p != null)
                {
                    await p.WaitForExitAsync(ct);
                    if (p.ExitCode == 0) return (true, null);
                }
            }

            // 2) Try Windows 11 built-in tar.exe (libarchive supports .7z natively!)
            var tarExe = Path.Combine(Environment.SystemDirectory, "tar.exe");
            if (File.Exists(tarExe))
            {
                var p = Process.Start(new ProcessStartInfo
                {
                    FileName = tarExe,
                    Arguments = $"-xf \"{archivePath}\" -C \"{destDir}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true
                });
                if (p != null)
                {
                    var err = await p.StandardError.ReadToEndAsync(ct);
                    await p.WaitForExitAsync(ct);
                    if (p.ExitCode == 0) return (true, null);
                    return (false, $"Não foi possível extrair arquivo .7z (instale 7-Zip para suporte completo): {err}");
                }
            }

            return (false, "Arquivo .7z baixado, mas 7-Zip/tar com suporte a 7z não foi encontrado neste Windows.");
        }

        return (false, "Formato de pacote não suportado para extração automática.");
    }

    private static string? FindInstalledExe(string rootDir, string[] candidates)
    {
        try
        {
            var allExes = Directory.EnumerateFiles(rootDir, "*.exe", SearchOption.AllDirectories).ToList();
            foreach (var cand in candidates)
            {
                var exact = allExes.FirstOrDefault(f => Path.GetFileName(f).Equals(cand, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }
            return allExes
                .Where(f =>
                {
                    var n = Path.GetFileName(f).ToLowerInvariant();
                    return !n.Contains("unins") && !n.Contains("updater") && !n.Contains("crash") && !n.Contains("redist");
                })
                .OrderByDescending(f => { try { return new FileInfo(f).Length; } catch { return 0L; } })
                .FirstOrDefault();
        }
        catch { return null; }
    }

    private static async Task<JsonElement?> FetchReleaseJsonAsync(string url, CancellationToken ct)
    {
        try
        {
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            return doc.RootElement.Clone();
        }
        catch { return null; }
    }

    private static (string Name, string Url, long Size)? PickBestAsset(JsonElement release, string[] keywords)
    {
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return null;

        var list = new List<(string Name, string Url, long Size)>();
        foreach (var a in assets.EnumerateArray())
        {
            var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
            long sz = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var sv) ? sv : 0;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url)) continue;
            if (name.Contains("symbols", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("arm64", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("linux", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("macos", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("android", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                continue;
            if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
            {
                list.Add((name, url, sz));
            }
        }

        foreach (var kw in keywords)
        {
            var match = list.FirstOrDefault(x => x.Name.Contains(kw, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(match.Name)) return match;
        }
        return null;
    }

    public static string? GetOfficialUrl(string emuId)
        => Sources.TryGetValue(emuId, out var s) ? s.OfficialUrl : null;
}
