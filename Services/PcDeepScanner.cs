using System.Diagnostics;
using System.Text.RegularExpressions;

namespace LumeConsole.Services;

public sealed class ScannedGameCandidate
{
    public string Name { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string InstallDir { get; set; } = "";
    public long ExeSizeBytes { get; set; }
    public string SourceFolder { get; set; } = "";
}

/// <summary>
/// Deep PC scanner that searches standard game folders across fixed drives (or a user-picked folder),
/// filters out crash handlers / redistributables / installers, deduplicates against the existing library,
/// and returns clean selectable candidates.
/// </summary>
public sealed class PcDeepScanner
{
    private static readonly string[] IgnoredDirNames =
    [
        "windows", "$recycle.bin", "system volume information", "programdata",
        "node_modules", ".git", "redist", "_commonredist", "commonredist",
        "directx", "vcredist", "dotnet", "installer", "support", "logs",
        "crashpad", "crashreport", "easyanticheat", "battleye", "steamapps",
        "appdata", "windowsapps", "temp", "cache"
    ];

    private static readonly string[] IgnoredExeSubstrings =
    [
        "unins", "uninst", "setup", "install", "crash", "report", "redist",
        "vcredist", "dxsetup", "prereq", "helper", "updater", "update",
        "cleanup", "anticheat", "battleye", "eac_", "unitycrashhandler",
        "ue4prereq", "ueprereq", "cefprocess", "subprocess", "benchmark",
        "config", "settings", "register", "activation", "webhelper",
        "7z", "rar", "ffmpeg", "node", "python", "dotnet", "powershell",
        "cmd", "consolehost", "compiler", "shader", "tool", "editor",
        "server", "dedicated", "modmanager", "vortex"
    ];

    public Task<List<ScannedGameCandidate>> ScanAsync(
        string? customFolder,
        IReadOnlyList<GameItem> existingLibrary,
        Action<string, int>? onProgress = null)
    {
        return Task.Run(() =>
        {
            var results = new List<ScannedGameCandidate>();
            var existingExes = new HashSet<string>(
                existingLibrary.Where(g => !string.IsNullOrWhiteSpace(g.ExePath)).Select(g => Path.GetFullPath(g.ExePath!)),
                StringComparer.OrdinalIgnoreCase);
            var existingDirs = new HashSet<string>(
                existingLibrary.Where(g => !string.IsNullOrWhiteSpace(g.InstallDir)).Select(g => Path.GetFullPath(g.InstallDir!).TrimEnd('\\')),
                StringComparer.OrdinalIgnoreCase);
            var existingNames = new HashSet<string>(
                existingLibrary.Select(g => NormalizeName(g.Name)),
                StringComparer.OrdinalIgnoreCase);

            var roots = new List<string>();
            if (!string.IsNullOrWhiteSpace(customFolder) && Directory.Exists(customFolder))
            {
                roots.Add(customFolder);
            }
            else
            {
                string[] commonSubfolders =
                [
                    "Games", "Jogos", "PC Games", "GOG Games", "Recomps",
                    "Emulators", "Emuladores", "Amazon Games\\Library",
                    "Riot Games", "Ubisoft\\Ubisoft Game Launcher\\games",
                    "Program Files (x86)\\GOG Galaxy\\Games",
                    "Program Files\\GOG Galaxy\\Games"
                ];

                foreach (var drive in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (!drive.IsReady || drive.DriveType != DriveType.Fixed) continue;
                        foreach (var sub in commonSubfolders)
                        {
                            var path = Path.Combine(drive.RootDirectory.FullName, sub);
                            if (Directory.Exists(path)) roots.Add(path);
                        }
                    }
                    catch { }
                }

                var userGames = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Games");
                if (Directory.Exists(userGames) && !roots.Contains(userGames, StringComparer.OrdinalIgnoreCase))
                    roots.Add(userGames);
            }

            if (roots.Count == 0)
            {
                onProgress?.Invoke("Nenhuma pasta padrão de jogos encontrada — escolha uma pasta manualmente.", 100);
                return results;
            }

            var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int rIdx = 0; rIdx < roots.Count; rIdx++)
            {
                var root = roots[rIdx];
                int pct = (int)((rIdx / (double)roots.Count) * 90);
                onProgress?.Invoke($"Varrendo {root}...", pct);

                string[] gameFolders;
                try
                {
                    gameFolders = Directory.GetDirectories(root);
                }
                catch
                {
                    continue;
                }

                // Also check if the chosen customFolder itself is a single game folder
                if (!string.IsNullOrWhiteSpace(customFolder))
                {
                    var directExe = PickBestExe(root, 1);
                    if (directExe != null)
                        TryAddCandidate(root, directExe, root, existingExes, existingDirs, existingNames, seenDirs, results);
                }

                foreach (var dir in gameFolders)
                {
                    var dirName = Path.GetFileName(dir);
                    if (IgnoredDirNames.Contains(dirName.ToLowerInvariant())) continue;
                    if (!seenDirs.Add(dir)) continue;

                    var bestExe = PickBestExe(dir, maxDepth: 2);
                    if (bestExe == null) continue;

                    TryAddCandidate(dir, bestExe, root, existingExes, existingDirs, existingNames, seenDirs, results);
                }
            }

            onProgress?.Invoke($"Varredura concluída: {results.Count} jogo(s) encontrado(s).", 100);
            return results.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        });
    }

    private static void TryAddCandidate(
        string gameDir,
        string exePath,
        string sourceRoot,
        HashSet<string> existingExes,
        HashSet<string> existingDirs,
        HashSet<string> existingNames,
        HashSet<string> seenDirs,
        List<ScannedGameCandidate> results)
    {
        var fullExe = Path.GetFullPath(exePath);
        var fullDir = Path.GetFullPath(gameDir).TrimEnd('\\');
        if (existingExes.Contains(fullExe) || existingDirs.Contains(fullDir)) return;

        var title = InferGameTitle(gameDir, fullExe);
        if (string.IsNullOrWhiteSpace(title)) return;
        if (existingNames.Contains(NormalizeName(title))) return;

        long size = 0;
        try { size = new FileInfo(fullExe).Length; } catch { }
        if (size < 250_000) return; // Ignore tiny stubs (<250 KB)

        existingNames.Add(NormalizeName(title));
        results.Add(new ScannedGameCandidate
        {
            Name = title,
            ExePath = fullExe,
            InstallDir = fullDir,
            ExeSizeBytes = size,
            SourceFolder = sourceRoot
        });
    }

    private static string? PickBestExe(string dir, int maxDepth)
    {
        var exes = new List<string>();
        CollectExes(dir, 0, maxDepth, exes);
        if (exes.Count == 0) return null;

        var folderNorm = NormalizeName(Path.GetFileName(dir));

        return exes
            .Select(path =>
            {
                var file = Path.GetFileNameWithoutExtension(path);
                var fileNorm = NormalizeName(file);
                long size = 0;
                try { size = new FileInfo(path).Length; } catch { }

                double score = Math.Log10(Math.Max(1000, size)) * 10.0;
                if (fileNorm.Contains(folderNorm) || folderNorm.Contains(fileNorm)) score += 30.0;
                if (path.Contains("Binaries\\Win64", StringComparison.OrdinalIgnoreCase)) score += 18.0;
                if (file.EndsWith("-Win64-Shipping", StringComparison.OrdinalIgnoreCase)) score += 25.0;
                if (Path.GetDirectoryName(path)?.Equals(dir, StringComparison.OrdinalIgnoreCase) == true) score += 10.0;
                return (path, score);
            })
            .OrderByDescending(x => x.score)
            .Select(x => x.path)
            .FirstOrDefault();
    }

    private static void CollectExes(string dir, int depth, int maxDepth, List<string> acc)
    {
        try
        {
            foreach (var f in Directory.GetFiles(dir, "*.exe", SearchOption.TopDirectoryOnly))
            {
                var low = Path.GetFileName(f).ToLowerInvariant();
                if (IgnoredExeSubstrings.Any(bad => low.Contains(bad))) continue;
                acc.Add(f);
            }

            if (depth >= maxDepth) return;
            foreach (var sub in Directory.GetDirectories(dir))
            {
                var name = Path.GetFileName(sub).ToLowerInvariant();
                if (IgnoredDirNames.Contains(name)) continue;
                CollectExes(sub, depth + 1, maxDepth, acc);
            }
        }
        catch { }
    }

    private static string InferGameTitle(string gameDir, string exePath)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            var prod = info.ProductName?.Trim();
            if (!string.IsNullOrWhiteSpace(prod) && prod.Length >= 3 && prod.Length <= 64 &&
                !prod.Contains("Unreal", StringComparison.OrdinalIgnoreCase) &&
                !prod.Contains("Unity", StringComparison.OrdinalIgnoreCase) &&
                !prod.Contains("Bootstrap", StringComparison.OrdinalIgnoreCase) &&
                !prod.Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
            {
                return prod;
            }
        }
        catch { }

        var folder = Path.GetFileName(gameDir);
        folder = Regex.Replace(folder, @"[_\.]+", " ");
        folder = Regex.Replace(folder, @"\s+", " ").Trim();
        return folder;
    }

    private static string NormalizeName(string s)
        => Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]", "");
}
