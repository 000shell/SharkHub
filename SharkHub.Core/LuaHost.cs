using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using MoonSharp.Interpreter;

namespace SharkHub.Core;

/// <summary>
/// Runs a G Hub style Lua script (OnEvent + Logitech API names) on its own thread.
/// Events are queued and handled one at a time, like G Hub; Sleep blocks only the script thread.
/// </summary>
public sealed class LuaHost : IDisposable
{
    sealed class AbortException : Exception { }

    readonly BlockingCollection<(string evt, int arg)> _queue = new();
    readonly Thread _thread;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    volatile bool _abort, _disposed;
    Script? _script;
    bool _primaryEvents;

    public Action<string>? Log;
    public Func<string, bool>? HostButtonDown;        // physical button id -> currently down (for buttons the OS cannot see)
    public Action<int[], int>? SetDpiTable;           // stages, 1-based index
    public Action<int>? SetDpiIndex;
    public Action<string, string>? Macro;             // (play|press|release|abort, name)
    public Action<string>? SetColor;                  // #RRGGBB
    public bool Running => _script != null;

    public LuaHost()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "lua" };
        _thread.Start();
    }

    const string Prelude = @"
function OutputLogMessage(fmt, ...) __log(string.format(fmt, ...)) end
function OutputDebugMessage(fmt, ...) __log(string.format(fmt, ...)) end
function GetDate(fmt, t) return os.date(fmt, t) end
function SetMKeyState(m, f) end
function GetMKeyState(f) return 1 end
function OutputLCDMessage(t) __log(tostring(t)) end
function ClearLCD() end
";

    public string? Load(string code)
    {
        Stop();
        var s = new Script(CoreModules.Preset_SoftSandbox | CoreModules.OS_Time);
        var g = s.Globals;
        g["__log"] = (Action<string>)(m => Log?.Invoke(m));
        g["Sleep"] = (Action<double>)(ms => SleepChecked((int)ms));
        g["GetRunningTime"] = (Func<double>)(() => _clock.ElapsedMilliseconds);
        g["ClearLog"] = (Action)(() => Log?.Invoke("\u0001clear"));
        g["PressKey"] = DynValue.NewCallback((_, a) => { Keys_(a, true); return DynValue.Nil; });
        g["ReleaseKey"] = DynValue.NewCallback((_, a) => { Keys_(a, false); return DynValue.Nil; });
        g["PressAndReleaseKey"] = DynValue.NewCallback((_, a) => { TapKeys(a); return DynValue.Nil; });
        g["PressMouseButton"] = (Action<int>)(b => InputSender.MouseButton(b, true));
        g["ReleaseMouseButton"] = (Action<int>)(b => InputSender.MouseButton(b, false));
        g["PressAndReleaseMouseButton"] = (Action<int>)(b => { InputSender.MouseButton(b, true); InputSender.MouseButton(b, false); });
        g["IsMouseButtonPressed"] = (Func<int, bool>)IsMouseButtonPressed;
        g["MoveMouseTo"] = (Action<int, int>)InputSender.MoveTo;
        g["MoveMouseRelative"] = (Action<int, int>)InputSender.MoveRelative;
        g["MoveMouseWheel"] = (Action<int>)InputSender.Wheel;
        g["MoveMouseToVirtual"] = (Action<int, int>)InputSender.MoveTo;
        g["GetMousePosition"] = DynValue.NewCallback((_, _) => { var (x, y) = InputSender.CursorNormalized(); return DynValue.NewTuple(DynValue.NewNumber(x), DynValue.NewNumber(y)); });
        g["IsModifierPressed"] = (Func<string, bool>)IsModifierPressed;
        g["IsKeyLockOn"] = (Func<string, bool>)(k => InputSender.IsToggled(k.ToLowerInvariant() switch { "capslock" => 0x14, "numlock" => 0x90, "scrolllock" => 0x91, _ => 0 }));
        g["EnablePrimaryMouseButtonEvents"] = (Action<bool>)(e => _primaryEvents = e);
        g["PlayMacro"] = (Action<string>)(n => Macro?.Invoke("play", n));
        g["PressMacro"] = (Action<string>)(n => Macro?.Invoke("press", n));
        g["ReleaseMacro"] = (Action<string>)(n => Macro?.Invoke("release", n));
        g["AbortMacro"] = (Action)(() => Macro?.Invoke("abort", ""));
        g["SetMouseDPITable"] = DynValue.NewCallback((_, a) =>
        {
            var t = a.AsType(0, "SetMouseDPITable", DataType.Table).Table;
            var i = a.Count > 1 && a[1].Type == DataType.Number ? (int)a[1].Number : 1;
            SetDpiTable?.Invoke(t.Values.Where(v => v.Type == DataType.Number).Select(v => (int)v.Number).ToArray(), i);
            return DynValue.Nil;
        });
        g["SetMouseDPITableIndex"] = (Action<int>)(i => SetDpiIndex?.Invoke(i));
        g["SetBacklightColor"] = (Action<int, int, int>)((r, gr, b) => SetColor?.Invoke($"#{r:X2}{gr:X2}{b:X2}"));
        try
        {
            s.DoString(Prelude);
            s.DoString(code, null, "script");
        }
        catch (InterpreterException e) { return e.DecoratedMessage ?? e.Message; }
        if (s.Globals.Get("OnEvent").Type != DataType.Function) return "o script precisa definir function OnEvent(event, arg)";
        _primaryEvents = false;
        _abort = false;
        _script = s;
        Post("PROFILE_ACTIVATED", 0);
        return null;
    }

    public void Stop()
    {
        if (_script == null) return;
        _abort = true;                                   // breaks a running Sleep / long loop
        while (_queue.TryTake(out _)) { }
        _queue.Add(("\u0001deactivate", 0));
        _queue.Add(("\u0001done", 0));
        // PROFILE_DEACTIVATED gets a short grace period, then the script is dropped.
        SpinWait.SpinUntil(() => _script == null, 1500);
        _script = null;
    }

    public void Post(string evt, int arg)
    {
        if (_script == null) return;
        if (arg == 1 && evt.StartsWith("MOUSE_BUTTON") && !_primaryEvents) return;
        _queue.Add((evt, arg));
    }

    void Loop()
    {
        foreach (var (evt, arg) in _queue.GetConsumingEnumerable())
        {
            if (_disposed) break;
            var s = _script;
            if (s == null) continue;
            if (evt == "\u0001deactivate") { _abort = false; Run(s, "PROFILE_DEACTIVATED", 0, 1000); continue; }
            if (evt == "\u0001done") { _script = null; continue; }
            Run(s, evt, arg, 0);
        }
    }

    void Run(Script s, string evt, int arg, int timeoutMs)
    {
        var fn = s.Globals.Get("OnEvent");
        if (fn.Type != DataType.Function) return;
        var co = s.CreateCoroutine(fn).Coroutine;
        co.AutoYieldCounter = 2000; // lets us abort tight loops that never call Sleep
        var started = Stopwatch.StartNew();
        try
        {
            var r = co.Resume(evt, arg, "mouse");
            while (co.State is CoroutineState.Suspended or CoroutineState.ForceSuspended) // ForceSuspended = AutoYieldCounter slice, must keep going
            {
                if (_abort || (timeoutMs > 0 && started.ElapsedMilliseconds > timeoutMs)) return;
                r = co.Resume();
            }
        }
        catch (AbortException) { }
        catch (InterpreterException e) when (e.InnerException is AbortException || _abort) { }
        catch (InterpreterException e) { Log?.Invoke("[erro] " + (e.DecoratedMessage ?? e.Message)); }
        catch (Exception e) { Log?.Invoke("[erro] " + e.Message); }
    }

    void SleepChecked(int ms)
    {
        var end = Environment.TickCount64 + Math.Max(0, ms);
        while (true)
        {
            if (_abort) throw new AbortException();
            long left = end - Environment.TickCount64;
            if (left <= 0) return;
            Thread.Sleep((int)Math.Min(left, 5));
        }
    }

    static void Keys_(CallbackArguments a, bool down)
    {
        for (int i = 0; i < a.Count; i++)
        {
            var v = a[i];
            if (v.Type == DataType.Table) { foreach (var t in v.Table.Values) Key1(t, down); }
            else Key1(v, down);
        }
    }

    /// <summary>Press every key (modifiers first, whatever the argument order), then release in reverse: ("j", "lshift") types J.</summary>
    static void TapKeys(CallbackArguments a)
    {
        var all = new List<DynValue>();
        for (int i = 0; i < a.Count; i++)
            if (a[i].Type == DataType.Table) all.AddRange(a[i].Table.Values); else all.Add(a[i]);
        static bool IsMod(DynValue v) => v.Type == DataType.String && Keys.TryName(v.String, out var k) && Keys.ModifierBit(k.Usage) != 0;
        var ordered = all.Where(IsMod).Concat(all.Where(v => !IsMod(v))).ToList();
        foreach (var v in ordered) Key1(v, true);
        for (int i = ordered.Count - 1; i >= 0; i--) Key1(ordered[i], false);
    }
    static void Key1(DynValue v, bool down)
    {
        if (v.Type == DataType.Number) { InputSender.Key((ushort)v.Number, down); return; } // G Hub accepts scan codes
        if (v.Type == DataType.String && Keys.TryName(v.String, out var k)) InputSender.Key(k.Scan, down);
    }

    bool IsMouseButtonPressed(int b)
    {
        // G Hub numbering here: 1 left, 2 middle, 3 right, 4 back, 5 forward
        string id = b switch { 1 => "left", 2 => "middle", 3 => "right", 4 => "back", 5 => "forward", _ => "" };
        if (HostButtonDown?.Invoke(id) == true) return true;
        int vk = b switch { 1 => 0x01, 2 => 0x04, 3 => 0x02, 4 => 0x05, 5 => 0x06, _ => 0 };
        if (vk is 0x01 or 0x02 && GetSystemMetrics(23) != 0) vk ^= 0x03; // swapped buttons
        return vk != 0 && InputSender.IsVkDown(vk);
    }

    static bool IsModifierPressed(string m) => m.ToLowerInvariant() switch
    {
        "lalt" => InputSender.IsVkDown(0xA4), "ralt" => InputSender.IsVkDown(0xA5), "alt" => InputSender.IsVkDown(0x12),
        "lshift" => InputSender.IsVkDown(0xA0), "rshift" => InputSender.IsVkDown(0xA1), "shift" => InputSender.IsVkDown(0x10),
        "lctrl" => InputSender.IsVkDown(0xA2), "rctrl" => InputSender.IsVkDown(0xA3), "ctrl" => InputSender.IsVkDown(0x11),
        _ => false,
    };

    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);

    public void Dispose()
    {
        _disposed = true;
        _abort = true;
        _queue.CompleteAdding();
    }
}
