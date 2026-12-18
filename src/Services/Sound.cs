using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Dsp;
using NAudio.Wave;

namespace DynamicNotch;

internal sealed class Analyzer
{
    const int Size = 1024;
    readonly Complex[] fft = new Complex[Size];
    readonly float[] window = Enumerable.Range(0, Size).Select(i => (float)FastFourierTransform.HannWindow(i, Size)).ToArray();
    readonly int[] boundaries = [40, 125, 280, 620, 1300, 2800, 6000, 15500];
    int at;
    long written, lastSignal;
    public Action? Started;
    public bool Audible => Environment.TickCount64 - Interlocked.Read(ref lastSignal) < 220;
    public readonly float[] Bars = new float[7];
    public bool Fresh => Environment.TickCount64 - Interlocked.Read(ref written) < 170;
    public void Process(ReadOnlySpan<byte> raw, int rate, int channels, int bits, bool floating)
    {
        int bytes = bits / 8, stride = channels * bytes;
        if (stride == 0) return;
        for (int p = 0; p + stride <= raw.Length; p += stride)
        {
            float sample = 0;
            for (int i = p; i < p + stride; i += bytes)
            {
                sample += bits switch
                {
                    32 when floating => BitConverter.ToSingle(raw[i..]),
                    32 => BitConverter.ToInt32(raw[i..]) / 2147483648f,
                    24 => ((raw[i] << 8) | (raw[i + 1] << 16) | (raw[i + 2] << 24)) / 2147483648f,
                    16 => BitConverter.ToInt16(raw[i..]) / 32768f,
                    _ => 0f
                };
            }
            fft[at].X = sample / channels * window[at]; fft[at].Y = 0;
            if (++at < Size) continue;
            at = 0;
            FastFourierTransform.FFT(true, 10, fft);
            int k = 1;
            bool signal = false;
            for (int band = 0; band < 7; band++)
            {
                double power = 0;
                for (; k < Size / 2 && (k * rate / Size < boundaries[band + 1] || k == band + 1); k++)
                    power += fft[k].X * fft[k].X + fft[k].Y * fft[k].Y;
                double db = 10 * Math.Log10(power + 1e-12);
                Bars[band] = double.IsFinite(db) ? (float)Math.Clamp((db + 70 + band * 1.6) / 55, 0, 1) : 0;
                signal |= Bars[band] > .005f;
            }
            long now = Environment.TickCount64;
            Interlocked.Exchange(ref written, now);
            if (signal && now - Interlocked.Exchange(ref lastSignal, now) > 175) Started?.Invoke();
        }
    }
}

internal sealed class Loopback : WasapiCapture
{
    public Loopback(MMDevice output) : base(output, true, 40) { }
    protected override AudioClientStreamFlags GetAudioClientStreamFlags() => base.GetAudioClientStreamFlags() | AudioClientStreamFlags.Loopback;
}

internal sealed class Sound : IMMNotificationClient, IAudioSessionEventsHandler, IDisposable
{
    readonly MMDeviceEnumerator devices = new();
    readonly List<AudioSessionControl> sessions = [];
    readonly Timer reset, rescans;
    MMDevice? output, input;
    Loopback? capture;
    bool wantCapture, disposed;
    public Analyzer Analysis { get; private set; } = new();
    public bool Muted, MicMuted, MicActive;
    public float Volume;
    public bool Available => output != null;
    public bool HasMic => input != null;
    public bool Capturing => capture != null;
    public event Action<string>? Changed;
    public event Action? Signal;
    public void Reconnect() => reset.Restart();
    public Sound()
    {
        reset = Pulse(420, Connect, true);
        rescans = Pulse(200, Scan, true);
        Safely(() => devices.RegisterEndpointNotificationCallback(this));
        Connect();
    }
    void Connect()
    {
        if (disposed) return;
        string? old = null;
        Safely(() => old = output?.ID);
        Release();
        Safely(() =>
        {
            if (!devices.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return;
            output = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            Volume = output.AudioEndpointVolume.MasterVolumeLevelScalar;
            Muted = output.AudioEndpointVolume.Mute;
            output.AudioEndpointVolume.OnVolumeNotification += OutChange;
            if (old != output.ID) Changed?.Invoke(output.FriendlyName);
            Listen(wantCapture);
        });
        Safely(() =>
        {
            if (!devices.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia)) return;
            input = devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
            MicMuted = input.AudioEndpointVolume.Mute;
            input.AudioEndpointVolume.OnVolumeNotification += InChange;
            input.AudioSessionManager.OnSessionCreated += Created;
            Scan();
        });
        Changed?.Invoke("");
    }
    public void Set(double volume) => Safely(() =>
    {
        if (output == null) return;
        if (Muted) output.AudioEndpointVolume.Mute = false;
        output.AudioEndpointVolume.MasterVolumeLevelScalar = (float)Math.Clamp(volume, 0, 1);
    });
    public void Mute() => Safely(() => { if (output != null) output.AudioEndpointVolume.Mute = !Muted; });
    public void ToggleMic() => Safely(() => { if (input != null) input.AudioEndpointVolume.Mute = !MicMuted; });
    void OutChange(AudioVolumeNotificationData data) => Post(() =>
    {
        if (disposed || (Muted == data.Muted && Math.Abs(Volume - data.MasterVolume) < .0001)) return;
        Muted = data.Muted; Volume = data.MasterVolume; Changed?.Invoke("volume");
    });
    void InChange(AudioVolumeNotificationData data) => Post(() =>
    {
        if (disposed || MicMuted == data.Muted) return;
        MicMuted = data.Muted; Changed?.Invoke("mic");
    });
    void Created(object sender, IAudioSessionControl session) => Post(() => { if (!disposed) rescans.Restart(); });
    void ClearSessions()
    {
        foreach (var s in sessions)
        {
            Safely(() => s.UnRegisterEventClient(this));
            Safely(s.Dispose);
        }
        sessions.Clear();
    }
    void Scan()
    {
        if (input == null || disposed) return;
        ClearSessions();
        var m = input.AudioSessionManager;
        m.RefreshSessions();
        var all = m.Sessions;
        for (int i = 0; i < all.Count; i++)
        {
            var s = all[i]; sessions.Add(s);
            Safely(() => s.RegisterEventClient(this));
        }
        CheckMic();
    }
    void CheckMic()
    {
        if (disposed) return;
        bool active = sessions.Any(s => s.State == AudioSessionState.AudioSessionStateActive);
        if (active != MicActive) { MicActive = active; Changed?.Invoke("recording"); }
    }
    public void Listen(bool on)
    {
        wantCapture = on;
        if (!on || output == null || disposed)
        {
            if (capture != null)
            {
                var old = capture;
                capture = null;
                Safely(old.StopRecording);
                Safely(old.Dispose);
            }
            return;
        }
        if (capture != null) return;
        try
        {
            var c = new Loopback(output);
            capture = c;
            var a = Analysis = new Analyzer { Started = () => Post(() => Signal?.Invoke()) };
            var f = c.WaveFormat;
            bool floating = f.Encoding == WaveFormatEncoding.IeeeFloat || f is WaveFormatExtensible ext && ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71");
            c.DataAvailable += (_, e) => a.Process(e.Buffer.AsSpan(0, e.BytesRecorded), f.SampleRate, f.Channels, f.BitsPerSample, floating);
            c.RecordingStopped += (_, args) => Post(() =>
            {
                if (c != capture) return;
                capture = null; Safely(c.Dispose);
                if (args.Exception != null) Issue(args.Exception);
                Changed?.Invoke("stopped");
            });
            c.StartRecording();
        }
        catch (Exception e) { Issue(e); var failed = capture; capture = null; if (failed != null) Safely(failed.Dispose); }
    }
    void Release()
    {
        bool resume = wantCapture; Listen(false); wantCapture = resume;
        ClearSessions(); MicActive = false;
        if (input != null)
        {
            Safely(() => input.AudioSessionManager.OnSessionCreated -= Created);
            Safely(() => input.AudioEndpointVolume.OnVolumeNotification -= InChange);
            Safely(input.Dispose); input = null;
        }
        if (output != null)
        {
            Safely(() => output.AudioEndpointVolume.OnVolumeNotification -= OutChange);
            Safely(output.Dispose); output = null;
        }
    }
    public void Dispose()
    {
        disposed = true; reset.Stop(); rescans.Stop();
        Safely(() => devices.UnregisterEndpointNotificationCallback(this));
        Release(); devices.Dispose();
    }
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string id) { if (role == Role.Multimedia) Post(() => { if (!disposed) reset.Restart(); }); }
    public void OnDeviceStateChanged(string id, DeviceState state) => Post(() =>
    {
        if (disposed) return;
        if (state == DeviceState.Active && id != output?.ID)
        {
            using var d = devices.GetDevice(id);
            if (d.DataFlow == DataFlow.Render) Changed?.Invoke(d.FriendlyName);
        }
        if (id == output?.ID || id == input?.ID || output == null || input == null) reset.Restart();
    });
    public void OnDeviceAdded(string id) { }
    public void OnDeviceRemoved(string id) { }
    public void OnPropertyValueChanged(string id, PropertyKey key) { }
    public void OnStateChanged(AudioSessionState state) => Post(CheckMic);
    public void OnSessionDisconnected(AudioSessionDisconnectReason reason) => Post(() => { if (!disposed) rescans.Restart(); });
    public void OnVolumeChanged(float v, bool m) { }
    public void OnDisplayNameChanged(string name) { }
    public void OnIconPathChanged(string path) { }
    public void OnChannelVolumeChanged(uint c, IntPtr v, uint changed) { }
    public void OnGroupingParamChanged(ref Guid id) { }
}
