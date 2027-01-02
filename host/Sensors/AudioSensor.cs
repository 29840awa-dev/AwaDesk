using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using AwaDesk.Core;
using AwaDesk.Windowing;
using NAudio.Dsp;
using NAudio.Wave;
using NaCore = NAudio.CoreAudioApi;

namespace AwaDesk.Sensors;

public sealed record AudioDeviceInfo(
    string Id,
    string Name,
    string ShortName,
    bool IsCurrent);

public sealed record AudioSensorPayload(
    string DeviceId,
    string DeviceName,
    string ShortName,
    double Volume,
    bool IsMuted,
    double PeakLeft,
    double PeakRight,
    double PeakMaster,
    double[] Bars);

/// <summary>
/// CoreAudio volume, mute, active render device, and 7-bar real-time soundwave sensor.
/// Strictly follows the verified STA safety rules from HeadphoneVolumeWidget:
/// - All CoreAudio COM interfaces use [PreserveSig] (defined in NativeMethods.cs).
/// - All COM creation, access, and Marshal.ReleaseComObject happen exclusively on the STA Dispatcher.
/// - MTA callbacks (OnNotify / IMMNotificationClient) NEVER touch COM directly; they only
///   dispatch back onto the STA Dispatcher via coalesced Interlocked flags.
/// </summary>
public sealed class AudioSensor : ISensorPlugin, IAudioEndpointVolumeCallback, IMMNotificationClient
{
    private const int eRender = 0;
    private const int eConsole = 0;
    private const int DEVICE_STATE_ACTIVE = 1;
    private const int CLSCTX_ALL = 23;
    private const int STGM_READ = 0;
    private const int BarCount = 17;

    // 1024-point WASAPI Loopback FFT constants (55 Hz ~ 7.2 kHz golden active range, 17 logarithmic bands)
    private const int FftSize = 1024;
    private const int FftLog2 = 10;
    private const double FftMinHz = 55.0;
    private const double FftMaxHz = 7200.0;
    private const double FftSilenceFloor = 0.0006;
    private const double FftDisplayRangeDb = 30.0;
    private const double FftMinRefDb = -62.0;
    private const double FftInitRefDb = -38.0;

    private static readonly Guid SubtypeIeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly float[] HannWindow = BuildHannWindow(FftSize);
    private static readonly double[] HighFreqTilt = BuildHighFreqTilt(BarCount);

    private static readonly PROPERTYKEY PKEY_Device_FriendlyName = new()
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 14
    };

    // Fallback weights used ONLY if a virtual audio device does not support WASAPI Loopback
    private static readonly double[] FallbackBarWeights =
    {
        0.46, 0.56, 0.66, 0.76, 0.84, 0.90, 0.95, 0.98, 1.00,
        0.98, 0.95, 0.90, 0.84, 0.76, 0.66, 0.56, 0.46
    };

    private readonly Dispatcher _dispatcher;
    private readonly ConfigStore _configStore;
    private readonly Func<bool> _hasActiveSubscriber;

    private IMMDeviceEnumerator? _enumerator;
    private IMMDevice? _currentDevice;
    private IAudioEndpointVolume? _endpointVolume;
    private IAudioMeterInformation? _meterInfo;
    private uint _meterChannelCount;
    private readonly float[] _channelPeaks = new float[2];

    // WASAPI Loopback 17-band FFT state
    private WasapiLoopbackCapture? _loopbackCapture;
    private NaCore.MMDevice? _loopbackDevice;
    private volatile bool _loopbackActive;
    private long _lastFftDataTickMs;
    private readonly float[] _ringBuffer = new float[FftSize];
    private int _ringWritePos;
    private int _ringFilled;
    private readonly Complex[] _fftBuf = new Complex[FftSize];
    private readonly double[] _bandRaw = new double[BarCount];
    private readonly double[] _bandDb = new double[BarCount];
    private readonly double[] _bandPeakDb = new double[BarCount];
    private readonly double[] _fftSmoothed = new double[BarCount];
    private readonly int[] _bandBinStart = new int[BarCount];
    private readonly int[] _bandBinEnd = new int[BarCount];
    private double _fftRollingPeakDb = FftInitRefDb;
    private readonly object _fftOutLock = new();
    private readonly double[] _latestFftBars = new double[BarCount];
    private double _latestFftPeak;

    private readonly double[] _barLevels = new double[BarCount];
    private double _phase;
    private double _rollingPeak = 0.28;
    private long _lastWaveTickMs;

    private string _pinnedDeviceId = "";
    private string _currentDeviceId = "";
    private string _currentDeviceName = "音频设备";
    private float _volume;
    private float _volumeDb;
    private bool _isMuted;

    private readonly object _snapshotLock = new();
    private AudioSensorPayload? _pendingPayload;
    private AudioSensorPayload _latestPayload = new(
        "",
        "音频设备",
        "音频设备",
        0,
        false,
        0,
        0,
        0,
        new double[BarCount]);
    private List<AudioDeviceInfo> _cachedDevices = new();

    private string _lastPublishedDeviceId = "";
    private string _lastPublishedDeviceName = "";
    private int _lastPublishedVolPct = -1;
    private bool _lastPublishedMuted;
    private bool _wasActiveWave;

    private int _refreshPending;
    private int _rebindPending;
    private int _waveStepPending;
    private volatile bool _initialized;
    private volatile bool _disposed;

    public event Action? DeviceOrVolumeChanged;

    public string Topic => "sensor:audio";
    public TimeSpan Interval => TimeSpan.FromMilliseconds(22); // ~45 FPS smooth soundwave
    public bool IsSticky => true;

    public AudioSensor(
        Dispatcher dispatcher,
        ConfigStore configStore,
        Func<bool> hasActiveSubscriber)
    {
        _dispatcher = dispatcher;
        _configStore = configStore;
        _hasActiveSubscriber = hasActiveSubscriber;
        _pinnedDeviceId = configStore.Current.General.PinnedAudioDeviceId ?? "";

        // Initialize CoreAudio COM on STA thread
        _dispatcher.BeginInvoke(DispatcherPriority.Normal, InitializeOnSta);
    }

    public AudioSensorPayload LatestPayload
    {
        get
        {
            lock (_snapshotLock)
            {
                return _latestPayload;
            }
        }
    }

    public string CurrentDeviceName
    {
        get
        {
            lock (_snapshotLock)
            {
                return _latestPayload.DeviceName;
            }
        }
    }

    public string CurrentDeviceId
    {
        get
        {
            lock (_snapshotLock)
            {
                return _latestPayload.DeviceId;
            }
        }
    }

    public void SetPinnedDeviceId(string? deviceId)
    {
        string normalized = deviceId?.Trim() ?? "";
        if (string.Equals(_pinnedDeviceId, normalized, StringComparison.Ordinal))
            return;

        _pinnedDeviceId = normalized;
        ScheduleRebind();
    }

    public void SetVolumeScalar(float scalar)
    {
        if (_disposed) return;
        float clamped = float.IsFinite(scalar) ? Math.Clamp(scalar, 0f, 1f) : 0f;
        _dispatcher.BeginInvoke(DispatcherPriority.Normal, () => SetVolumeScalarOnSta(clamped));
    }

    public void SetMute(bool muted)
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Normal, () => SetMuteOnSta(muted));
    }

    public void ToggleMute()
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Normal, ToggleMuteOnSta);
    }

    public IReadOnlyList<AudioDeviceInfo> GetActiveRenderDevices()
    {
        if (_disposed) return Array.Empty<AudioDeviceInfo>();

        if (_dispatcher.CheckAccess())
        {
            RefreshDeviceListOnSta();
        }

        lock (_snapshotLock)
        {
            return _cachedDevices.ToArray();
        }
    }

    /// <summary>
    /// Called on a ThreadPool thread by SensorBus (~45 FPS).
    /// Never invokes COM on this thread; triggers a coalesced STA step when a subscriber is active,
    /// and returns a payload only when audio wave is active or static device/volume state changed.
    /// </summary>
    public object? Sample()
    {
        if (_disposed || !_initialized) return null;

        bool hasSubscriber = _hasActiveSubscriber();
        if (hasSubscriber && Interlocked.CompareExchange(ref _waveStepPending, 1, 0) == 0)
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
            {
                Interlocked.Exchange(ref _waveStepPending, 0);
                StepWaveOnSta();
            });
        }

        lock (_snapshotLock)
        {
            if (_pendingPayload is null) return null;
            var toEmit = _pendingPayload;
            _pendingPayload = null;
            return toEmit;
        }
    }

    private void InitializeOnSta()
    {
        if (_disposed || _initialized) return;
        try
        {
            _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            _enumerator.RegisterEndpointNotificationCallback(this);
            _initialized = true;
            RebindDeviceOnSta();
        }
        catch
        {
            _initialized = false;
        }
    }

    private void RebindDeviceOnSta()
    {
        if (_disposed || _enumerator is null) return;

        string prevDeviceId = _currentDeviceId;
        try
        {
            ReleaseCurrentEndpointOnSta();

            IMMDevice? dev = null;
            string pinned = _pinnedDeviceId;
            if (!string.IsNullOrEmpty(pinned))
            {
                if (_enumerator.GetDevice(pinned, out var candidate) == 0 && candidate is not null)
                {
                    if (candidate.GetState(out int state) == 0 && state == DEVICE_STATE_ACTIVE)
                    {
                        dev = candidate;
                    }
                    else
                    {
                        try { Marshal.ReleaseComObject(candidate); } catch { }
                    }
                }
            }

            if (dev is null)
            {
                _enumerator.GetDefaultAudioEndpoint(eRender, eConsole, out dev);
            }

            if (dev is null)
            {
                _currentDeviceId = "";
                _currentDeviceName = "无输出设备";
                _volume = 0f;
                _volumeDb = 0f;
                _rollingPeak = 0.28;
                _isMuted = true;
            }
            else
            {
                _currentDevice = dev;
                dev.GetId(out string id);
                _currentDeviceId = id ?? "";
                _currentDeviceName = GetFriendlyNameOnSta(dev);

                Guid iidVol = NativeMethods.IID_IAudioEndpointVolume;
                if (dev.Activate(ref iidVol, CLSCTX_ALL, IntPtr.Zero, out object objVol) == 0 && objVol is not null)
                {
                    _endpointVolume = (IAudioEndpointVolume)objVol;
                    _endpointVolume.RegisterControlChangeNotify(this);
                    ReadCurrentValuesOnSta();
                }

                Guid iidMeter = NativeMethods.IID_IAudioMeterInformation;
                if (dev.Activate(ref iidMeter, CLSCTX_ALL, IntPtr.Zero, out object objMeter) == 0 && objMeter is not null)
                {
                    _meterInfo = (IAudioMeterInformation)objMeter;
                    if (_meterInfo.GetMeteringChannelCount(out uint ch) == 0)
                    {
                        _meterChannelCount = ch;
                    }
                }

                StartLoopbackOnSta(_currentDeviceId);
            }

            RefreshDeviceListOnSta();
        }
        catch
        {
            _currentDeviceName = "音频设备";
        }

        CommitSnapshotOnSta(0f, 0f, 0f, forcePublish: true);
        if (!string.Equals(prevDeviceId, _currentDeviceId, StringComparison.Ordinal))
        {
            DeviceOrVolumeChanged?.Invoke();
        }
        else
        {
            DeviceOrVolumeChanged?.Invoke();
        }
    }

    private void RefreshOnSta()
    {
        if (_disposed) return;
        try
        {
            if (_endpointVolume is null || !ReadCurrentValuesOnSta())
            {
                RebindDeviceOnSta();
                return;
            }
        }
        catch { }

        CommitSnapshotOnSta(0f, 0f, 0f, forcePublish: true);
        DeviceOrVolumeChanged?.Invoke();
    }

    private void SetVolumeScalarOnSta(float scalar)
    {
        if (_disposed) return;
        try
        {
            if (_endpointVolume is null)
            {
                RebindDeviceOnSta();
            }
            if (_endpointVolume is null) return;

            Guid eventContext = Guid.Empty;
            int hr = _endpointVolume.SetMasterVolumeLevelScalar(scalar, ref eventContext);
            if (hr != 0)
            {
                RebindDeviceOnSta();
                if (_endpointVolume is not null)
                {
                    _endpointVolume.SetMasterVolumeLevelScalar(scalar, ref eventContext);
                }
            }
        }
        catch { }

        RefreshOnSta();
    }

    private void SetMuteOnSta(bool muted)
    {
        if (_disposed) return;
        try
        {
            if (_endpointVolume is null)
            {
                RebindDeviceOnSta();
            }
            if (_endpointVolume is null) return;

            Guid eventContext = Guid.Empty;
            int hr = _endpointVolume.SetMute(muted, ref eventContext);
            if (hr != 0)
            {
                RebindDeviceOnSta();
                if (_endpointVolume is not null)
                {
                    _endpointVolume.SetMute(muted, ref eventContext);
                }
            }
        }
        catch { }

        RefreshOnSta();
    }

    private void ToggleMuteOnSta()
    {
        if (_disposed) return;
        try
        {
            if (_endpointVolume is null)
            {
                RebindDeviceOnSta();
            }
            if (_endpointVolume is null) return;

            bool currentMuted = _isMuted;
            if (_endpointVolume.GetMute(out bool hwMuted) == 0)
            {
                currentMuted = hwMuted;
            }

            Guid eventContext = Guid.Empty;
            int hr = _endpointVolume.SetMute(!currentMuted, ref eventContext);
            if (hr != 0)
            {
                RebindDeviceOnSta();
                if (_endpointVolume is not null)
                {
                    _endpointVolume.SetMute(!currentMuted, ref eventContext);
                }
            }
        }
        catch { }

        RefreshOnSta();
    }

    private void StepWaveOnSta()
    {
        if (_disposed || !_initialized) return;

        long nowTick = Environment.TickCount64;
        double dtScale = _lastWaveTickMs > 0
            ? Math.Clamp((nowTick - _lastWaveTickMs) / 16.0, 0.5, 2.5)
            : 1.0;
        _lastWaveTickMs = nowTick;

        float left = 0f;
        float right = 0f;
        float master = 0f;
        double maxBar = 0.0;
        bool isWaveActive;

        if (_loopbackActive)
        {
            long ageMs = nowTick - Volatile.Read(ref _lastFftDataTickMs);
            bool hasFreshFft = !_isMuted && ageMs <= 95;

            if (hasFreshFft)
            {
                double peakCopy;
                lock (_fftOutLock)
                {
                    for (int i = 0; i < BarCount; i++)
                    {
                        double v = _latestFftBars[i];
                        _barLevels[i] = v;
                        if (v > maxBar) maxBar = v;
                    }
                    peakCopy = _latestFftPeak;
                }

                master = (float)Math.Clamp(peakCopy, 0.0, 1.0);
                left = master;
                right = master;
            }
            else
            {
                // Loopback paused/idle or muted: smoothly settle all 17 bars cleanly to 0
                double settleDecay = Math.Min(0.55, 0.28 * dtScale);
                for (int i = 0; i < BarCount; i++)
                {
                    double cur = _barLevels[i] * (1.0 - settleDecay);
                    if (cur < 0.004) cur = 0.0;
                    _barLevels[i] = cur;
                    if (cur > maxBar) maxBar = cur;
                }
            }

            isWaveActive = maxBar > 0.004;
        }
        else
        {
            // Silent fallback when a virtual audio endpoint does not support WASAPI Loopback
            if (_meterInfo is not null && !_isMuted)
            {
                try
                {
                    if (_meterInfo.GetPeakValue(out float peak) == 0)
                    {
                        master = Math.Clamp(peak, 0f, 1f);
                    }

                    if (_meterChannelCount >= 2 && _meterInfo.GetChannelsPeakValues(2, _channelPeaks) == 0)
                    {
                        left = Math.Clamp(_channelPeaks[0], 0f, 1f);
                        right = Math.Clamp(_channelPeaks[1], 0f, 1f);
                    }
                    else
                    {
                        left = master;
                        right = master;
                    }
                }
                catch { }
            }

            double masterGain = Math.Clamp(Math.Pow(10.0, _volumeDb / 20.0), 0.012, 1.0);
            double compLeft = left > 0.00025f ? Math.Clamp(left / masterGain, 0.0, 1.0) : 0.0;
            double compRight = right > 0.00025f ? Math.Clamp(right / masterGain, 0.0, 1.0) : 0.0;
            double compMaster = master > 0.00025f ? Math.Clamp(master / masterGain, 0.0, 1.0) : 0.0;

            if (compMaster > _rollingPeak)
            {
                double peakAttack = Math.Min(0.85, 0.14 * dtScale);
                _rollingPeak += (compMaster - _rollingPeak) * peakAttack;
            }
            else
            {
                double peakDecay = Math.Min(0.15, 0.0035 * dtScale);
                _rollingPeak += (compMaster - _rollingPeak) * peakDecay;
            }
            _rollingPeak = Math.Max(0.14, _rollingPeak);

            double agcRef = Math.Max(0.14, _rollingPeak * 1.08);
            double energyL = Math.Pow(Math.Clamp(compLeft / agcRef, 0.0, 1.0), 0.72);
            double energyR = Math.Pow(Math.Clamp(compRight / agcRef, 0.0, 1.0), 0.72);
            double energyM = Math.Pow(Math.Clamp(compMaster / agcRef, 0.0, 1.0), 0.72);

            _phase += (energyM > 0.02 ? (0.19 + energyM * 0.22) : 0.025) * dtScale;

            double attack = Math.Min(0.75, 0.36 * dtScale);
            double decay = Math.Min(0.45, 0.13 * dtScale);

            for (int i = 0; i < BarCount; i++)
            {
                double chEnergy = i < 7 ? energyL : (i > 9 ? energyR : energyM);
                double harmonic = 0.62 + 0.38 * Math.Sin(_phase * (1.0 + i * 0.21) + i * 1.15);
                double target = _isMuted ? 0.0 : Math.Min(1.0, chEnergy * FallbackBarWeights[i] * harmonic);

                double cur = _barLevels[i];
                cur += target > cur ? (target - cur) * attack : (target - cur) * decay;
                if (cur < 0.004 && target < 0.004) cur = 0.0;
                _barLevels[i] = cur;
                if (cur > maxBar) maxBar = cur;
            }

            isWaveActive = energyM > 0.005 || maxBar > 0.004;
        }

        bool staticChanged = HasStaticStateChanged();

        // Throttle when completely silent and static state hasn't changed;
        // emit one settling frame when transitioning from active -> silent so bars rest cleanly at 0.
        if (isWaveActive || _wasActiveWave || staticChanged)
        {
            _wasActiveWave = isWaveActive;
            CommitSnapshotOnSta(left, right, master, forcePublish: true);
        }
    }

    private void StartLoopbackOnSta(string targetDeviceId)
    {
        StopLoopbackOnSta();
        if (_disposed) return;

        try
        {
            using var naEnum = new NaCore.MMDeviceEnumerator();
            NaCore.MMDevice? dev = null;

            if (!string.IsNullOrWhiteSpace(targetDeviceId))
            {
                try
                {
                    var candidate = naEnum.GetDevice(targetDeviceId);
                    if (candidate is not null && candidate.State == NaCore.DeviceState.Active)
                    {
                        dev = candidate;
                    }
                    else
                    {
                        candidate?.Dispose();
                    }
                }
                catch { }
            }

            dev ??= naEnum.GetDefaultAudioEndpoint(NaCore.DataFlow.Render, NaCore.Role.Console);
            if (dev is null) return;

            var capture = new WasapiLoopbackCapture(dev);
            BuildLogBandBins(capture.WaveFormat.SampleRate);

            _ringWritePos = 0;
            _ringFilled = 0;
            Array.Clear(_ringBuffer);
            Array.Clear(_fftSmoothed);
            _fftRollingPeakDb = FftInitRefDb;
            Array.Fill(_bandPeakDb, FftInitRefDb);
            Volatile.Write(ref _lastFftDataTickMs, 0);
            lock (_fftOutLock)
            {
                Array.Clear(_latestFftBars);
                _latestFftPeak = 0.0;
            }

            capture.DataAvailable += OnLoopbackDataAvailable;
            capture.RecordingStopped += OnLoopbackRecordingStopped;
            _loopbackDevice = dev;
            _loopbackCapture = capture;

            capture.StartRecording();
            _loopbackActive = true;
        }
        catch
        {
            // Virtual/unsupported endpoint: silently fall back to CoreAudio peak meter
            StopLoopbackOnSta();
        }
    }

    private void StopLoopbackOnSta()
    {
        _loopbackActive = false;

        var cap = _loopbackCapture;
        _loopbackCapture = null;
        if (cap is not null)
        {
            try { cap.DataAvailable -= OnLoopbackDataAvailable; } catch { }
            try { cap.RecordingStopped -= OnLoopbackRecordingStopped; } catch { }
            try { cap.StopRecording(); } catch { }
            try { cap.Dispose(); } catch { }
        }

        var dev = _loopbackDevice;
        _loopbackDevice = null;
        if (dev is not null)
        {
            try { dev.Dispose(); } catch { }
        }

        Volatile.Write(ref _lastFftDataTickMs, 0);
        lock (_fftOutLock)
        {
            Array.Clear(_latestFftBars);
            _latestFftPeak = 0.0;
        }
    }

    private void OnLoopbackRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (_disposed) return;
        if (ReferenceEquals(sender, _loopbackCapture))
        {
            _loopbackActive = false;
        }
    }

    private void BuildLogBandBins(int sampleRate)
    {
        int sr = sampleRate > 8000 ? sampleRate : 48000;
        double binHz = (double)sr / FftSize;
        int maxBin = (FftSize / 2) - 1;
        double maxFreq = Math.Min(FftMaxHz, sr * 0.48);

        for (int i = 0; i < BarCount; i++)
        {
            double fLo = FftMinHz * Math.Pow(maxFreq / FftMinHz, (double)i / BarCount);
            double fHi = FftMinHz * Math.Pow(maxFreq / FftMinHz, (double)(i + 1) / BarCount);

            int start = Math.Clamp((int)Math.Floor(fLo / binHz), 1, maxBin);
            int end = Math.Clamp((int)Math.Ceiling(fHi / binHz), start, maxBin);
            _bandBinStart[i] = start;
            _bandBinEnd[i] = end;
        }
    }

    private void OnLoopbackDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (_disposed || !_loopbackActive || e.BytesRecorded <= 0) return;
        if (sender is not WasapiLoopbackCapture cap) return;

        var wf = cap.WaveFormat;
        int channels = Math.Max(1, wf.Channels);
        int bits = wf.BitsPerSample;
        int blockAlign = wf.BlockAlign;
        if (blockAlign <= 0) return;

        bool isFloat32 = wf.Encoding == WaveFormatEncoding.IeeeFloat ||
                         (wf.Encoding == WaveFormatEncoding.Extensible &&
                          bits == 32 &&
                          wf is WaveFormatExtensible ext &&
                          ext.SubFormat == SubtypeIeeeFloat);
        bool isPcm16 = bits == 16 &&
                       (wf.Encoding == WaveFormatEncoding.Pcm || wf.Encoding == WaveFormatEncoding.Extensible);
        bool isPcm32 = !isFloat32 && bits == 32 &&
                       (wf.Encoding == WaveFormatEncoding.Pcm || wf.Encoding == WaveFormatEncoding.Extensible);

        if (!isFloat32 && !isPcm16 && !isPcm32) return;

        int frameCount = e.BytesRecorded / blockAlign;
        if (frameCount <= 0) return;

        byte[] buf = e.Buffer;
        float invChannels = 1.0f / channels;
        double chunkPeakAbs = 0.0;

        for (int f = 0; f < frameCount; f++)
        {
            int frameOffset = f * blockAlign;
            float mono = 0f;

            if (isFloat32)
            {
                for (int c = 0; c < channels; c++)
                {
                    float s = BitConverter.ToSingle(buf, frameOffset + c * 4);
                    if (float.IsFinite(s)) mono += s;
                }
            }
            else if (isPcm16)
            {
                for (int c = 0; c < channels; c++)
                {
                    short s = BitConverter.ToInt16(buf, frameOffset + c * 2);
                    mono += s * (1.0f / 32768.0f);
                }
            }
            else
            {
                for (int c = 0; c < channels; c++)
                {
                    int s = BitConverter.ToInt32(buf, frameOffset + c * 4);
                    mono += s * (1.0f / 2147483648.0f);
                }
            }

            mono *= invChannels;
            double absMono = Math.Abs(mono);
            if (absMono > chunkPeakAbs) chunkPeakAbs = absMono;

            _ringBuffer[_ringWritePos] = mono;
            _ringWritePos = (_ringWritePos + 1) & (FftSize - 1);
            if (_ringFilled < FftSize) _ringFilled++;
        }

        if (_ringFilled < FftSize) return;

        // Apply Hann window to the latest 1024 mono samples and execute in-place Radix-2 FFT
        int readIdx = _ringWritePos;
        for (int n = 0; n < FftSize; n++)
        {
            _fftBuf[n].X = _ringBuffer[readIdx] * HannWindow[n];
            _fftBuf[n].Y = 0f;
            readIdx = (readIdx + 1) & (FftSize - 1);
        }

        FastFourierTransform.FFT(true, FftLog2, _fftBuf);

        // Extract 17 logarithmic frequency bands (55 Hz ~ 7.2 kHz) with exponential high-frequency tilt & dB scale
        double framePeak = 0.0;
        double framePeakDb = -120.0;
        for (int i = 0; i < BarCount; i++)
        {
            int start = _bandBinStart[i];
            int end = _bandBinEnd[i];
            double sumSq = 0.0;
            double maxMag = 0.0;
            int count = 0;

            for (int b = start; b <= end; b++)
            {
                double re = _fftBuf[b].X;
                double im = _fftBuf[b].Y;
                double mag = Math.Sqrt(re * re + im * im);
                sumSq += mag * mag;
                if (mag > maxMag) maxMag = mag;
                count++;
            }

            double rmsMag = count > 0 ? Math.Sqrt(sumSq / count) : 0.0;
            double bandMag = rmsMag * 0.55 + maxMag * 0.45;

            // Exponential high-frequency compensation (1.18^i) + logarithmic dB scale
            double compensated = bandMag * HighFreqTilt[i];
            double db = 20.0 * Math.Log10(compensated + 1e-6);

            _bandRaw[i] = compensated;
            _bandDb[i] = db;
            if (compensated > framePeak) framePeak = compensated;
            if (db > framePeakDb) framePeakDb = db;
        }

        // Hybrid global + per-band rolling peak dB baseline with 30 dB visual window
        bool isSilent = framePeak < FftSilenceFloor || chunkPeakAbs < 0.00035;
        if (!isSilent)
        {
            if (framePeakDb > _fftRollingPeakDb)
            {
                _fftRollingPeakDb += (framePeakDb - _fftRollingPeakDb) * 0.18;
            }
            else
            {
                _fftRollingPeakDb += (framePeakDb - _fftRollingPeakDb) * 0.008;
            }
            _fftRollingPeakDb = Math.Max(FftMinRefDb, _fftRollingPeakDb);
        }
        else
        {
            _fftRollingPeakDb = Math.Max(FftMinRefDb, _fftRollingPeakDb + (FftMinRefDb - _fftRollingPeakDb) * 0.008);
        }

        for (int i = 0; i < BarCount; i++)
        {
            double target = 0.0;
            if (!isSilent)
            {
                double db = _bandDb[i];
                if (db > _bandPeakDb[i])
                {
                    _bandPeakDb[i] += (db - _bandPeakDb[i]) * 0.10;
                }
                else
                {
                    _bandPeakDb[i] += (db - _bandPeakDb[i]) * 0.003;
                }
                _bandPeakDb[i] = Math.Max(FftMinRefDb, _bandPeakDb[i]);

                if (_bandRaw[i] >= FftSilenceFloor * 0.5)
                {
                    double refDb = _fftRollingPeakDb * 0.55 + _bandPeakDb[i] * 0.45;
                    double norm = Math.Clamp((db - (refDb - FftDisplayRangeDb)) / FftDisplayRangeDb, 0.0, 1.0);
                    target = Math.Pow(norm, 1.55);
                }
            }
            else
            {
                _bandPeakDb[i] = Math.Max(FftMinRefDb, _bandPeakDb[i] + (FftMinRefDb - _bandPeakDb[i]) * 0.003);
            }

            double prev = _fftSmoothed[i];
            double alpha = target > prev ? 0.65 : 0.28;
            double cur = prev + (target - prev) * alpha;
            if (cur < 0.005 && target < 0.005) cur = 0.0;
            _fftSmoothed[i] = cur;
        }

        lock (_fftOutLock)
        {
            for (int i = 0; i < BarCount; i++)
            {
                _latestFftBars[i] = _fftSmoothed[i];
            }
            _latestFftPeak = Math.Clamp(chunkPeakAbs, 0.0, 1.0);
        }
        Volatile.Write(ref _lastFftDataTickMs, Environment.TickCount64);
    }

    private static double[] BuildHighFreqTilt(int count)
    {
        var tilt = new double[count];
        for (int i = 0; i < count; i++)
        {
            tilt[i] = Math.Pow(1.18, i);
        }
        return tilt;
    }

    private static float[] BuildHannWindow(int size)
    {
        var w = new float[size];
        double denom = size - 1;
        for (int n = 0; n < size; n++)
        {
            w[n] = (float)(0.5 * (1.0 - Math.Cos(2.0 * Math.PI * n / denom)));
        }
        return w;
    }

    private bool HasStaticStateChanged()
    {
        int volPct = (int)Math.Round(_volume * 100.0);
        return !string.Equals(_lastPublishedDeviceId, _currentDeviceId, StringComparison.Ordinal) ||
               !string.Equals(_lastPublishedDeviceName, _currentDeviceName, StringComparison.Ordinal) ||
               _lastPublishedVolPct != volPct ||
               _lastPublishedMuted != _isMuted;
    }

    private void CommitSnapshotOnSta(float left, float right, float master, bool forcePublish)
    {
        double[] barsCopy = new double[BarCount];
        for (int i = 0; i < BarCount; i++)
        {
            barsCopy[i] = Math.Round(_barLevels[i], 3);
        }

        string shortName = FormatShortDeviceName(_currentDeviceName);
        var payload = new AudioSensorPayload(
            DeviceId: _currentDeviceId,
            DeviceName: _currentDeviceName,
            ShortName: shortName,
            Volume: Math.Round(Math.Clamp(_volume, 0f, 1f), 4),
            IsMuted: _isMuted,
            PeakLeft: Math.Round(left, 3),
            PeakRight: Math.Round(right, 3),
            PeakMaster: Math.Round(master, 3),
            Bars: barsCopy);

        _lastPublishedDeviceId = _currentDeviceId;
        _lastPublishedDeviceName = _currentDeviceName;
        _lastPublishedVolPct = (int)Math.Round(_volume * 100.0);
        _lastPublishedMuted = _isMuted;

        lock (_snapshotLock)
        {
            _latestPayload = payload;
            if (forcePublish)
            {
                _pendingPayload = payload;
            }
        }
    }

    private bool ReadCurrentValuesOnSta()
    {
        if (_endpointVolume is null) return false;
        int hr1 = _endpointVolume.GetMasterVolumeLevelScalar(out float v);
        int hr2 = _endpointVolume.GetMute(out bool m);
        if (hr1 != 0 || hr2 != 0) return false;
        _volume = Math.Clamp(v, 0f, 1f);
        _isMuted = m;
        if (_endpointVolume.GetMasterVolumeLevel(out float levelDb) == 0 && float.IsFinite(levelDb))
        {
            _volumeDb = levelDb;
        }
        return true;
    }

    private void RefreshDeviceListOnSta()
    {
        var list = new List<AudioDeviceInfo>();
        if (_disposed || _enumerator is null) return;

        if (_enumerator.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, out var collection) != 0 || collection is null)
            return;

        try
        {
            collection.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                if (collection.Item(i, out var dev) == 0 && dev is not null)
                {
                    try
                    {
                        dev.GetId(out string id);
                        string safeId = id ?? "";
                        string name = GetFriendlyNameOnSta(dev);
                        list.Add(new AudioDeviceInfo(
                            Id: safeId,
                            Name: name,
                            ShortName: FormatShortDeviceName(name),
                            IsCurrent: string.Equals(safeId, _currentDeviceId, StringComparison.OrdinalIgnoreCase)));
                    }
                    finally
                    {
                        try { Marshal.ReleaseComObject(dev); } catch { }
                    }
                }
            }
        }
        catch { }
        finally
        {
            try { Marshal.ReleaseComObject(collection); } catch { }
        }

        lock (_snapshotLock)
        {
            _cachedDevices = list;
        }
    }

    private static string GetFriendlyNameOnSta(IMMDevice dev)
    {
        try
        {
            if (dev.OpenPropertyStore(STGM_READ, out var store) == 0 && store is not null)
            {
                try
                {
                    PROPERTYKEY key = PKEY_Device_FriendlyName;
                    if (store.GetValue(ref key, out var pv) == 0)
                    {
                        try
                        {
                            if (pv.vt == 31 && pv.pointerValue != IntPtr.Zero)
                            {
                                return Marshal.PtrToStringUni(pv.pointerValue) ?? "音频设备";
                            }
                        }
                        finally
                        {
                            NativeMethods.PropVariantClear(ref pv);
                        }
                    }
                }
                finally
                {
                    try { Marshal.ReleaseComObject(store); } catch { }
                }
            }
        }
        catch { }
        return "音频设备";
    }

    public static string FormatShortDeviceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "音频设备";
        int l = name.IndexOf('(');
        int r = name.LastIndexOf(')');
        if (l >= 0 && r > l + 1)
        {
            string inner = name.Substring(l + 1, r - l - 1).Trim();
            inner = inner.Replace("Hands-Free AG", "", StringComparison.OrdinalIgnoreCase)
                         .Replace("Hands-Free", "", StringComparison.OrdinalIgnoreCase)
                         .Trim();
            if (!string.IsNullOrEmpty(inner)) return inner;
        }
        return name.Trim();
    }

    private void ReleaseCurrentEndpointOnSta()
    {
        StopLoopbackOnSta();
        if (_meterInfo is not null)
        {
            try { Marshal.ReleaseComObject(_meterInfo); } catch { }
            _meterInfo = null;
            _meterChannelCount = 0;
        }
        if (_endpointVolume is not null)
        {
            try { _endpointVolume.UnregisterControlChangeNotify(this); } catch { }
            try { Marshal.ReleaseComObject(_endpointVolume); } catch { }
            _endpointVolume = null;
        }
        if (_currentDevice is not null)
        {
            try { Marshal.ReleaseComObject(_currentDevice); } catch { }
            _currentDevice = null;
        }
    }

    private void ScheduleRefresh()
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _refreshPending, 1) == 0)
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
            {
                Interlocked.Exchange(ref _refreshPending, 0);
                RefreshOnSta();
            });
        }
    }

    private void ScheduleRebind()
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _rebindPending, 1) == 0)
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
            {
                Interlocked.Exchange(ref _rebindPending, 0);
                RebindDeviceOnSta();
            });
        }
    }

    // COM callbacks execute on MTA worker threads — NEVER touch COM here; dispatch back to STA only!
    int IAudioEndpointVolumeCallback.OnNotify(IntPtr pNotifyData)
    {
        ScheduleRefresh();
        return 0;
    }

    int IMMNotificationClient.OnDeviceStateChanged(string pwstrDeviceId, uint dwNewState)
    {
        ScheduleRebind();
        return 0;
    }

    int IMMNotificationClient.OnDeviceAdded(string pwstrDeviceId)
    {
        ScheduleRebind();
        return 0;
    }

    int IMMNotificationClient.OnDeviceRemoved(string pwstrDeviceId)
    {
        ScheduleRebind();
        return 0;
    }

    int IMMNotificationClient.OnDefaultDeviceChanged(int flow, int role, string pwstrDefaultDeviceId)
    {
        if (flow == eRender && role == eConsole)
        {
            ScheduleRebind();
        }
        return 0;
    }

    int IMMNotificationClient.OnPropertyValueChanged(string pwstrDeviceId, PROPERTYKEY key) => 0;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        void CleanupOnSta()
        {
            ReleaseCurrentEndpointOnSta();
            if (_enumerator is not null)
            {
                try { _enumerator.UnregisterEndpointNotificationCallback(this); } catch { }
                try { Marshal.ReleaseComObject(_enumerator); } catch { }
                _enumerator = null;
            }
        }

        if (_dispatcher.CheckAccess())
        {
            CleanupOnSta();
        }
        else
        {
            try { _dispatcher.BeginInvoke(DispatcherPriority.Normal, CleanupOnSta); } catch { }
        }
    }
}
