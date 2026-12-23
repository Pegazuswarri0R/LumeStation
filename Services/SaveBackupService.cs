using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LumeConsole.Services;

public sealed class SaveBackupEntryDto
{
    public string Id { get; set; } = "";
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string SourceDir { get; set; } = "";
    public string ZipPath { get; set; } = "";
    public long SizeBytes { get; set; }
    public int FileCount { get; set; }
    public string ContentSignature { get; set; } = "";
    public string Trigger { get; set; } = "manual"; // manual | auto | pre-restore
    public long CreatedAt { get; set; }
}

public sealed class GameSaveStateDto
{
    public string GameId { get; set; } = "";
    public string? SaveDir { get; set; }
    public bool SaveDirExists { get; set; }
    public bool IsCustomPath { get; set; }
    public List<SaveBackupEntryDto> Backups { get; set; } = new();
}

/// <summary>
/// Automatic post-session versioned Save Game Backup & 1-Click Restore service.
/// Stores up to 10 versioned ZIP snapshots per game under Data\save-backups\<slug>\
/// and creates an automatic safety snapshot before restoring any older save.
/// </summary>
public sealed class SaveBackupService
{
    private const int MaxVersionsPerGame = 10;
    private const long MaxSingleSaveDirBytes = 250L * 1024 * 1024; // 250 MB safety cap

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _lock = new();
    private Dictionary<string, string> _customPaths = new(StringComparer.OrdinalIgnoreCase);
    private List<SaveBackupEntryDto> _entries = new();

    public string BackupsRootDir { get; }
    private string IndexPath => Path.Combine(BackupsRootDir, "save-backups-index.json");
    private string PathsConfigPath => Path.Combine(BackupsRootDir, "save-paths.json");

    public SaveBackupService(SettingsStore store)
    {
        BackupsRootDir = Path.Combine(store.DataDir, "save-backups");
        Directory.CreateDirectory(BackupsRootDir);
        Load();
    }

    public int TotalBackupCount
    {
        get { lock (_lock) { return _entries.Count(e => File.Exists(e.ZipPath)); } }
    }

    public void SetCustomSaveDir(string gameId, string saveDir)
    {
        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(saveDir))
                _customPaths.Remove(gameId);
            else
                _customPaths[gameId] = saveDir.Trim();
            SaveConfigsLocked();
        }
    }

    public (string? SaveDir, bool IsCustom) ResolveSaveDir(GameItem game, EmulatorService? emulators)
    {
        lock (_lock)
        {
            if (_customPaths.TryGetValue(game.Id, out var custom) && !string.IsNullOrWhiteSpace(custom))
                return (custom, true);
        }

        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        // 1. Emulators memory cards / savedata directories
        if (game.Platform.Equals("emulator", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(game.AppId))
        {
            var emu = emulators?.GetAll().FirstOrDefault(e => e.Id.Equals(game.AppId, StringComparison.OrdinalIgnoreCase));
            var emuDir = !string.IsNullOrWhiteSpace(emu?.ExePath) && File.Exists(emu.ExePath)
                ? Path.GetDirectoryName(emu.ExePath)
                : null;

            var candidates = game.AppId.ToLowerInvariant() switch
            {
                "pcsx2" => new[] { emuDir != null ? Path.Combine(emuDir, "memcards") : "", Path.Combine(docs, "PCSX2", "memcards") },
                "duckstation" => new[] { emuDir != null ? Path.Combine(emuDir, "memcards") : "", Path.Combine(docs, "DuckStation", "memcards") },
                "dolphin" => new[] { emuDir != null ? Path.Combine(emuDir, "User", "GC") : "", Path.Combine(docs, "Dolphin Emulator", "GC") },
                "ppsspp" => new[] { emuDir != null ? Path.Combine(emuDir, "memstick", "PSP", "SAVEDATA") : "", Path.Combine(docs, "PPSSPP", "PSP", "SAVEDATA") },
                "rpcs3" => new[] { emuDir != null ? Path.Combine(emuDir, "dev_hdd0", "home", "00000001", "savedata") : "" },
                "cemu" => new[] { emuDir != null ? Path.Combine(emuDir, "mlc01", "usr", "save") : "" },
                "retroarch" => new[] { emuDir != null ? Path.Combine(emuDir, "saves") : "" },
                _ => Array.Empty<string>()
            };
            var hit = candidates.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d));
            if (hit != null) return (hit, false);
        }

        // 2. Local save folder inside the game's InstallDir (common for Recomps, PC ports & portable games)
        var root = !string.IsNullOrWhiteSpace(game.InstallDir) && Directory.Exists(game.InstallDir)
            ? game.InstallDir
            : (!string.IsNullOrWhiteSpace(game.ExePath) && File.Exists(game.ExePath) ? Path.GetDirectoryName(game.ExePath) : null);

        if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
        {
            foreach (var sub in new[] { "saves", "save", "savedata", "SaveGames", "Saves", "savegame" })
            {
                var p = Path.Combine(root, sub);
                if (Directory.Exists(p)) return (p, false);
            }
        }

        // 3. Standard Windows user save locations matched cleanly by normalized game name
        var normGame = NormalizeTitle(game.Name);
        if (normGame.Length >= 4)
        {
            var searchRoots = new[]
            {
                Path.Combine(user, "Saved Games"),
                Path.Combine(docs, "My Games"),
                appData,
                localApp
            };
            foreach (var sr in searchRoots)
            {
                if (!Directory.Exists(sr)) continue;
                try
                {
                    foreach (var dir in Directory.GetDirectories(sr))
                    {
                        var dn = NormalizeTitle(Path.GetFileName(dir));
                        if (dn.Length >= 4 && (dn == normGame || dn.Contains(normGame) || normGame.Contains(dn)))
                            return (dir, false);
                    }
                }
                catch { }
            }
        }

        return (null, false);
    }

    public GameSaveStateDto GetGameSaveState(GameItem game, EmulatorService? emulators)
    {
        var (dir, isCustom) = ResolveSaveDir(game, emulators);
        List<SaveBackupEntryDto> backups;
        lock (_lock)
        {
            backups = _entries
                .Where(e => e.GameId.Equals(game.Id, StringComparison.OrdinalIgnoreCase) && File.Exists(e.ZipPath))
                .OrderByDescending(e => e.CreatedAt)
                .ToList();
        }
        return new GameSaveStateDto
        {
            GameId = game.Id,
            SaveDir = dir,
            SaveDirExists = !string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir),
            IsCustomPath = isCustom,
            Backups = backups
        };
    }

    public (bool Ok, string Message, SaveBackupEntryDto? Entry) CreateBackup(
        GameItem game,
        EmulatorService? emulators,
        string trigger = "manual",
        bool skipIfUnchanged = false)
    {
        var (saveDir, _) = ResolveSaveDir(game, emulators);
        if (string.IsNullOrWhiteSpace(saveDir) || !Directory.Exists(saveDir))
            return (false, "Pasta de saves não detectada automaticamente. Use 'Definir Pasta de Save' para escolher manualmente.", null);

        try
        {
            var files = Directory.EnumerateFiles(saveDir, "*", SearchOption.AllDirectories)
                .Where(f => !f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (files.Count == 0)
                return (false, "A pasta de saves está vazia — nenhum arquivo para fazer backup.", null);

            long totalSize = 0;
            foreach (var f in files)
            {
                try { totalSize += new FileInfo(f).Length; } catch { }
                if (totalSize > MaxSingleSaveDirBytes)
                    return (false, "A pasta selecionada excede 250 MB — selecione especificamente a subpasta de saves (não a pasta inteira do jogo).", null);
            }

            var signature = ComputeDirectorySignature(saveDir, files);
            if (skipIfUnchanged)
            {
                lock (_lock)
                {
                    var latest = _entries
                        .Where(e => e.GameId.Equals(game.Id, StringComparison.OrdinalIgnoreCase) && File.Exists(e.ZipPath))
                        .OrderByDescending(e => e.CreatedAt)
                        .FirstOrDefault();
                    if (latest != null && latest.ContentSignature == signature)
                        return (false, "Save sem alterações desde o último backup.", latest);
                }
            }

            var slug = MakeSlug(game.Name);
            var gameBackupDir = Path.Combine(BackupsRootDir, slug);
            Directory.CreateDirectory(gameBackupDir);

            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var zipName = $"{slug}_{trigger}_{stamp}.zip";
            var zipPath = Path.Combine(gameBackupDir, zipName);

            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                foreach (var f in files)
                {
                    var rel = Path.GetRelativePath(saveDir, f);
                    try
                    {
                        zip.CreateEntryFromFile(f, rel, CompressionLevel.Optimal);
                    }
                    catch { }
                }
            }

            var fi = new FileInfo(zipPath);
            var entry = new SaveBackupEntryDto
            {
                Id = Guid.NewGuid().ToString("N")[..12],
                GameId = game.Id,
                GameName = game.Name,
                SourceDir = saveDir,
                ZipPath = zipPath,
                SizeBytes = fi.Exists ? fi.Length : 0,
                FileCount = files.Count,
                ContentSignature = signature,
                Trigger = trigger,
                CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };

            lock (_lock)
            {
                _entries.Insert(0, entry);
                // Keep only MaxVersionsPerGame newest backups per game
                var perGame = _entries.Where(e => e.GameId.Equals(game.Id, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(e => e.CreatedAt)
                    .ToList();
                if (perGame.Count > MaxVersionsPerGame)
                {
                    foreach (var old in perGame.Skip(MaxVersionsPerGame))
                    {
                        try { if (File.Exists(old.ZipPath)) File.Delete(old.ZipPath); } catch { }
                        _entries.Remove(old);
                    }
                }
                SaveIndexLocked();
            }

            return (true, $"Backup de save salvo ({files.Count} arquivo(s), {fi.Length / 1024.0:0.0} KB)!", entry);
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao criar backup de save: {ex.Message}", null);
        }
    }

    public (bool Ok, string Message) RestoreBackup(string backupId, GameItem game, EmulatorService? emulators)
    {
        SaveBackupEntryDto? target;
        lock (_lock)
        {
            target = _entries.FirstOrDefault(e => e.Id.Equals(backupId, StringComparison.OrdinalIgnoreCase));
        }
        if (target == null || !File.Exists(target.ZipPath))
            return (false, "Arquivo de backup não encontrado no disco.");

        var destDir = !string.IsNullOrWhiteSpace(target.SourceDir)
            ? target.SourceDir
            : ResolveSaveDir(game, emulators).SaveDir;

        if (string.IsNullOrWhiteSpace(destDir))
            return (false, "Não foi possível determinar a pasta de destino do save.");

        try
        {
            // Safety snapshot of current save before overwriting!
            if (Directory.Exists(destDir) && Directory.EnumerateFiles(destDir, "*", SearchOption.AllDirectories).Any())
                CreateBackup(game, emulators, trigger: "pre-restore", skipIfUnchanged: true);

            Directory.CreateDirectory(destDir);
            ZipFile.ExtractToDirectory(target.ZipPath, destDir, overwriteFiles: true);
            return (true, $"✅ Save de \"{game.Name}\" restaurado com segurança (backup pré-restauração preservado)!");
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao restaurar save (feche o jogo antes): {ex.Message}");
        }
    }

    public bool DeleteBackup(string backupId)
    {
        lock (_lock)
        {
            var hit = _entries.FirstOrDefault(e => e.Id.Equals(backupId, StringComparison.OrdinalIgnoreCase));
            if (hit == null) return false;
            try { if (File.Exists(hit.ZipPath)) File.Delete(hit.ZipPath); } catch { }
            _entries.Remove(hit);
            SaveIndexLocked();
            return true;
        }
    }

    public bool OpenBackupsFolder()
    {
        try
        {
            Directory.CreateDirectory(BackupsRootDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{BackupsRootDir}\"") { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }

    private static string ComputeDirectorySignature(string rootDir, List<string> files)
    {
        using var sha = SHA256.Create();
        var sb = new System.Text.StringBuilder();
        foreach (var f in files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var fi = new FileInfo(f);
                sb.Append(Path.GetRelativePath(rootDir, f).ToLowerInvariant())
                  .Append('|').Append(fi.Length)
                  .Append('|').Append(fi.LastWriteTimeUtc.Ticks).Append('\n');
            }
            catch { }
        }
        return Convert.ToHexString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    private static string NormalizeTitle(string name)
        => Regex.Replace((name ?? "").ToLowerInvariant(), @"[^a-z0-9]", "");

    private static string MakeSlug(string name)
    {
        var s = Regex.Replace((name ?? "game").ToLowerInvariant(), @"[^a-z0-9_-]+", "-").Trim('-');
        if (string.IsNullOrWhiteSpace(s)) s = "game";
        return s.Length > 40 ? s[..40] : s;
    }

    private void Load()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(IndexPath))
                {
                    var loaded = JsonSerializer.Deserialize<List<SaveBackupEntryDto>>(File.ReadAllText(IndexPath), JsonOpts);
                    if (loaded != null) _entries = loaded;
                }
            }
            catch { }
            try
            {
                if (File.Exists(PathsConfigPath))
                {
                    var p = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(PathsConfigPath), JsonOpts);
                    if (p != null) _customPaths = new(p, StringComparer.OrdinalIgnoreCase);
                }
            }
            catch { }
        }
    }

    private void SaveIndexLocked()
    {
        try { File.WriteAllText(IndexPath, JsonSerializer.Serialize(_entries, JsonOpts)); } catch { }
    }

    private void SaveConfigsLocked()
    {
        try { File.WriteAllText(PathsConfigPath, JsonSerializer.Serialize(_customPaths, JsonOpts)); } catch { }
    }
}
