using System.Runtime.InteropServices;
using OtomoEQ.Core;

namespace OtomoEQ;

/// <summary>
/// Records what the PC plays on the default output, the way Windows offers it to any program.
/// It never touches the game, and the sound stays in memory.
/// </summary>
sealed class LoopbackRecorder
{
    volatile bool _stop;
    /// <summary>Loudest sample lately, 0 to 1.</summary>
    public volatile float Level;

    /// <summary>Ends Record early; it returns what it has.</summary>
    public void Stop() => _stop = true;

    /// <summary>Returns stereo samples at SoundMatch.Rate. Blocks, so call it off the UI thread.</summary>
    public float[] Record(TimeSpan longest)
    {
        var devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        Check(devices.GetDefaultAudioEndpoint(0, 0, out var device));
        var iid = typeof(IAudioClient).GUID;
        Check(device.Activate(ref iid, 23, 0, out var o));
        var client = (IAudioClient)o;
        // 32-bit float stereo; Windows converts from whatever the device uses.
        var format = new WAVEFORMATEX { Tag = 3, Channels = 2, Rate = SoundMatch.Rate, BytesPerSecond = SoundMatch.Rate * 8, Align = 8, Bits = 32 };
        const int loopback = 0x20000, convert = unchecked((int)0x80000000) | 0x08000000;
        Guid none = Guid.Empty;
        Check(client.Initialize(0, loopback | convert, 5_000_000, 0, ref format, ref none));
        var cid = typeof(IAudioCaptureClient).GUID;
        Check(client.GetService(ref cid, out o));
        var capture = (IAudioCaptureClient)o;
        var samples = new List<float>(SoundMatch.Rate * 2 * (int)longest.TotalSeconds);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Check(client.Start());
        try
        {
            while (!_stop && clock.Elapsed < longest)
            {
                Thread.Sleep(10);
                float peak = 0;
                while (true)
                {
                    Check(capture.GetNextPacketSize(out uint ready));
                    if (ready == 0) break;
                    Check(capture.GetBuffer(out nint data, out uint frames, out uint flags, out _, out _));
                    var packet = new float[frames * 2];
                    if ((flags & 2) == 0) Marshal.Copy(data, packet, 0, packet.Length); // 2 = silent
                    Check(capture.ReleaseBuffer(frames));
                    samples.AddRange(packet);
                    foreach (float s in packet) peak = Math.Max(peak, Math.Abs(s));
                }
                Level = Math.Max(peak, Level * 0.9f);
            }
        }
        finally
        {
            client.Stop();
            Marshal.FinalReleaseComObject(capture);
            Marshal.FinalReleaseComObject(client);
        }
        return [.. samples];
    }

    static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct WAVEFORMATEX { public short Tag, Channels; public int Rate, BytesPerSecond; public short Align, Bits, Extra; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator { [PreserveSig] int EnumAudioEndpoints(int flow, int state, out nint list); [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice { [PreserveSig] int Activate(ref Guid iid, int context, nint args, [MarshalAs(UnmanagedType.IUnknown)] out object client); }
    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        [PreserveSig] int Initialize(int mode, int flags, long duration, long period, ref WAVEFORMATEX format, ref Guid session);
        [PreserveSig] int GetBufferSize(out uint frames); [PreserveSig] int GetStreamLatency(out long latency); [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int mode, nint format, out nint closest); [PreserveSig] int GetMixFormat(out nint format); [PreserveSig] int GetDevicePeriod(out long normal, out long minimum);
        [PreserveSig] int Start(); [PreserveSig] int Stop(); [PreserveSig] int Reset(); [PreserveSig] int SetEventHandle(nint handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }
    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient { [PreserveSig] int GetBuffer(out nint data, out uint frames, out uint flags, out ulong position, out ulong time); [PreserveSig] int ReleaseBuffer(uint frames); [PreserveSig] int GetNextPacketSize(out uint frames); }
}
