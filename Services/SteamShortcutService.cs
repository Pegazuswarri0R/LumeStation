using System.Text;
using Microsoft.Win32;

namespace LumeConsole.Services;

/// <summary>
/// Pure-C# binary Valve VDF reader/writer for Steam's userdata/&lt;id&gt;/config/shortcuts.vdf.
/// Exports any non-Steam game (Recomp, Emulator ROM, Epic, GOG, PC .exe) into Steam with 1 click
/// (preserving all existing shortcuts, creating a .bak safety backup, and copying Cover/Hero art to Steam grid/).
/// </summary>
public sealed class SteamShortcutService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public sealed class SteamShortcutEntry
    {
        public uint AppId { get; set; }
        public string AppName { get; set; } = "";
        public string Exe { get; set; } = "";
        public string StartDir { get; set; } = "";
        public string Icon { get; set; } = "";
        public string ShortcutPath { get; set; } = "";
        public string LaunchOptions { get; set; } = "";
        public uint IsHidden { get; set; }
        public uint AllowDesktopConfig { get; set; } = 1;
        public uint AllowOverlay { get; set; } = 1;
        public uint OpenVR { get; set; }
        public uint Devkit { get; set; }
        public string DevkitGameID { get; set; } = "";
        public uint DevkitOverrideAppID { get; set; }
        public uint LastPlayTime { get; set; }
        public string FlatpakAppID { get; set; } = "";
        public List<string> Tags { get; set; } = new();
    }

    public async Task<(bool Ok, string Message, uint ShortcutAppId)> ExportGameToSteamAsync(
        GameItem game,
        EmulatorService? emulators = null)
    {
        if (game.Platform.Equals("steam", StringComparison.OrdinalIgnoreCase))
            return (false, "Este jogo já pertence à sua biblioteca oficial da Steam!", 0);

        var (exePath, startDir, launchArgs) = ResolveTargetExecutable(game, emulators);
        if (string.IsNullOrWhiteSpace(exePath))
            return (false, "Não foi possível localizar o executável (.exe) deste jogo para exportar à Steam.", 0);

        var userConfigDirs = FindSteamUserConfigDirs();
        if (userConfigDirs.Count == 0)
            return (false, "Nenhuma conta Steam local encontrada em Steam\\userdata. Abra a Steam ao menos uma vez primeiro.", 0);

        var quotedExe = exePath.StartsWith('"') ? exePath : $"\"{exePath}\"";
        var quotedDir = string.IsNullOrWhiteSpace(startDir)
            ? $"\"{Path.GetDirectoryName(exePath) ?? ""}\""
            : (startDir.StartsWith('"') ? startDir : $"\"{startDir}\"");

        uint appId = ComputeSteamShortcutAppId(quotedExe, game.Name);
        int updatedUsers = 0;

        foreach (var cfgDir in userConfigDirs)
        {
            try
            {
                Directory.CreateDirectory(cfgDir);
                var vdfPath = Path.Combine(cfgDir, "shortcuts.vdf");
                var existing = File.Exists(vdfPath) ? ReadShortcutsVdf(vdfPath) : new List<SteamShortcutEntry>();

                // Backup existing shortcuts.vdf safely before writing
                if (File.Exists(vdfPath))
                {
                    try { File.Copy(vdfPath, vdfPath + ".lume.bak", overwrite: true); } catch { }
                }

                var hit = existing.FirstOrDefault(e =>
                    e.AppName.Equals(game.Name, StringComparison.OrdinalIgnoreCase) ||
                    e.Exe.Trim('"').Equals(exePath, StringComparison.OrdinalIgnoreCase));

                if (hit != null)
                {
                    hit.AppId = appId;
                    hit.AppName = game.Name;
                    hit.Exe = quotedExe;
                    hit.StartDir = quotedDir;
                    hit.LaunchOptions = launchArgs;
                    if (!hit.Tags.Contains("LumeStation", StringComparer.OrdinalIgnoreCase))
                        hit.Tags.Add("LumeStation");
                }
                else
                {
                    existing.Add(new SteamShortcutEntry
                    {
                        AppId = appId,
                        AppName = game.Name,
                        Exe = quotedExe,
                        StartDir = quotedDir,
                        Icon = exePath,
                        LaunchOptions = launchArgs,
                        AllowDesktopConfig = 1,
                        AllowOverlay = 1,
                        Tags = new List<string> { "LumeStation", game.PlatformLabel }
                    });
                }

                WriteShortcutsVdf(vdfPath, existing);
                await ExportSteamGridArtworkAsync(cfgDir, appId, game);
                updatedUsers++;
            }
            catch { }
        }

        if (updatedUsers == 0)
            return (false, "Falha ao gravar em shortcuts.vdf da Steam (verifique permissões da pasta Steam).", 0);

        return (true, $"✅ \"{game.Name}\" exportado para a Steam (com capas em grid/)! Reinicie a Steam para ver o atalho e usar o Steam Input.", appId);
    }

    private static (string? ExePath, string? StartDir, string Args) ResolveTargetExecutable(GameItem game, EmulatorService? emulators)
    {
        if (game.Platform.Equals("emulator", StringComparison.OrdinalIgnoreCase) &&
            emulators != null &&
            !string.IsNullOrWhiteSpace(game.AppId) &&
            !string.IsNullOrWhiteSpace(game.ExePath))
        {
            var emu = emulators.GetAll().FirstOrDefault(e => e.Id.Equals(game.AppId, StringComparison.OrdinalIgnoreCase));
            if (emu != null && !string.IsNullOrWhiteSpace(emu.ExePath) && File.Exists(emu.ExePath))
            {
                var args = (emu.LaunchArgs ?? "\"{rom}\"").Replace("{rom}", game.ExePath);
                return (emu.ExePath, Path.GetDirectoryName(emu.ExePath), args);
            }
            return (null, null, "");
        }

        if (!string.IsNullOrWhiteSpace(game.ExePath) && File.Exists(game.ExePath))
            return (game.ExePath, game.InstallDir ?? Path.GetDirectoryName(game.ExePath), "");

        return (null, null, "");
    }

    private static async Task ExportSteamGridArtworkAsync(string cfgDir, uint appId, GameItem game)
    {
        try
        {
            var gridDir = Path.Combine(cfgDir, "grid");
            Directory.CreateDirectory(gridDir);

            async Task SaveArtAsync(string? srcUrl, string destFile)
            {
                if (string.IsNullOrWhiteSpace(srcUrl)) return;
                try
                {
                    if (srcUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                        srcUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        if (srcUrl.Contains("lume-art.local", StringComparison.OrdinalIgnoreCase) ||
                            srcUrl.Contains("lume-steam.local", StringComparison.OrdinalIgnoreCase))
                            return;
                        var bytes = await Http.GetByteArrayAsync(srcUrl);
                        if (bytes.Length > 512) await File.WriteAllBytesAsync(destFile, bytes);
                    }
                    else if (File.Exists(srcUrl))
                    {
                        File.Copy(srcUrl, destFile, overwrite: true);
                    }
                }
                catch { }
            }

            await SaveArtAsync(game.CoverUrl, Path.Combine(gridDir, $"{appId}p.jpg"));
            await SaveArtAsync(game.HeroUrl ?? game.HeaderUrl ?? game.CoverUrl, Path.Combine(gridDir, $"{appId}_hero.jpg"));
            await SaveArtAsync(game.HeaderUrl ?? game.HeroUrl ?? game.CoverUrl, Path.Combine(gridDir, $"{appId}.jpg"));
        }
        catch { }
    }

    public static List<string> FindSteamUserConfigDirs()
    {
        var dirs = new List<string>();
        string? steamPath = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var val = key?.GetValue("SteamPath") as string;
            if (!string.IsNullOrWhiteSpace(val)) steamPath = Path.GetFullPath(val.Replace('/', '\\'));
        }
        catch { }
        steamPath ??= new[] { @"C:\Program Files (x86)\Steam", @"C:\Program Files\Steam" }.FirstOrDefault(Directory.Exists);
        if (string.IsNullOrWhiteSpace(steamPath)) return dirs;

        var ud = Path.Combine(steamPath, "userdata");
        if (!Directory.Exists(ud)) return dirs;
        foreach (var sub in Directory.GetDirectories(ud))
        {
            var name = Path.GetFileName(sub);
            if (name == "0" || name.Equals("anonymous", StringComparison.OrdinalIgnoreCase)) continue;
            if (long.TryParse(name, out _))
                dirs.Add(Path.Combine(sub, "config"));
        }
        return dirs;
    }

    /// <summary>
    /// Official Steam Shortcut AppID = (CRC32(exe + appname) | 0x80000000).
    /// </summary>
    public static uint ComputeSteamShortcutAppId(string exe, string appName)
    {
        var bytes = Encoding.UTF8.GetBytes(exe + appName);
        uint crc = 0xFFFFFFFF;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : (crc >> 1);
        }
        return (~crc) | 0x80000000u;
    }

    // ── Binary Valve VDF Parser & Serializer (0x00=Map, 0x01=String, 0x02=UInt32, 0x08=EndMap) ──

    public static List<SteamShortcutEntry> ReadShortcutsVdf(string path)
    {
        var list = new List<SteamShortcutEntry>();
        try
        {
            var data = File.ReadAllBytes(path);
            int pos = 0;

            string ReadCString()
            {
                int start = pos;
                while (pos < data.Length && data[pos] != 0) pos++;
                var s = Encoding.UTF8.GetString(data, start, pos - start);
                if (pos < data.Length) pos++;
                return s;
            }

            uint ReadUInt32()
            {
                if (pos + 4 > data.Length) { pos = data.Length; return 0; }
                uint v = BitConverter.ToUInt32(data, pos);
                pos += 4;
                return v;
            }

            void SkipMap()
            {
                while (pos < data.Length)
                {
                    byte t = data[pos++];
                    if (t == 0x08) break;
                    _ = ReadCString();
                    if (t == 0x00) SkipMap();
                    else if (t == 0x01) _ = ReadCString();
                    else if (t == 0x02) _ = ReadUInt32();
                }
            }

            if (pos < data.Length && data[pos] == 0x00)
            {
                pos++;
                var rootName = ReadCString(); // "shortcuts"
                if (rootName.Equals("shortcuts", StringComparison.OrdinalIgnoreCase))
                {
                    while (pos < data.Length)
                    {
                        byte t = data[pos++];
                        if (t == 0x08) break;
                        if (t != 0x00) break;
                        _ = ReadCString(); // index "0", "1", ...

                        var entry = new SteamShortcutEntry();
                        while (pos < data.Length)
                        {
                            byte ft = data[pos++];
                            if (ft == 0x08) break;
                            var key = ReadCString();
                            if (ft == 0x01)
                            {
                                var val = ReadCString();
                                switch (key.ToLowerInvariant())
                                {
                                    case "appname": entry.AppName = val; break;
                                    case "exe": entry.Exe = val; break;
                                    case "startdir": entry.StartDir = val; break;
                                    case "icon": entry.Icon = val; break;
                                    case "shortcutpath": entry.ShortcutPath = val; break;
                                    case "launchoptions": entry.LaunchOptions = val; break;
                                    case "devkitgameid": entry.DevkitGameID = val; break;
                                    case "flatpakappid": entry.FlatpakAppID = val; break;
                                }
                            }
                            else if (ft == 0x02)
                            {
                                var val = ReadUInt32();
                                switch (key.ToLowerInvariant())
                                {
                                    case "appid": entry.AppId = val; break;
                                    case "ishidden": entry.IsHidden = val; break;
                                    case "allowdesktopconfig": entry.AllowDesktopConfig = val; break;
                                    case "allowoverlay": entry.AllowOverlay = val; break;
                                    case "openvr": entry.OpenVR = val; break;
                                    case "devkit": entry.Devkit = val; break;
                                    case "devkitoverrideappid": entry.DevkitOverrideAppID = val; break;
                                    case "lastplaytime": entry.LastPlayTime = val; break;
                                }
                            }
                            else if (ft == 0x00)
                            {
                                if (key.Equals("tags", StringComparison.OrdinalIgnoreCase))
                                {
                                    while (pos < data.Length)
                                    {
                                        byte tt = data[pos++];
                                        if (tt == 0x08) break;
                                        _ = ReadCString();
                                        if (tt == 0x01) entry.Tags.Add(ReadCString());
                                        else if (tt == 0x02) _ = ReadUInt32();
                                        else if (tt == 0x00) SkipMap();
                                    }
                                }
                                else SkipMap();
                            }
                        }
                        if (!string.IsNullOrWhiteSpace(entry.AppName) || !string.IsNullOrWhiteSpace(entry.Exe))
                            list.Add(entry);
                    }
                }
            }
        }
        catch { }
        return list;
    }

    public static void WriteShortcutsVdf(string path, List<SteamShortcutEntry> entries)
    {
        using var ms = new MemoryStream();
        void WriteCString(string s)
        {
            var b = Encoding.UTF8.GetBytes(s ?? "");
            ms.Write(b, 0, b.Length);
            ms.WriteByte(0x00);
        }
        void WriteStrField(string key, string val)
        {
            ms.WriteByte(0x01);
            WriteCString(key);
            WriteCString(val);
        }
        void WriteIntField(string key, uint val)
        {
            ms.WriteByte(0x02);
            WriteCString(key);
            ms.Write(BitConverter.GetBytes(val), 0, 4);
        }

        ms.WriteByte(0x00);
        WriteCString("shortcuts");

        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            ms.WriteByte(0x00);
            WriteCString(i.ToString());

            WriteIntField("appid", e.AppId != 0 ? e.AppId : ComputeSteamShortcutAppId(e.Exe, e.AppName));
            WriteStrField("AppName", e.AppName);
            WriteStrField("Exe", e.Exe);
            WriteStrField("StartDir", e.StartDir);
            WriteStrField("icon", e.Icon);
            WriteStrField("ShortcutPath", e.ShortcutPath);
            WriteStrField("LaunchOptions", e.LaunchOptions);
            WriteIntField("IsHidden", e.IsHidden);
            WriteIntField("AllowDesktopConfig", e.AllowDesktopConfig);
            WriteIntField("AllowOverlay", e.AllowOverlay);
            WriteIntField("OpenVR", e.OpenVR);
            WriteIntField("Devkit", e.Devkit);
            WriteStrField("DevkitGameID", e.DevkitGameID);
            WriteIntField("DevkitOverrideAppID", e.DevkitOverrideAppID);
            WriteIntField("LastPlayTime", e.LastPlayTime);
            WriteStrField("FlatpakAppID", e.FlatpakAppID);

            ms.WriteByte(0x00);
            WriteCString("tags");
            for (int t = 0; t < e.Tags.Count; t++)
                WriteStrField(t.ToString(), e.Tags[t]);
            ms.WriteByte(0x08); // end tags

            ms.WriteByte(0x08); // end shortcut entry
        }

        ms.WriteByte(0x08); // end shortcuts
        ms.WriteByte(0x08); // end root

        File.WriteAllBytes(path, ms.ToArray());
    }
}
