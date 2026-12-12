namespace SharkHub.Core;

/// <summary>Plays software macros (SendInput) with press / release / hold / toggle triggers.</summary>
public sealed class MacroEngine
{
    readonly Dictionary<string, CancellationTokenSource> _running = new();
    readonly object _lock = new();
    public Action<string>? Log;

    /// <summary>Feed a button edge for a button assigned to a software macro.</summary>
    public void OnButton(string buttonId, bool pressed, Assignment a, MacroDef? macro)
    {
        if (macro is null || !InputSender.Enabled) return;
        string key = buttonId;
        switch (a.Trigger)
        {
            case "release":
                if (!pressed) Start(key, macro, loop: false);
                break;
            case "hold":
                if (pressed) Start(key, macro, loop: true); else Stop(key);
                break;
            case "toggle":
                if (pressed) { if (IsRunning(key)) Stop(key); else Start(key, macro, loop: true); }
                break;
            default: // press
                if (pressed) Start(key, macro, loop: false);
                break;
        }
    }

    bool IsRunning(string key) { lock (_lock) return _running.ContainsKey(key); }

    public void Start(string key, MacroDef m, bool loop)
    {
        var cts = new CancellationTokenSource();
        lock (_lock)
        {
            if (_running.Remove(key, out var old)) old.Cancel();
            _running[key] = cts;
        }
        _ = Task.Run(async () =>
        {
            var held = new List<MacroStep>();
            try
            {
                int reps = loop ? int.MaxValue : Math.Max(1, m.Repeat);
                for (int r = 0; r < reps && !cts.IsCancellationRequested; r++)
                    foreach (var s in m.Steps)
                    {
                        if (cts.IsCancellationRequested) break;
                        await Play(s, held, cts.Token);
                    }
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { Log?.Invoke($"macro '{m.Name}': {e.Message}"); }
            finally
            {
                // never leave a key or button stuck down
                foreach (var s in held) Release(s);
                lock (_lock) if (_running.TryGetValue(key, out var c) && c == cts) _running.Remove(key);
            }
        });
    }

    public void Stop(string key) { lock (_lock) if (_running.Remove(key, out var c)) c.Cancel(); }
    public void StopAll() { lock (_lock) { foreach (var c in _running.Values) c.Cancel(); _running.Clear(); } }

    static async Task Play(MacroStep s, List<MacroStep> held, CancellationToken ct)
    {
        switch (s.Type)
        {
            case "delay":
                await Task.Delay(Math.Max(1, s.Ms), ct);
                break;
            case "key" when s.Key != null && Keys.TryName(s.Key, out var k):
                InputSender.Key(k.Scan, s.Down);
                Track(s, held);
                break;
            case "mouse":
                InputSender.MouseButton(s.Button, s.Down);
                Track(s, held);
                break;
        }
    }

    static void Track(MacroStep s, List<MacroStep> held)
    {
        held.RemoveAll(h => h.Type == s.Type && h.Key == s.Key && h.Button == s.Button);
        if (s.Down) held.Add(s);
    }

    static void Release(MacroStep s)
    {
        if (s.Type == "key" && s.Key != null && Keys.TryName(s.Key, out var k)) InputSender.Key(k.Scan, false);
        else if (s.Type == "mouse") InputSender.MouseButton(s.Button, false);
    }

    /// <summary>Converts a macro to the firmware format (HID usages, 10 ms delay grid).</summary>
    public static FwMacro ToFirmware(MacroDef m, byte id)
    {
        var fw = new FwMacro
        {
            Id = id, Name = m.Name.Length > 20 ? m.Name[..20] : m.Name,
            Mode = m.FwMode switch { "hold" => FwMacroMode.WhilePressed, "untilpress" => FwMacroMode.UntilKeyPress, _ => FwMacroMode.FixedLoop },
            Loops = (byte)Math.Clamp(m.FwMode == "loop" ? m.Repeat : 1, 1, 255),
        };
        // Each firmware action is "event, then wait"; the delay steps that follow an event become its wait.
        // shortcut: assumes the wait follows the event (common in this firmware family); confirm on device if timing looks shifted.
        for (int i = 0; i < m.Steps.Count; i++)
        {
            var s = m.Steps[i];
            if (s.Type == "delay") continue;
            byte code = 0;
            if (s.Type == "key" && s.Key != null && Keys.TryName(s.Key, out var k)) code = k.Usage;
            else if (s.Type == "mouse") code = s.Button switch { 1 => 0xF1, 3 => 0xF2, 2 => 0xF3, 4 => 0xF4, 5 => 0xF5, _ => (byte)0 };
            if (code == 0) continue;
            int wait = 0;
            for (int j = i + 1; j < m.Steps.Count && m.Steps[j].Type == "delay"; j++) wait += m.Steps[j].Ms;
            fw.Steps.Add(new FwMacroStep(!s.Down, code, Math.Clamp(wait, 10, 50000)));
        }
        return fw;
    }

    public static int FirmwareBytes(MacroDef m) => ToFirmware(m, 1).Steps.Sum(FwMacro.EncodedSize);
}
