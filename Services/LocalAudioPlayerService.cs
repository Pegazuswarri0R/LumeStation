using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace LumeConsole.Services;

public sealed class LocalAudioTrack
{
    public string Id { get; set; } = "";
    public string Path { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Folder { get; set; } = "";
    public string Extension { get; set; } = "";
    public double DurationSec { get; set; }
    public long SizeBytes { get; set; }
}

public sealed class LocalAudioConfig
{
    public List<string> Folders { get; set; } = new();
    public List<string> ExtraFiles { get; set; } = new();
    public int VolumePercent { get; set; } = 85;
    public bool Shuffle { get; set; }
    public string RepeatMode { get; set; } = "all"; // off | all | one
    public string? LastTrackId { get; set; }
}

public sealed class LocalAudioSnapshot
{
    public bool HasTrack { get; set; }
    public bool IsPlaying { get; set; }
    public string CurrentTrackId { get; set; } = "";
    public int CurrentIndex { get; set; } = -1;
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public double PositionSec { get; set; }
    public double DurationSec { get; set; }
    public int VolumePercent { get; set; } = 85;
    public bool IsMuted { get; set; }
    public bool Shuffle { get; set; }
    public string RepeatMode { get; set; } = "all";
    public List<string> Folders { get; set; } = new();
    public List<LocalAudioTrack> Tracks { get; set; } = new();
}

/// <summary>
/// Native C# local PC audio player (MP3, FLAC, WAV, M4A, AAC, OGG, WMA, OPUS)
/// powered by Windows.Media.Playback.MediaPlayer. Keeps playing smoothly even when
/// LumeStation's WebView2 hibernates during gameplay (~2 MB RAM, 0% WebView dependency).
/// </summary>
public sealed class LocalAudioPlayerService : IDisposable
{
    private static readonly HashSet<string> SupportedExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".wma", ".opus"
    };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly SettingsStore _store;
    private readonly MediaPlayer _player = new();
    private readonly object _lock = new();
    private readonly Random _rng = new();
    private readonly System.Threading.Timer _posTimer;

    private LocalAudioConfig _cfg = new();
    private List<LocalAudioTrack> _tracks = new();
    private int _currentIndex = -1;
    private bool _isPlaying;
    private bool _isMuted;
    private int _volumePct = 85;
    private double _lastPosSec;
    private double _lastDurSec;
    private bool _disposed;

    public event Action<LocalAudioSnapshot>? OnStateChanged;
    public event Action<MediaSessionSnapshot>? OnMediaSnapshotChanged;

    public bool IsActivePlayback => _currentIndex >= 0 && _currentIndex < _tracks.Count && (_isPlaying || _lastPosSec > 0);
    public bool IsPlaying => _isPlaying;

    public LocalAudioPlayerService(SettingsStore store)
    {
        _store = store;
        _player.AutoPlay = true;
        _player.AudioCategory = MediaPlayerAudioCategory.Media;
        _player.MediaEnded += OnMediaEnded;
        _player.CurrentStateChanged += OnCurrentStateChanged;
        _player.MediaOpened += OnMediaOpened;
        _player.MediaFailed += OnMediaFailed;

        LoadConfigAndScan();

        _posTimer = new System.Threading.Timer(_ => PollPlaybackPosition(), null, 1000, 1000);
    }

    public void ReloadProfile()
    {
        StopInternal(resetIndex: true);
        LoadConfigAndScan();
        EmitChanged();
    }

    private void LoadConfigAndScan()
    {
        lock (_lock)
        {
            _cfg = new LocalAudioConfig();
            try
            {
                if (File.Exists(_store.LocalAudioConfigPath))
                {
                    var json = File.ReadAllText(_store.LocalAudioConfigPath);
                    _cfg = JsonSerializer.Deserialize<LocalAudioConfig>(json, JsonOpts) ?? new LocalAudioConfig();
                }
            }
            catch { }

            _volumePct = Math.Clamp(_cfg.VolumePercent, 0, 100);
            _player.Volume = _volumePct / 100.0;
            RebuildTrackListLocked();

            if (!string.IsNullOrWhiteSpace(_cfg.LastTrackId))
            {
                var idx = _tracks.FindIndex(t => t.Id == _cfg.LastTrackId);
                if (idx >= 0) _currentIndex = idx;
            }
        }
    }

    private void SaveConfigLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_store.LocalAudioConfigPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            _cfg.VolumePercent = _volumePct;
            File.WriteAllText(_store.LocalAudioConfigPath, JsonSerializer.Serialize(_cfg, JsonOpts));
        }
        catch { }
    }

    private void RebuildTrackListLocked()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<LocalAudioTrack>();

        foreach (var folder in _cfg.Folders.ToList())
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories))
                {
                    var ext = Path.GetExtension(file);
                    if (!SupportedExts.Contains(ext)) continue;
                    if (!seen.Add(file)) continue;
                    list.Add(BuildTrackEntry(file, folder));
                    if (list.Count >= 2500) break;
                }
            }
            catch { }
        }

        foreach (var file in _cfg.ExtraFiles.ToList())
        {
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) continue;
            var ext = Path.GetExtension(file);
            if (!SupportedExts.Contains(ext)) continue;
            if (!seen.Add(file)) continue;
            list.Add(BuildTrackEntry(file, Path.GetDirectoryName(file) ?? ""));
        }

        list.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase));
        _tracks = list;

        if (_currentIndex >= _tracks.Count)
            _currentIndex = _tracks.Count > 0 ? 0 : -1;
    }

    private static LocalAudioTrack BuildTrackEntry(string filePath, string rootFolder)
    {
        var fileName = Path.GetFileNameWithoutExtension(filePath);
        string title = fileName;
        string artist = "";
        var sepIdx = fileName.IndexOf(" - ", StringComparison.Ordinal);
        if (sepIdx > 1 && sepIdx < fileName.Length - 3)
        {
            artist = fileName[..sepIdx].Trim();
            title = fileName[(sepIdx + 3)..].Trim();
            // Strip leading track numbers like "01. " or "01 - "
            if (artist.Length <= 3 && artist.All(char.IsDigit))
            {
                artist = "";
                var sep2 = title.IndexOf(" - ", StringComparison.Ordinal);
                if (sep2 > 1 && sep2 < title.Length - 3)
                {
                    artist = title[..sep2].Trim();
                    title = title[(sep2 + 3)..].Trim();
                }
            }
        }

        long size = 0;
        try { size = new FileInfo(filePath).Length; } catch { }

        return new LocalAudioTrack
        {
            Id = MakeId(filePath),
            Path = filePath,
            Title = string.IsNullOrWhiteSpace(title) ? fileName : title,
            Artist = artist,
            Album = Path.GetFileName(Path.GetDirectoryName(filePath) ?? "") ?? "",
            Folder = rootFolder,
            Extension = Path.GetExtension(filePath).TrimStart('.').ToUpperInvariant(),
            SizeBytes = size
        };
    }

    private static string MakeId(string path)
    {
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant()));
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }

    public LocalAudioSnapshot AddFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return GetSnapshot();

        lock (_lock)
        {
            var norm = folderPath.TrimEnd('\\');
            if (!_cfg.Folders.Any(f => string.Equals(f, norm, StringComparison.OrdinalIgnoreCase)))
                _cfg.Folders.Add(norm);
            RebuildTrackListLocked();
            SaveConfigLocked();
        }
        EmitChanged();
        return GetSnapshot();
    }

    public LocalAudioSnapshot RemoveFolder(string folderPath)
    {
        lock (_lock)
        {
            _cfg.Folders.RemoveAll(f => string.Equals(f, folderPath, StringComparison.OrdinalIgnoreCase));
            RebuildTrackListLocked();
            SaveConfigLocked();
        }
        EmitChanged();
        return GetSnapshot();
    }

    public LocalAudioSnapshot AddFiles(IEnumerable<string> files)
    {
        lock (_lock)
        {
            foreach (var f in files)
            {
                if (string.IsNullOrWhiteSpace(f) || !File.Exists(f)) continue;
                if (!SupportedExts.Contains(Path.GetExtension(f))) continue;
                if (!_cfg.ExtraFiles.Any(x => string.Equals(x, f, StringComparison.OrdinalIgnoreCase)))
                    _cfg.ExtraFiles.Add(f);
            }
            RebuildTrackListLocked();
            SaveConfigLocked();
        }
        EmitChanged();
        return GetSnapshot();
    }

    public LocalAudioSnapshot ClearAll()
    {
        StopInternal(resetIndex: true);
        lock (_lock)
        {
            _cfg.Folders.Clear();
            _cfg.ExtraFiles.Clear();
            _cfg.LastTrackId = null;
            _tracks.Clear();
            SaveConfigLocked();
        }
        EmitChanged();
        return GetSnapshot();
    }

    public LocalAudioSnapshot PlayById(string trackId)
    {
        int idx;
        lock (_lock)
        {
            idx = _tracks.FindIndex(t => t.Id == trackId);
        }
        if (idx >= 0) PlayIndex(idx);
        return GetSnapshot();
    }

    public void PlayIndex(int idx)
    {
        LocalAudioTrack? track = null;
        lock (_lock)
        {
            if (_tracks.Count == 0) return;
            if (idx < 0) idx = _tracks.Count - 1;
            if (idx >= _tracks.Count) idx = 0;
            _currentIndex = idx;
            track = _tracks[idx];
            _cfg.LastTrackId = track.Id;
            SaveConfigLocked();
        }

        if (track == null || !File.Exists(track.Path)) return;

        try
        {
            _lastPosSec = 0;
            _lastDurSec = track.DurationSec;
            var uri = new Uri(track.Path);
            _player.Source = MediaSource.CreateFromUri(uri);
            _player.Volume = _isMuted ? 0 : (_volumePct / 100.0);
            _player.Play();
            _isPlaying = true;
            _ = EnrichMetadataAsync(track);
            EmitChanged();
        }
        catch { }
    }

    private async Task EnrichMetadataAsync(LocalAudioTrack track)
    {
        try
        {
            var sf = await StorageFile.GetFileFromPathAsync(track.Path);
            var mp = await sf.Properties.GetMusicPropertiesAsync();
            if (mp == null) return;
            bool changed = false;
            lock (_lock)
            {
                if (!string.IsNullOrWhiteSpace(mp.Title) && mp.Title != track.Title) { track.Title = mp.Title.Trim(); changed = true; }
                if (!string.IsNullOrWhiteSpace(mp.Artist) && mp.Artist != track.Artist) { track.Artist = mp.Artist.Trim(); changed = true; }
                if (!string.IsNullOrWhiteSpace(mp.Album) && mp.Album != track.Album) { track.Album = mp.Album.Trim(); changed = true; }
                if (mp.Duration.TotalSeconds > 0 && Math.Abs(mp.Duration.TotalSeconds - track.DurationSec) > 0.5)
                {
                    track.DurationSec = Math.Round(mp.Duration.TotalSeconds, 1);
                    changed = true;
                }
            }
            if (changed) EmitChanged();
        }
        catch { }
    }

    public LocalAudioSnapshot TogglePlayPause()
    {
        lock (_lock)
        {
            if (_tracks.Count == 0) return GetSnapshot();
            if (_currentIndex < 0)
            {
                PlayIndex(0);
                return GetSnapshot();
            }
        }

        try
        {
            var st = _player.PlaybackSession.PlaybackState;
            if (st == MediaPlaybackState.Playing)
            {
                _player.Pause();
                _isPlaying = false;
            }
            else if (st == MediaPlaybackState.Paused)
            {
                _player.Play();
                _isPlaying = true;
            }
            else
            {
                PlayIndex(_currentIndex);
                return GetSnapshot();
            }
        }
        catch
        {
            PlayIndex(_currentIndex);
            return GetSnapshot();
        }

        EmitChanged();
        return GetSnapshot();
    }

    public LocalAudioSnapshot Next(bool fromAutoEnd = false)
    {
        int nextIdx = -1;
        lock (_lock)
        {
            if (_tracks.Count == 0) return GetSnapshot();
            if (fromAutoEnd && _cfg.RepeatMode == "one")
            {
                nextIdx = _currentIndex >= 0 ? _currentIndex : 0;
            }
            else if (_cfg.Shuffle && _tracks.Count > 1)
            {
                do { nextIdx = _rng.Next(0, _tracks.Count); } while (nextIdx == _currentIndex);
            }
            else
            {
                nextIdx = _currentIndex + 1;
                if (nextIdx >= _tracks.Count)
                {
                    if (fromAutoEnd && _cfg.RepeatMode == "off")
                    {
                        _isPlaying = false;
                        EmitChanged();
                        return GetSnapshot();
                    }
                    nextIdx = 0;
                }
            }
        }
        if (nextIdx >= 0) PlayIndex(nextIdx);
        return GetSnapshot();
    }

    public LocalAudioSnapshot Prev()
    {
        try
        {
            if (_player.PlaybackSession.Position.TotalSeconds > 4)
            {
                Seek(0);
                return GetSnapshot();
            }
        }
        catch { }

        int prevIdx;
        lock (_lock)
        {
            if (_tracks.Count == 0) return GetSnapshot();
            prevIdx = _currentIndex - 1;
            if (prevIdx < 0) prevIdx = _tracks.Count - 1;
        }
        PlayIndex(prevIdx);
        return GetSnapshot();
    }

    public LocalAudioSnapshot Seek(double seconds)
    {
        try
        {
            var dur = _player.PlaybackSession.NaturalDuration.TotalSeconds;
            if (dur > 0)
            {
                var clamped = Math.Clamp(seconds, 0, dur);
                _player.PlaybackSession.Position = TimeSpan.FromSeconds(clamped);
                _lastPosSec = clamped;
                EmitChanged();
            }
        }
        catch { }
        return GetSnapshot();
    }

    public LocalAudioSnapshot SetVolume(int percent)
    {
        _volumePct = Math.Clamp(percent, 0, 100);
        if (_volumePct > 0) _isMuted = false;
        try { _player.Volume = _isMuted ? 0 : (_volumePct / 100.0); } catch { }
        lock (_lock) { SaveConfigLocked(); }
        EmitChanged();
        return GetSnapshot();
    }

    public LocalAudioSnapshot ToggleMute()
    {
        _isMuted = !_isMuted;
        try { _player.Volume = _isMuted ? 0 : (_volumePct / 100.0); } catch { }
        EmitChanged();
        return GetSnapshot();
    }

    public LocalAudioSnapshot ToggleShuffle()
    {
        lock (_lock)
        {
            _cfg.Shuffle = !_cfg.Shuffle;
            SaveConfigLocked();
        }
        EmitChanged();
        return GetSnapshot();
    }

    public LocalAudioSnapshot CycleRepeat()
    {
        lock (_lock)
        {
            _cfg.RepeatMode = _cfg.RepeatMode switch
            {
                "off" => "all",
                "all" => "one",
                _ => "off"
            };
            SaveConfigLocked();
        }
        EmitChanged();
        return GetSnapshot();
    }

    public LocalAudioSnapshot Stop()
    {
        StopInternal(resetIndex: false);
        EmitChanged();
        return GetSnapshot();
    }

    private void StopInternal(bool resetIndex)
    {
        try
        {
            _player.Pause();
            _player.Source = null;
        }
        catch { }
        _isPlaying = false;
        _lastPosSec = 0;
        if (resetIndex) _currentIndex = -1;
    }

    private void OnMediaOpened(MediaPlayer sender, object args)
    {
        try
        {
            var dur = sender.PlaybackSession.NaturalDuration.TotalSeconds;
            if (dur > 0 && !double.IsNaN(dur) && !double.IsInfinity(dur))
            {
                _lastDurSec = Math.Round(dur, 1);
                lock (_lock)
                {
                    if (_currentIndex >= 0 && _currentIndex < _tracks.Count)
                        _tracks[_currentIndex].DurationSec = _lastDurSec;
                }
                EmitChanged();
            }
        }
        catch { }
    }

    private void OnCurrentStateChanged(MediaPlayer sender, object args)
    {
        try
        {
            var playing = sender.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
            if (playing != _isPlaying)
            {
                _isPlaying = playing;
                EmitChanged();
            }
        }
        catch { }
    }

    private void OnMediaEnded(MediaPlayer sender, object args)
    {
        _ = Task.Run(() => Next(fromAutoEnd: true));
    }

    private void OnMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        _isPlaying = false;
        EmitChanged();
    }

    private void PollPlaybackPosition()
    {
        if (_disposed || !_isPlaying) return;
        try
        {
            var pos = _player.PlaybackSession.Position.TotalSeconds;
            var dur = _player.PlaybackSession.NaturalDuration.TotalSeconds;
            if (!double.IsNaN(pos) && !double.IsInfinity(pos))
                _lastPosSec = Math.Round(pos, 1);
            if (dur > 0 && !double.IsNaN(dur) && !double.IsInfinity(dur))
                _lastDurSec = Math.Round(dur, 1);
            EmitChanged();
        }
        catch { }
    }

    public LocalAudioSnapshot GetSnapshot()
    {
        lock (_lock)
        {
            var cur = (_currentIndex >= 0 && _currentIndex < _tracks.Count) ? _tracks[_currentIndex] : null;
            return new LocalAudioSnapshot
            {
                HasTrack = cur != null,
                IsPlaying = _isPlaying,
                CurrentTrackId = cur?.Id ?? "",
                CurrentIndex = _currentIndex,
                Title = cur?.Title ?? "",
                Artist = cur?.Artist ?? "",
                Album = cur?.Album ?? "",
                PositionSec = _lastPosSec,
                DurationSec = _lastDurSec > 0 ? _lastDurSec : (cur?.DurationSec ?? 0),
                VolumePercent = _volumePct,
                IsMuted = _isMuted,
                Shuffle = _cfg.Shuffle,
                RepeatMode = _cfg.RepeatMode,
                Folders = new List<string>(_cfg.Folders),
                Tracks = new List<LocalAudioTrack>(_tracks)
            };
        }
    }

    public MediaSessionSnapshot ToMediaSessionSnapshot()
    {
        var s = GetSnapshot();
        return new MediaSessionSnapshot
        {
            HasSession = s.HasTrack && (s.IsPlaying || s.PositionSec > 0),
            IsPlaying = s.IsPlaying,
            Title = string.IsNullOrWhiteSpace(s.Title) ? "MP3 PC" : s.Title,
            Artist = string.IsNullOrWhiteSpace(s.Artist) ? (string.IsNullOrWhiteSpace(s.Album) ? "Biblioteca Local" : s.Album) : s.Artist,
            Album = s.Album,
            SourceAppId = "lumestation.local.audio",
            SourceName = "MP3 PC",
            SourceKind = "local",
            ThumbnailDataUrl = null,
            SessionCount = 1,
            PositionSec = s.PositionSec,
            DurationSec = s.DurationSec,
            CanSeek = s.DurationSec > 1,
            VolumePercent = s.VolumePercent,
            IsMuted = s.IsMuted
        };
    }

    private void EmitChanged()
    {
        if (_disposed) return;
        var snap = GetSnapshot();
        OnStateChanged?.Invoke(snap);
        if (IsActivePlayback)
            OnMediaSnapshotChanged?.Invoke(ToMediaSessionSnapshot());
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _posTimer.Dispose();
        try
        {
            _player.Pause();
            _player.Dispose();
        }
        catch { }
    }
}
