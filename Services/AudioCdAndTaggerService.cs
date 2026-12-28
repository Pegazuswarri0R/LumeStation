using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace LumeConsole.Services;

public sealed class AudioCdTrackDto
{
    public int TrackNumber { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public double DurationSec { get; set; }
    public int StartLba { get; set; }
    public int EndLba { get; set; }
}

public sealed class AudioCdStateDto
{
    public List<string> OpticalDrives { get; set; } = new();
    public string ActiveDrive { get; set; } = "";
    public bool HasDisc { get; set; }
    public string MusicBrainzDiscId { get; set; } = "";
    public string FreeDbDiscId { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Year { get; set; } = "";
    public string Genre { get; set; } = "";
    public string CoverUrl { get; set; } = "";
    public string TagSource { get; set; } = "";
    public bool AutoTagMatched { get; set; }
    public string StatusNote { get; set; } = "";
    public bool IsPlaying { get; set; }
    public bool IsPaused { get; set; }
    public int CurrentTrack { get; set; }
    public double CurrentPosSec { get; set; }
    public double CurrentDurSec { get; set; }
    public List<AudioCdTrackDto> Tracks { get; set; } = new();
}

public sealed class AlbumSearchResultDto
{
    public string Id { get; set; } = "";
    public string Source { get; set; } = ""; // MusicBrainz | Discogs | iTunes | Deezer | GnuDB
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Year { get; set; } = "";
    public string Genre { get; set; } = "";
    public string CoverUrl { get; set; } = "";
    public int TrackCount { get; set; }
    public List<string> Tracks { get; set; } = new();
}

public sealed class LyricsResultDto
{
    public bool Found { get; set; }
    public string Source { get; set; } = "LRCLIB";
    public string Artist { get; set; } = "";
    public string Title { get; set; } = "";
    public string Album { get; set; } = "";
    public bool Instrumental { get; set; }
    public string SyncedLyrics { get; set; } = "";
    public string PlainLyrics { get; set; } = "";
}

public sealed class CdRipProgressDto
{
    public bool Running { get; set; }
    public bool Done { get; set; }
    public bool Ok { get; set; }
    public int TrackIndex { get; set; }
    public int TotalTracks { get; set; }
    public int Percent { get; set; }
    public string StatusText { get; set; } = "";
    public string OutputDir { get; set; } = "";
}

internal sealed class CachedCdTagRecord
{
    public string DiscId { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Year { get; set; } = "";
    public string Genre { get; set; } = "";
    public string CoverUrl { get; set; } = "";
    public string Source { get; set; } = "";
    public List<string> Tracks { get; set; } = new();
}

/// <summary>
/// 100% Native C# Audiophile Engine (zero external bloat):
/// - Real Optical Audio CD (CD-DA) TOC reader via Win32 IOCTL_CDROM_READ_TOC + MusicBrainz DiscID &amp; FreeDB/GnuDB ID
/// - Native CD playback via Windows MCI (winmm.dll) + Digital Audio CD Ripper (IOCTL_CDROM_RAW_READ -> WAV/FLAC/MP3)
/// - 5-Source Auto-Tagger &amp; Band/Album Search: MusicBrainz + Cover Art Archive, GnuDB/FreeDB, Discogs, iTunes, Deezer
/// - Pure C# lossless ID3v2.3 MP3 tag + embedded cover art writer (plus FFmpeg/sidecar tagging for FLAC/M4A/OGG)
/// - Synchronized &amp; plain Lyrics lookup via LRCLIB (free &amp; open).
/// </summary>
public sealed class AudioCdAndTaggerService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private static readonly HttpClient Http = CreateHttpClient();

    private readonly SettingsStore _store;
    private readonly object _cdLock = new();
    private AudioCdStateDto _cdState = new();
    private Dictionary<string, CachedCdTagRecord> _cdCache = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _playCts;
    private Thread? _playThread;
    private IntPtr _hWaveOut = IntPtr.Zero;
    private readonly object _waveLock = new();
    private volatile bool _isPausedFlag;
    private int _volumePct = 85;
    private bool _isMuted;
    private string _cachedCoverUrl = "";
    private string? _cachedCoverDataUrl;
    private bool _ripRunning;
    private bool _disposed;

    public event Action<AudioCdStateDto>? OnCdStateChanged;
    public event Action<MediaSessionSnapshot>? OnMediaSnapshotChanged;
    public event Action<CdRipProgressDto>? OnRipProgress;

    public bool IsPlaying { get { lock (_cdLock) return _cdState.HasDisc && _cdState.IsPlaying; } }
    public bool IsActivePlayback { get { lock (_cdLock) return _cdState.HasDisc && (_cdState.IsPlaying || _cdState.IsPaused || _cdState.CurrentTrack > 0); } }

    #region Win32 CD-ROM, Storage Eject & waveOut Digital Audio Interop

    private const uint GENERIC_READ = 0x80000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint IOCTL_CDROM_READ_TOC = 0x00024000;
    private const uint IOCTL_CDROM_RAW_READ = 0x0002403E;
    private const uint IOCTL_STORAGE_EJECT_MEDIA = 0x002D4808;
    private const int RAW_SECTOR_SIZE = 2352;
    private const uint WAVE_MAPPER = 0xFFFFFFFF;
    private const uint WHDR_DONE = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACK_DATA
    {
        public byte Reserved;
        public byte ControlAdr;
        public byte TrackNumber;
        public byte Reserved1;
        public byte Address0;
        public byte Address1;
        public byte Address2;
        public byte Address3;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CDROM_TOC
    {
        public ushort Length;
        public byte FirstTrack;
        public byte LastTrack;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 100)]
        public TRACK_DATA[] TrackData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAW_READ_INFO
    {
        public long DiskOffset;
        public uint SectorCount;
        public uint TrackMode; // 2 = CDDA
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode,
        IntPtr lpInBuffer, uint nInBufferSize,
        IntPtr lpOutBuffer, uint nOutBufferSize,
        out uint lpBytesReturned, IntPtr lpOverlapped);

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern uint mciSendStringW(string command, StringBuilder? buffer, int bufferSize, IntPtr hwndCallback);

    [DllImport("winmm.dll")]
    private static extern uint waveOutOpen(out IntPtr hWaveOut, uint uDeviceID, ref WAVEFORMATEX lpFormat, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);

    [DllImport("winmm.dll")]
    private static extern uint waveOutPrepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, uint uSize);

    [DllImport("winmm.dll")]
    private static extern uint waveOutUnprepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, uint uSize);

    [DllImport("winmm.dll")]
    private static extern uint waveOutWrite(IntPtr hWaveOut, IntPtr lpWaveOutHdr, uint uSize);

    [DllImport("winmm.dll")]
    private static extern uint waveOutPause(IntPtr hWaveOut);

    [DllImport("winmm.dll")]
    private static extern uint waveOutRestart(IntPtr hWaveOut);

    [DllImport("winmm.dll")]
    private static extern uint waveOutReset(IntPtr hWaveOut);

    [DllImport("winmm.dll")]
    private static extern uint waveOutClose(IntPtr hWaveOut);

    [DllImport("winmm.dll")]
    private static extern uint waveOutSetVolume(IntPtr hWaveOut, uint dwVolume);

    #endregion

    public AudioCdAndTaggerService(SettingsStore store)
    {
        _store = store;
        LoadCdCache();
        _cdState.OpticalDrives = ListOpticalDrives();
        _cdState.ActiveDrive = _cdState.OpticalDrives.FirstOrDefault() ?? "";
    }

    private static HttpClient CreateHttpClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(18) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("LumeStation/4.1.4 (https://github.com/Pegazuswarri0R/LumeStation)");
        h.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return h;
    }

    private string CdCachePath => Path.Combine(_store.DataDir, "cd-tags-cache.json");

    private void LoadCdCache()
    {
        try
        {
            if (File.Exists(CdCachePath))
            {
                var loaded = JsonSerializer.Deserialize<Dictionary<string, CachedCdTagRecord>>(
                    File.ReadAllText(CdCachePath), JsonOpts);
                if (loaded != null)
                    _cdCache = new Dictionary<string, CachedCdTagRecord>(loaded, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
    }

    private void SaveCdCache()
    {
        try
        {
            Directory.CreateDirectory(_store.DataDir);
            File.WriteAllText(CdCachePath, JsonSerializer.Serialize(_cdCache, JsonOpts), new UTF8Encoding(false));
        }
        catch { }
    }

    public static List<string> ListOpticalDrives()
    {
        var list = new List<string>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.DriveType == DriveType.CDRom)
                    list.Add(d.Name.Substring(0, 1).ToUpperInvariant());
            }
        }
        catch { }
        return list;
    }

    public AudioCdStateDto GetCdState()
    {
        lock (_cdLock)
        {
            _cdState.OpticalDrives = ListOpticalDrives();
            return CloneCdStateLocked();
        }
    }

    private AudioCdStateDto CloneCdStateLocked() => new()
    {
        OpticalDrives = new List<string>(_cdState.OpticalDrives),
        ActiveDrive = _cdState.ActiveDrive,
        HasDisc = _cdState.HasDisc,
        MusicBrainzDiscId = _cdState.MusicBrainzDiscId,
        FreeDbDiscId = _cdState.FreeDbDiscId,
        Artist = _cdState.Artist,
        Album = _cdState.Album,
        Year = _cdState.Year,
        Genre = _cdState.Genre,
        CoverUrl = _cdState.CoverUrl,
        TagSource = _cdState.TagSource,
        AutoTagMatched = _cdState.AutoTagMatched,
        StatusNote = _cdState.StatusNote,
        IsPlaying = _cdState.IsPlaying,
        IsPaused = _cdState.IsPaused,
        CurrentTrack = _cdState.CurrentTrack,
        CurrentPosSec = _cdState.CurrentPosSec,
        CurrentDurSec = _cdState.CurrentDurSec,
        Tracks = _cdState.Tracks.Select(t => new AudioCdTrackDto
        {
            TrackNumber = t.TrackNumber,
            Title = t.Title,
            Artist = t.Artist,
            DurationSec = t.DurationSec,
            StartLba = t.StartLba,
            EndLba = t.EndLba
        }).ToList()
    };

    // ═══════════════════ AUDIO CD TOC READER + AUTO-TAGGER ═══════════════════

    public async Task<AudioCdStateDto> ScanAndAutoTagCdAsync(string? driveLetter = null, bool forceOnline = false)
    {
        var drives = ListOpticalDrives();
        var drv = !string.IsNullOrWhiteSpace(driveLetter)
            ? driveLetter.Trim().Substring(0, 1).ToUpperInvariant()
            : drives.FirstOrDefault() ?? "";

        if (string.IsNullOrWhiteSpace(drv))
        {
            lock (_cdLock)
            {
                _cdState = new AudioCdStateDto
                {
                    OpticalDrives = drives,
                    HasDisc = false,
                    StatusNote = "Nenhum drive de CD/DVD detectado neste PC. Você ainda pode usar o Auto-Tagger (5 fontes) em suas pastas de MP3/FLAC!"
                };
            }
            var snap = GetCdState();
            OnCdStateChanged?.Invoke(snap);
            return snap;
        }

        // Read Audio CD Table of Contents via Win32 IOCTL_CDROM_READ_TOC
        var toc = ReadAudioCdToc(drv);
        if (toc == null || toc.Tracks.Count == 0)
        {
            CloseMciLocked();
            lock (_cdLock)
            {
                _cdState = new AudioCdStateDto
                {
                    OpticalDrives = drives,
                    ActiveDrive = drv,
                    HasDisc = false,
                    StatusNote = $"Nenhum CD de áudio detectado na unidade {drv}:. Insira um CD de música e clique em '💿 Ler CD'."
                };
            }
            var snap = GetCdState();
            OnCdStateChanged?.Invoke(snap);
            return snap;
        }

        var state = new AudioCdStateDto
        {
            OpticalDrives = drives,
            ActiveDrive = drv,
            HasDisc = true,
            MusicBrainzDiscId = toc.MbDiscId,
            FreeDbDiscId = toc.FreeDbId,
            Artist = "Artista Desconhecido",
            Album = $"CD de Áudio ({drv}:)",
            Tracks = toc.Tracks,
            StatusNote = $"CD lido ({toc.Tracks.Count} faixas) · Buscando tags automaticamente..."
        };

        // 1. Check local cache first (instant offline!)
        if (!forceOnline && _cdCache.TryGetValue(toc.MbDiscId, out var cached))
        {
            ApplyRecordToCdState(state, cached.Artist, cached.Album, cached.Year, cached.Genre, cached.CoverUrl, cached.Tracks, $"{cached.Source} (Cache)");
            state.AutoTagMatched = true;
            state.StatusNote = $"✅ CD identificado instantaneamente via {cached.Source}!";
        }
        else
        {
            // 2. Try MusicBrainz DiscID + Fuzzy TOC AND GnuDB CDDBP (port 8880, same as foo_freedb2) + FreeDB HTTP fallback
            var mbTask = LookupMusicBrainzByDiscIdAsync(toc);
            var gnuTask = LookupGnuDbByTocAsync(toc);
            await Task.WhenAll(mbTask, gnuTask);

            var mb = mbTask.Result;
            var gnu = gnuTask.Result;

            if (mb != null)
            {
                if (string.IsNullOrWhiteSpace(mb.CoverUrl))
                    mb.CoverUrl = await QuickFindCoverArtAsync(mb.Artist, mb.Album);
                ApplyRecordToCdState(state, mb.Artist, mb.Album, mb.Year, mb.Genre, mb.CoverUrl, mb.Tracks, "MusicBrainz");
                state.AutoTagMatched = true;
                state.StatusNote = $"✅ Auto-tag via MusicBrainz ({toc.MbDiscId})!";
                CacheCdRecord(toc.MbDiscId, state);
            }
            else if (gnu != null)
            {
                if (string.IsNullOrWhiteSpace(gnu.CoverUrl) && (!string.IsNullOrWhiteSpace(gnu.Artist) || !string.IsNullOrWhiteSpace(gnu.Album)))
                    gnu.CoverUrl = await QuickFindCoverArtAsync(gnu.Artist, gnu.Album);

                ApplyRecordToCdState(state, gnu.Artist, gnu.Album, gnu.Year, gnu.Genre, gnu.CoverUrl, gnu.Tracks, gnu.Source);
                state.AutoTagMatched = true;
                state.StatusNote = $"✅ Auto-tag via {gnu.Source} (FreeDB {toc.FreeDbId})!";
                CacheCdRecord(toc.MbDiscId, state);
            }
            else
            {
                state.AutoTagMatched = false;
                state.StatusNote = $"⚠️ CD não encontrado automaticamente (DiscID {toc.MbDiscId} / FreeDB {toc.FreeDbId}). Clique em '🔍 Buscar Banda / Álbum' e pesquise até por nome parcial!";
            }
        }

        lock (_cdLock)
        {
            // Preserve playback state if same disc & drive
            bool sameDisc = _cdState.HasDisc && _cdState.ActiveDrive == state.ActiveDrive && _cdState.MusicBrainzDiscId == state.MusicBrainzDiscId;
            if (sameDisc)
            {
                state.IsPlaying = _cdState.IsPlaying;
                state.IsPaused = _cdState.IsPaused;
                state.CurrentTrack = _cdState.CurrentTrack;
                state.CurrentPosSec = _cdState.CurrentPosSec;
                state.CurrentDurSec = _cdState.CurrentDurSec;
            }
            _cdState = state;
        }

        var finalSnap = GetCdState();
        if (!string.IsNullOrWhiteSpace(finalSnap.CoverUrl))
            _ = RefreshCoverDataUrlAsync(finalSnap.CoverUrl);
        OnCdStateChanged?.Invoke(finalSnap);
        return finalSnap;
    }

    private sealed class RawCdToc
    {
        public int FirstTrack;
        public int LastTrack;
        public int LeadOutLba;
        public string MbDiscId = "";
        public string FreeDbId = "";
        public List<AudioCdTrackDto> Tracks = new();
    }

    private static RawCdToc? ReadAudioCdToc(string driveLetter)
    {
        var devPath = $"\\\\.\\{driveLetter}:";
        using var handle = CreateFileW(devPath, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle.IsInvalid) return null;

        int tocSize = Marshal.SizeOf<CDROM_TOC>();
        IntPtr buf = Marshal.AllocHGlobal(tocSize);
        try
        {
            for (int i = 0; i < tocSize; i++) Marshal.WriteByte(buf, i, 0);
            if (!DeviceIoControl(handle, IOCTL_CDROM_READ_TOC, IntPtr.Zero, 0, buf, (uint)tocSize, out uint bytesRet, IntPtr.Zero) || bytesRet < 4)
                return null;

            var toc = Marshal.PtrToStructure<CDROM_TOC>(buf);
            int first = toc.FirstTrack;
            int last = toc.LastTrack;
            if (first < 1 || last < first || last > 99) return null;

            int entryCount = (last - first) + 2; // tracks + lead-out (0xAA)
            var audioTracks = new List<AudioCdTrackDto>();
            int leadOutLba = 0;

            for (int i = 0; i < entryCount && i < 100; i++)
            {
                var td = toc.TrackData[i];
                int lba = MsfToLba(td.Address1, td.Address2, td.Address3);
                if (td.TrackNumber == 0xAA)
                {
                    leadOutLba = lba;
                    break;
                }
                bool isDataTrack = (td.ControlAdr & 0x04) != 0;
                if (isDataTrack) continue;

                audioTracks.Add(new AudioCdTrackDto
                {
                    TrackNumber = td.TrackNumber,
                    Title = $"Faixa {td.TrackNumber:00}",
                    StartLba = lba
                });
            }

            if (audioTracks.Count == 0 || leadOutLba <= 0) return null;

            for (int i = 0; i < audioTracks.Count; i++)
            {
                int nextLba = (i + 1 < audioTracks.Count) ? audioTracks[i + 1].StartLba : leadOutLba;
                audioTracks[i].EndLba = Math.Max(audioTracks[i].StartLba, nextLba);
                audioTracks[i].DurationSec = Math.Max(0, (audioTracks[i].EndLba - audioTracks[i].StartLba) / 75.0);
            }

            int lastAudioNum = audioTracks[^1].TrackNumber;
            // For Enhanced CDs (audio + trailing data track), MusicBrainz subtracts 11400 frames from data track start
            int mbLeadOut = (lastAudioNum < last) ? Math.Max(0, audioTracks[^1].EndLba - 11400) : leadOutLba;
            var mbId = ComputeMusicBrainzDiscId(audioTracks[0].TrackNumber, lastAudioNum, mbLeadOut, audioTracks);
            var fbId = ComputeFreeDbDiscId(audioTracks, leadOutLba);

            return new RawCdToc
            {
                FirstTrack = audioTracks[0].TrackNumber,
                LastTrack = lastAudioNum,
                LeadOutLba = leadOutLba,
                MbDiscId = mbId,
                FreeDbId = fbId,
                Tracks = audioTracks
            };
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static int MsfToLba(byte m, byte s, byte f) => (m * 60 * 75) + (s * 75) + f - 150;

    private static string ComputeMusicBrainzDiscId(int firstTrack, int lastTrack, int leadOutLba, List<AudioCdTrackDto> tracks)
    {
        var sb = new StringBuilder(820);
        sb.AppendFormat("{0:X2}{1:X2}", firstTrack, lastTrack);
        sb.AppendFormat("{0:X8}", leadOutLba + 150);

        var byNum = tracks.ToDictionary(t => t.TrackNumber, t => t.StartLba + 150);
        for (int i = 1; i <= 99; i++)
            sb.AppendFormat("{0:X8}", byNum.TryGetValue(i, out var off) ? off : 0);

        var sha1 = SHA1.HashData(Encoding.ASCII.GetBytes(sb.ToString()));
        return Convert.ToBase64String(sha1).Replace('+', '.').Replace('/', '_').Replace('=', '-');
    }

    private static string ComputeFreeDbDiscId(List<AudioCdTrackDto> tracks, int leadOutLba)
    {
        int n = 0;
        foreach (var t in tracks)
        {
            int sec = (t.StartLba + 150) / 75;
            while (sec > 0) { n += sec % 10; sec /= 10; }
        }
        int totalSec = ((leadOutLba + 150) / 75) - ((tracks[0].StartLba + 150) / 75);
        uint id = (((uint)(n % 255)) << 24) | (((uint)Math.Max(0, totalSec)) << 8) | (uint)tracks.Count;
        return id.ToString("x8");
    }

    private static void ApplyRecordToCdState(
        AudioCdStateDto state, string artist, string album, string year, string genre,
        string coverUrl, List<string> trackTitles, string source)
    {
        state.Artist = string.IsNullOrWhiteSpace(artist) ? state.Artist : artist.Trim();
        state.Album = string.IsNullOrWhiteSpace(album) ? state.Album : album.Trim();
        state.Year = (year ?? "").Trim();
        state.Genre = (genre ?? "").Trim();
        state.CoverUrl = (coverUrl ?? "").Trim();
        state.TagSource = source;

        for (int i = 0; i < state.Tracks.Count; i++)
        {
            state.Tracks[i].Artist = state.Artist;
            if (i < trackTitles.Count && !string.IsNullOrWhiteSpace(trackTitles[i]))
                state.Tracks[i].Title = trackTitles[i].Trim();
        }
    }

    private void CacheCdRecord(string discId, AudioCdStateDto st)
    {
        if (string.IsNullOrWhiteSpace(discId)) return;
        _cdCache[discId] = new CachedCdTagRecord
        {
            DiscId = discId,
            Artist = st.Artist,
            Album = st.Album,
            Year = st.Year,
            Genre = st.Genre,
            CoverUrl = st.CoverUrl,
            Source = st.TagSource,
            Tracks = st.Tracks.Select(t => t.Title).ToList()
        };
        SaveCdCache();
    }

    // ═══════════════════ DIGITAL AUDIO CD PLAYBACK ENGINE (IOCTL_CDROM_RAW_READ -> WINMM WAVEOUT) ═══════════════════
    // Streams bit-perfect 44.1kHz / 16-bit / Stereo PCM directly from USB & internal CD/DVD drives!

    private async Task RefreshCoverDataUrlAsync(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            _cachedCoverUrl = "";
            _cachedCoverDataUrl = null;
            return;
        }
        if (string.Equals(_cachedCoverUrl, url, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(_cachedCoverDataUrl))
            return;
        try
        {
            var bytes = await Http.GetByteArrayAsync(url);
            if (bytes.Length > 300 && bytes.Length < 4 * 1024 * 1024)
            {
                bool isPng = bytes.Length > 4 && bytes[0] == 0x89 && bytes[1] == 0x50;
                _cachedCoverUrl = url;
                _cachedCoverDataUrl = $"data:{(isPng ? "image/png" : "image/jpeg")};base64,{Convert.ToBase64String(bytes)}";
                if (IsActivePlayback)
                    OnMediaSnapshotChanged?.Invoke(ToMediaSessionSnapshot());
            }
        }
        catch { }
    }

    public MediaSessionSnapshot ToMediaSessionSnapshot()
    {
        AudioCdStateDto s;
        int vol;
        bool muted;
        lock (_cdLock)
        {
            s = CloneCdStateLocked();
            vol = _volumePct;
            muted = _isMuted;
        }
        var tr = s.Tracks.FirstOrDefault(t => t.TrackNumber == s.CurrentTrack) ?? s.Tracks.FirstOrDefault();
        return new MediaSessionSnapshot
        {
            HasSession = s.HasDisc && (s.IsPlaying || s.IsPaused || s.CurrentTrack > 0),
            IsPlaying = s.IsPlaying,
            Title = tr != null && !string.IsNullOrWhiteSpace(tr.Title) ? tr.Title : $"Faixa {Math.Max(1, s.CurrentTrack):00}",
            Artist = string.IsNullOrWhiteSpace(s.Artist) ? "CD de Áudio" : s.Artist,
            Album = s.Album,
            SourceAppId = "lumestation.audio.cd",
            SourceName = "CD de Áudio",
            SourceKind = "local",
            ThumbnailDataUrl = _cachedCoverDataUrl,
            SessionCount = 1,
            PositionSec = Math.Round(s.CurrentPosSec, 1),
            DurationSec = Math.Round(s.CurrentDurSec > 0 ? s.CurrentDurSec : (tr?.DurationSec ?? 0), 1),
            CanSeek = (s.CurrentDurSec > 1) || ((tr?.DurationSec ?? 0) > 1),
            VolumePercent = vol,
            IsMuted = muted
        };
    }

    private void EmitCdAndMediaChanged()
    {
        if (_disposed) return;
        var snap = GetCdState();
        OnCdStateChanged?.Invoke(snap);
        OnMediaSnapshotChanged?.Invoke(ToMediaSessionSnapshot());
    }

    private void ApplyWaveVolumeLocked()
    {
        lock (_waveLock)
        {
            if (_hWaveOut == IntPtr.Zero) return;
            uint ch = _isMuted ? 0u : (uint)Math.Round(Math.Clamp(_volumePct, 0, 100) * 655.35);
            uint stereo = (ch & 0xFFFF) | ((ch & 0xFFFF) << 16);
            try { waveOutSetVolume(_hWaveOut, stereo); } catch { }
        }
    }

    private void StopDigitalPlayback()
    {
        CancellationTokenSource? oldCts;
        Thread? oldThread;
        lock (_cdLock)
        {
            oldCts = _playCts;
            oldThread = _playThread;
            _playCts = null;
            _playThread = null;
            _isPausedFlag = false;
        }
        try { oldCts?.Cancel(); } catch { }
        lock (_waveLock)
        {
            if (_hWaveOut != IntPtr.Zero)
            {
                try { waveOutReset(_hWaveOut); } catch { }
            }
        }
        if (oldThread != null && oldThread != Thread.CurrentThread && oldThread.IsAlive)
        {
            try { oldThread.Join(1200); } catch { }
        }
        try { oldCts?.Dispose(); } catch { }
    }

    private void CloseMciLocked()
    {
        // Legacy helper kept for compatibility — stops digital stream cleanly
        try { _playCts?.Cancel(); } catch { }
        lock (_waveLock)
        {
            if (_hWaveOut != IntPtr.Zero)
            {
                try { waveOutReset(_hWaveOut); } catch { }
            }
        }
    }

    public AudioCdStateDto PlayCdTrack(int trackNumber, double startOffsetSec = 0)
    {
        StopDigitalPlayback();

        string drive;
        AudioCdTrackDto? track;
        int startLba;
        int endLba;
        string coverUrl;
        CancellationTokenSource cts;

        lock (_cdLock)
        {
            if (!_cdState.HasDisc || _cdState.Tracks.Count == 0) return CloneCdStateLocked();
            track = _cdState.Tracks.FirstOrDefault(t => t.TrackNumber == trackNumber) ?? _cdState.Tracks[0];
            drive = _cdState.ActiveDrive;
            coverUrl = _cdState.CoverUrl;

            double clampedOffset = Math.Clamp(startOffsetSec, 0, Math.Max(0, track.DurationSec - 1));
            startLba = track.StartLba + (int)Math.Round(clampedOffset * 75.0);
            endLba = track.EndLba;
            if (startLba >= endLba) startLba = track.StartLba;

            _cdState.CurrentTrack = track.TrackNumber;
            _cdState.CurrentPosSec = clampedOffset;
            _cdState.CurrentDurSec = track.DurationSec;
            _cdState.IsPlaying = true;
            _cdState.IsPaused = false;
            _isPausedFlag = false;

            cts = new CancellationTokenSource();
            _playCts = cts;
            int capturedTrackNum = track.TrackNumber;
            double capturedBaseSec = clampedOffset;
            double capturedDur = track.DurationSec;

            var thread = new Thread(() => DigitalCdPlaybackWorker(drive, capturedTrackNum, startLba, endLba, capturedBaseSec, capturedDur, cts.Token))
            {
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal,
                Name = $"LumeCdAudio-{drive}"
            };
            _playThread = thread;
            thread.Start();
        }

        if (!string.IsNullOrWhiteSpace(coverUrl))
            _ = RefreshCoverDataUrlAsync(coverUrl);

        EmitCdAndMediaChanged();
        return GetCdState();
    }

    private void DigitalCdPlaybackWorker(
        string drive, int trackNum, int startLba, int endLba, double baseOffsetSec, double trackDurationSec, CancellationToken ct)
    {
        const int numBuffers = 4;
        const int sectorsPerBuf = 25; // 25 sectors = 58,800 bytes = 0.333 sec per buffer
        int bufBytes = sectorsPerBuf * RAW_SECTOR_SIZE;
        int hdrSize = Marshal.SizeOf<WAVEHDR>();
        int flagsOffset = (int)Marshal.OffsetOf<WAVEHDR>("dwFlags");
        int rawInfoSize = Marshal.SizeOf<RAW_READ_INFO>();

        IntPtr hWave = IntPtr.Zero;
        IntPtr inPtr = Marshal.AllocHGlobal(rawInfoSize);
        IntPtr outPtr = Marshal.AllocHGlobal(bufBytes);

        var buffers = new byte[numBuffers][];
        var pins = new GCHandle[numBuffers];
        var hdrPtrs = new IntPtr[numBuffers];
        var prepared = new bool[numBuffers];
        var inUse = new bool[numBuffers];

        bool finishedNaturally = false;

        try
        {
            var devPath = $"\\\\.\\{drive}:";
            using var cdHandle = CreateFileW(devPath, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (cdHandle.IsInvalid)
            {
                lock (_cdLock)
                {
                    _cdState.IsPlaying = false;
                    _cdState.StatusNote = $"Não foi possível abrir o drive {drive}: para leitura digital do CD.";
                }
                EmitCdAndMediaChanged();
                return;
            }

            var fmt = new WAVEFORMATEX
            {
                wFormatTag = 1, // PCM
                nChannels = 2,
                nSamplesPerSec = 44100,
                nAvgBytesPerSec = 44100 * 4,
                nBlockAlign = 4,
                wBitsPerSample = 16,
                cbSize = 0
            };

            uint openRes = waveOutOpen(out hWave, WAVE_MAPPER, ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
            if (openRes != 0 || hWave == IntPtr.Zero)
            {
                lock (_cdLock)
                {
                    _cdState.IsPlaying = false;
                    _cdState.StatusNote = $"Erro ao abrir saída de áudio do Windows (waveOut #{openRes}).";
                }
                EmitCdAndMediaChanged();
                return;
            }

            lock (_waveLock) { _hWaveOut = hWave; }
            ApplyWaveVolumeLocked();

            for (int i = 0; i < numBuffers; i++)
            {
                buffers[i] = new byte[bufBytes];
                pins[i] = GCHandle.Alloc(buffers[i], GCHandleType.Pinned);
                hdrPtrs[i] = Marshal.AllocHGlobal(hdrSize);
                var hdr = new WAVEHDR
                {
                    lpData = pins[i].AddrOfPinnedObject(),
                    dwBufferLength = (uint)bufBytes,
                    dwFlags = 0
                };
                Marshal.StructureToPtr(hdr, hdrPtrs[i], false);
                if (waveOutPrepareHeader(hWave, hdrPtrs[i], (uint)hdrSize) == 0)
                    prepared[i] = true;
            }

            int curLba = startLba;
            int nextBuf = 0;
            var sw = Stopwatch.StartNew();
            double accumulatedSec = baseOffsetSec;
            var lastUiTick = DateTime.UtcNow;

            while (curLba < endLba && !ct.IsCancellationRequested)
            {
                // Handle pause cleanly
                if (_isPausedFlag)
                {
                    if (sw.IsRunning)
                    {
                        accumulatedSec += sw.Elapsed.TotalSeconds;
                        sw.Reset();
                    }
                    Thread.Sleep(40);
                    continue;
                }
                else if (!sw.IsRunning)
                {
                    sw.Restart();
                }

                // Wait until next ring buffer slot is free
                while (inUse[nextBuf] && !ct.IsCancellationRequested)
                {
                    uint fl = (uint)Marshal.ReadInt32(hdrPtrs[nextBuf], flagsOffset);
                    if ((fl & WHDR_DONE) != 0)
                    {
                        inUse[nextBuf] = false;
                        break;
                    }
                    Thread.Sleep(15);

                    // Keep live timeline moving smoothly while waiting for audio drain
                    if ((DateTime.UtcNow - lastUiTick).TotalMilliseconds >= 850 && !_isPausedFlag)
                    {
                        lastUiTick = DateTime.UtcNow;
                        UpdateCdLivePosition(accumulatedSec + sw.Elapsed.TotalSeconds, trackDurationSec);
                    }
                }
                if (ct.IsCancellationRequested) break;

                uint count = (uint)Math.Min(sectorsPerBuf, endLba - curLba);
                var info = new RAW_READ_INFO
                {
                    DiskOffset = (long)curLba * 2048L,
                    SectorCount = count,
                    TrackMode = 2 // CDDA
                };
                Marshal.StructureToPtr(info, inPtr, false);

                bool ok = DeviceIoControl(cdHandle, IOCTL_CDROM_RAW_READ, inPtr, (uint)rawInfoSize,
                    outPtr, count * RAW_SECTOR_SIZE, out uint bytesRet, IntPtr.Zero);
                if (!ok || bytesRet == 0)
                {
                    // Retry once in case USB drive spun up late
                    Thread.Sleep(120);
                    ok = DeviceIoControl(cdHandle, IOCTL_CDROM_RAW_READ, inPtr, (uint)rawInfoSize,
                        outPtr, count * RAW_SECTOR_SIZE, out bytesRet, IntPtr.Zero);
                    if (!ok || bytesRet == 0) break;
                }

                Marshal.Copy(outPtr, buffers[nextBuf], 0, (int)bytesRet);

                // Update dwBufferLength if last chunk is shorter than full buffer
                var hdr = Marshal.PtrToStructure<WAVEHDR>(hdrPtrs[nextBuf]);
                if (hdr.dwBufferLength != bytesRet)
                {
                    if (prepared[nextBuf]) waveOutUnprepareHeader(hWave, hdrPtrs[nextBuf], (uint)hdrSize);
                    hdr.dwBufferLength = bytesRet;
                    hdr.dwFlags = 0;
                    Marshal.StructureToPtr(hdr, hdrPtrs[nextBuf], false);
                    prepared[nextBuf] = waveOutPrepareHeader(hWave, hdrPtrs[nextBuf], (uint)hdrSize) == 0;
                }

                uint wRes = waveOutWrite(hWave, hdrPtrs[nextBuf], (uint)hdrSize);
                if (wRes != 0) break;
                inUse[nextBuf] = true;
                curLba += (int)count;
                nextBuf = (nextBuf + 1) % numBuffers;

                if ((DateTime.UtcNow - lastUiTick).TotalMilliseconds >= 850)
                {
                    lastUiTick = DateTime.UtcNow;
                    UpdateCdLivePosition(accumulatedSec + sw.Elapsed.TotalSeconds, trackDurationSec);
                }
            }

            // Drain remaining queued audio buffers before advancing track
            if (!ct.IsCancellationRequested && curLba >= endLba)
            {
                while (!ct.IsCancellationRequested)
                {
                    if (_isPausedFlag)
                    {
                        if (sw.IsRunning) { accumulatedSec += sw.Elapsed.TotalSeconds; sw.Reset(); }
                        Thread.Sleep(40);
                        continue;
                    }
                    else if (!sw.IsRunning) sw.Restart();

                    bool anyPlaying = false;
                    for (int i = 0; i < numBuffers; i++)
                    {
                        if (!inUse[i]) continue;
                        uint fl = (uint)Marshal.ReadInt32(hdrPtrs[i], flagsOffset);
                        if ((fl & WHDR_DONE) == 0) { anyPlaying = true; break; }
                        inUse[i] = false;
                    }
                    if (!anyPlaying) { finishedNaturally = true; break; }
                    if ((DateTime.UtcNow - lastUiTick).TotalMilliseconds >= 850)
                    {
                        lastUiTick = DateTime.UtcNow;
                        UpdateCdLivePosition(accumulatedSec + sw.Elapsed.TotalSeconds, trackDurationSec);
                    }
                    Thread.Sleep(30);
                }
            }
        }
        catch { }
        finally
        {
            lock (_waveLock)
            {
                if (_hWaveOut == hWave) _hWaveOut = IntPtr.Zero;
            }
            if (hWave != IntPtr.Zero)
            {
                try { waveOutReset(hWave); } catch { }
                for (int i = 0; i < numBuffers; i++)
                {
                    if (prepared[i] && hdrPtrs[i] != IntPtr.Zero)
                        try { waveOutUnprepareHeader(hWave, hdrPtrs[i], (uint)hdrSize); } catch { }
                }
                try { waveOutClose(hWave); } catch { }
            }
            for (int i = 0; i < numBuffers; i++)
            {
                if (hdrPtrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(hdrPtrs[i]);
                if (pins[i].IsAllocated) pins[i].Free();
            }
            Marshal.FreeHGlobal(inPtr);
            Marshal.FreeHGlobal(outPtr);
        }

        // Auto-advance to next CD track when finished naturally
        if (finishedNaturally && !_disposed && !ct.IsCancellationRequested)
        {
            int nextTrack = -1;
            lock (_cdLock)
            {
                int idx = _cdState.Tracks.FindIndex(t => t.TrackNumber == trackNum);
                if (idx >= 0 && idx + 1 < _cdState.Tracks.Count)
                    nextTrack = _cdState.Tracks[idx + 1].TrackNumber;
                else
                {
                    _cdState.IsPlaying = false;
                    _cdState.IsPaused = false;
                    _cdState.CurrentPosSec = 0;
                }
            }
            if (nextTrack > 0)
                Task.Run(() => PlayCdTrack(nextTrack));
            else
                EmitCdAndMediaChanged();
        }
    }

    private void UpdateCdLivePosition(double posSec, double durSec)
    {
        lock (_cdLock)
        {
            if (!_cdState.IsPlaying) return;
            _cdState.CurrentPosSec = Math.Clamp(posSec, 0, Math.Max(0, durSec));
        }
        EmitCdAndMediaChanged();
    }

    public AudioCdStateDto SeekCd(double seconds)
    {
        int curTrack;
        bool hasDisc;
        lock (_cdLock)
        {
            hasDisc = _cdState.HasDisc && _cdState.Tracks.Count > 0;
            curTrack = _cdState.CurrentTrack > 0 ? _cdState.CurrentTrack : (_cdState.Tracks.FirstOrDefault()?.TrackNumber ?? 1);
        }
        if (!hasDisc) return GetCdState();
        return PlayCdTrack(curTrack, Math.Max(0, seconds));
    }

    public AudioCdStateDto SetVolume(int percent)
    {
        lock (_cdLock)
        {
            _volumePct = Math.Clamp(percent, 0, 100);
            if (_volumePct > 0) _isMuted = false;
            ApplyWaveVolumeLocked();
        }
        EmitCdAndMediaChanged();
        return GetCdState();
    }

    public AudioCdStateDto ToggleMute()
    {
        lock (_cdLock)
        {
            _isMuted = !_isMuted;
            ApplyWaveVolumeLocked();
        }
        EmitCdAndMediaChanged();
        return GetCdState();
    }

    private static void EjectOpticalDrive(string drive)
    {
        if (string.IsNullOrWhiteSpace(drive)) return;
        try
        {
            using var h = CreateFileW($"\\\\.\\{drive}:", GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (!h.IsInvalid && DeviceIoControl(h, IOCTL_STORAGE_EJECT_MEDIA, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
                return;
        }
        catch { }
        try
        {
            mciSendStringW($"open \"{drive}:\" type cdaudio alias lumeej shareable", null, 0, IntPtr.Zero);
            mciSendStringW("set lumeej door open", null, 0, IntPtr.Zero);
            mciSendStringW("close lumeej", null, 0, IntPtr.Zero);
        }
        catch { }
    }

    public AudioCdStateDto CdCommand(string action)
    {
        var act = (action ?? "").ToLowerInvariant();
        if (act == "stop")
        {
            StopDigitalPlayback();
            lock (_cdLock)
            {
                _cdState.IsPlaying = false;
                _cdState.IsPaused = false;
                _cdState.CurrentPosSec = 0;
            }
            EmitCdAndMediaChanged();
            return GetCdState();
        }
        if (act == "eject")
        {
            StopDigitalPlayback();
            string drv;
            lock (_cdLock)
            {
                drv = _cdState.ActiveDrive;
                _cdState.HasDisc = false;
                _cdState.IsPlaying = false;
                _cdState.IsPaused = false;
                _cdState.CurrentTrack = 0;
                _cdState.CurrentPosSec = 0;
                _cdState.Tracks.Clear();
                _cdState.StatusNote = "Bandeja do CD ejetada.";
            }
            EjectOpticalDrive(drv);
            EmitCdAndMediaChanged();
            return GetCdState();
        }

        int playTrackAfter = -1;
        lock (_cdLock)
        {
            if (!_cdState.HasDisc) return CloneCdStateLocked();
            switch (act)
            {
                case "playpause":
                    if (_cdState.IsPlaying)
                    {
                        _isPausedFlag = true;
                        lock (_waveLock) { if (_hWaveOut != IntPtr.Zero) waveOutPause(_hWaveOut); }
                        _cdState.IsPlaying = false;
                        _cdState.IsPaused = true;
                    }
                    else if (_cdState.IsPaused && _playThread != null && _playThread.IsAlive)
                    {
                        _isPausedFlag = false;
                        lock (_waveLock) { if (_hWaveOut != IntPtr.Zero) waveOutRestart(_hWaveOut); }
                        _cdState.IsPlaying = true;
                        _cdState.IsPaused = false;
                    }
                    else
                    {
                        playTrackAfter = _cdState.CurrentTrack > 0 ? _cdState.CurrentTrack : (_cdState.Tracks.FirstOrDefault()?.TrackNumber ?? 1);
                    }
                    break;
                case "next":
                    if (_cdState.Tracks.Count > 0)
                    {
                        int curIdx = _cdState.Tracks.FindIndex(t => t.TrackNumber == _cdState.CurrentTrack);
                        int nextIdx = (curIdx + 1) % _cdState.Tracks.Count;
                        playTrackAfter = _cdState.Tracks[nextIdx].TrackNumber;
                    }
                    break;
                case "prev":
                    if (_cdState.Tracks.Count > 0)
                    {
                        int curIdx = _cdState.Tracks.FindIndex(t => t.TrackNumber == _cdState.CurrentTrack);
                        int prevIdx = curIdx <= 0 ? _cdState.Tracks.Count - 1 : curIdx - 1;
                        playTrackAfter = _cdState.Tracks[prevIdx].TrackNumber;
                    }
                    break;
                case "mute":
                    _isMuted = !_isMuted;
                    ApplyWaveVolumeLocked();
                    break;
            }
        }

        if (playTrackAfter > 0)
            return PlayCdTrack(playTrackAfter);

        EmitCdAndMediaChanged();
        return GetCdState();
    }

    // ═══════════════════ AUDIO CD RIPPER (DIGITAL RAW READ -> FLAC / MP3 / WAV) ═══════════════════

    public async Task<(bool Ok, string Message, string? OutputDir)> RipAudioCdAsync(
        string format, string? targetBaseDir, string? ffmpegPath, CancellationToken ct = default)
    {
        if (_ripRunning) return (false, "Já existe uma ripagem de CD em andamento.", null);
        AudioCdStateDto snap;
        lock (_cdLock)
        {
            if (!_cdState.HasDisc || _cdState.Tracks.Count == 0)
                return (false, "Nenhum CD de áudio carregado para ripar.", null);
            CloseMciLocked();
            _cdState.IsPlaying = false;
            _cdState.IsPaused = false;
            snap = CloneCdStateLocked();
        }

        _ripRunning = true;
        try
        {
            format = (format ?? "flac").Trim().ToLowerInvariant();
            if (format is not ("flac" or "mp3" or "wav")) format = "flac";
            bool hasFfmpeg = !string.IsNullOrWhiteSpace(ffmpegPath) && File.Exists(ffmpegPath);
            if (!hasFfmpeg && format != "wav")
                format = "wav";

            var baseDir = string.IsNullOrWhiteSpace(targetBaseDir)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "LumeStation CDs")
                : targetBaseDir;
            var folderName = SanitizeFileName($"{snap.Artist} - {snap.Album}");
            var outDir = Path.Combine(baseDir, string.IsNullOrWhiteSpace(folderName) ? $"CD_{snap.MusicBrainzDiscId}" : folderName);
            Directory.CreateDirectory(outDir);

            // Download cover art if available
            byte[]? coverBytes = null;
            string coverPath = Path.Combine(outDir, "cover.jpg");
            if (!string.IsNullOrWhiteSpace(snap.CoverUrl))
            {
                try
                {
                    coverBytes = await Http.GetByteArrayAsync(snap.CoverUrl, ct);
                    if (coverBytes.Length > 500) await File.WriteAllBytesAsync(coverPath, coverBytes, ct);
                }
                catch { coverBytes = null; }
            }

            var devPath = $"\\\\.\\{snap.ActiveDrive}:";
            using var handle = CreateFileW(devPath, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (handle.IsInvalid)
                return (false, $"Não foi possível abrir o drive {snap.ActiveDrive}: para leitura digital.", null);

            var sidecarMap = new Dictionary<string, LocalAlbumSidecarTrack>(StringComparer.OrdinalIgnoreCase);

            for (int ti = 0; ti < snap.Tracks.Count; ti++)
            {
                ct.ThrowIfCancellationRequested();
                var tr = snap.Tracks[ti];
                int pctBase = (int)Math.Round(ti * 100.0 / snap.Tracks.Count);
                OnRipProgress?.Invoke(new CdRipProgressDto
                {
                    Running = true,
                    TrackIndex = ti + 1,
                    TotalTracks = snap.Tracks.Count,
                    Percent = pctBase,
                    StatusText = $"Ripando faixa {ti + 1}/{snap.Tracks.Count}: {tr.Title}...",
                    OutputDir = outDir
                });

                var safeTitle = SanitizeFileName(tr.Title);
                var baseFile = $"{tr.TrackNumber:00} - {safeTitle}";
                var wavPath = Path.Combine(outDir, baseFile + ".wav");
                var finalPath = Path.Combine(outDir, baseFile + "." + format);

                bool readOk = await Task.Run(() => RipTrackToWav(handle, tr.StartLba, tr.EndLba, wavPath, ct), ct);
                if (!readOk)
                    return (false, $"Erro de leitura digital na faixa {tr.TrackNumber} ({tr.Title}).", outDir);

                if (format != "wav" && hasFfmpeg)
                {
                    bool encOk = await EncodeWithFfmpegAsync(ffmpegPath!, wavPath, finalPath, format,
                        tr.Title, snap.Artist, snap.Album, tr.TrackNumber, snap.Tracks.Count, snap.Year, snap.Genre,
                        coverBytes != null && File.Exists(coverPath) ? coverPath : null, ct);
                    if (encOk)
                    {
                        try { File.Delete(wavPath); } catch { }
                    }
                    else
                    {
                        finalPath = wavPath;
                    }
                }

                sidecarMap[Path.GetFileName(finalPath)] = new LocalAlbumSidecarTrack
                {
                    TrackNumber = tr.TrackNumber,
                    Title = tr.Title,
                    Artist = snap.Artist,
                    Album = snap.Album,
                    Year = snap.Year,
                    Genre = snap.Genre
                };
            }

            // Write clean sidecar so LumeStation displays 100% rich metadata + cover immediately!
            var sidecar = new LocalAlbumSidecar
            {
                Artist = snap.Artist,
                Album = snap.Album,
                Year = snap.Year,
                Genre = snap.Genre,
                CoverFile = File.Exists(coverPath) ? "cover.jpg" : "",
                Tracks = sidecarMap
            };
            await File.WriteAllTextAsync(Path.Combine(outDir, "lume-album-tags.json"),
                JsonSerializer.Serialize(sidecar, JsonOpts), new UTF8Encoding(false), ct);

            OnRipProgress?.Invoke(new CdRipProgressDto
            {
                Running = false,
                Done = true,
                Ok = true,
                TrackIndex = snap.Tracks.Count,
                TotalTracks = snap.Tracks.Count,
                Percent = 100,
                StatusText = $"✅ CD ripado ({format.ToUpperInvariant()}) com tags e capa em {outDir}!",
                OutputDir = outDir
            });

            return (true, $"✅ {snap.Tracks.Count} faixas ripadas em {format.ToUpperInvariant()} com tags e capa!", outDir);
        }
        catch (Exception ex)
        {
            OnRipProgress?.Invoke(new CdRipProgressDto { Running = false, Done = true, Ok = false, StatusText = $"Erro: {ex.Message}" });
            return (false, $"Erro ao ripar CD: {ex.Message}", null);
        }
        finally
        {
            _ripRunning = false;
        }
    }

    private static bool RipTrackToWav(SafeFileHandle handle, int startLba, int endLba, string wavPath, CancellationToken ct)
    {
        int totalSectors = Math.Max(0, endLba - startLba);
        if (totalSectors <= 0) return false;
        long totalAudioBytes = (long)totalSectors * RAW_SECTOR_SIZE;

        const int chunkSectors = 20;
        int outBufSize = chunkSectors * RAW_SECTOR_SIZE;
        IntPtr inPtr = Marshal.AllocHGlobal(Marshal.SizeOf<RAW_READ_INFO>());
        IntPtr outPtr = Marshal.AllocHGlobal(outBufSize);
        var managedBuf = new byte[outBufSize];

        try
        {
            using var fs = new FileStream(wavPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
            using var bw = new BinaryWriter(fs);

            // Standard 44.1 kHz 16-bit Stereo PCM WAV header
            bw.Write(Encoding.ASCII.GetBytes("RIFF"));
            bw.Write((uint)(36 + totalAudioBytes));
            bw.Write(Encoding.ASCII.GetBytes("WAVE"));
            bw.Write(Encoding.ASCII.GetBytes("fmt "));
            bw.Write(16);
            bw.Write((ushort)1); // PCM
            bw.Write((ushort)2); // Stereo
            bw.Write(44100);
            bw.Write(44100 * 4);
            bw.Write((ushort)4);
            bw.Write((ushort)16);
            bw.Write(Encoding.ASCII.GetBytes("data"));
            bw.Write((uint)totalAudioBytes);

            int cur = startLba;
            while (cur < endLba)
            {
                ct.ThrowIfCancellationRequested();
                uint count = (uint)Math.Min(chunkSectors, endLba - cur);
                var info = new RAW_READ_INFO
                {
                    DiskOffset = (long)cur * 2048L,
                    SectorCount = count,
                    TrackMode = 2 // CDDA
                };
                Marshal.StructureToPtr(info, inPtr, false);
                if (!DeviceIoControl(handle, IOCTL_CDROM_RAW_READ, inPtr, (uint)Marshal.SizeOf<RAW_READ_INFO>(),
                        outPtr, count * RAW_SECTOR_SIZE, out uint bytesRet, IntPtr.Zero) || bytesRet == 0)
                    return false;

                Marshal.Copy(outPtr, managedBuf, 0, (int)bytesRet);
                bw.Write(managedBuf, 0, (int)bytesRet);
                cur += (int)count;
            }
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(inPtr);
            Marshal.FreeHGlobal(outPtr);
        }
    }

    private static async Task<bool> EncodeWithFfmpegAsync(
        string ffmpeg, string wavPath, string outPath, string format,
        string title, string artist, string album, int trackNum, int totalTracks,
        string year, string genre, string? coverPath, CancellationToken ct)
    {
        static string Esc(string s) => (s ?? "").Replace("\"", "\\\"");
        var meta =
            $"-metadata title=\"{Esc(title)}\" -metadata artist=\"{Esc(artist)}\" -metadata album=\"{Esc(album)}\" " +
            $"-metadata track=\"{trackNum}/{totalTracks}\" " +
            (string.IsNullOrWhiteSpace(year) ? "" : $"-metadata date=\"{Esc(year)}\" ") +
            (string.IsNullOrWhiteSpace(genre) ? "" : $"-metadata genre=\"{Esc(genre)}\" ");

        string coverInput = !string.IsNullOrWhiteSpace(coverPath) ? $"-i \"{coverPath}\" " : "";
        string mapArgs = !string.IsNullOrWhiteSpace(coverPath)
            ? "-map 0:a -map 1:v -c:v mjpeg -disposition:v attached_pic "
            : "-map 0:a ";
        string codec = format == "flac" ? "-c:a flac -compression_level 5" : "-c:a libmp3lame -b:a 320k -id3v2_version 3";

        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg,
            Arguments = $"-y -hide_banner -loglevel error -i \"{wavPath}\" {coverInput}{mapArgs}{codec} {meta}\"{outPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var p = Process.Start(psi);
        if (p == null) return false;
        await p.WaitForExitAsync(ct);
        return p.ExitCode == 0 && File.Exists(outPath);
    }

    // ═══════════════════ 5-SOURCE ALBUM & TRACKLIST SEARCH ENGINE (PARTIAL MATCH FRIENDLY!) ═══════════════════

    private static readonly SemaphoreSlim MbRateLock = new(1, 1);
    private static DateTime _lastMbCallUtc = DateTime.MinValue;

    private static async Task<HttpResponseMessage?> GetMusicBrainzPoliteAsync(string url, CancellationToken ct = default)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            await MbRateLock.WaitAsync(ct);
            try
            {
                var elapsed = DateTime.UtcNow - _lastMbCallUtc;
                if (elapsed.TotalMilliseconds < 1150)
                    await Task.Delay(1150 - (int)elapsed.TotalMilliseconds, ct);
                _lastMbCallUtc = DateTime.UtcNow;
                var resp = await Http.GetAsync(url, ct);
                if (resp.StatusCode == HttpStatusCode.ServiceUnavailable && attempt == 0)
                {
                    resp.Dispose();
                    await Task.Delay(1200, ct);
                    continue;
                }
                return resp;
            }
            catch
            {
                if (attempt == 1) return null;
            }
            finally
            {
                MbRateLock.Release();
            }
        }
        return null;
    }

    private static string NormalizeSearchText(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var formD = s.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (var ch in formD)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.IsLetterOrDigit(ch) || ch == ' ' ? ch : ' ');
        }
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    private static int ScoreAlbumResult(AlbumSearchResultDto item, string artistQuery, string albumQuery, int expectedTracks)
    {
        int score = 0;
        var normAlb = NormalizeSearchText(item.Album);
        var normArt = NormalizeSearchText(item.Artist);
        var qAlb = NormalizeSearchText(albumQuery);
        var qArt = NormalizeSearchText(artistQuery);

        if (!string.IsNullOrWhiteSpace(qAlb))
        {
            if (normAlb == qAlb) score += 60;
            else if (normAlb.Contains(qAlb, StringComparison.Ordinal)) score += 45;
            else
            {
                var tokens = qAlb.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                int hits = tokens.Count(t => t.Length >= 2 && normAlb.Contains(t, StringComparison.Ordinal));
                score += hits * 15;
            }
        }

        if (!string.IsNullOrWhiteSpace(qArt))
        {
            if (normArt == qArt) score += 50;
            else if (normArt.Contains(qArt, StringComparison.Ordinal)) score += 35;
            else
            {
                var tokens = qArt.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                int hits = tokens.Count(t => t.Length >= 2 && normArt.Contains(t, StringComparison.Ordinal));
                score += hits * 12;
            }
        }

        if (expectedTracks > 0 && item.TrackCount > 0)
        {
            if (item.TrackCount == expectedTracks) score += 55;
            else if (Math.Abs(item.TrackCount - expectedTracks) <= 1) score += 18;
        }

        if (!string.IsNullOrWhiteSpace(item.CoverUrl)) score += 12;
        if (item.Tracks.Count > 0) score += 15;
        return score;
    }

    public async Task<List<AlbumSearchResultDto>> SearchAlbumMultiSourceAsync(
        string artist, string album, string source = "all", int expectedTracks = 0, CancellationToken ct = default)
    {
        artist = (artist ?? "").Trim();
        album = (album ?? "").Trim();
        if (string.IsNullOrWhiteSpace(artist) && string.IsNullOrWhiteSpace(album))
            return new List<AlbumSearchResultDto>();

        var src = (source ?? "all").Trim().ToLowerInvariant();
        var tasks = new List<Task<List<AlbumSearchResultDto>>>();

        if (src is "all" or "itunes") tasks.Add(SafeRun(() => SearchItunesAsync(artist, album, ct)));
        if (src is "all" or "deezer") tasks.Add(SafeRun(() => SearchDeezerAsync(artist, album, ct)));
        if (src is "all" or "musicbrainz") tasks.Add(SafeRun(() => SearchMusicBrainzAsync(artist, album, ct)));
        if (src is "all" or "audiodb" or "discogs") tasks.Add(SafeRun(() => SearchAudioDbAsync(artist, album, ct)));
        if (src is "all" or "gnudb") tasks.Add(SafeRun(() => SearchGnuDbMatchesAsync(artist, album, ct)));

        var all = await Task.WhenAll(tasks);
        var merged = new List<AlbumSearchResultDto>();
        foreach (var batch in all) merged.AddRange(batch);

        // Deduplicate by (Source + normalized Artist + normalized Album + TrackCount) and sort by relevance
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dedup = new List<AlbumSearchResultDto>();
        foreach (var item in merged)
        {
            if (item.Tracks.Count == 0 && string.IsNullOrWhiteSpace(item.Album)) continue;
            var key = $"{item.Source}|{NormalizeSearchText(item.Artist)}|{NormalizeSearchText(item.Album)}|{item.TrackCount}";
            if (seen.Add(key)) dedup.Add(item);
        }

        return dedup
            .OrderByDescending(r => ScoreAlbumResult(r, artist, album, expectedTracks))
            .ThenByDescending(r => r.Tracks.Count > 0)
            .Take(32)
            .ToList();
    }

    private static async Task<List<AlbumSearchResultDto>> SafeRun(Func<Task<List<AlbumSearchResultDto>>> fn)
    {
        try { return await fn(); } catch { return new List<AlbumSearchResultDto>(); }
    }

    // Source 1: MusicBrainz DiscID + Fuzzy TOC + Partial Wildcard Text Search + Cover Art Archive
    private static async Task<AlbumSearchResultDto?> LookupMusicBrainzByDiscIdAsync(RawCdToc toc)
    {
        try
        {
            var offsets = string.Join("+", toc.Tracks.Select(t => (t.StartLba + 150).ToString()));
            var tocParam = $"{toc.FirstTrack}+{toc.LastTrack}+{toc.LeadOutLba + 150}+{offsets}";
            var url = $"https://musicbrainz.org/ws/2/discid/{Uri.EscapeDataString(toc.MbDiscId)}?toc={tocParam}&inc=recordings+artists+release-groups&fmt=json";
            using var resp = await GetMusicBrainzPoliteAsync(url);
            if (resp == null || !resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (!doc.RootElement.TryGetProperty("releases", out var rels) || rels.ValueKind != JsonValueKind.Array || rels.GetArrayLength() == 0)
                return null;

            // Pick release matching track count best
            JsonElement rel = rels[0];
            foreach (var cand in rels.EnumerateArray())
            {
                if (cand.TryGetProperty("media", out var cm) && cm.ValueKind == JsonValueKind.Array && cm.GetArrayLength() > 0)
                {
                    if (cm[0].TryGetProperty("track-count", out var tc) && tc.TryGetInt32(out var cnt) && cnt == toc.Tracks.Count)
                    {
                        rel = cand;
                        break;
                    }
                }
            }

            var mbid = rel.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
            var title = rel.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "" : "";
            var date = rel.TryGetProperty("date", out var dEl) ? dEl.GetString() ?? "" : "";
            string artist = ExtractMbArtist(rel);
            var tracks = new List<string>();

            if (rel.TryGetProperty("media", out var media) && media.ValueKind == JsonValueKind.Array)
            {
                foreach (var med in media.EnumerateArray())
                {
                    if (med.TryGetProperty("tracks", out var trs) && trs.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var tr in trs.EnumerateArray())
                        {
                            var tt = tr.TryGetProperty("title", out var ttEl) ? ttEl.GetString() : null;
                            if (!string.IsNullOrWhiteSpace(tt)) tracks.Add(tt.Trim());
                        }
                        if (tracks.Count > 0) break;
                    }
                }
            }

            string coverUrl = !string.IsNullOrWhiteSpace(mbid) ? await TryResolveCoverArtArchiveAsync(mbid) : "";
            if (string.IsNullOrWhiteSpace(coverUrl))
                coverUrl = await QuickFindCoverArtAsync(artist, title);

            return new AlbumSearchResultDto
            {
                Id = $"mb:{mbid}",
                Source = "MusicBrainz",
                Artist = artist,
                Album = title,
                Year = date.Length >= 4 ? date[..4] : date,
                CoverUrl = coverUrl,
                TrackCount = tracks.Count,
                Tracks = tracks
            };
        }
        catch { return null; }
    }

    private static string BuildMbPartialClause(string field, string input)
    {
        var tokens = Regex.Split(input.Trim(), @"\s+")
            .Select(t => Regex.Replace(t, @"[^a-zA-Z0-9\p{L}\-]", ""))
            .Where(t => t.Length >= 2)
            .Take(5)
            .ToList();
        if (tokens.Count == 0) return $"{field}:{input.Trim()}*";
        return "(" + string.Join(" AND ", tokens.Select(t => $"{field}:{t}*")) + ")";
    }

    private static async Task<List<AlbumSearchResultDto>> SearchMusicBrainzAsync(string artist, string album, CancellationToken ct)
    {
        var results = new List<AlbumSearchResultDto>();
        var qParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(artist)) qParts.Add(BuildMbPartialClause("artist", artist));
        if (!string.IsNullOrWhiteSpace(album)) qParts.Add(BuildMbPartialClause("release", album));
        var query = string.Join(" AND ", qParts);

        var url = $"https://musicbrainz.org/ws/2/release/?query={Uri.EscapeDataString(query)}&limit=6&fmt=json";
        using var resp = await GetMusicBrainzPoliteAsync(url, ct);
        if (resp == null || !resp.IsSuccessStatusCode) return results;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("releases", out var rels) || rels.ValueKind != JsonValueKind.Array)
            return results;

        var seenAlbum = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int fetched = 0;
        foreach (var rel in rels.EnumerateArray())
        {
            if (fetched >= 3) break;
            var mbid = rel.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
            var rTitle = rel.TryGetProperty("title", out var rtEl) ? rtEl.GetString() ?? "" : "";
            var rArt = ExtractMbArtist(rel);
            if (string.IsNullOrWhiteSpace(mbid) || !seenAlbum.Add($"{rArt}|{rTitle}")) continue;
            fetched++;

            try
            {
                var detUrl = $"https://musicbrainz.org/ws/2/release/{mbid}?inc=recordings+artists&fmt=json";
                using var dResp = await GetMusicBrainzPoliteAsync(detUrl, ct);
                if (dResp == null || !dResp.IsSuccessStatusCode) continue;
                using var dDoc = JsonDocument.Parse(await dResp.Content.ReadAsStringAsync(ct));
                var root = dDoc.RootElement;
                var title = root.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "" : "";
                var date = root.TryGetProperty("date", out var dEl) ? dEl.GetString() ?? "" : "";
                var art = ExtractMbArtist(root);
                var tracks = new List<string>();
                if (root.TryGetProperty("media", out var media) && media.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in media.EnumerateArray())
                    {
                        if (m.TryGetProperty("tracks", out var trs) && trs.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var tr in trs.EnumerateArray())
                            {
                                var tt = tr.TryGetProperty("title", out var ttEl) ? ttEl.GetString() : null;
                                if (!string.IsNullOrWhiteSpace(tt)) tracks.Add(tt.Trim());
                            }
                        }
                    }
                }
                if (tracks.Count == 0) continue;
                results.Add(new AlbumSearchResultDto
                {
                    Id = $"mb:{mbid}",
                    Source = "MusicBrainz",
                    Artist = art,
                    Album = title,
                    Year = date.Length >= 4 ? date[..4] : date,
                    CoverUrl = $"https://coverartarchive.org/release/{mbid}/front-500",
                    TrackCount = tracks.Count,
                    Tracks = tracks
                });
            }
            catch { }
        }
        return results;
    }

    private static string ExtractMbArtist(JsonElement rel)
    {
        if (rel.TryGetProperty("artist-credit", out var ac) && ac.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var item in ac.EnumerateArray())
            {
                if (item.TryGetProperty("name", out var n)) sb.Append(n.GetString());
                if (item.TryGetProperty("joinphrase", out var jp)) sb.Append(jp.GetString());
            }
            var res = sb.ToString().Trim();
            if (!string.IsNullOrWhiteSpace(res)) return res;
        }
        return "";
    }

    private static async Task<string> TryResolveCoverArtArchiveAsync(string mbid)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, $"https://coverartarchive.org/release/{mbid}/front-500");
            using var resp = await Http.SendAsync(req);
            if (resp.IsSuccessStatusCode)
                return resp.RequestMessage?.RequestUri?.ToString() ?? $"https://coverartarchive.org/release/{mbid}/front-500";
        }
        catch { }
        return "";
    }

    // Source 2: iTunes / Apple Music Search API (Zero API key, partial album & artist friendly, 600x600 HD covers!)
    private static async Task<List<AlbumSearchResultDto>> SearchItunesAsync(string artist, string album, CancellationToken ct)
    {
        var results = new List<AlbumSearchResultDto>();
        var term = $"{artist} {album}".Trim();
        var attr = string.IsNullOrWhiteSpace(artist) && !string.IsNullOrWhiteSpace(album)
            ? "&attribute=albumTerm"
            : (!string.IsNullOrWhiteSpace(artist) && string.IsNullOrWhiteSpace(album) ? "&attribute=artistTerm" : "");
        var url = $"https://itunes.apple.com/search?term={Uri.EscapeDataString(term)}&entity=album{attr}&limit=8";
        using var resp = await Http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode) return results;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("results", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return results;

        var normAlb = NormalizeSearchText(album);
        var normArt = NormalizeSearchText(artist);

        // Pre-rank candidates so partial album matches get looked up first
        var candidates = arr.EnumerateArray()
            .Select(it =>
            {
                var a = it.TryGetProperty("artistName", out var aEl) ? aEl.GetString() ?? "" : "";
                var c = it.TryGetProperty("collectionName", out var cEl) ? cEl.GetString() ?? "" : "";
                int sc = 0;
                if (!string.IsNullOrWhiteSpace(normAlb) && NormalizeSearchText(c).Contains(normAlb, StringComparison.Ordinal)) sc += 20;
                if (!string.IsNullOrWhiteSpace(normArt) && NormalizeSearchText(a).Contains(normArt, StringComparison.Ordinal)) sc += 15;
                return (it, sc);
            })
            .OrderByDescending(x => x.sc)
            .Take(6)
            .ToList();

        foreach (var (it, _) in candidates)
        {
            if (!it.TryGetProperty("collectionId", out var cidEl) || !cidEl.TryGetInt64(out var cid)) continue;
            var art = it.TryGetProperty("artistName", out var aEl) ? aEl.GetString() ?? "" : "";
            var alb = it.TryGetProperty("collectionName", out var cEl) ? cEl.GetString() ?? "" : "";
            var genre = it.TryGetProperty("primaryGenreName", out var gEl) ? gEl.GetString() ?? "" : "";
            var relDate = it.TryGetProperty("releaseDate", out var rEl) ? rEl.GetString() ?? "" : "";
            var cover = (it.TryGetProperty("artworkUrl100", out var cvEl) ? cvEl.GetString() ?? "" : "")
                .Replace("100x100bb", "600x600bb");

            var tracks = new List<string>();
            try
            {
                using var lResp = await Http.GetAsync($"https://itunes.apple.com/lookup?id={cid}&entity=song", ct);
                if (lResp.IsSuccessStatusCode)
                {
                    using var lDoc = JsonDocument.Parse(await lResp.Content.ReadAsStringAsync(ct));
                    if (lDoc.RootElement.TryGetProperty("results", out var lArr) && lArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var tr in lArr.EnumerateArray())
                        {
                            var wt = tr.TryGetProperty("wrapperType", out var wEl) ? wEl.GetString() : "";
                            if (!string.Equals(wt, "track", StringComparison.OrdinalIgnoreCase)) continue;
                            var tn = tr.TryGetProperty("trackName", out var tnEl) ? tnEl.GetString() : null;
                            if (!string.IsNullOrWhiteSpace(tn)) tracks.Add(tn.Trim());
                        }
                    }
                }
            }
            catch { }

            if (tracks.Count == 0) continue;
            results.Add(new AlbumSearchResultDto
            {
                Id = $"itunes:{cid}",
                Source = "iTunes",
                Artist = art,
                Album = alb,
                Year = relDate.Length >= 4 ? relDate[..4] : "",
                Genre = genre,
                CoverUrl = cover,
                TrackCount = tracks.Count,
                Tracks = tracks
            });
        }
        return results;
    }

    // Source 3: Deezer Public API (Zero API key, free-text partial album & artist search + 1000x1000 HD covers!)
    private static async Task<List<AlbumSearchResultDto>> SearchDeezerAsync(string artist, string album, CancellationToken ct)
    {
        var results = new List<AlbumSearchResultDto>();
        // Free-text query (NO strict quotes!) so partial album names like "MacBeth" or "Power" match immediately!
        var q = $"{artist} {album}".Trim();
        var url = $"https://api.deezer.com/search/album?q={Uri.EscapeDataString(q)}&limit=8";
        using var resp = await Http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode) return results;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("data", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return results;

        var normAlb = NormalizeSearchText(album);
        var normArt = NormalizeSearchText(artist);

        var candidates = arr.EnumerateArray()
            .Select(item =>
            {
                var t = item.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "" : "";
                var a = item.TryGetProperty("artist", out var aObj) && aObj.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                int sc = 0;
                if (!string.IsNullOrWhiteSpace(normAlb) && NormalizeSearchText(t).Contains(normAlb, StringComparison.Ordinal)) sc += 20;
                if (!string.IsNullOrWhiteSpace(normArt) && NormalizeSearchText(a).Contains(normArt, StringComparison.Ordinal)) sc += 15;
                return (item, sc);
            })
            .OrderByDescending(x => x.sc)
            .Take(6)
            .ToList();

        foreach (var (item, _) in candidates)
        {
            if (!item.TryGetProperty("id", out var idEl) || !idEl.TryGetInt64(out var aid)) continue;
            try
            {
                using var dResp = await Http.GetAsync($"https://api.deezer.com/album/{aid}", ct);
                if (!dResp.IsSuccessStatusCode) continue;
                using var dDoc = JsonDocument.Parse(await dResp.Content.ReadAsStringAsync(ct));
                var root = dDoc.RootElement;
                var title = root.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "" : "";
                var art = root.TryGetProperty("artist", out var aObj) && aObj.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                var relDate = root.TryGetProperty("release_date", out var rEl) ? rEl.GetString() ?? "" : "";
                var cover = (root.TryGetProperty("cover_xl", out var cx) ? cx.GetString() : null)
                            ?? (root.TryGetProperty("cover_big", out var cb) ? cb.GetString() : null)
                            ?? "";
                var genre = "";
                if (root.TryGetProperty("genres", out var gObj) && gObj.TryGetProperty("data", out var gArr) && gArr.GetArrayLength() > 0)
                    genre = gArr[0].TryGetProperty("name", out var gn) ? gn.GetString() ?? "" : "";

                var tracks = new List<string>();
                if (root.TryGetProperty("tracks", out var tObj) && tObj.TryGetProperty("data", out var tArr) && tArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var tr in tArr.EnumerateArray())
                    {
                        var tn = tr.TryGetProperty("title", out var tnEl) ? tnEl.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(tn)) tracks.Add(tn.Trim());
                    }
                }
                if (tracks.Count == 0) continue;
                results.Add(new AlbumSearchResultDto
                {
                    Id = $"deezer:{aid}",
                    Source = "Deezer",
                    Artist = art,
                    Album = title,
                    Year = relDate.Length >= 4 ? relDate[..4] : "",
                    Genre = genre,
                    CoverUrl = cover,
                    TrackCount = tracks.Count,
                    Tracks = tracks
                });
            }
            catch { }
        }
        return results;
    }

    // Source 4: TheAudioDB Free Public API (key 123 — huge discographies + local partial album filtering + HD covers!)
    private static async Task<List<AlbumSearchResultDto>> SearchAudioDbAsync(string artist, string album, CancellationToken ct)
    {
        var results = new List<AlbumSearchResultDto>();
        try
        {
            var url = !string.IsNullOrWhiteSpace(artist)
                ? $"https://www.theaudiodb.com/api/v1/json/123/searchalbum.php?s={Uri.EscapeDataString(artist)}"
                : $"https://www.theaudiodb.com/api/v1/json/123/searchalbum.php?a={Uri.EscapeDataString(album)}";

            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return results;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (!doc.RootElement.TryGetProperty("album", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return results;

            var normAlb = NormalizeSearchText(album);
            var matched = new List<JsonElement>();
            foreach (var al in arr.EnumerateArray())
            {
                var name = al.TryGetProperty("strAlbum", out var nEl) ? nEl.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(normAlb))
                {
                    matched.Add(al);
                }
                else
                {
                    var normName = NormalizeSearchText(name);
                    var tokens = normAlb.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (normName.Contains(normAlb, StringComparison.Ordinal) ||
                        (tokens.Length > 0 && tokens.All(tk => normName.Contains(tk, StringComparison.Ordinal))))
                    {
                        matched.Add(al);
                    }
                }
            }

            foreach (var al in matched.Take(5))
            {
                var idAlbum = al.TryGetProperty("idAlbum", out var idEl) ? idEl.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(idAlbum)) continue;
                var art = al.TryGetProperty("strArtist", out var arEl) ? arEl.GetString() ?? "" : artist;
                var alb = al.TryGetProperty("strAlbum", out var alEl) ? alEl.GetString() ?? "" : "";
                var year = al.TryGetProperty("intYearReleased", out var yEl) ? yEl.GetString() ?? "" : "";
                var genre = al.TryGetProperty("strGenre", out var gEl) ? gEl.GetString() ?? "" : "";
                var cover = (al.TryGetProperty("strAlbumThumb", out var cvEl) && cvEl.ValueKind == JsonValueKind.String) ? cvEl.GetString() ?? "" : "";

                var tracks = new List<string>();
                try
                {
                    using var tResp = await Http.GetAsync($"https://www.theaudiodb.com/api/v1/json/123/track.php?m={Uri.EscapeDataString(idAlbum)}", ct);
                    if (tResp.IsSuccessStatusCode)
                    {
                        using var tDoc = JsonDocument.Parse(await tResp.Content.ReadAsStringAsync(ct));
                        if (tDoc.RootElement.TryGetProperty("track", out var tArr) && tArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var tr in tArr.EnumerateArray())
                            {
                                var tn = tr.TryGetProperty("strTrack", out var tnEl) ? tnEl.GetString() : null;
                                if (!string.IsNullOrWhiteSpace(tn)) tracks.Add(tn.Trim());
                            }
                        }
                    }
                }
                catch { }

                results.Add(new AlbumSearchResultDto
                {
                    Id = $"audiodb:{idAlbum}",
                    Source = "AudioDB",
                    Artist = art,
                    Album = alb,
                    Year = year.Length >= 4 ? year[..4] : year,
                    Genre = genre,
                    CoverUrl = cover,
                    TrackCount = tracks.Count,
                    Tracks = tracks
                });
            }
        }
        catch { }
        return results;
    }

    // Source 5: GnuDB Native CDDBP TCP (port 8880 — exact foo_freedb2 protocol!) + dbPoweramp FreeDB HTTP fallback
    private static async Task<AlbumSearchResultDto?> LookupGnuDbByTocAsync(RawCdToc toc)
    {
        var matches = await QueryGnuDbCddbpAllAsync(toc);
        if (matches.Count > 0) return matches[0];
        return await LookupFreeDbHttpFallbackAsync(toc);
    }

    private static async Task<List<AlbumSearchResultDto>> QueryGnuDbCddbpAllAsync(RawCdToc toc)
    {
        var results = new List<AlbumSearchResultDto>();
        try
        {
            using var tcp = new TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await tcp.ConnectAsync("gnudb.gnudb.org", 8880, cts.Token);
            using var stream = tcp.GetStream();
            stream.ReadTimeout = 8000;
            stream.WriteTimeout = 5000;
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            using var writer = new StreamWriter(stream, Encoding.ASCII, leaveOpen: true) { AutoFlush = true, NewLine = "\r\n" };

            var banner = await reader.ReadLineAsync(cts.Token);
            if (banner == null || !banner.StartsWith("200")) return results;

            await writer.WriteLineAsync("cddb hello lumestation pc LumeStation 4.1");
            await reader.ReadLineAsync(cts.Token);

            await writer.WriteLineAsync("proto 6");
            await reader.ReadLineAsync(cts.Token);

            var offsets = string.Join(" ", toc.Tracks.Select(t => (t.StartLba + 150).ToString()));
            int totalSec = (toc.LeadOutLba + 150) / 75;
            await writer.WriteLineAsync($"cddb query {toc.FreeDbId} {toc.Tracks.Count} {offsets} {totalSec}");

            var qLine = await reader.ReadLineAsync(cts.Token);
            if (string.IsNullOrWhiteSpace(qLine)) return results;

            var entries = new List<(string Categ, string DiscId)>();
            if (qLine.StartsWith("200 "))
            {
                var p = qLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 3) entries.Add((p[1], p[2]));
            }
            else if (qLine.StartsWith("210 ") || qLine.StartsWith("211 "))
            {
                while (true)
                {
                    var ln = await reader.ReadLineAsync(cts.Token);
                    if (ln == null || ln == ".") break;
                    var p = ln.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length >= 2) entries.Add((p[0], p[1]));
                }
            }

            foreach (var (categ, discId) in entries.Take(4))
            {
                await writer.WriteLineAsync($"cddb read {categ} {discId}");
                var rHdr = await reader.ReadLineAsync(cts.Token);
                if (rHdr == null || !rHdr.StartsWith("210")) continue;

                var body = new StringBuilder();
                while (true)
                {
                    var ln = await reader.ReadLineAsync(cts.Token);
                    if (ln == null || ln == ".") break;
                    body.AppendLine(ln);
                }
                var parsed = ParseCddbRecord(body.ToString(), categ, discId, "GnuDB / FreeDB");
                if (parsed != null) results.Add(parsed);
            }

            try { await writer.WriteLineAsync("quit"); } catch { }
        }
        catch { }
        return results;
    }

    private static async Task<AlbumSearchResultDto?> LookupFreeDbHttpFallbackAsync(RawCdToc toc)
    {
        try
        {
            var offsets = string.Join("+", toc.Tracks.Select(t => (t.StartLba + 150).ToString()));
            int totalSec = (toc.LeadOutLba + 150) / 75;
            var queryUrl = $"http://freedb.dbpoweramp.com/~cddb/cddb.cgi?cmd=cddb+query+{toc.FreeDbId}+{toc.Tracks.Count}+{offsets}+{totalSec}&hello=lumestation+pc+LumeStation+4.1&proto=6";
            var qText = await Http.GetStringAsync(queryUrl);
            var lines = qText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return null;

            string? categ = null, discId = null;
            if (lines[0].StartsWith("200 "))
            {
                var p = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 3) { categ = p[1]; discId = p[2]; }
            }
            else if ((lines[0].StartsWith("210 ") || lines[0].StartsWith("211 ")) && lines.Length >= 2)
            {
                var p = lines[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 2) { categ = p[0]; discId = p[1]; }
            }
            if (string.IsNullOrWhiteSpace(categ) || string.IsNullOrWhiteSpace(discId)) return null;

            var readUrl = $"http://freedb.dbpoweramp.com/~cddb/cddb.cgi?cmd=cddb+read+{Uri.EscapeDataString(categ)}+{Uri.EscapeDataString(discId)}&hello=lumestation+pc+LumeStation+4.1&proto=6";
            var body = await Http.GetStringAsync(readUrl);
            return ParseCddbRecord(body, categ, discId, "FreeDB (Mirror)");
        }
        catch { return null; }
    }

    private static AlbumSearchResultDto? ParseCddbRecord(string body, string categ, string discId, string sourceLabel)
    {
        string dtitle = "", dyear = "", dgenre = "";
        var tmap = new SortedDictionary<int, string>();

        foreach (var raw in body.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (raw.StartsWith("DTITLE=")) dtitle += raw[7..];
            else if (raw.StartsWith("DYEAR=")) dyear = raw[6..].Trim();
            else if (raw.StartsWith("DGENRE=")) dgenre = raw[7..].Trim();
            else if (raw.StartsWith("TTITLE"))
            {
                int eq = raw.IndexOf('=');
                if (eq > 6 && int.TryParse(raw[6..eq], out var idx))
                    tmap[idx] = (tmap.TryGetValue(idx, out var prev) ? prev : "") + raw[(eq + 1)..];
            }
        }

        if (tmap.Count == 0) return null;
        string artist = "", album = dtitle.Trim();
        int slash = dtitle.IndexOf(" / ", StringComparison.Ordinal);
        if (slash > 0)
        {
            artist = dtitle[..slash].Trim();
            album = dtitle[(slash + 3)..].Trim();
        }

        return new AlbumSearchResultDto
        {
            Id = $"gnudb:{categ}/{discId}",
            Source = sourceLabel,
            Artist = artist,
            Album = album,
            Year = dyear,
            Genre = dgenre,
            TrackCount = tmap.Count,
            Tracks = tmap.Values.Select(v => v.Trim()).ToList()
        };
    }

    private async Task<List<AlbumSearchResultDto>> SearchGnuDbMatchesAsync(string artist, string album, CancellationToken ct)
    {
        var results = new List<AlbumSearchResultDto>();
        // If an Audio CD is loaded, expose ALL CDDBP 8880 pressing matches directly!
        string activeDrive;
        lock (_cdLock) { activeDrive = _cdState.HasDisc ? _cdState.ActiveDrive : ""; }
        if (!string.IsNullOrWhiteSpace(activeDrive))
        {
            var toc = ReadAudioCdToc(activeDrive);
            if (toc != null)
            {
                var matches = await QueryGnuDbCddbpAllAsync(toc);
                foreach (var m in matches)
                {
                    if (string.IsNullOrWhiteSpace(m.CoverUrl))
                        m.CoverUrl = await QuickFindCoverArtAsync(m.Artist, m.Album);
                    results.Add(m);
                }
            }
        }
        return results;
    }

    private static async Task<string> QuickFindCoverArtAsync(string artist, string album)
    {
        var queries = new List<string>();
        var full = $"{artist} {album}".Trim();
        if (!string.IsNullOrWhiteSpace(full)) queries.Add(full);
        // Also try shorter partial album name (helps when CDDB title has subtitles like "Shakespeare's MacBeth - A Tragedy In Steel")
        if (!string.IsNullOrWhiteSpace(album))
        {
            var shortAlb = album.Split(new[] { " - ", " (", " [" }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
            if (!string.IsNullOrWhiteSpace(shortAlb) && shortAlb.Length < album.Length)
                queries.Add($"{artist} {shortAlb}".Trim());
        }

        foreach (var term in queries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // 1. iTunes
            try
            {
                using var resp = await Http.GetAsync($"https://itunes.apple.com/search?term={Uri.EscapeDataString(term)}&entity=album&limit=1");
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                    if (doc.RootElement.TryGetProperty("results", out var arr) && arr.GetArrayLength() > 0)
                    {
                        var art = arr[0].TryGetProperty("artworkUrl100", out var cv) ? cv.GetString() ?? "" : "";
                        if (!string.IsNullOrWhiteSpace(art)) return art.Replace("100x100bb", "600x600bb");
                    }
                }
            }
            catch { }

            // 2. Deezer
            try
            {
                using var resp = await Http.GetAsync($"https://api.deezer.com/search/album?q={Uri.EscapeDataString(term)}&limit=1");
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                    if (doc.RootElement.TryGetProperty("data", out var arr) && arr.GetArrayLength() > 0)
                    {
                        var cv = (arr[0].TryGetProperty("cover_xl", out var cx) ? cx.GetString() : null)
                                 ?? (arr[0].TryGetProperty("cover_big", out var cb) ? cb.GetString() : null)
                                 ?? "";
                        if (!string.IsNullOrWhiteSpace(cv)) return cv;
                    }
                }
            }
            catch { }
        }
        return "";
    }

    // ═══════════════════ APPLY TAGS TO AUDIO CD OR LOCAL FOLDER (ID3v2.3 + COVER ART) ═══════════════════

    public AudioCdStateDto ApplyAlbumMatchToCd(AlbumSearchResultDto match)
    {
        lock (_cdLock)
        {
            if (!_cdState.HasDisc) return CloneCdStateLocked();
            ApplyRecordToCdState(_cdState, match.Artist, match.Album, match.Year, match.Genre, match.CoverUrl, match.Tracks, match.Source);
            _cdState.AutoTagMatched = true;
            _cdState.StatusNote = $"✅ Tags aplicadas via {match.Source} e salvas no cache local do CD!";
            CacheCdRecord(_cdState.MusicBrainzDiscId, _cdState);
        }
        var snap = GetCdState();
        if (!string.IsNullOrWhiteSpace(snap.CoverUrl))
            _ = RefreshCoverDataUrlAsync(snap.CoverUrl);
        EmitCdAndMediaChanged();
        return snap;
    }

    public async Task<(bool Ok, string Message, int TaggedCount)> ApplyAlbumMatchToLocalFolderAsync(
        string folderPath, AlbumSearchResultDto match, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return (false, "Pasta de álbum não encontrada.", 0);

        var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".wma", ".opus" };
        var files = Directory.GetFiles(folderPath)
            .Where(f => exts.Contains(Path.GetExtension(f)))
            .OrderBy(f => NaturalSortKey(Path.GetFileName(f)), StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (files.Count == 0)
            return (false, "Nenhum arquivo de áudio encontrado diretamente na pasta selecionada.", 0);

        // Download album cover
        byte[]? coverBytes = null;
        string coverPath = Path.Combine(folderPath, "cover.jpg");
        if (!string.IsNullOrWhiteSpace(match.CoverUrl))
        {
            try
            {
                coverBytes = await Http.GetByteArrayAsync(match.CoverUrl, ct);
                if (coverBytes.Length > 500)
                    await File.WriteAllBytesAsync(coverPath, coverBytes, ct);
            }
            catch { coverBytes = null; }
        }

        int tagged = 0;
        var sidecarTracks = new Dictionary<string, LocalAlbumSidecarTrack>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var f = files[i];
            var trackTitle = (i < match.Tracks.Count && !string.IsNullOrWhiteSpace(match.Tracks[i]))
                ? match.Tracks[i].Trim()
                : Path.GetFileNameWithoutExtension(f);
            int trackNum = i + 1;

            sidecarTracks[Path.GetFileName(f)] = new LocalAlbumSidecarTrack
            {
                TrackNumber = trackNum,
                Title = trackTitle,
                Artist = match.Artist,
                Album = match.Album,
                Year = match.Year,
                Genre = match.Genre
            };

            if (Path.GetExtension(f).Equals(".mp3", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    WriteMp3Id3v23Tag(f, trackTitle, match.Artist, match.Album, trackNum, files.Count, match.Year, match.Genre, coverBytes);
                    tagged++;
                }
                catch { }
            }
            else
            {
                tagged++;
            }
        }

        // Write clean sidecar for FLAC/WAV/M4A/OGG + instant cover recognition in LumeStation
        var sidecar = new LocalAlbumSidecar
        {
            Artist = match.Artist,
            Album = match.Album,
            Year = match.Year,
            Genre = match.Genre,
            CoverFile = File.Exists(coverPath) ? "cover.jpg" : "",
            Tracks = sidecarTracks
        };
        await File.WriteAllTextAsync(Path.Combine(folderPath, "lume-album-tags.json"),
            JsonSerializer.Serialize(sidecar, JsonOpts), new UTF8Encoding(false), ct);

        return (true, $"✅ {tagged} faixa(s) tagueadas via {match.Source} ({match.Artist} — {match.Album}) + capa salva!", tagged);
    }

    /// <summary>
    /// Pure C# lossless ID3v2.3 writer for MP3 files (writes TIT2, TPE1, TALB, TRCK, TYER, TCON + APIC cover art
    /// while preserving 100% of original MPEG audio frames untouched!).
    /// </summary>
    private static void WriteMp3Id3v23Tag(
        string filePath, string title, string artist, string album,
        int trackNum, int totalTracks, string year, string genre, byte[]? coverJpeg)
    {
        var original = File.ReadAllBytes(filePath);
        int audioOffset = 0;

        // Skip any existing ID3v2 header
        if (original.Length >= 10 && original[0] == (byte)'I' && original[1] == (byte)'D' && original[2] == (byte)'3')
        {
            int tagSize = ((original[6] & 0x7F) << 21) | ((original[7] & 0x7F) << 14) | ((original[8] & 0x7F) << 7) | (original[9] & 0x7F);
            bool hasFooter = (original[5] & 0x10) != 0;
            audioOffset = Math.Min(original.Length, 10 + tagSize + (hasFooter ? 10 : 0));
        }

        using var frames = new MemoryStream();
        void AddTextFrame(string frameId, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var payload = new List<byte> { 0x01, 0xFF, 0xFE }; // UTF-16 with BOM
            payload.AddRange(Encoding.Unicode.GetBytes(value));
            frames.Write(Encoding.ASCII.GetBytes(frameId));
            WriteBigEndianInt32(frames, payload.Count);
            frames.WriteByte(0); frames.WriteByte(0); // flags
            frames.Write(payload.ToArray());
        }

        AddTextFrame("TIT2", title);
        AddTextFrame("TPE1", artist);
        AddTextFrame("TALB", album);
        AddTextFrame("TRCK", totalTracks > 0 ? $"{trackNum}/{totalTracks}" : trackNum.ToString());
        if (!string.IsNullOrWhiteSpace(year)) AddTextFrame("TYER", year.Length >= 4 ? year[..4] : year);
        if (!string.IsNullOrWhiteSpace(genre)) AddTextFrame("TCON", genre);

        if (coverJpeg != null && coverJpeg.Length > 500)
        {
            bool isPng = coverJpeg.Length > 4 && coverJpeg[0] == 0x89 && coverJpeg[1] == 0x50;
            var mime = isPng ? "image/png" : "image/jpeg";
            using var apic = new MemoryStream();
            apic.WriteByte(0x00); // ISO-8859-1
            apic.Write(Encoding.ASCII.GetBytes(mime));
            apic.WriteByte(0x00);
            apic.WriteByte(0x03); // Front Cover
            apic.WriteByte(0x00); // empty description
            apic.Write(coverJpeg);
            var apicBytes = apic.ToArray();
            frames.Write(Encoding.ASCII.GetBytes("APIC"));
            WriteBigEndianInt32(frames, apicBytes.Length);
            frames.WriteByte(0); frames.WriteByte(0);
            frames.Write(apicBytes);
        }

        var frameBytes = frames.ToArray();
        int sz = frameBytes.Length;
        var header = new byte[10];
        header[0] = (byte)'I'; header[1] = (byte)'D'; header[2] = (byte)'3';
        header[3] = 3; header[4] = 0; header[5] = 0; // ID3v2.3.0
        header[6] = (byte)((sz >> 21) & 0x7F);
        header[7] = (byte)((sz >> 14) & 0x7F);
        header[8] = (byte)((sz >> 7) & 0x7F);
        header[9] = (byte)(sz & 0x7F);

        var tmpPath = filePath + ".lumetmp";
        using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(header);
            fs.Write(frameBytes);
            fs.Write(original, audioOffset, original.Length - audioOffset);
        }
        File.Move(tmpPath, filePath, overwrite: true);
    }

    private static void WriteBigEndianInt32(Stream s, int v)
    {
        s.WriteByte((byte)((v >> 24) & 0xFF));
        s.WriteByte((byte)((v >> 16) & 0xFF));
        s.WriteByte((byte)((v >> 8) & 0xFF));
        s.WriteByte((byte)(v & 0xFF));
    }

    // ═══════════════════ LYRICS ENGINE (LRCLIB — FREE, SYNCED & PLAIN) ═══════════════════

    public async Task<LyricsResultDto> FetchLyricsAsync(string artist, string title, string album = "", double durationSec = 0)
    {
        artist = (artist ?? "").Trim();
        title = (title ?? "").Trim();
        if (string.IsNullOrWhiteSpace(title))
            return new LyricsResultDto { Found = false };

        try
        {
            var url = $"https://lrclib.net/api/get?artist_name={Uri.EscapeDataString(artist)}&track_name={Uri.EscapeDataString(title)}"
                      + (!string.IsNullOrWhiteSpace(album) ? $"&album_name={Uri.EscapeDataString(album)}" : "")
                      + (durationSec > 10 ? $"&duration={(int)Math.Round(durationSec)}" : "");
            using var resp = await Http.GetAsync(url);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var r = ParseLrcLibObject(doc.RootElement);
                if (r.Found) return r;
            }
        }
        catch { }

        // Fallback: broader search endpoint
        try
        {
            var q = $"{artist} {title}".Trim();
            using var resp = await Http.GetAsync($"https://lrclib.net/api/search?q={Uri.EscapeDataString(q)}");
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        var r = ParseLrcLibObject(el);
                        if (r.Found) return r;
                    }
                }
            }
        }
        catch { }

        return new LyricsResultDto { Found = false, Artist = artist, Title = title };
    }

    private static LyricsResultDto ParseLrcLibObject(JsonElement el)
    {
        var synced = el.TryGetProperty("syncedLyrics", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "";
        var plain = el.TryGetProperty("plainLyrics", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
        var inst = el.TryGetProperty("instrumental", out var ins) && ins.ValueKind == JsonValueKind.True;
        if (string.IsNullOrWhiteSpace(synced) && string.IsNullOrWhiteSpace(plain) && !inst)
            return new LyricsResultDto { Found = false };

        return new LyricsResultDto
        {
            Found = true,
            Source = "LRCLIB",
            Artist = el.TryGetProperty("artistName", out var a) ? a.GetString() ?? "" : "",
            Title = el.TryGetProperty("trackName", out var t) ? t.GetString() ?? "" : "",
            Album = el.TryGetProperty("albumName", out var al) ? al.GetString() ?? "" : "",
            Instrumental = inst,
            SyncedLyrics = synced,
            PlainLyrics = plain
        };
    }

    private static string SanitizeFileName(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string((s ?? "").Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
        return Regex.Replace(clean, @"\s+", " ");
    }

    private static string NaturalSortKey(string s) => Regex.Replace(s ?? "", @"\d+", m => m.Value.PadLeft(6, '0'));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopDigitalPlayback();
    }
}

public sealed class LocalAlbumSidecar
{
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Year { get; set; } = "";
    public string Genre { get; set; } = "";
    public string CoverFile { get; set; } = "";
    public Dictionary<string, LocalAlbumSidecarTrack> Tracks { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class LocalAlbumSidecarTrack
{
    public int TrackNumber { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Year { get; set; } = "";
    public string Genre { get; set; } = "";
}
