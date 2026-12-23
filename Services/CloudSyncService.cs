using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LumeConsole.Services;

public sealed class CloudSyncConfigDto
{
    public string Mode { get; set; } = "guest"; // guest | drive_folder | gdrive_oauth
    public string? SyncFolderPath { get; set; }
    public bool IncludeSaveBackups { get; set; } = true;
    public bool AutoSyncOnExit { get; set; } = false;
    public string? GoogleClientId { get; set; }
    public string? GoogleClientSecret { get; set; }
    public string? GoogleAccountEmail { get; set; }
    public string? GoogleRefreshToken { get; set; }
    public long LastSyncAt { get; set; }
    public string? LastSyncStatus { get; set; }
}

public sealed class CloudSyncStatusDto
{
    public string Mode { get; set; } = "guest";
    public bool Connected { get; set; }
    public string? AccountLabel { get; set; }
    public string? SyncFolderPath { get; set; }
    public string? DetectedCloudFolder { get; set; }
    public bool IncludeSaveBackups { get; set; }
    public bool AutoSyncOnExit { get; set; }
    public bool HasGoogleClientId { get; set; }
    public long LastSyncAt { get; set; }
    public string LastSyncStatus { get; set; } = "Modo Convidado — seus dados ficam 100% locais no PC.";
    public double LastPackageSizeKb { get; set; }
}

/// <summary>
/// Optional Cloud Sync supporting:
///  1. Guest Mode (default — 100% local, zero accounts required)
///  2. Cloud Folder Sync (auto-detects Google Drive for Desktop / OneDrive or custom folder — zero API setup!)
///  3. Direct Google Drive REST API (OAuth2 PKCE + restricted drive.file scope — touches only LumeStation folder)
/// Security: NEVER uploads store cookies, passwords, IPTV credentials, or WebView sessions.
/// </summary>
public sealed class CloudSyncService
{
    private const string SyncBundleName = "LumeStation-CloudSync.zip";
    private const string DriveFolderName = "LumeStation";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(3) };

    private readonly SettingsStore _store;
    private readonly SaveBackupService _saves;
    private readonly object _lock = new();
    private CloudSyncConfigDto _cfg = new();

    private string ConfigPath => Path.Combine(_store.DataDir, "cloud-sync-config.json");

    public CloudSyncService(SettingsStore store, SaveBackupService saves)
    {
        _store = store;
        _saves = saves;
        Load();
    }

    public CloudSyncStatusDto GetStatus()
    {
        lock (_lock)
        {
            var detected = DetectLocalCloudFolder();
            bool connected = _cfg.Mode switch
            {
                "drive_folder" => !string.IsNullOrWhiteSpace(_cfg.SyncFolderPath) && Directory.Exists(_cfg.SyncFolderPath),
                "gdrive_oauth" => !string.IsNullOrWhiteSpace(_cfg.GoogleRefreshToken),
                _ => false
            };

            string? label = _cfg.Mode switch
            {
                "drive_folder" => _cfg.SyncFolderPath,
                "gdrive_oauth" => string.IsNullOrWhiteSpace(_cfg.GoogleAccountEmail) ? "Conta Google Conectada" : _cfg.GoogleAccountEmail,
                _ => "Modo Convidado (Local)"
            };

            double pkgKb = 0;
            if (_cfg.Mode == "drive_folder" && !string.IsNullOrWhiteSpace(_cfg.SyncFolderPath))
            {
                var p = Path.Combine(_cfg.SyncFolderPath, SyncBundleName);
                if (File.Exists(p))
                    try { pkgKb = Math.Round(new FileInfo(p).Length / 1024.0, 1); } catch { }
            }

            return new CloudSyncStatusDto
            {
                Mode = _cfg.Mode,
                Connected = connected,
                AccountLabel = label,
                SyncFolderPath = _cfg.SyncFolderPath,
                DetectedCloudFolder = detected,
                IncludeSaveBackups = _cfg.IncludeSaveBackups,
                AutoSyncOnExit = _cfg.AutoSyncOnExit,
                HasGoogleClientId = !string.IsNullOrWhiteSpace(_cfg.GoogleClientId),
                LastSyncAt = _cfg.LastSyncAt,
                LastSyncStatus = string.IsNullOrWhiteSpace(_cfg.LastSyncStatus)
                    ? "Modo Convidado — seus dados ficam 100% locais no PC."
                    : _cfg.LastSyncStatus,
                LastPackageSizeKb = pkgKb
            };
        }
    }

    public CloudSyncStatusDto Configure(
        string? mode = null,
        string? syncFolderPath = null,
        bool? includeSaveBackups = null,
        bool? autoSyncOnExit = null,
        string? googleClientId = null,
        string? googleClientSecret = null)
    {
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(mode)) _cfg.Mode = mode;
            if (syncFolderPath != null) _cfg.SyncFolderPath = string.IsNullOrWhiteSpace(syncFolderPath) ? null : syncFolderPath.Trim();
            if (includeSaveBackups.HasValue) _cfg.IncludeSaveBackups = includeSaveBackups.Value;
            if (autoSyncOnExit.HasValue) _cfg.AutoSyncOnExit = autoSyncOnExit.Value;
            if (googleClientId != null) _cfg.GoogleClientId = googleClientId.Trim();
            if (googleClientSecret != null) _cfg.GoogleClientSecret = googleClientSecret.Trim();
            if (_cfg.Mode == "guest")
                _cfg.LastSyncStatus = "Modo Convidado ativo — sincronização em nuvem desativada.";
            SaveLocked();
        }
        return GetStatus();
    }

    public CloudSyncStatusDto DisconnectToGuest()
    {
        lock (_lock)
        {
            _cfg.Mode = "guest";
            _cfg.GoogleRefreshToken = null;
            _cfg.GoogleAccountEmail = null;
            _cfg.LastSyncStatus = "Desconectado — operando em Modo Convidado local.";
            SaveLocked();
        }
        return GetStatus();
    }

    /// <summary>
    /// Connects user's Google Drive account via OAuth2 PKCE (restricted drive.file scope).
    /// </summary>
    public async Task<(bool Ok, string Message, CloudSyncStatusDto Status)> ConnectGoogleDriveOAuthAsync(CancellationToken ct = default)
    {
        string? clientId, clientSecret;
        lock (_lock)
        {
            clientId = _cfg.GoogleClientId;
            clientSecret = _cfg.GoogleClientSecret;
        }

        if (string.IsNullOrWhiteSpace(clientId))
            return (false, "Informe seu Google OAuth Client ID (Desktop) ou use o modo 'Pasta Google Drive / OneDrive' para sincronizar sem precisar de chave API!", GetStatus());

        int port = FindFreePort();
        var redirectUri = $"http://127.0.0.1:{port}/callback/";
        var codeVerifier = GeneratePkceVerifier();
        var codeChallenge = ComputePkceChallenge(codeVerifier);
        var state = Guid.NewGuid().ToString("N");

        using var listener = new HttpListener();
        listener.Prefixes.Add(redirectUri);
        listener.Start();

        var authUrl = "https://accounts.google.com/o/oauth2/v2/auth" +
            $"?client_id={Uri.EscapeDataString(clientId)}" +
            $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
            "&response_type=code" +
            $"&scope={Uri.EscapeDataString("https://www.googleapis.com/auth/drive.file email")}" +
            $"&code_challenge={Uri.EscapeDataString(codeChallenge)}" +
            "&code_challenge_method=S256" +
            "&access_type=offline&prompt=consent" +
            $"&state={state}";

        Process.Start(new ProcessStartInfo { FileName = authUrl, UseShellExecute = true });

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(3));

        HttpListenerContext ctx;
        try
        {
            ctx = await listener.GetContextAsync().WaitAsync(timeoutCts.Token);
        }
        catch
        {
            return (false, "Tempo limite de login Google excedido ou cancelado.", GetStatus());
        }

        var code = ctx.Request.QueryString["code"];
        var retState = ctx.Request.QueryString["state"];
        var err = ctx.Request.QueryString["error"];

        var html = string.IsNullOrWhiteSpace(err) && !string.IsNullOrWhiteSpace(code)
            ? "<html><body style='background:#0b1020;color:#e2e8f0;font-family:Segoe UI;text-align:center;padding:48px'><h2>✅ LumeStation conectado ao Google Drive!</h2><p>Você já pode fechar esta aba e voltar ao LumeStation.</p></body></html>"
            : "<html><body style='background:#0b1020;color:#fca5a5;font-family:Segoe UI;text-align:center;padding:48px'><h2>❌ Login cancelado</h2><p>Volte ao LumeStation.</p></body></html>";
        var htmlBytes = Encoding.UTF8.GetBytes(html);
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.ContentLength64 = htmlBytes.Length;
        await ctx.Response.OutputStream.WriteAsync(htmlBytes, ct);
        ctx.Response.Close();

        if (!string.IsNullOrWhiteSpace(err) || string.IsNullOrWhiteSpace(code) || retState != state)
            return (false, $"Autorização Google não concluída ({err ?? "cancelada"}).", GetStatus());

        var form = new Dictionary<string, string>
        {
            ["code"] = code,
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["grant_type"] = "authorization_code",
            ["code_verifier"] = codeVerifier
        };
        if (!string.IsNullOrWhiteSpace(clientSecret))
            form["client_secret"] = clientSecret;

        using var tokResp = await Http.PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(form), ct);
        var tokJson = await tokResp.Content.ReadAsStringAsync(ct);
        if (!tokResp.IsSuccessStatusCode)
            return (false, $"Erro ao trocar token OAuth2 do Google: {tokResp.StatusCode}", GetStatus());

        using var doc = JsonDocument.Parse(tokJson);
        var accessToken = doc.RootElement.TryGetProperty("access_token", out var at) ? at.GetString() : null;
        var refreshToken = doc.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;
        if (string.IsNullOrWhiteSpace(refreshToken))
            return (false, "Google não retornou refresh_token. Tente novamente revogando o acesso anterior.", GetStatus());

        string? email = null;
        if (!string.IsNullOrWhiteSpace(accessToken))
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://www.googleapis.com/oauth2/v2/userinfo");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                using var uResp = await Http.SendAsync(req, ct);
                if (uResp.IsSuccessStatusCode)
                {
                    using var uDoc = JsonDocument.Parse(await uResp.Content.ReadAsStringAsync(ct));
                    if (uDoc.RootElement.TryGetProperty("email", out var em)) email = em.GetString();
                }
            }
            catch { }
        }

        lock (_lock)
        {
            _cfg.Mode = "gdrive_oauth";
            _cfg.GoogleRefreshToken = refreshToken;
            _cfg.GoogleAccountEmail = email ?? "Google Drive";
            _cfg.LastSyncStatus = $"Conectado ao Google Drive ({_cfg.GoogleAccountEmail}).";
            SaveLocked();
        }
        return (true, $"✅ Google Drive conectado ({email ?? "conta ativa"})!", GetStatus());
    }

    public async Task<(bool Ok, string Message, CloudSyncStatusDto Status)> UploadSyncAsync(CancellationToken ct = default)
    {
        CloudSyncConfigDto snap;
        lock (_lock) { snap = JsonSerializer.Deserialize<CloudSyncConfigDto>(JsonSerializer.Serialize(_cfg))!; }

        if (snap.Mode == "guest")
            return (false, "Ative a Sincronização em Pasta Nuvem (Google Drive/OneDrive) ou conecte sua Conta Google antes de sincronizar.", GetStatus());

        var tempZip = Path.Combine(Path.GetTempPath(), $"LumeCloudUp_{Guid.NewGuid():N}.zip");
        try
        {
            int itemCount = BuildSafeSyncBundle(tempZip, snap.IncludeSaveBackups);
            var sizeKb = Math.Round(new FileInfo(tempZip).Length / 1024.0, 1);

            if (snap.Mode == "drive_folder")
            {
                if (string.IsNullOrWhiteSpace(snap.SyncFolderPath))
                    return (false, "Escolha a pasta do Google Drive / OneDrive primeiro.", GetStatus());
                Directory.CreateDirectory(snap.SyncFolderPath);
                var dest = Path.Combine(snap.SyncFolderPath, SyncBundleName);
                File.Copy(tempZip, dest, overwrite: true);
                RecordSyncOutcome($"Enviado para pasta nuvem ({itemCount} itens, {sizeKb:0.0} KB)");
                return (true, $"☁ Sincronização enviada! {itemCount} arquivo(s) salvos ({sizeKb:0.0} KB).", GetStatus());
            }

            if (snap.Mode == "gdrive_oauth")
            {
                var accessToken = await RefreshGoogleAccessTokenAsync(snap, ct);
                if (string.IsNullOrWhiteSpace(accessToken))
                    return (false, "Sessão Google expirada. Clique em Conectar Google Drive novamente.", GetStatus());

                var folderId = await EnsureDriveFolderAsync(accessToken, ct);
                var existingFileId = await FindDriveFileAsync(accessToken, folderId, SyncBundleName, ct);
                await UploadFileToGoogleDriveAsync(accessToken, folderId, existingFileId, tempZip, ct);
                RecordSyncOutcome($"Enviado ao Google Drive ({itemCount} itens, {sizeKb:0.0} KB)");
                return (true, $"☁ Backup sincronizado na pasta LumeStation do Google Drive ({sizeKb:0.0} KB)!", GetStatus());
            }

            return (false, "Modo de sincronização desconhecido.", GetStatus());
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao enviar sincronização: {ex.Message}", GetStatus());
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
        }
    }

    public async Task<(bool Ok, string Message, CloudSyncStatusDto Status)> DownloadSyncAsync(CancellationToken ct = default)
    {
        CloudSyncConfigDto snap;
        lock (_lock) { snap = JsonSerializer.Deserialize<CloudSyncConfigDto>(JsonSerializer.Serialize(_cfg))!; }

        if (snap.Mode == "guest")
            return (false, "Configure primeiro a sincronização em nuvem.", GetStatus());

        var tempZip = Path.Combine(Path.GetTempPath(), $"LumeCloudDown_{Guid.NewGuid():N}.zip");
        try
        {
            if (snap.Mode == "drive_folder")
            {
                var src = string.IsNullOrWhiteSpace(snap.SyncFolderPath) ? "" : Path.Combine(snap.SyncFolderPath, SyncBundleName);
                if (!File.Exists(src))
                    return (false, "Nenhum pacote de sincronização encontrado nesta pasta ainda. Envie primeiro deste ou de outro PC.", GetStatus());
                File.Copy(src, tempZip, overwrite: true);
            }
            else if (snap.Mode == "gdrive_oauth")
            {
                var accessToken = await RefreshGoogleAccessTokenAsync(snap, ct);
                if (string.IsNullOrWhiteSpace(accessToken))
                    return (false, "Sessão Google expirada. Conecte novamente.", GetStatus());
                var folderId = await EnsureDriveFolderAsync(accessToken, ct);
                var fileId = await FindDriveFileAsync(accessToken, folderId, SyncBundleName, ct);
                if (string.IsNullOrWhiteSpace(fileId))
                    return (false, "Nenhum backup encontrado na pasta LumeStation do seu Google Drive.", GetStatus());

                using var req = new HttpRequestMessage(HttpMethod.Get, $"https://www.googleapis.com/drive/v3/files/{fileId}?alt=media");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                using var resp = await Http.SendAsync(req, ct);
                resp.EnsureSuccessStatusCode();
                await File.WriteAllBytesAsync(tempZip, await resp.Content.ReadAsByteArrayAsync(ct), ct);
            }

            int restored = ApplySafeSyncBundle(tempZip);
            RecordSyncOutcome($"Restaurado da nuvem ({restored} arquivo(s))");
            return (true, $"✅ {restored} arquivo(s) de preferências, estatísticas e backups restaurados da nuvem!", GetStatus());
        }
        catch (Exception ex)
        {
            return (false, $"Erro ao restaurar da nuvem: {ex.Message}", GetStatus());
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
        }
    }

    /// <summary>
    /// Packages ONLY safe portable user metadata (prefs, play-sessions, custom games, overrides, mods config,
    /// emulator configs, hotkeys, and optionally recent save-backups). NEVER touches cookies/store tokens/IPTV passwords!
    /// </summary>
    public int BuildSafeSyncBundle(string destZipPath, bool includeSaveBackups)
    {
        int count = 0;
        using var zip = ZipFile.Open(destZipPath, ZipArchiveMode.Create);

        void TryAddFile(string fullPath, string entryName)
        {
            if (!File.Exists(fullPath)) return;
            try
            {
                zip.CreateEntryFromFile(fullPath, entryName, CompressionLevel.Optimal);
                count++;
            }
            catch { }
        }

        // Profile-level safe files (explicitly EXCLUDING store-accounts.json, iptv-config.json, WebView2-Session!)
        TryAddFile(_store.PrefsPath, "profile/prefs.json");
        TryAddFile(Path.Combine(_store.ActiveProfileDir, "play-sessions.json"), "profile/play-sessions.json");
        TryAddFile(_store.HotkeysConfigPath, "profile/hotkeys.json");

        // Root-level safe library metadata
        TryAddFile(_store.CustomGamesPath, "root/custom-games.json");
        TryAddFile(_store.ArtOverridesPath, "root/game-art-overrides.json");
        TryAddFile(_store.TitleOverridesPath, "root/game-title-overrides.json");
        TryAddFile(_store.EmulatorsConfigPath, "root/emulators.json");
        TryAddFile(Path.Combine(_store.DataDir, "game-mods-config.json"), "root/game-mods-config.json");

        // Optional save backups (latest backup index + save-paths + zip snapshots up to 120 MB)
        if (includeSaveBackups && Directory.Exists(_saves.BackupsRootDir))
        {
            long budget = 120L * 1024 * 1024;
            long used = 0;
            TryAddFile(Path.Combine(_saves.BackupsRootDir, "save-backups-index.json"), "save-backups/save-backups-index.json");
            TryAddFile(Path.Combine(_saves.BackupsRootDir, "save-paths.json"), "save-backups/save-paths.json");
            foreach (var f in Directory.EnumerateFiles(_saves.BackupsRootDir, "*.zip", SearchOption.AllDirectories)
                .OrderByDescending(x => File.GetLastWriteTimeUtc(x)))
            {
                long sz = 0;
                try { sz = new FileInfo(f).Length; } catch { }
                if (used + sz > budget) break;
                var rel = Path.GetRelativePath(_saves.BackupsRootDir, f).Replace('\\', '/');
                TryAddFile(f, $"save-backups/{rel}");
                used += sz;
            }
        }

        return count;
    }

    public int ApplySafeSyncBundle(string zipPath)
    {
        int restored = 0;
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var norm = entry.FullName.Replace('\\', '/');
            if (norm.Contains("..")) continue;

            string? target = null;
            if (norm.StartsWith("profile/"))
            {
                var rel = norm["profile/".Length..];
                if (rel is "prefs.json" or "play-sessions.json" or "hotkeys.json")
                    target = Path.Combine(_store.ActiveProfileDir, rel);
            }
            else if (norm.StartsWith("root/"))
            {
                var rel = norm["root/".Length..];
                if (rel is "custom-games.json" or "game-art-overrides.json" or "game-title-overrides.json" or "emulators.json" or "game-mods-config.json")
                    target = Path.Combine(_store.DataDir, rel);
            }
            else if (norm.StartsWith("save-backups/"))
            {
                var rel = norm["save-backups/".Length..].Replace('/', Path.DirectorySeparatorChar);
                target = Path.Combine(_saves.BackupsRootDir, rel);
            }

            if (target != null)
            {
                var dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                entry.ExtractToFile(target, overwrite: true);
                restored++;
            }
        }
        return restored;
    }

    public static string? DetectLocalCloudFolder()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = new[]
        {
            @"G:\Meu Drive",
            @"G:\My Drive",
            Path.Combine(user, "Google Drive"),
            Environment.GetEnvironmentVariable("OneDrive") ?? "",
            Path.Combine(user, "OneDrive")
        };
        var hit = candidates.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d));
        return hit != null ? Path.Combine(hit, DriveFolderName) : null;
    }

    private async Task<string?> RefreshGoogleAccessTokenAsync(CloudSyncConfigDto cfg, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cfg.GoogleClientId) || string.IsNullOrWhiteSpace(cfg.GoogleRefreshToken))
            return null;
        var form = new Dictionary<string, string>
        {
            ["client_id"] = cfg.GoogleClientId,
            ["refresh_token"] = cfg.GoogleRefreshToken,
            ["grant_type"] = "refresh_token"
        };
        if (!string.IsNullOrWhiteSpace(cfg.GoogleClientSecret))
            form["client_secret"] = cfg.GoogleClientSecret;

        using var resp = await Http.PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(form), ct);
        if (!resp.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        return doc.RootElement.TryGetProperty("access_token", out var at) ? at.GetString() : null;
    }

    private static async Task<string> EnsureDriveFolderAsync(string accessToken, CancellationToken ct)
    {
        var q = Uri.EscapeDataString($"name='{DriveFolderName}' and mimeType='application/vnd.google-apps.folder' and trashed=false");
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://www.googleapis.com/drive/v3/files?q={q}&fields=files(id,name)");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var resp = await Http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (doc.RootElement.TryGetProperty("files", out var files) && files.GetArrayLength() > 0)
            return files[0].GetProperty("id").GetString()!;

        using var createReq = new HttpRequestMessage(HttpMethod.Post, "https://www.googleapis.com/drive/v3/files");
        createReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        createReq.Content = new StringContent(
            JsonSerializer.Serialize(new { name = DriveFolderName, mimeType = "application/vnd.google-apps.folder" }),
            Encoding.UTF8, "application/json");
        using var cResp = await Http.SendAsync(createReq, ct);
        cResp.EnsureSuccessStatusCode();
        using var cDoc = JsonDocument.Parse(await cResp.Content.ReadAsStringAsync(ct));
        return cDoc.RootElement.GetProperty("id").GetString()!;
    }

    private static async Task<string?> FindDriveFileAsync(string accessToken, string folderId, string fileName, CancellationToken ct)
    {
        var q = Uri.EscapeDataString($"name='{fileName}' and '{folderId}' in parents and trashed=false");
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://www.googleapis.com/drive/v3/files?q={q}&fields=files(id,name)");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var resp = await Http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (doc.RootElement.TryGetProperty("files", out var files) && files.GetArrayLength() > 0)
            return files[0].GetProperty("id").GetString();
        return null;
    }

    private static async Task UploadFileToGoogleDriveAsync(string accessToken, string folderId, string? existingFileId, string zipPath, CancellationToken ct)
    {
        var bytes = await File.ReadAllBytesAsync(zipPath, ct);
        if (!string.IsNullOrWhiteSpace(existingFileId))
        {
            using var req = new HttpRequestMessage(HttpMethod.Patch, $"https://www.googleapis.com/upload/drive/v3/files/{existingFileId}?uploadType=media");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            req.Content = new ByteArrayContent(bytes);
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            using var resp = await Http.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();
            return;
        }

        var boundary = "lume_boundary_" + Guid.NewGuid().ToString("N");
        var metaJson = JsonSerializer.Serialize(new { name = SyncBundleName, parents = new[] { folderId } });
        using var ms = new MemoryStream();
        var header = $"--{boundary}\r\nContent-Type: application/json; charset=UTF-8\r\n\r\n{metaJson}\r\n--{boundary}\r\nContent-Type: application/zip\r\n\r\n";
        var footer = $"\r\n--{boundary}--\r\n";
        ms.Write(Encoding.UTF8.GetBytes(header));
        ms.Write(bytes);
        ms.Write(Encoding.UTF8.GetBytes(footer));

        using var reqNew = new HttpRequestMessage(HttpMethod.Post, "https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart");
        reqNew.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        reqNew.Content = new ByteArrayContent(ms.ToArray());
        reqNew.Content.Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/related; boundary={boundary}");
        using var rNew = await Http.SendAsync(reqNew, ct);
        rNew.EnsureSuccessStatusCode();
    }

    private static int FindFreePort()
    {
        using var sock = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        sock.Start();
        return ((IPEndPoint)sock.LocalEndpoint).Port;
    }

    private static string GeneratePkceVerifier()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static string ComputePkceChallenge(string verifier)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
        return Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private void RecordSyncOutcome(string msg)
    {
        lock (_lock)
        {
            _cfg.LastSyncAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _cfg.LastSyncStatus = msg;
            SaveLocked();
        }
    }

    private void Load()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var loaded = JsonSerializer.Deserialize<CloudSyncConfigDto>(File.ReadAllText(ConfigPath), JsonOpts);
                    if (loaded != null) _cfg = loaded;
                }
            }
            catch { }
        }
    }

    private void SaveLocked()
    {
        try { File.WriteAllText(ConfigPath, JsonSerializer.Serialize(_cfg, JsonOpts)); } catch { }
    }
}
