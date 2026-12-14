using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace LumeConsole.Services;

/// <summary>
/// Captures Windows System Audio natively via WASAPI Loopback (IMMDeviceEnumerator -> IAudioClient -> IAudioCaptureClient)
/// with zero third-party drivers (no Stereo Mix or VB-Cable required) and streams continuous 32-bit float stereo PCM
/// over a local Windows Named Pipe so FFmpeg can mix System Audio + Microphone with independent volume controls.
/// </summary>
public sealed class WasapiLoopbackCapture : IDisposable
{
    private const uint CLSCTX_ALL = 23;
    private const int AUDCLNT_SHAREMODE_SHARED = 0;
    private const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    private const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uMilliseconds);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uMilliseconds);

    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    private static readonly Guid IID_IAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
        int GetBufferSize(out uint pNumBufferFrames);
        int GetStreamLatency(out long phnsLatency);
        int GetCurrentPadding(out uint pNumPaddingFrames);
        int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
        int GetMixFormat(out IntPtr ppDeviceFormat);
        int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
        int Start();
        int Stop();
        int Reset();
        int SetEventHandle(IntPtr eventHandle);
        int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
        int ReleaseBuffer(uint numFramesRead);
        int GetNextPacketSize(out uint pNumFramesInNextPacket);
    }

    [StructLayout(LayoutKind.Sequential)]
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

    public string PipeName { get; }
    public string PipePath => $@"\\.\pipe\{PipeName}";
    public int SampleRate { get; private set; } = 48000;
    public int Channels { get; } = 2; // Always outputs clean 32-bit float stereo (f32le)
    public string? LastError { get; private set; }

    private CancellationTokenSource? _cts;
    private Thread? _worker;
    private volatile bool _disposed;

    public WasapiLoopbackCapture()
    {
        PipeName = $"lume_sysaudio_{Guid.NewGuid():N}";
    }

    /// <summary>
    /// Probes the default playback endpoint's sample rate and starts the background WASAPI loopback -> NamedPipe pump.
    /// </summary>
    public bool Start()
    {
        try
        {
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _cts = new CancellationTokenSource();
            var token = _cts.Token;

            _worker = new Thread(() =>
            {
                RunLoop(ready, token);
            })
            {
                IsBackground = true,
                Name = "LumeWasapiLoopback",
                Priority = ThreadPriority.AboveNormal
            };
            _worker.SetApartmentState(ApartmentState.MTA);
            _worker.Start();

            return ready.Task.Wait(2500) && ready.Task.Result;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    private void RunLoop(TaskCompletionSource<bool> ready, CancellationToken ct)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        IntPtr mixFormatPtr = IntPtr.Zero;
        NamedPipeServerStream? pipe = null;

        try
        {
            var enumType = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
            if (enumType == null) { ready.TrySetResult(false); return; }
            enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(enumType)!;

            // eRender (0), eConsole (0) -> default speaker/headset playback device
            if (enumerator.GetDefaultAudioEndpoint(0, 0, out device) != 0 || device == null)
            {
                ready.TrySetResult(false);
                return;
            }

            Guid iidClient = IID_IAudioClient;
            if (device.Activate(ref iidClient, CLSCTX_ALL, IntPtr.Zero, out var clientObj) != 0)
            {
                ready.TrySetResult(false);
                return;
            }
            client = (IAudioClient)clientObj;

            if (client.GetMixFormat(out mixFormatPtr) != 0 || mixFormatPtr == IntPtr.Zero)
            {
                ready.TrySetResult(false);
                return;
            }

            var wf = Marshal.PtrToStructure<WAVEFORMATEX>(mixFormatPtr);
            int srcRate = wf.nSamplesPerSec > 0 ? (int)wf.nSamplesPerSec : 48000;
            int srcChannels = Math.Max(1, (int)wf.nChannels);
            int srcBits = wf.wBitsPerSample > 0 ? wf.wBitsPerSample : 32;
            SampleRate = srcRate;

            // 100ms buffer in 100-nanosecond units
            long bufferDuration = 1_000_000;
            if (client.Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK, bufferDuration, 0, mixFormatPtr, IntPtr.Zero) != 0)
            {
                ready.TrySetResult(false);
                return;
            }

            Guid iidCap = IID_IAudioCaptureClient;
            if (client.GetService(ref iidCap, out var capObj) != 0)
            {
                ready.TrySetResult(false);
                return;
            }
            capture = (IAudioCaptureClient)capObj;

            pipe = new NamedPipeServerStream(
                PipeName,
                PipeDirection.Out,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                0,
                65536);

            if (client.Start() != 0)
            {
                ready.TrySetResult(false);
                return;
            }

            ready.TrySetResult(true);

            // Wait for FFmpeg to connect to the named pipe (up to 8s)
            var waitTask = pipe.WaitForConnectionAsync(ct);
            if (!waitTask.Wait(8000, ct)) return;

            int bytesPerOutFrame = Channels * 4; // 2ch * float32 = 8 bytes/frame
            var silenceChunk = new byte[(srcRate / 10) * bytesPerOutFrame]; // up to 100ms silence buffer
            var outBuf = new byte[Math.Max(silenceChunk.Length, 32768)];
            bool timerOwned = false;
            try { timerOwned = timeBeginPeriod(1) == 0; } catch { }
            var sw = Stopwatch.StartNew();
            long framesWritten = 0;

            try
            {
                while (!ct.IsCancellationRequested && pipe.IsConnected)
                {
                    bool gotPacket = false;
                    while (!ct.IsCancellationRequested)
                    {
                        if (capture.GetNextPacketSize(out uint packetFrames) != 0 || packetFrames == 0)
                            break;

                        if (capture.GetBuffer(out IntPtr dataPtr, out uint framesToRead, out uint flags, out _, out _) != 0)
                            break;

                        try
                        {
                            gotPacket = true;
                            int needBytes = (int)framesToRead * bytesPerOutFrame;
                            if (outBuf.Length < needBytes) outBuf = new byte[needBytes];

                            if ((flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0 || dataPtr == IntPtr.Zero)
                            {
                                Array.Clear(outBuf, 0, needBytes);
                            }
                            else
                            {
                                ConvertToStereoFloat32(dataPtr, (int)framesToRead, srcChannels, srcBits, outBuf);
                            }

                            pipe.Write(outBuf, 0, needBytes);
                            framesWritten += framesToRead;
                        }
                        finally
                        {
                            capture.ReleaseBuffer(framesToRead);
                        }
                    }

                    // Keep EXACT 1.000x real-time pacing even during silence (never under-run FFmpeg's filtergraph!)
                    long expectedFrames = (long)(sw.Elapsed.TotalSeconds * srcRate);
                    if (gotPacket)
                    {
                        // If hardware audio clock runs slightly ahead of wallclock, keep reference tight without drifting
                        if (framesWritten > expectedFrames + (srcRate / 5))
                        {
                            sw.Restart();
                            framesWritten = 0;
                        }
                    }
                    else
                    {
                        long deficit = expectedFrames - framesWritten;
                        if (deficit >= (srcRate / 100)) // >= 10ms
                        {
                            int padFrames = (int)Math.Min(deficit, srcRate / 10); // up to 100ms catch-up -> guaranteed 1.000x speed!
                            int padBytes = padFrames * bytesPerOutFrame;
                            if (silenceChunk.Length < padBytes) silenceChunk = new byte[padBytes];
                            pipe.Write(silenceChunk, 0, padBytes);
                            framesWritten += padFrames;
                        }
                        else
                        {
                            Thread.Sleep(4);
                        }
                    }
                }
            }
            finally
            {
                if (timerOwned) { try { timeEndPeriod(1); } catch { } }
            }
        }
        catch (Exception ex) { LastError = ex.Message; }
        finally
        {
            ready.TrySetResult(false);
            try { client?.Stop(); } catch { }
            try { pipe?.Dispose(); } catch { }
            if (mixFormatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFormatPtr);
            if (capture != null) try { Marshal.ReleaseComObject(capture); } catch { }
            if (client != null) try { Marshal.ReleaseComObject(client); } catch { }
            if (device != null) try { Marshal.ReleaseComObject(device); } catch { }
            if (enumerator != null) try { Marshal.ReleaseComObject(enumerator); } catch { }
        }
    }

    private static void ConvertToStereoFloat32(IntPtr srcPtr, int frames, int srcCh, int srcBits, byte[] dstBytes)
    {
        if (srcBits == 32 && srcCh == 2)
        {
            Marshal.Copy(srcPtr, dstBytes, 0, frames * 8);
            return;
        }

        if (srcBits == 32)
        {
            var src = new float[frames * srcCh];
            Marshal.Copy(srcPtr, src, 0, src.Length);
            var stereo = new float[frames * 2];
            if (srcCh == 1)
            {
                for (int i = 0; i < frames; i++)
                {
                    stereo[i * 2] = src[i];
                    stereo[i * 2 + 1] = src[i];
                }
            }
            else
            {
                for (int i = 0; i < frames; i++)
                {
                    int off = i * srcCh;
                    float c = srcCh >= 3 ? src[off + 2] * 0.707f : 0f;
                    stereo[i * 2] = Math.Clamp(src[off] + c, -1f, 1f);
                    stereo[i * 2 + 1] = Math.Clamp(src[off + 1] + c, -1f, 1f);
                }
            }
            Buffer.BlockCopy(stereo, 0, dstBytes, 0, frames * 8);
            return;
        }

        if (srcBits == 16)
        {
            var src = new short[frames * srcCh];
            Marshal.Copy(srcPtr, src, 0, src.Length);
            var stereo = new float[frames * 2];
            const float inv = 1f / 32768f;
            for (int i = 0; i < frames; i++)
            {
                int off = i * srcCh;
                float l = src[off] * inv;
                float r = srcCh >= 2 ? src[off + 1] * inv : l;
                stereo[i * 2] = l;
                stereo[i * 2 + 1] = r;
            }
            Buffer.BlockCopy(stereo, 0, dstBytes, 0, frames * 8);
            return;
        }

        Array.Clear(dstBytes, 0, frames * 8);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts?.Cancel(); } catch { }
        try { _worker?.Join(600); } catch { }
        try { _cts?.Dispose(); } catch { }
    }
}
