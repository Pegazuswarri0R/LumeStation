using System.Diagnostics;
using System.Text.Json;

namespace LumeConsole.Services;

public sealed class GameModConfigEntry
{
    public string GameId { get; set; } = "";
    public string LaunchArgs { get; set; } = "";
    public string? CustomModsDir { get; set; }
    public string EnvVarsText { get; set; } = ""; // Optional KEY=VALUE per line
}

public sealed class ModItemDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "file"; // file | folder
    public bool Enabled { get; set; }
    public long SizeBytes { get; set; }
    public string Path { get; set; } = "";
}

public sealed class GameModsStateDto
{
    public string GameId { get; set; } = "";
    public string LaunchArgs { get; set; } = "";
    public string EnvVarsText { get; set; } = "";
    public string? ModsDir { get; set; }
    public bool ModsDirExists { get; set; }
    public bool SupportsMods { get; set; }
    public List<ModItemDto> Mods { get; set; } = new();
}

/// <summary>
/// Per-game Launch Options, HD Texture Packs & Mod Manager (Recomps, PC Ports, Local PC games & Emulators).
/// Safely toggles mods by moving items between the active mods directory and `_lume_disabled_mods/`.
/// </summary>
public sealed class GameModsService
{
    private const string DisabledSubDirName = "_lume_disabled_mods";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly string[] AutoModFolderCandidates =
    [
        "mods", "Mods",
        "textures", "Textures", "TexturePacks", "HiresTextures", "hires_textures",
        "BepInEx\\plugins", "Content\\Paks\\~mods", "plugins", "packs", "mod"
    ];

    private readonly string _configPath;
    private readonly object _lock = new();
    private Dictionary<string, GameModConfigEntry> _configs = new(StringComparer.OrdinalIgnoreCase);

    public GameModsService(SettingsStore store)
    {
        _configPath = Path.Combine(store.DataDir, "game-mods-config.json");
        Load();
    }

    public GameModConfigEntry GetConfig(string gameId)
    {
        lock (_lock)
        {
            if (_configs.TryGetValue(gameId, out var c)) return c;
            return new GameModConfigEntry { GameId = gameId };
        }
    }

    public GameModConfigEntry SaveConfig(string gameId, string? launchArgs, string? customModsDir = null, string? envVarsText = null)
    {
        lock (_lock)
        {
            if (!_configs.TryGetValue(gameId, out var c))
            {
                c = new GameModConfigEntry { GameId = gameId };
                _configs[gameId] = c;
            }
            if (launchArgs != null) c.LaunchArgs = launchArgs.Trim();
            if (customModsDir != null) c.CustomModsDir = string.IsNullOrWhiteSpace(customModsDir) ? null : customModsDir.Trim();
            if (envVarsText != null) c.EnvVarsText = envVarsText.Trim();
            SaveLocked();
            return c;
        }
    }

    public string? ResolveModsDir(GameItem game)
    {
        var cfg = GetConfig(game.Id);
        if (!string.IsNullOrWhiteSpace(cfg.CustomModsDir))
            return cfg.CustomModsDir;

        var gameRoot = !string.IsNullOrWhiteSpace(game.InstallDir) && Directory.Exists(game.InstallDir)
            ? game.InstallDir
            : (!string.IsNullOrWhiteSpace(game.ExePath) && File.Exists(game.ExePath) ? Path.GetDirectoryName(game.ExePath) : null);

        if (string.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot))
            return null;

        foreach (var sub in AutoModFolderCandidates)
        {
            var p = Path.Combine(gameRoot, sub);
            if (Directory.Exists(p)) return p;
        }

        // Default target folder for Recomps / PC games even if not yet created
        return Path.Combine(gameRoot, "mods");
    }

    public GameModsStateDto GetGameModsState(GameItem game)
    {
        var cfg = GetConfig(game.Id);
        var modsDir = ResolveModsDir(game);
        bool exists = !string.IsNullOrWhiteSpace(modsDir) && Directory.Exists(modsDir);
        var mods = new List<ModItemDto>();

        if (exists && modsDir != null)
        {
            CollectModEntries(modsDir, enabled: true, mods);
            var disabledDir = Path.Combine(modsDir, DisabledSubDirName);
            if (Directory.Exists(disabledDir))
                CollectModEntries(disabledDir, enabled: false, mods);
        }

        mods = mods.OrderByDescending(m => m.Enabled).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();

        return new GameModsStateDto
        {
            GameId = game.Id,
            LaunchArgs = cfg.LaunchArgs,
            EnvVarsText = cfg.EnvVarsText,
            ModsDir = modsDir,
            ModsDirExists = exists,
            SupportsMods = !string.IsNullOrWhiteSpace(modsDir),
            Mods = mods
        };
    }

    public (bool Ok, string Message, GameModsStateDto? State) ToggleMod(GameItem game, string modName, bool enable)
    {
        var modsDir = ResolveModsDir(game);
        if (string.IsNullOrWhiteSpace(modsDir) || !Directory.Exists(modsDir))
            return (false, "Pasta de mods não encontrada para este jogo.", null);

        var safeName = Path.GetFileName(modName);
        if (string.IsNullOrWhiteSpace(safeName) || safeName.Equals(DisabledSubDirName, StringComparison.OrdinalIgnoreCase))
            return (false, "Nome de mod inválido.", null);

        var disabledDir = Path.Combine(modsDir, DisabledSubDirName);
        var activePath = Path.Combine(modsDir, safeName);
        var disabledPath = Path.Combine(disabledDir, safeName);

        try
        {
            if (enable)
            {
                if (File.Exists(disabledPath))
                {
                    if (File.Exists(activePath)) File.Delete(activePath);
                    File.Move(disabledPath, activePath);
                }
                else if (Directory.Exists(disabledPath))
                {
                    if (Directory.Exists(activePath)) Directory.Delete(activePath, recursive: true);
                    Directory.Move(disabledPath, activePath);
                }
                else
                {
                    return (false, "Mod desativado não encontrado no disco.", GetGameModsState(game));
                }
            }
            else
            {
                Directory.CreateDirectory(disabledDir);
                if (File.Exists(activePath))
                {
                    if (File.Exists(disabledPath)) File.Delete(disabledPath);
                    File.Move(activePath, disabledPath);
                }
                else if (Directory.Exists(activePath))
                {
                    if (Directory.Exists(disabledPath)) Directory.Delete(disabledPath, recursive: true);
                    Directory.Move(activePath, disabledPath);
                }
                else
                {
                    return (false, "Mod ativo não encontrado no disco.", GetGameModsState(game));
                }
            }

            return (true, enable ? $"Mod \"{safeName}\" ativado!" : $"Mod \"{safeName}\" desativado!", GetGameModsState(game));
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao alternar mod (feche o jogo antes): {ex.Message}", GetGameModsState(game));
        }
    }

    public (bool Ok, string Message, GameModsStateDto? State) ImportModFile(GameItem game, string sourceFilePath)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            return (false, "Arquivo de mod inválido.", null);

        var modsDir = ResolveModsDir(game);
        if (string.IsNullOrWhiteSpace(modsDir))
            return (false, "Este jogo não possui pasta local configurada para mods.", null);

        try
        {
            Directory.CreateDirectory(modsDir);
            var dest = Path.Combine(modsDir, Path.GetFileName(sourceFilePath));
            File.Copy(sourceFilePath, dest, overwrite: true);
            return (true, $"Mod \"{Path.GetFileName(sourceFilePath)}\" instalado em {modsDir}!", GetGameModsState(game));
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao importar mod: {ex.Message}", null);
        }
    }

    public bool OpenModsFolder(GameItem game)
    {
        var modsDir = ResolveModsDir(game);
        if (string.IsNullOrWhiteSpace(modsDir)) return false;
        try
        {
            Directory.CreateDirectory(modsDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{modsDir}\"") { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }

    public Dictionary<string, string> ParseEnvVars(string gameId)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var txt = GetConfig(gameId).EnvVarsText;
        if (string.IsNullOrWhiteSpace(txt)) return map;
        foreach (var raw in txt.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
            int idx = line.IndexOf('=');
            if (idx > 0)
            {
                var k = line[..idx].Trim();
                var v = line[(idx + 1)..].Trim();
                if (!string.IsNullOrWhiteSpace(k)) map[k] = v;
            }
        }
        return map;
    }

    private static void CollectModEntries(string dir, bool enabled, List<ModItemDto> output)
    {
        try
        {
            foreach (var sub in Directory.GetDirectories(dir))
            {
                var name = Path.GetFileName(sub);
                if (name.Equals(DisabledSubDirName, StringComparison.OrdinalIgnoreCase)) continue;
                output.Add(new ModItemDto
                {
                    Id = $"{(enabled ? "on" : "off")}:{name}",
                    Name = name,
                    Kind = "folder",
                    Enabled = enabled,
                    SizeBytes = SafeDirSize(sub),
                    Path = sub
                });
            }

            foreach (var f in Directory.GetFiles(dir))
            {
                var name = Path.GetFileName(f);
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase))
                    continue;
                long sz = 0;
                try { sz = new FileInfo(f).Length; } catch { }
                output.Add(new ModItemDto
                {
                    Id = $"{(enabled ? "on" : "off")}:{name}",
                    Name = name,
                    Kind = "file",
                    Enabled = enabled,
                    SizeBytes = sz,
                    Path = f
                });
            }
        }
        catch { }
    }

    private static long SafeDirSize(string dir)
    {
        long total = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Take(250))
            {
                try { total += new FileInfo(f).Length; } catch { }
            }
        }
        catch { }
        return total;
    }

    private void Load()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_configPath))
                {
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, GameModConfigEntry>>(File.ReadAllText(_configPath), JsonOpts);
                    if (loaded != null) _configs = new(loaded, StringComparer.OrdinalIgnoreCase);
                }
            }
            catch { }
        }
    }

    private void SaveLocked()
    {
        try
        {
            File.WriteAllText(_configPath, JsonSerializer.Serialize(_configs, JsonOpts));
        }
        catch { }
    }
}
