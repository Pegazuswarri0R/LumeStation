using System.Text.Json;

namespace LumeConsole.Services;

public sealed class UserProfileDto
{
    public string Id { get; set; } = "default";
    public string Name { get; set; } = "Jogador 1";
    public string AvatarColor { get; set; } = "#7c5cff";
    public string AvatarIcon { get; set; } = "🎮";
    public string? AvatarImageUrl { get; set; }
    public long CreatedAt { get; set; }
}

public sealed class ProfilesIndex
{
    public string ActiveProfileId { get; set; } = "default";
    public bool AskOnStartup { get; set; } = false;
    public List<UserProfileDto> Profiles { get; set; } = new();
}

/// <summary>
/// Manages multiple user profiles so each person has isolated history, favorites, preferences,
/// store account logins, and trophy progress under %APPDATA%\LumeConsole\profiles\<profileId>\.
/// </summary>
public sealed class ProfileManager
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public string RootDataDir { get; }
    public string ProfilesDir { get; }
    public bool IsPortableMode { get; }
    private readonly string _indexPath;
    private ProfilesIndex _index = new();

    public ProfileManager()
    {
        var exeDir = AppContext.BaseDirectory;
        var portableFlag = Path.Combine(exeDir, "portable.flag");
        var portableDataDir = Path.Combine(exeDir, "Data");
        if (File.Exists(portableFlag) || Directory.Exists(portableDataDir))
        {
            IsPortableMode = true;
            RootDataDir = portableDataDir;
        }
        else
        {
            IsPortableMode = false;
            RootDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "LumeConsole");
        }
        ProfilesDir = Path.Combine(RootDataDir, "profiles");
        Directory.CreateDirectory(RootDataDir);
        Directory.CreateDirectory(ProfilesDir);
        _indexPath = Path.Combine(RootDataDir, "profiles-index.json");

        LoadOrInit();
    }

    public UserProfileDto ActiveProfile =>
        _index.Profiles.FirstOrDefault(p => p.Id == _index.ActiveProfileId)
        ?? _index.Profiles[0];

    public bool AskOnStartup
    {
        get => _index.AskOnStartup;
        set { _index.AskOnStartup = value; Save(); }
    }

    public List<UserProfileDto> GetAllProfiles() => _index.Profiles.ToList();

    public string GetProfileDir(string? profileId = null)
    {
        var id = string.IsNullOrWhiteSpace(profileId) ? ActiveProfile.Id : profileId;
        var dir = Path.Combine(ProfilesDir, id);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public UserProfileDto CreateProfile(string name, string avatarColor, string avatarIcon)
    {
        var cleanName = string.IsNullOrWhiteSpace(name) ? $"Jogador {_index.Profiles.Count + 1}" : name.Trim();
        var profile = new UserProfileDto
        {
            Id = $"p_{Guid.NewGuid():N}"[..12],
            Name = cleanName,
            AvatarColor = string.IsNullOrWhiteSpace(avatarColor) ? "#38bdf8" : avatarColor,
            AvatarIcon = string.IsNullOrWhiteSpace(avatarIcon) ? "🎮" : avatarIcon,
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        _index.Profiles.Add(profile);
        GetProfileDir(profile.Id);
        Save();
        return profile;
    }

    public bool UpdateProfile(string id, string? name, string? avatarColor, string? avatarIcon, string? avatarImageUrl = null)
    {
        var p = _index.Profiles.FirstOrDefault(x => x.Id == id);
        if (p == null) return false;
        if (!string.IsNullOrWhiteSpace(name)) p.Name = name.Trim();
        if (!string.IsNullOrWhiteSpace(avatarColor)) p.AvatarColor = avatarColor;
        if (!string.IsNullOrWhiteSpace(avatarIcon)) p.AvatarIcon = avatarIcon;
        if (avatarImageUrl != null) p.AvatarImageUrl = avatarImageUrl;
        Save();
        return true;
    }

    public bool SwitchProfile(string id)
    {
        if (!_index.Profiles.Any(p => p.Id == id)) return false;
        _index.ActiveProfileId = id;
        GetProfileDir(id);
        Save();
        return true;
    }

    public (bool Ok, string Message) DeleteProfile(string id)
    {
        if (_index.Profiles.Count <= 1)
            return (false, "É necessário manter pelo menos 1 perfil ativo.");
        var p = _index.Profiles.FirstOrDefault(x => x.Id == id);
        if (p == null) return (false, "Perfil não encontrado.");

        _index.Profiles.Remove(p);
        if (_index.ActiveProfileId == id)
            _index.ActiveProfileId = _index.Profiles[0].Id;
        Save();
        return (true, $"Perfil \"{p.Name}\" removido.");
    }

    private void LoadOrInit()
    {
        try
        {
            if (File.Exists(_indexPath))
            {
                _index = JsonSerializer.Deserialize<ProfilesIndex>(File.ReadAllText(_indexPath), JsonOpts) ?? new ProfilesIndex();
            }
        }
        catch
        {
            _index = new ProfilesIndex();
        }

        if (_index.Profiles.Count == 0)
        {
            var defaultName = Environment.UserName;
            if (string.IsNullOrWhiteSpace(defaultName)) defaultName = "Jogador 1";

            _index.Profiles.Add(new UserProfileDto
            {
                Id = "default",
                Name = defaultName,
                AvatarColor = "#7c5cff",
                AvatarIcon = "⚡",
                CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            });
            _index.ActiveProfileId = "default";

            // Migrate existing v1.0-v1.3 root files into profiles/default/ so nothing is lost!
            var defDir = GetProfileDir("default");
            string[] legacyFiles = ["prefs.json", "store-accounts.json"];
            foreach (var f in legacyFiles)
            {
                var oldPath = Path.Combine(RootDataDir, f);
                var newPath = Path.Combine(defDir, f);
                if (File.Exists(oldPath) && !File.Exists(newPath))
                {
                    try { File.Copy(oldPath, newPath); } catch { }
                }
            }
            Save();
        }
        else if (!_index.Profiles.Any(p => p.Id == _index.ActiveProfileId))
        {
            _index.ActiveProfileId = _index.Profiles[0].Id;
            Save();
        }
    }

    private void Save()
    {
        try
        {
            File.WriteAllText(_indexPath, JsonSerializer.Serialize(_index, JsonOpts));
        }
        catch { }
    }
}
