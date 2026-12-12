using Microsoft.Win32.SafeHandles;

namespace SharkHub.Core;

public enum BatteryState : byte { Normal = 1, Full = 2, Charging = 3 }

/// <summary>
/// Talks to the Attack Shark X11 over its vendor HID collections (interface 2):
/// usage page 0x0B = feature-report command channel, 0x0A = event channel (acks, battery, button events).
/// </summary>
public sealed class X11Mouse : IDisposable
{
    public const ushort Vid = 0x1D57;

    // Only these report IDs may ever be written. 0x10 reboots the mouse into its bootloader: never allowed.
    static readonly HashSet<byte> Writable = new() { ReportId.Dpi, ReportId.Lighting, ReportId.Polling, ReportId.Buttons, ReportId.Macro, ReportId.ProfileSettings, ReportId.ReadPermission };
    static readonly HashSet<byte> Readable = new() { ReportId.Dpi, ReportId.Lighting, ReportId.Polling, ReportId.Buttons, ReportId.Version, ReportId.ProfileSettings };

    readonly SafeFileHandle _cmd;
    readonly FileStream _events;
    readonly int _featureLen, _eventLen;
    readonly CancellationTokenSource _cts = new();
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly object _ackLock = new();
    byte _pendingId;
    TaskCompletionSource<bool>? _pendingAck;

    public ConnectionMode Mode { get; }
    public int ReadDelayMs { get; set; } = 250; // wireless needs time to fetch the report from the mouse
    public bool Connected { get; private set; } = true;
    public int BatteryPercent { get; private set; } = -1;
    public BatteryState Battery { get; private set; }

    public event Action<byte[]>? RawEvent;
    public event Action<int, int>? BatteryChanged;        // percent, state
    public event Action<int>? ProfileChanged;             // 1..5
    public event Action<int, bool>? HostButton;           // firmware button code, pressed
    public event Action<int, int>? DpiStageChanged;       // raw params
    public event Action? Disconnected;
    public Action<string>? Log;

    X11Mouse(SafeFileHandle cmd, FileStream events, int featureLen, int eventLen, ConnectionMode mode)
    {
        _cmd = cmd; _events = events; _featureLen = featureLen; _eventLen = eventLen; Mode = mode;
        _ = Task.Run(ReadLoop);
    }

    public static X11Mouse? Open(Action<string>? log = null)
    {
        foreach (var mode in new[] { ConnectionMode.Wired, ConnectionMode.Wireless })
        {
            string tag = $"vid_{Vid:x4}&pid_{(ushort)mode:x4}&mi_02";
            string? cmdPath = null, evPath = null; int featLen = 0, evLen = 0;
            foreach (var p in Native.EnumerateHidPaths())
            {
                if (!p.ToLowerInvariant().Contains(tag)) continue;
                var caps = Native.GetCaps(p);
                if (caps is null) continue;
                if (caps.Value.UsagePage == 0x0B && caps.Value.FeatureReportByteLength > 0) { cmdPath = p; featLen = caps.Value.FeatureReportByteLength; }
                else if (caps.Value.UsagePage == 0x0A) { evPath = p; evLen = caps.Value.InputReportByteLength; }
            }
            if (cmdPath is null || evPath is null) continue;

            var cmd = Native.CreateFile(cmdPath, Native.GENERIC_READ | Native.GENERIC_WRITE, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
            if (cmd.IsInvalid) { log?.Invoke($"cannot open command channel ({System.Runtime.InteropServices.Marshal.GetLastWin32Error()})"); continue; }
            var evh = Native.CreateFile(evPath, Native.GENERIC_READ, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (evh.IsInvalid) { cmd.Dispose(); log?.Invoke("cannot open event channel"); continue; }
            var fs = new FileStream(evh, FileAccess.Read, 0, true);
            log?.Invoke($"X11 found ({mode}), feature len {featLen}, event len {evLen}");
            return new X11Mouse(cmd, fs, featLen, evLen, mode) { Log = log };
        }
        return null;
    }

    async Task ReadLoop()
    {
        var buf = new byte[Math.Max(_eventLen, 8)];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                int n = await _events.ReadAsync(buf.AsMemory(0, _eventLen), _cts.Token);
                if (n <= 0) break;
                var data = buf[..n];
                RawEvent?.Invoke(data);
                Dispatch(data);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log?.Invoke("event loop ended: " + e.Message); }
        if (!_cts.IsCancellationRequested) { Connected = false; Disconnected?.Invoke(); }
    }

    void Dispatch(byte[] d)
    {
        if (d.Length < 5) return;
        byte type = d[2], p1 = d[3], p2 = d[4];
        switch (type)
        {
            case 0x50: // command acknowledgment: p1 = status (0 ok), p2 = report id
                lock (_ackLock)
                {
                    if (_pendingAck != null && p2 == _pendingId) { _pendingAck.TrySetResult(p1 == 0); _pendingAck = null; }
                }
                break;
            case 0x40 or 0x41:
                if (p1 is >= 1 and <= 3) { Battery = (BatteryState)p1; BatteryPercent = p2; BatteryChanged?.Invoke(p2, p1); }
                break;
            case 0x80:
                if (p1 < 5) ProfileChanged?.Invoke(p1 + 1);
                break;
            case 0x30: // button assigned to FwAction.HostEvent: p1 = slot number, p2 = 1 pressed / 0 released (verified on device 2026-12-05)
                HostButton?.Invoke(p1, p2 == 1);
                break;
            case 0x10:
                DpiStageChanged?.Invoke(p1, p2);
                break;
        }
    }

    byte[] Pad(byte[] payload)
    {
        var b = new byte[Math.Max(_featureLen, payload.Length)];
        Array.Copy(payload, b, payload.Length);
        return b;
    }

    void SetFeatureRaw(byte[] payload)
    {
        if (!Writable.Contains(payload[0])) throw new InvalidOperationException($"refusing to write report 0x{payload[0]:X2}");
        if (Native.DeviceIoControl(_cmd, Native.IOCTL_HID_SET_FEATURE, payload, payload.Length, null, 0, out _, IntPtr.Zero)) return;
        int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        if (!Native.HidD_SetFeature(_cmd, Pad(payload), Math.Max(_featureLen, payload.Length)))
            throw new IOException($"SetFeature 0x{payload[0]:X2} failed (ioctl {err}, hidd {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
    }

    byte[] GetFeatureRaw(byte id, int len)
    {
        // Same call hidapi makes: IOCTL_HID_GET_FEATURE with the exact report length.
        var b = new byte[len];
        b[0] = id;
        if (Native.DeviceIoControl(_cmd, Native.IOCTL_HID_GET_FEATURE, b, b.Length, b, b.Length, out _, IntPtr.Zero))
            return b;
        int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        var full = new byte[Math.Max(_featureLen, len)];
        full[0] = id;
        if (!Native.HidD_GetFeature(_cmd, full, full.Length))
            throw new IOException($"GetFeature 0x{id:X2} failed (ioctl {err}, hidd {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
        return full[..len];
    }

    byte[] Trim(byte[] payload)
    {
        if (Mode != ConnectionMode.Wired) return payload;
        int len = payload[0] switch { ReportId.Dpi => 51, ReportId.Lighting => 13, ReportId.ProfileSettings => 6, _ => payload.Length };
        return payload[..len];
    }

    /// <summary>Writes one command and waits for the firmware acknowledgment. Retries on timeout.</summary>
    public async Task<bool> SendAsync(byte[] payload, int timeoutMs = 1000, int retries = 2)
    {
        payload = Trim(payload);
        await _gate.WaitAsync();
        try
        {
            for (int attempt = 0; attempt <= retries; attempt++)
            {
                var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_ackLock) { _pendingId = payload[0]; _pendingAck = tcs; }
                Log?.Invoke($"> {Convert.ToHexString(payload)}");
                SetFeatureRaw(payload);
                var done = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
                if (done == tcs.Task)
                {
                    Log?.Invoke($"< ack 0x{payload[0]:X2} {(tcs.Task.Result ? "ok" : "REJECTED")}");
                    return tcs.Task.Result;
                }
                Log?.Invoke($"< ack 0x{payload[0]:X2} timeout (attempt {attempt + 1})");
            }
            return false;
        }
        finally
        {
            lock (_ackLock) _pendingAck = null;
            _gate.Release();
        }
    }

    /// <summary>Reads a report: 0xA0 authorization, check, then GET_REPORT.</summary>
    public async Task<byte[]> ReadAsync(byte id, int len, byte param = 1)
    {
        if (!Readable.Contains(id)) throw new InvalidOperationException($"refusing to read report 0x{id:X2}");
        await _gate.WaitAsync();
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                string why;
                try
                {
                    SetFeatureRaw(new byte[] { ReportId.ReadPermission, id, (byte)len, 0, param, 0, 0, 0 });
                    await Task.Delay(ReadDelayMs);
                    var ok = GetFeatureRaw(ReportId.ReadPermission, 8);
                    if (ok[1] == 1)
                    {
                        var data = GetFeatureRaw(id, len);
                        Log?.Invoke($"< read 0x{id:X2}/{param}: {Convert.ToHexString(data)}");
                        return data;
                    }
                    why = $"not granted: {Convert.ToHexString(ok)}";
                }
                catch (IOException e) { why = e.Message; }
                Log?.Invoke($"< read 0x{id:X2}/{param} attempt {attempt + 1} failed: {why}");
                if (attempt >= 3) throw new IOException($"mouse refused to read report 0x{id:X2} ({why})");
                await Task.Delay(300);
            }
        }
        finally { _gate.Release(); }
    }

    // ---- typed helpers
    public async Task<DpiSettings> GetDpiAsync(byte profile) => DpiSettings.Parse(await ReadAsync(ReportId.Dpi, DpiSettings.Length, profile));
    public async Task<LightingSettings> GetLightingAsync(byte profile) => LightingSettings.Parse(await ReadAsync(ReportId.Lighting, LightingSettings.Length, profile));
    public async Task<int> GetPollingAsync(byte profile) => Polling.Parse(await ReadAsync(ReportId.Polling, 9, profile));
    public async Task<ButtonMap> GetButtonsAsync(byte profile) => ButtonMap.Parse(await ReadAsync(ReportId.Buttons, ButtonMap.Length, profile));
    public async Task<(byte current, byte count)> GetProfileSettingsAsync() => ProfileSettings.Parse(await ReadAsync(ReportId.ProfileSettings, ProfileSettings.Length, 0));
    public Task<byte[]> GetVersionAsync() => ReadAsync(ReportId.Version, 8, 0);

    public Task<bool> SetDpiAsync(DpiSettings d) => SendAsync(d.Build());
    public Task<bool> SetLightingAsync(LightingSettings l) => SendAsync(l.Build());
    public Task<bool> SetPollingAsync(byte profile, int hz) => SendAsync(Polling.Build(profile, hz));
    public Task<bool> SetButtonsAsync(ButtonMap m) => SendAsync(m.Build());
    public Task<bool> SetProfileSettingsAsync(byte current, byte count) => SendAsync(ProfileSettings.Build(current, count));

    public async Task<bool> SetMacroAsync(FwMacro m)
    {
        foreach (var page in m.Build())
            if (!await SendAsync(page)) return false;
        return true;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _events.Dispose(); } catch { }
        _cmd.Dispose();
    }
}
