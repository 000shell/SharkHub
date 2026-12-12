using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace SharkHub.Core;

/// <summary>
/// The brain: keeps the mouse connected, maps app profiles to the mouse's 5 onboard slots, follows the foreground
/// app, routes button events to software macros / Lua, and drops to firmware-only while an anti-cheat runs.
/// </summary>
public sealed class Controller : IDisposable
{
    public AppConfig Config { get; private set; }
    public X11Mouse? Mouse { get; private set; }
    public AntiCheatGuard Guard { get; }
    public MacroEngine Macros { get; } = new();
    public LuaHost Lua { get; } = new();
    public Profile Active { get; private set; }
    public string? ForegroundExe { get; private set; }
    public string? LastError { get; private set; }
    public bool Busy { get; private set; }

    public event Action? StateChanged;
    public event Action<string>? Log;
    public event Action<string>? ScriptLog;
    public event Action<string, bool>? ButtonEdge;

    readonly Timer _connectTimer, _focusTimer;
    readonly SemaphoreSlim _applyGate = new(1, 1);
    readonly Dictionary<string, bool> _hostDown = new();
    string? _pendingExe; int _pendingTicks;
    DateTime _lastLuaWrite = DateTime.MinValue;
    bool _backupOk, _dirty;
    (byte, byte)? _lastProfileSetting;
    int _connecting;

    public bool SoftwareAllowed => !Guard.Active;

    public Controller()
    {
        Config = AppConfig.Load();
        Active = Config.Desktop;
        Guard = new AntiCheatGuard(() => Config.AntiCheatProcesses, () => Config.ForceSafeMode);
        Guard.Changed += (on, why) =>
        {
            Info(on ? $"Anti-cheat detectado ({why}): camada de software DESLIGADA, só firmware." : "Anti-cheat fechado: camada de software religada.");
            _ = ApplyAsync(Active, restartScript: true);
        };
        Macros.Log = Info;
        Lua.Log = m => ScriptLog?.Invoke(m);
        Lua.HostButtonDown = id => { lock (_hostDown) return _hostDown.TryGetValue(id, out var d) && d; };
        Lua.Macro = (op, name) =>
        {
            var m = Config.Macros.FirstOrDefault(x => x.Name == name);
            switch (op)
            {
                case "play" when m != null: Macros.Start("lua:" + name, m, false); break;
                case "press" when m != null: Macros.Start("lua:" + name, m, true); break;
                case "release": Macros.Stop("lua:" + name); break;
                case "abort": Macros.StopAll(); break;
            }
        };
        Lua.SetDpiTable = (stages, idx) => _ = LuaDpiAsync(stages, idx);
        Lua.SetDpiIndex = idx => _ = LuaDpiAsync(null, idx);
        Lua.SetColor = hex => _ = LuaColorAsync(hex);

        _connectTimer = new Timer(_ => _ = EnsureConnectedAsync(), null, 0, 3000);
        _focusTimer = new Timer(_ => FollowFocus(), null, 500, 400);
    }

    void Info(string m) { Log?.Invoke($"[{DateTime.Now:HH:mm:ss}] {m}"); }
    void Changed() => StateChanged?.Invoke();

    // ------------------------------------------------------------------ connection
    async Task EnsureConnectedAsync()
    {
        if (Mouse is { Connected: true } m0)
        {
            // Mouse was asleep before: finish the first backup / pending writes once it answers.
            if ((!_backupOk || _dirty) && Interlocked.Exchange(ref _connecting, 1) == 0)
            {
                try
                {
                    if (!_backupOk) await FirstContactAsync(m0);
                    if (_backupOk && _dirty) await ApplyAsync(Active);
                }
                finally { Interlocked.Exchange(ref _connecting, 0); }
            }
            return;
        }
        if (Interlocked.Exchange(ref _connecting, 1) == 1) return;
        try
        {
            Mouse?.Dispose();
            Mouse = null;
            var m = X11Mouse.Open();
            if (m == null) return;
            m.Log = s => Debug.WriteLine(s);
            m.HostButton += OnHostButton;
            m.BatteryChanged += (_, _) => Changed();
            m.DpiStageChanged += (stage, _) => OnDpiStage(stage);
            m.ProfileChanged += p => Info($"Mouse trocou para o perfil onboard {p}");
            m.Disconnected += () => { Info("Mouse desconectado"); Changed(); };
            Mouse = m;
            _lastProfileSetting = null;
            Info($"X11 conectado ({(m.Mode == ConnectionMode.Wireless ? "2.4 GHz" : "cabo")})");
            Changed();
            await FirstContactAsync(m);
            await ApplyAsync(Active, restartScript: true);
        }
        catch (Exception e) { LastError = e.Message; Info("Conexão: " + e.Message); }
        finally { Interlocked.Exchange(ref _connecting, 0); }
    }

    /// <summary>Nothing is ever written to the mouse before a raw backup of its original state exists.</summary>
    async Task FirstContactAsync(X11Mouse m)
    {
        if (MouseBackup.Oldest() != null) { _backupOk = true; return; }
        try
        {
            await m.GetVersionAsync(); // throws while the mouse sleeps
            var path = (await MouseBackup.TakeAsync(m, Info)).Save();
            _backupOk = true;
            Info("Backup original do mouse salvo em " + path);
        }
        catch (Exception e)
        {
            LastError = "mouse dormindo? mexa o mouse";
            Info("Backup adiado (mouse dormindo?): " + e.Message);
        }
    }

    // ------------------------------------------------------------------ profile following
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    void FollowFocus()
    {
        string? exe = null;
        try
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
            if (pid == Environment.ProcessId) return; // our own window: keep the current profile
            if (pid != 0)
                using (var p = Process.GetProcessById((int)pid)) exe = p.ProcessName.ToLowerInvariant() + ".exe";
        }
        catch { }
        ForegroundExe = exe;

        Profile target = Config.PersistentProfile is { } fixedId && Config.Profiles.FirstOrDefault(p => p.Id == fixedId) is { } fixedP
            ? fixedP
            : Config.Profiles.FirstOrDefault(p => p.Exe != null && string.Equals(p.Exe, exe, StringComparison.OrdinalIgnoreCase)) ?? Config.Desktop;
        if (target == Active) { _pendingExe = null; return; }
        if (_pendingExe != target.Id) { _pendingExe = target.Id; _pendingTicks = 0; return; }
        if (++_pendingTicks < 2) return; // ~800 ms of stable focus before switching (avoids flash writes on alt-tab spam)
        _pendingExe = null;
        Info($"Perfil: {target.Name}");
        _ = ApplyAsync(target, restartScript: true);
    }

    public Task ActivateAsync(string profileId)
    {
        var p = Config.Profiles.FirstOrDefault(x => x.Id == profileId) ?? Config.Desktop;
        return ApplyAsync(p, restartScript: true);
    }

    // ------------------------------------------------------------------ applying to the mouse
    /// <summary>Onboard slot of a profile: desktop = 1, game profiles 2..5 in list order, the rest share slot 5.</summary>
    int SlotOf(Profile p)
    {
        if (p.Exe == null) return 1;
        int i = Config.Profiles.Where(x => x.Exe != null).ToList().IndexOf(p);
        return Math.Min(2 + Math.Max(0, i), 5);
    }

    int SlotCount => Math.Min(5, 1 + Config.Profiles.Count(x => x.Exe != null));

    public async Task ApplyAsync(Profile p, bool restartScript = false, bool force = false)
    {
        await _applyGate.WaitAsync();
        try
        {
            bool switching = p != Active;
            if (switching || restartScript)
            {
                Lua.Stop();
                Macros.StopAll();
                lock (_hostDown) _hostDown.Clear();
            }
            Active = p;
            Changed();

            var m = Mouse;
            if (m is { Connected: true } && _backupOk)
            {
                Busy = true; Changed();
                try { await WriteProfileAsync(m, p, force); LastError = null; _dirty = false; }
                catch (Exception e)
                {
                    _dirty = true;
                    LastError = "mouse dormindo? mexa o mouse para aplicar";
                    Info("Falha ao gravar no mouse (vai tentar de novo): " + e.Message);
                }
                finally { Busy = false; }
            }
            else if (m is { Connected: true }) _dirty = true;

            if ((switching || restartScript) && p.ScriptEnabled && !string.IsNullOrWhiteSpace(p.Script) && SoftwareAllowed)
            {
                var err = Lua.Load(p.Script);
                ScriptLog?.Invoke(err == null ? $"[script '{p.Name}' carregado]" : "[erro] " + err);
            }
            Changed();
        }
        finally { _applyGate.Release(); }
    }

    (DpiSettings dpi, LightingSettings light, ButtonMap buttons, List<FwMacro> macros) Build(Profile p, byte slot)
    {
        var d = p.Dpi;
        int count = Math.Clamp(d.Stages.Count, 1, 8);
        var dpi = new DpiSettings
        {
            Profile = slot, AngleSnap = d.AngleSnap, Ripple = d.Ripple, Indicator = d.Indicator,
            ActiveMask = (byte)((1 << count) - 1),
            CurrentStage = (byte)Math.Clamp(d.Current, 1, count),
        };
        for (int i = 0; i < 8; i++)
        {
            dpi.Stages[i] = i < d.Stages.Count ? Dpi.Snap(d.Stages[i]) : 0;
            dpi.Colors[i] = i < d.Colors.Count ? Rgb.FromHex(d.Colors[i]) : new Rgb(0xFF, 0xFF, 0xFF);
        }

        var light = new LightingSettings
        {
            Profile = slot, Mode = p.Light.Mode, Color = Rgb.FromHex(p.Light.Color), Speed = p.Light.Speed, Brightness = p.Light.Brightness,
            SleepMinutes = Config.SleepMinutes, DeepSleepMinutes = Config.DeepSleepMinutes, KeyResponseMs = Config.DebounceMs,
        };

        var map = new ButtonMap { Profile = slot };
        var macros = new List<FwMacro>();
        foreach (var (id, s, _, _) in Physical.Buttons)
        {
            var a = p.Get(id);
            SlotBinding b;
            switch (a.Kind)
            {
                case "mouse" or "media" or "dpi" or "system": b = new(a.Action); break;
                case "disabled": b = new(FwAction.Disabled); break;
                case "key" when a.Key != null && Keys.TryName(a.Key, out var k):
                    byte mods = 0;
                    foreach (var mod in a.Mods) if (Keys.TryName(mod, out var mk)) mods |= Keys.ModifierBit(mk.Usage);
                    b = new(FwAction.Keyboard, mods, k.Usage);
                    break;
                // shortcut: onboard (firmware) macros are disabled. Writing one froze the X11 on 2026-12-05 until a power cycle;
                // re-enable only after the 0x09 macro format is verified on the device. "fwmacro" now runs as a software macro.
                case "macro" or "fwmacro" or "script" when SoftwareAllowed: b = Keeps(id, a) ? Physical.DefaultFor(id) : new(FwAction.HostEvent); break;
                default: b = Physical.DefaultFor(id); break; // includes software kinds while an anti-cheat runs
            }
            map.Slot[s - 1] = b;
        }
        return (dpi, light, map, macros);
    }

    static string Hash(IEnumerable<byte[]> parts)
    {
        using var sha = SHA1.Create();
        foreach (var x in parts) sha.TransformBlock(x, 0, x.Length, null, 0);
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash!)[..16];
    }

    async Task WriteProfileAsync(X11Mouse m, Profile p, bool force)
    {
        byte slot = (byte)SlotOf(p);
        var (dpi, light, buttons, macros) = Build(p, slot);
        var parts = new (string name, byte[][] payloads)[]
        {
            ("dpi", new[] { dpi.Build() }),
            ("light", new[] { light.Build() }),
            ("poll", new[] { Polling.Build(slot, p.Polling) }),
            ("macros", macros.SelectMany(x => x.Build()).ToArray()), // before buttons, so a button never points to a missing macro
            ("buttons", new[] { buttons.Build() }),
        };
        var owner = Encoding.UTF8.GetBytes(p.Id); // slot 5 can be shared: the hash also records which profile it holds

        // Only rewrite what changed since the last successful write to this slot (saves flash wear).
        bool wrote = false;
        foreach (var (name, payloads) in parts)
        {
            string hkey = $"{slot}:{name}";
            string h = Hash(payloads.Append(owner));
            if (!force && Config.SlotHashes.TryGetValue(hkey, out var old) && old == h) continue;
            if (name == "macros")
            {
                foreach (var fm in macros)
                    if (!await m.SetMacroAsync(fm)) throw new IOException($"mouse recusou a macro '{fm.Name}'");
            }
            else
            {
                foreach (var pl in payloads)
                    if (!await m.SendAsync(pl)) throw new IOException($"mouse recusou {name} (slot {slot})");
            }
            Config.SlotHashes[hkey] = h;
            wrote = true;
        }

        var wanted = (slot, (byte)SlotCount);
        if (force || _lastProfileSetting != wanted)
        {
            if (!await m.SetProfileSettingsAsync(wanted.Item1, wanted.Item2)) throw new IOException("mouse recusou a troca de perfil");
            _lastProfileSetting = wanted;
            wrote = true;
        }
        if (wrote) { Config.Save(); Info($"Perfil '{p.Name}' gravado no slot {slot} do mouse"); }
    }

    // ------------------------------------------------------------------ events
    /// <summary>Software-driven button that still clicks normally: the mouse keeps its own function, we only watch it.</summary>
    static bool Keeps(string id, Assignment a) => a.NeedsSoftware && a.KeepOriginal && Physical.CanKeep(id);

    /// <summary>True when the UI window should listen to Raw Input from the mouse.</summary>
    public bool NeedsRawInput => SoftwareAllowed && (Lua.Running || Active.Buttons.Any(kv => Keeps(kv.Key, kv.Value)));

    void OnHostButton(int code, bool pressed)
    {
        if (!Physical.HostCodeToId.TryGetValue(code, out var id)) { Info($"evento de botão desconhecido 0x{code:X2}"); return; }
        lock (_hostDown) _hostDown[id] = pressed;
        RouteButton(id, pressed, fromHost: true);
    }

    /// <summary>Raw-input edges for buttons that keep their normal function (fed by the UI window).</summary>
    public void OnRawButton(string id, bool pressed)
    {
        var a = Active.Get(id);
        if (a.Kind is not ("default" or "mouse") && !Keeps(id, a)) return; // remapped buttons come through the host channel
        RouteButton(id, pressed, fromHost: false);
    }

    void RouteButton(string id, bool pressed, bool fromHost)
    {
        ButtonEdge?.Invoke(id, pressed);
        if (!SoftwareAllowed) return;
        var a = Active.Get(id);
        if (a.Kind is "macro" or "fwmacro" && fromHost != Keeps(id, a))
            Macros.OnButton(id, pressed, a, Config.Macros.FirstOrDefault(x => x.Name == a.Macro));
        if (Lua.Running && (a.Kind == "script" || !fromHost))
        {
            int n = Physical.Buttons.First(b => b.Id == id).GhubEvent;
            Lua.Post(pressed ? "MOUSE_BUTTON_PRESSED" : "MOUSE_BUTTON_RELEASED", n);
        }
    }

    void OnDpiStage(int stage)
    {
        if (stage < 1 || stage > 8) return;
        Active.Dpi.Current = stage;
        // the mouse already has this stage selected: record it so the next apply does not rewrite DPI for nothing
        var slot = (byte)SlotOf(Active);
        var (dpi, _, _, _) = Build(Active, slot);
        Config.SlotHashes[$"{slot}:dpi"] = Hash(new[] { dpi.Build(), Encoding.UTF8.GetBytes(Active.Id) });
        Config.Save();
        Changed();
    }

    bool LuaWriteAllowed()
    {
        if ((DateTime.Now - _lastLuaWrite).TotalMilliseconds < 300) return false; // protect the flash from scripts in loops
        _lastLuaWrite = DateTime.Now;
        return true;
    }

    async Task LuaDpiAsync(int[]? stages, int idx)
    {
        if (!LuaWriteAllowed()) return;
        if (stages is { Length: > 0 }) Active.Dpi.Stages = stages.Take(8).ToList();
        Active.Dpi.Current = Math.Clamp(idx, 1, Active.Dpi.Stages.Count);
        await ApplyAsync(Active);
    }

    async Task LuaColorAsync(string hex)
    {
        if (!LuaWriteAllowed()) return;
        Active.Light.Color = hex;
        if (Active.Light.Mode == LightMode.Off) Active.Light.Mode = LightMode.Static;
        await ApplyAsync(Active);
    }

    // ------------------------------------------------------------------ config edits from the UI
    public async Task ReplaceConfigAsync(AppConfig c)
    {
        c.SlotHashes = Config.SlotHashes;
        var activeId = Active.Id;
        bool scriptChanged = c.Profiles.FirstOrDefault(x => x.Id == activeId) is { } np &&
                             (np.Script != Active.Script || np.ScriptEnabled != Active.ScriptEnabled);
        Config = c;
        Config.Save();
        Active = Config.Profiles.FirstOrDefault(x => x.Id == activeId) ?? Config.Desktop;
        Guard.Check();
        await ApplyAsync(Active, restartScript: scriptChanged);
    }

    public async Task<string> RestoreOriginalAsync()
    {
        var m = Mouse ?? throw new InvalidOperationException("mouse não conectado");
        var file = MouseBackup.Oldest() ?? throw new InvalidOperationException("nenhum backup encontrado");
        Lua.Stop(); Macros.StopAll();
        bool ok = await MouseBackup.Load(file).RestoreAsync(m, Info);
        Config.SlotHashes.Clear(); _lastProfileSetting = null; Config.Save();
        return ok ? "Configuração original restaurada." : "Restauração parcial: veja o log.";
    }

    public async Task<string> FactoryResetAsync()
    {
        var m = Mouse ?? throw new InvalidOperationException("mouse não conectado");
        Lua.Stop(); Macros.StopAll();
        bool ok = await MouseBackup.FactoryResetAsync(m, Info);
        Config.SlotHashes.Clear(); _lastProfileSetting = null; Config.Save();
        return ok ? "Padrão de fábrica aplicado." : "Reset parcial: veja o log.";
    }

    /// <summary>Called on exit: buttons that only worked through SharkHub go back to their normal function.</summary>
    public async Task ShutdownAsync()
    {
        Lua.Stop(); Macros.StopAll();
        var m = Mouse;
        if (m is { Connected: true } && _backupOk && Config.Profiles.Any(p => p.Buttons.Values.Any(a => a.NeedsSoftware)))
        {
            bool was = Config.ForceSafeMode;
            Config.ForceSafeMode = true; // makes Build() fall back to firmware-only
            try { await WriteProfileAsync(m, Active, force: false); } catch { }
            Config.ForceSafeMode = was;
            Config.SlotHashes.Clear(); // next start rewrites the software bindings
            Config.Save();
        }
    }

    public void Dispose()
    {
        _connectTimer.Dispose(); _focusTimer.Dispose(); Guard.Dispose(); Lua.Dispose(); Mouse?.Dispose();
    }
}
