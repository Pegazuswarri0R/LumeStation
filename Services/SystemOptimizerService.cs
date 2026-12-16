using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;

namespace LumeConsole.Services;

public sealed class RamSnapshotDto
{
    public long TotalMb { get; set; }
    public long AvailableMb { get; set; }
    public long UsedMb { get; set; }
    public long StandbyCacheMb { get; set; }
    public int MemoryLoadPercent { get; set; }
    public bool IsAdmin { get; set; }
}

public sealed class RamCleanResultDto
{
    public bool Ok { get; set; }
    public long FreedMb { get; set; }
    public long AvailableBeforeMb { get; set; }
    public long AvailableAfterMb { get; set; }
    public long StandbyBeforeMb { get; set; }
    public long StandbyAfterMb { get; set; }
    public bool StandbyListPurged { get; set; }
    public int TrimmedProcesses { get; set; }
    public string Message { get; set; } = "";
    public RamSnapshotDto Snapshot { get; set; } = new();
}

public sealed class CacheCategoryDto
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Description { get; set; } = "";
    public double SizeMb { get; set; }
    public int FileCount { get; set; }
    public bool DefaultSelected { get; set; } = true;
    public bool AdvancedWarning { get; set; } = false;
}

public sealed class CacheCleanResultDto
{
    public bool Ok { get; set; }
    public double FreedMb { get; set; }
    public int FilesDeleted { get; set; }
    public int SkippedInUse { get; set; }
    public string Message { get; set; } = "";
    public List<CacheCategoryDto> UpdatedCategories { get; set; } = new();
}

public sealed class OptimizerConfigDto
{
    public bool AutoCleanRamEnabled { get; set; } = false;
    public double AutoCleanMinFreeGb { get; set; } = 4.0;
    public int AutoCleanIntervalSeconds { get; set; } = 45;
    public long TotalRamFreedSessionMb { get; set; } = 0;
    public double TotalDiskFreedSessionMb { get; set; } = 0;
    public long LastRamCleanAt { get; set; } = 0;
}

/// <summary>
/// 100% Native C# System Optimizer:
/// - Real-time RAM & Standby Cache telemetry (GlobalMemoryStatusEx + GetPerformanceInfo)
/// - Deep RAM cleaner: Safe Working Set trimming + Windows Standby Memory List Purge (ISLC technique via NtSetSystemInformation)
/// - Optional Automatic Background Standby Cleaner (Auto-ISLC when free RAM drops below user threshold)
/// - Safe categorized Disk/Cache cleaner (%TEMP%, Windows Temp, Crash/Thumbs, LumeStation WebView cache, optional Recycle Bin & GPU Shaders)
/// </summary>
public sealed class SystemOptimizerService : IDisposable
{
    #region Win32 / Native Interop

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PERFORMANCE_INFORMATION
    {
        public uint cb;
        public UIntPtr CommitTotal;
        public UIntPtr CommitLimit;
        public UIntPtr CommitPeak;
        public UIntPtr PhysicalTotal;
        public UIntPtr PhysicalAvailable;
        public UIntPtr SystemCache;
        public UIntPtr KernelTotal;
        public UIntPtr KernelPaged;
        public UIntPtr KernelNonpaged;
        public UIntPtr PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetPerformanceInfo(out PERFORMANCE_INFORMATION pPerformanceInformation, uint cb);

    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr TokenHandle, bool DisableAllPrivileges, ref TOKEN_PRIVILEGES NewState,
        uint BufferLength, IntPtr PreviousState, IntPtr ReturnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(int SystemInformationClass, IntPtr SystemInformation, int SystemInformationLength);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;
    private const int SystemMemoryListInformation = 80;
    private const int MemoryEmptyWorkingSets = 2;
    private const int MemoryPurgeStandbyList = 4;
    private const uint SHERB_NOCONFIRMATION = 0x00000001;
    private const uint SHERB_NOPROGRESSUI = 0x00000002;
    private const uint SHERB_NOSOUND = 0x00000004;

    #endregion

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    // Never touch active streaming, anti-cheat or OS critical processes during WorkingSet trim
    private static readonly HashSet<string> TrimProtectedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "obs64", "obs32", "ffmpeg", "apollo", "sunshine", "parsecd",
        "audiodg", "dwm", "csrss", "lsass", "smss", "wininit", "services", "System", "Idle",
        "EasyAntiCheat", "EasyAntiCheat_EOS", "BEService", "BEDaisy", "vgc", "vgtray", "EAAntiCheat.GameService"
    };

    private readonly SettingsStore _store;
    private readonly string _configPath;
    private OptimizerConfigDto _config = new();
    private readonly System.Threading.Timer _autoCleanTimer;
    private long _lastAutoCleanTick;

    public OptimizerConfigDto Config => _config;
    public event Action<RamCleanResultDto>? OnAutoRamCleaned;

    public SystemOptimizerService(SettingsStore store)
    {
        _store = store;
        _configPath = Path.Combine(store.DataDir, "optimizer-config.json");
        LoadConfig();
        _autoCleanTimer = new System.Threading.Timer(_ => AutoCleanTick(), null, TimeSpan.FromSeconds(25), TimeSpan.FromSeconds(15));
    }

    public static bool IsRunningAsAdmin()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    public RamSnapshotDto GetRamSnapshot()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        GlobalMemoryStatusEx(ref mem);

        long totalMb = (long)(mem.ullTotalPhys / (1024 * 1024));
        long availMb = (long)(mem.ullAvailPhys / (1024 * 1024));
        long usedMb = Math.Max(0, totalMb - availMb);
        long cacheMb = 0;

        try
        {
            if (GetPerformanceInfo(out var pi, (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>()))
            {
                ulong pageBytes = (ulong)pi.PageSize;
                cacheMb = (long)(((ulong)pi.SystemCache * pageBytes) / (1024 * 1024));
            }
        }
        catch { }

        return new RamSnapshotDto
        {
            TotalMb = totalMb,
            AvailableMb = availMb,
            UsedMb = usedMb,
            StandbyCacheMb = cacheMb,
            MemoryLoadPercent = (int)mem.dwMemoryLoad,
            IsAdmin = IsRunningAsAdmin()
        };
    }

    /// <summary>
    /// Cleans RAM immediately:
    /// 1) Trims non-critical background process Working Sets (protecting active game & streaming encoders).
    /// 2) When running elevated (Admin), purges Windows Standby Memory List via NtSetSystemInformation (ISLC method).
    /// </summary>
    public RamCleanResultDto CleanRam(int? protectedGamePid = null, bool purgeStandbyList = true)
    {
        var before = GetRamSnapshot();
        int trimmed = 0;
        int myPid = Environment.ProcessId;

        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id <= 4 || p.Id == myPid) continue;
                if (protectedGamePid.HasValue && p.Id == protectedGamePid.Value) continue;
                if (TrimProtectedProcesses.Contains(p.ProcessName)) continue;

                if (p.WorkingSet64 > 16 * 1024 * 1024)
                {
                    if (EmptyWorkingSet(p.Handle))
                        trimmed++;
                }
            }
            catch { }
            finally { try { p.Dispose(); } catch { } }
        }

        // Also trim current process GC cleanly
        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, false);
            GC.WaitForPendingFinalizers();
            EmptyWorkingSet(Process.GetCurrentProcess().Handle);
        }
        catch { }

        bool standbyPurged = false;
        if (purgeStandbyList && IsRunningAsAdmin())
        {
            if (EnablePrivilege("SeProfileSingleProcessPrivilege"))
            {
                standbyPurged = InvokeMemoryListCommand(MemoryPurgeStandbyList);
                InvokeMemoryListCommand(MemoryEmptyWorkingSets);
            }
        }

        Thread.Sleep(180);
        var after = GetRamSnapshot();
        long freedMb = Math.Max(0, after.AvailableMb - before.AvailableMb);
        long standbyDelta = Math.Max(0, before.StandbyCacheMb - after.StandbyCacheMb);
        long reportedFreed = Math.Max(freedMb, standbyDelta);

        _config.TotalRamFreedSessionMb += reportedFreed;
        _config.LastRamCleanAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        SaveConfigInternal();

        string msg = standbyPurged
            ? $"RAM + Standby List limpos! {FormatMb(reportedFreed)} liberados · {trimmed} processos otimizados (Disponível: {FormatMb(after.AvailableMb)})."
            : $"RAM otimizada ({trimmed} processos · {FormatMb(reportedFreed)} liberados). Dica: abra como 🛡️ Admin para purgar também a Standby List (estilo ISLC)!";

        return new RamCleanResultDto
        {
            Ok = true,
            FreedMb = reportedFreed,
            AvailableBeforeMb = before.AvailableMb,
            AvailableAfterMb = after.AvailableMb,
            StandbyBeforeMb = before.StandbyCacheMb,
            StandbyAfterMb = after.StandbyCacheMb,
            StandbyListPurged = standbyPurged,
            TrimmedProcesses = trimmed,
            Message = msg,
            Snapshot = after
        };
    }

    public OptimizerConfigDto SaveConfig(OptimizerConfigDto incoming)
    {
        if (incoming != null)
        {
            _config.AutoCleanRamEnabled = incoming.AutoCleanRamEnabled;
            _config.AutoCleanMinFreeGb = Math.Clamp(incoming.AutoCleanMinFreeGb, 1.0, 32.0);
            _config.AutoCleanIntervalSeconds = Math.Clamp(incoming.AutoCleanIntervalSeconds, 15, 300);
        }
        SaveConfigInternal();
        return _config;
    }

    public async Task<List<CacheCategoryDto>> ScanCacheAsync()
    {
        return await Task.Run(() =>
        {
            var list = new List<CacheCategoryDto>();
            foreach (var def in GetCategoryDefinitions())
            {
                long totalBytes = 0;
                int fileCount = 0;
                foreach (var dir in def.Dirs)
                {
                    if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                    MeasureDirectorySafe(dir, def.Pattern, def.MinAgeMinutes, ref totalBytes, ref fileCount);
                }
                list.Add(new CacheCategoryDto
                {
                    Id = def.Id,
                    Label = def.Label,
                    Description = def.Description,
                    SizeMb = Math.Round(totalBytes / 1048576.0, 1),
                    FileCount = fileCount,
                    DefaultSelected = def.DefaultSelected,
                    AdvancedWarning = def.AdvancedWarning
                });
            }
            return list;
        });
    }

    public async Task<CacheCleanResultDto> CleanCacheAsync(IEnumerable<string> categoryIds)
    {
        var selected = new HashSet<string>(categoryIds ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        if (selected.Count == 0)
        {
            return new CacheCleanResultDto
            {
                Ok = false,
                Message = "Selecione pelo menos uma categoria para limpar.",
                UpdatedCategories = await ScanCacheAsync()
            };
        }

        return await Task.Run(async () =>
        {
            long bytesFreed = 0;
            int filesDeleted = 0;
            int skipped = 0;
            bool emptiedRecycleBin = false;

            foreach (var def in GetCategoryDefinitions())
            {
                if (!selected.Contains(def.Id)) continue;
                if (def.Id == "recycle_bin")
                {
                    try
                    {
                        int hr = SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
                        if (hr == 0) emptiedRecycleBin = true;
                    }
                    catch { }
                    continue;
                }

                foreach (var dir in def.Dirs)
                {
                    if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                    CleanDirectorySafe(dir, def.Pattern, def.MinAgeMinutes, ref bytesFreed, ref filesDeleted, ref skipped);
                }
            }

            double freedMb = Math.Round(bytesFreed / 1048576.0, 1);
            _config.TotalDiskFreedSessionMb = Math.Round(_config.TotalDiskFreedSessionMb + freedMb, 1);
            SaveConfigInternal();

            var updated = await ScanCacheAsync();
            var binNote = emptiedRecycleBin ? " + Lixeira esvaziada" : "";
            return new CacheCleanResultDto
            {
                Ok = true,
                FreedMb = freedMb,
                FilesDeleted = filesDeleted,
                SkippedInUse = skipped,
                Message = $"Limpeza concluída! {FormatMb((long)Math.Round(freedMb))} liberados ({filesDeleted} arquivos removidos{binNote}).",
                UpdatedCategories = updated
            };
        });
    }

    private sealed record CacheCategoryDef(
        string Id, string Label, string Description, string[] Dirs,
        string Pattern, int MinAgeMinutes, bool DefaultSelected, bool AdvancedWarning);

    private List<CacheCategoryDef> GetCategoryDefinitions()
    {
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var userTemp = Path.GetTempPath();

        // Only HTTP / Code Cache of WebView2 — NEVER deletes Cookies, Local Storage, or saved store/streaming logins!
        var wvCacheDirs = new List<string>();
        var mainWvCache = Path.Combine(_store.DataDir, "WebView2", "EBWebView", "Default", "Cache");
        var mainWvCode = Path.Combine(_store.DataDir, "WebView2", "EBWebView", "Default", "Code Cache");
        if (Directory.Exists(mainWvCache)) wvCacheDirs.Add(mainWvCache);
        if (Directory.Exists(mainWvCode)) wvCacheDirs.Add(mainWvCode);

        return
        [
            new("temp_user",
                "🗂 Arquivos Temporários do Usuário (%TEMP%)",
                "Lixo temporário de instaladores e apps (arquivos em uso são ignorados com segurança)",
                [userTemp], "*", 5, true, false),
            new("temp_win",
                "🪟 Temporários do Windows (Windows\\Temp)",
                "Logs antigos e arquivos temporários do sistema operacional",
                [Path.Combine(winDir, "Temp")], "*", 10, true, false),
            new("thumbs_dumps",
                "🖼 Miniaturas & Relatórios de Erro (CrashDumps / WER)",
                "Cache de miniaturas do Explorer e dumps antigos de travamentos",
                [
                    Path.Combine(localApp, "CrashDumps"),
                    Path.Combine(localApp, "Microsoft", "Windows", "WER", "ReportArchive"),
                    Path.Combine(localApp, "Microsoft", "Windows", "WER", "ReportQueue")
                ], "*", 0, true, false),
            new("lume_cache",
                "✨ Cache HTTP do LumeStation (WebView2)",
                "Limpa cache temporário de imagens/scripts sem nunca apagar seus logins ou configurações!",
                wvCacheDirs.ToArray(), "*", 0, true, false),
            new("recycle_bin",
                "🗑 Esvaziar Lixeira do Windows",
                "Remove permanentemente arquivos já enviados à Lixeira",
                Array.Empty<string>(), "*", 0, false, false),
            new("shader_cache",
                "⚠ Shader Cache de GPU (DirectX / NVIDIA / AMD — Avançado)",
                "Use apenas para corrigir bugs gráficos! Jogos podem dar leves engasgos na 1ª partida ao recompilar shaders.",
                [
                    Path.Combine(localApp, "D3DSCache"),
                    Path.Combine(localApp, "NVIDIA", "DXCache"),
                    Path.Combine(localApp, "NVIDIA", "GLCache"),
                    Path.Combine(localApp, "AMD", "DxCache")
                ], "*", 0, false, true)
        ];
    }

    private static void MeasureDirectorySafe(string root, string pattern, int minAgeMinutes, ref long bytes, ref int files)
    {
        var cutoff = minAgeMinutes > 0 ? DateTime.UtcNow.AddMinutes(-minAgeMinutes) : DateTime.MaxValue;
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, pattern))
                {
                    try
                    {
                        var fi = new FileInfo(f);
                        if (minAgeMinutes > 0 && fi.LastWriteTimeUtc > cutoff) continue;
                        bytes += fi.Length;
                        files++;
                    }
                    catch { }
                }
                foreach (var sub in Directory.EnumerateDirectories(dir))
                    stack.Push(sub);
            }
            catch { }
        }
    }

    private static void CleanDirectorySafe(string root, string pattern, int minAgeMinutes, ref long bytes, ref int deleted, ref int skipped)
    {
        var cutoff = minAgeMinutes > 0 ? DateTime.UtcNow.AddMinutes(-minAgeMinutes) : DateTime.MaxValue;
        var dirsToPrune = new Stack<string>();
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, pattern))
                {
                    try
                    {
                        var fi = new FileInfo(f);
                        if (minAgeMinutes > 0 && fi.LastWriteTimeUtc > cutoff) continue;
                        long len = fi.Length;
                        fi.IsReadOnly = false;
                        fi.Delete();
                        bytes += len;
                        deleted++;
                    }
                    catch { skipped++; }
                }
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    stack.Push(sub);
                    dirsToPrune.Push(sub);
                }
            }
            catch { }
        }

        while (dirsToPrune.Count > 0)
        {
            var sub = dirsToPrune.Pop();
            try
            {
                if (!Directory.EnumerateFileSystemEntries(sub).Any())
                    Directory.Delete(sub, false);
            }
            catch { }
        }
    }

    private void AutoCleanTick()
    {
        if (!_config.AutoCleanRamEnabled) return;
        long now = Environment.TickCount64;
        long intervalMs = Math.Max(15, _config.AutoCleanIntervalSeconds) * 1000L;
        if (now - _lastAutoCleanTick < intervalMs) return;

        try
        {
            var snap = GetRamSnapshot();
            long thresholdMb = (long)Math.Round(_config.AutoCleanMinFreeGb * 1024.0);
            if (snap.AvailableMb > 0 && snap.AvailableMb < thresholdMb)
            {
                _lastAutoCleanTick = now;
                var res = CleanRam(protectedGamePid: null, purgeStandbyList: true);
                if (res.FreedMb >= 64)
                    OnAutoRamCleaned?.Invoke(res);
            }
        }
        catch { }
    }

    private static bool EnablePrivilege(string privilegeName)
    {
        IntPtr token = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(Process.GetCurrentProcess().Handle, TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out token))
                return false;
            if (!LookupPrivilegeValue(null, privilegeName, out var luid))
                return false;
            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SE_PRIVILEGE_ENABLED
            };
            return AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero) && Marshal.GetLastWin32Error() == 0;
        }
        catch { return false; }
        finally { if (token != IntPtr.Zero) CloseHandle(token); }
    }

    private static bool InvokeMemoryListCommand(int command)
    {
        IntPtr ptr = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Marshal.WriteInt32(ptr, command);
            int status = NtSetSystemInformation(SystemMemoryListInformation, ptr, sizeof(int));
            return status == 0;
        }
        catch { return false; }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    private static string FormatMb(long mb) =>
        mb >= 1024 ? $"{mb / 1024.0:0.00} GB" : $"{mb} MB";

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(_configPath))
                _config = JsonSerializer.Deserialize<OptimizerConfigDto>(File.ReadAllText(_configPath), JsonOpts) ?? new OptimizerConfigDto();
        }
        catch { _config = new OptimizerConfigDto(); }
    }

    private void SaveConfigInternal()
    {
        try { File.WriteAllText(_configPath, JsonSerializer.Serialize(_config, JsonOpts)); }
        catch { }
    }

    public void Dispose()
    {
        try { _autoCleanTimer.Dispose(); } catch { }
    }
}
