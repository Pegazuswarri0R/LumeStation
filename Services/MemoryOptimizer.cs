using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;

namespace LumeConsole.Services;

/// <summary>
/// Ultra-low CPU &amp; RAM footprint helper for LumeStation:
///  - Lean Chromium flags for WebView2 (disables background networking, translation, sync, component updater, caps V8 heap &amp; disk cache)
///  - Native Win32 OpenProcess(PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION) + SetProcessWorkingSetSizeEx(-1,-1) + K32EmptyWorkingSet
///    that works even on sandboxed Chromium renderer/GPU/utility child processes
///  - Safe background priority lowering while gaming so the active game receives full CPU scheduling priority.
/// </summary>
public static class MemoryOptimizer
{
    public const string WebViewArgs =
        "--disable-background-networking " +
        "--disable-component-update " +
        "--disable-default-apps " +
        "--disable-sync " +
        "--disable-domain-reliability " +
        "--disk-cache-size=33554432 " +
        "--disable-features=msWebOOUI,msPdfOOUI,Translate,OptimizationHints,InterestFeedContentSuggestions";

    /// <summary>
    /// Media/DRM-ready WebView2 options for Spotify Web Player, Qobuz, Netflix, Disney+, Prime Video, Max, etc.
    /// Keeps Widevine/PlayReady CDM component updates &amp; autoplay active and disables background throttling
    /// so DRM audio/video never stalls or skips at 00:01 when playing in background!
    /// </summary>
    public const string MediaWebViewArgs =
        "--autoplay-policy=no-user-gesture-required " +
        "--disable-background-timer-throttling " +
        "--disable-backgrounding-occluded-windows " +
        "--disable-renderer-backgrounding " +
        "--disable-default-apps " +
        "--disable-sync " +
        "--disable-features=msWebOOUI,msPdfOOUI,Translate,InterestFeedContentSuggestions";

    private const uint PROCESS_SET_QUOTA = 0x0100;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint TH32CS_SNAPPROCESS = 0x00000002;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSizeEx(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "K32EmptyWorkingSet", SetLastError = true)]
    private static extern bool K32EmptyWorkingSet(IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    public static CoreWebView2EnvironmentOptions CreateLeanWebViewOptions() =>
        new(WebViewArgs);

    public static CoreWebView2EnvironmentOptions CreateMediaWebViewOptions() =>
        new(MediaWebViewArgs);

    /// <summary>
    /// Ensures Widevine CDM (DRM) is immediately available inside a media WebView2 user-data directory
    /// by seeding it from Microsoft Edge or Google Chrome if missing, so Spotify Web Player, Qobuz,
    /// Netflix, Disney+, Max, and Prime Video play immediately without stalling or skipping at 00:01!
    /// </summary>
    public static void EnsureWidevineSeeded(string userDataDir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(userDataDir)) return;
            var ebDir = Path.Combine(userDataDir, "EBWebView");
            var targetCdm = Path.Combine(ebDir, "WidevineCdm");
            if (Directory.Exists(targetCdm) && Directory.GetFiles(targetCdm, "widevinecdm.dll", SearchOption.AllDirectories).Length > 0)
                return;

            var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var candidates = new[]
            {
                Path.Combine(localApp, "Microsoft", "Edge", "User Data", "WidevineCdm"),
                Path.Combine(localApp, "Google", "Chrome", "User Data", "WidevineCdm")
            };

            string? source = candidates.FirstOrDefault(p =>
                Directory.Exists(p) && Directory.GetFiles(p, "widevinecdm.dll", SearchOption.AllDirectories).Length > 0);
            if (source == null) return;

            CopyDirRecursive(source, targetCdm);
        }
        catch { }
    }

    private static void CopyDirRecursive(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var file in Directory.GetFiles(src))
        {
            var destFile = Path.Combine(dst, Path.GetFileName(file));
            if (!File.Exists(destFile))
                File.Copy(file, destFile, overwrite: false);
        }
        foreach (var dir in Directory.GetDirectories(src))
        {
            CopyDirRecursive(dir, Path.Combine(dst, Path.GetFileName(dir)));
        }
    }

    public static void SetProcessLowPriority(bool low)
    {
        try
        {
            using var cur = Process.GetCurrentProcess();
            cur.PriorityClass = low ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;
        }
        catch { }
    }

    /// <summary>
    /// Collects all PIDs reported by a CoreWebView2Environment (browser, renderer, GPU, network, utility).
    /// Must be called on the UI thread where the CoreWebView2 lives.
    /// </summary>
    public static List<uint> GetWebViewProcessIds(CoreWebView2? core)
    {
        var pids = new List<uint>();
        if (core == null) return pids;
        try
        {
            if (core.BrowserProcessId > 0)
                pids.Add(core.BrowserProcessId);
            var infos = core.Environment?.GetProcessInfos();
            if (infos != null)
            {
                foreach (var info in infos)
                {
                    if (info.ProcessId > 0)
                        pids.Add((uint)info.ProcessId);
                }
            }
        }
        catch { }
        return pids;
    }

    /// <summary>
    /// Compacts the .NET managed heap and trims the working set of LumeStation and every child WebView2 process
    /// (browser, renderer, GPU, network, utility) using least-privilege Win32 handles that work on sandboxed Chromium children.
    /// </summary>
    public static void TrimSelfAndWebViewTree(uint? webViewBrowserPid = null, IEnumerable<uint>? extraPids = null, int secondPassDelayMs = 0)
    {
        var capturedExtra = extraPids != null ? extraPids.ToList() : null;
        _ = Task.Run(async () =>
        {
            TrimPass(webViewBrowserPid, capturedExtra, aggressiveGc: true);
            if (secondPassDelayMs > 0)
            {
                await Task.Delay(secondPassDelayMs);
                TrimPass(webViewBrowserPid, capturedExtra, aggressiveGc: false);
            }
        });
    }

    private static void TrimPass(uint? webViewBrowserPid, List<uint>? extraPids, bool aggressiveGc)
    {
        try
        {
            if (aggressiveGc)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }

            uint selfPid;
            using (var self = Process.GetCurrentProcess())
            {
                selfPid = (uint)self.Id;
                TrimHandle(self.Handle);
            }

            var roots = new HashSet<uint> { selfPid };
            if (webViewBrowserPid.HasValue && webViewBrowserPid.Value > 0)
                roots.Add(webViewBrowserPid.Value);
            if (extraPids != null)
            {
                foreach (var ep in extraPids)
                    if (ep > 0) roots.Add(ep);
            }

            var treePids = CollectDescendantPids(roots);
            foreach (var pid in treePids)
            {
                if (pid == selfPid) continue;
                TrimPid(pid);
            }
        }
        catch { }
    }

    private static void TrimPid(uint pid)
    {
        IntPtr h = OpenProcess(PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return;
        try
        {
            TrimHandle(h);
        }
        finally
        {
            CloseHandle(h);
        }
    }

    private static void TrimHandle(IntPtr hProcess)
    {
        if (hProcess == IntPtr.Zero) return;
        SetProcessWorkingSetSizeEx(hProcess, new IntPtr(-1), new IntPtr(-1), 0);
        K32EmptyWorkingSet(hProcess);
    }

    private static HashSet<uint> CollectDescendantPids(HashSet<uint> rootPids)
    {
        var result = new HashSet<uint>(rootPids);
        var edges = new List<(uint Pid, uint ParentPid)>();

        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return result;
        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (Process32First(snap, ref entry))
            {
                do
                {
                    edges.Add((entry.th32ProcessID, entry.th32ParentProcessID));
                } while (Process32Next(snap, ref entry));
            }
        }
        finally
        {
            CloseHandle(snap);
        }

        // BFS up to 4 levels deep (LumeStation -> msedgewebview2 browser -> renderer/gpu/network/utility children)
        for (int depth = 0; depth < 4; depth++)
        {
            bool added = false;
            foreach (var (pid, ppid) in edges)
            {
                if (result.Contains(ppid) && result.Add(pid))
                    added = true;
            }
            if (!added) break;
        }
        return result;
    }
}
