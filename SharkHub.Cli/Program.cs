using SharkHub.Core;

// Recovery and diagnostics tool. Usage:
//   sharkhub-cli probe            read everything (no writes)
//   sharkhub-cli backup           save a raw backup to %APPDATA%\SharkHub\backups
//   sharkhub-cli restore [file]   write a backup back (default: the oldest one = state before SharkHub)
//   sharkhub-cli reset            factory-like defaults on profile 1
//   sharkhub-cli selftest         payload encoders vs known-good bytes (no device needed)
//   sharkhub-cli echo             re-write the current settings unchanged and check every ack
//   sharkhub-cli listen [sec]     print raw events

var cmd = args.Length > 0 ? args[0] : "probe";
if (cmd == "selftest") return SelfTest.Run();
if (cmd == "luarun")
{
    // luarun <file.lua> <EVENT> <arg> [waitMs]: runs the script, fires one event and reports how far the cursor travelled.
    var lua = new LuaHost { Log = s => Console.Write("[lua] " + s) };
    InputSender.Enabled = true;
    Console.WriteLine("load: " + (lua.Load(File.ReadAllText(args[1])) ?? "ok"));
    var p0 = InputSender.CursorPixels();
    int minX = p0.X, maxX = p0.X, minY = p0.Y, maxY = p0.Y;
    lua.Post(args[2], int.Parse(args[3]));
    var until = DateTime.Now.AddMilliseconds(args.Length > 4 ? int.Parse(args[4]) : 2500);
    while (DateTime.Now < until)
    {
        var p = InputSender.CursorPixels();
        minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X); minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
        await Task.Delay(5);
    }
    var p1 = InputSender.CursorPixels();
    Console.WriteLine($"start=({p0.X},{p0.Y}) end=({p1.X},{p1.Y}) travelled x:{maxX - minX}px y:{maxY - minY}px");
    lua.Dispose();
    return 0;
}
if (cmd == "luatest")
{
    // Runs a G Hub style script through the real LuaHost (no device): keys go to the focused window, log to console.
    const string script = @"
function OnEvent(event, arg)
    if event == ""PROFILE_ACTIVATED"" then OutputLogMessage(""ativado\n"") end
    if event == ""MOUSE_BUTTON_PRESSED"" and arg == 4 then
        PressKey(""h""); Sleep(20); ReleaseKey(""h"")
        PressAndReleaseKey(""i"")
        OutputLogMessage(""t=%d shift=%s\n"", GetRunningTime() >= 0 and 1 or 0, tostring(IsModifierPressed(""shift"")))
    end
    if event == ""MOUSE_BUTTON_RELEASED"" and arg == 4 then
        PressAndReleaseKey(""j"", ""lshift"")
        local x, y = GetMousePosition()
        OutputLogMessage(""pos %s\n"", tostring(x ~= nil))
        MoveMouseRelative(0, 0)
    end
    if event == ""MOUSE_BUTTON_PRESSED"" and arg == 5 then
        for i = 1, 3 do PressAndReleaseKey(""k""); Sleep(10) end
    end
end";
    var lua = new LuaHost { Log = s => Console.Write("[lua] " + s) };
    InputSender.Enabled = true;
    Console.WriteLine("load: " + (lua.Load(script) ?? "ok"));
    lua.Post("PROFILE_ACTIVATED", 0);
    lua.Post("MOUSE_BUTTON_PRESSED", 4);
    await Task.Delay(500);
    lua.Post("MOUSE_BUTTON_RELEASED", 4);
    lua.Post("MOUSE_BUTTON_PRESSED", 5);
    await Task.Delay(800);
    Console.WriteLine("bad script: " + (lua.Load("function OnEvent( end") ?? "NO ERROR?!"));
    Console.WriteLine("sandbox: " + (lua.Load("function OnEvent(e,a) os.execute('calc') end") ?? "loaded (runtime check below)"));
    lua.Post("PROFILE_ACTIVATED", 0);
    await Task.Delay(500);
    lua.Dispose();
    return 0;
}
if (cmd == "playtest")
{
    // Plays the macro named args[1] from config.json through the real MacroEngine into the focused window (no device needed).
    var cfg = AppConfig.Load();
    var md = cfg.Macros.FirstOrDefault(x => x.Name == (args.Length > 1 ? args[1] : "")) ?? new MacroDef
    {
        Name = "test",
        Steps = "sharkhub".Select(ch => ch.ToString()).SelectMany(k => new[] { new MacroStep { Key = k, Down = true }, new MacroStep { Type = "delay", Ms = 20 }, new MacroStep { Key = k, Down = false } }).ToList(),
    };
    var eng = new MacroEngine { Log = Console.WriteLine };
    eng.OnButton("forward", true, new Assignment { Kind = "macro", Trigger = "press" }, md);
    await Task.Delay(md.Steps.Where(s => s.Type == "delay").Sum(s => s.Ms) + 500);
    Console.WriteLine("played " + md.Name);
    return 0;
}
if (cmd == "watch")
{
    // Wait until the mouse is awake, then: backup -> probe -> echo. Used for unattended first contact.
    var until = DateTime.Now.AddHours(args.Length > 1 ? double.Parse(args[1]) : 6);
    while (DateTime.Now < until)
    {
        using (var w = X11Mouse.Open())
        {
            if (w != null)
            {
                try
                {
                    await w.GetVersionAsync();
                    Console.WriteLine($"[{DateTime.Now:T}] mouse awake");
                    w.Log = Console.WriteLine;
                    Console.WriteLine("backup saved: " + (await MouseBackup.TakeAsync(w, Console.WriteLine)).Save());
                    w.Dispose();
                    var self = Environment.ProcessPath!;
                    foreach (var step in new[] { "probe", "echo", "probe" })
                    {
                        Console.WriteLine($"==== {step}");
                        var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(self, step) { RedirectStandardOutput = true, RedirectStandardError = true })!;
                        Console.WriteLine(await p.StandardOutput.ReadToEndAsync() + await p.StandardError.ReadToEndAsync());
                        p.WaitForExit();
                        Console.WriteLine($"exit {p.ExitCode}");
                    }
                    return 0;
                }
                catch (IOException) { }
            }
        }
        await Task.Delay(15000);
    }
    Console.WriteLine("mouse never woke up");
    return 3;
}

using var m = X11Mouse.Open(Console.WriteLine);
if (m is null) { Console.WriteLine("X11 not found (is the receiver/cable connected?)"); return 2; }
m.Log = Console.WriteLine;
m.RawEvent += d => Console.WriteLine($"  event {Convert.ToHexString(d)}");

switch (cmd)
{
    case "probe":
    {
        var (cur, count) = await m.GetProfileSettingsAsync();
        Console.WriteLine($"profile {cur}/{count}");
        for (byte p = 1; p <= count; p++)
        {
            var dpi = await m.GetDpiAsync(p);
            Console.WriteLine($"P{p} dpi stages={string.Join(",", dpi.Stages)} mask={dpi.ActiveMask:X2} current={dpi.CurrentStage} angleSnap={dpi.AngleSnap} ripple={dpi.Ripple} ind={dpi.Indicator}");
            var l = await m.GetLightingAsync(p);
            Console.WriteLine($"P{p} light mode={l.Mode} color={l.Color.Hex} speed={l.Speed} bright={l.Brightness} sleep={l.SleepMinutes} deep={l.DeepSleepMinutes} debounce={l.KeyResponseMs}");
            Console.WriteLine($"P{p} polling={await m.GetPollingAsync(p)}");
            var b = await m.GetButtonsAsync(p);
            Console.WriteLine($"P{p} buttons " + string.Join(" ", b.Slot.Select((s, i) => $"{i + 1}:{s.Action:X2}/{s.Modifiers:X2}/{s.Key:X2}")));
        }
        Console.WriteLine("version " + Convert.ToHexString(await m.GetVersionAsync()));
        break;
    }
    case "diag":
    {
        foreach (var (id, len, p) in new (byte, int, byte)[] { (0x0B, 8, 0), (0x0C, 10, 0), (0x0C, 10, 1), (0x04, 56, 1), (0x06, 9, 1), (0x05, 15, 1) })
        {
            try { await m.ReadAsync(id, len, p); }
            catch (Exception e) { Console.WriteLine($"read {id:X2}/{p}: {e.Message}"); }
        }
        break;
    }
    case "backup":
        Console.WriteLine("saved " + (await MouseBackup.TakeAsync(m, Console.WriteLine)).Save());
        break;
    case "restore":
    {
        var file = args.Length > 1 ? args[1] : MouseBackup.Oldest();
        if (file is null) { Console.WriteLine("no backup found"); return 1; }
        Console.WriteLine("restoring " + file);
        return await MouseBackup.Load(file).RestoreAsync(m, Console.WriteLine) ? 0 : 1;
    }
    case "reset":
        return await MouseBackup.FactoryResetAsync(m, Console.WriteLine) ? 0 : 1;
    case "echo":
    {
        var (cur, count) = await m.GetProfileSettingsAsync();
        bool ok = true;
        for (byte p = 1; p <= count; p++)
        {
            var dpi = await m.GetDpiAsync(p);
            var raw = await m.ReadAsync(ReportId.Dpi, DpiSettings.Length, p);
            var rebuilt = dpi.Build();
            Console.WriteLine($"P{p} dpi rebuild identical: {raw.AsSpan(0, 52).SequenceEqual(rebuilt.AsSpan(0, 52))}");
            ok &= await m.SetDpiAsync(dpi);
            ok &= await m.SetPollingAsync(p, await m.GetPollingAsync(p));
            var l = await m.GetLightingAsync(p);
            var lraw = await m.ReadAsync(ReportId.Lighting, LightingSettings.Length, p);
            Console.WriteLine($"P{p} lighting rebuild identical: {lraw.AsSpan(0, 13).SequenceEqual(l.Build().AsSpan(0, 13))}");
            ok &= await m.SetLightingAsync(l);
            var b = await m.GetButtonsAsync(p);
            ok &= await m.SetButtonsAsync(b);
        }
        ok &= await m.SetProfileSettingsAsync(cur, count);
        Console.WriteLine(ok ? "ECHO OK" : "ECHO FAILED");
        return ok ? 0 : 1;
    }
    case "listen":
    {
        int sec = args.Length > 1 ? int.Parse(args[1]) : 15;
        m.HostButton += (b, down) => Console.WriteLine($"  host button {b} {(down ? "down" : "up")}");
        Console.WriteLine($"listening {sec}s...");
        await Task.Delay(sec * 1000);
        break;
    }
    default:
        Console.WriteLine("unknown command");
        return 1;
}
return 0;

static class SelfTest
{
    public static int Run()
    {
        int fail = 0;
        void Eq(string name, byte[] got, string want)
        {
            var g = Convert.ToHexString(got);
            if (g != want) { fail++; Console.WriteLine($"FAIL {name}\n  got  {g}\n  want {want}"); }
            else Console.WriteLine($"ok   {name}");
        }
        // Known-good bytes from the protocol docs / driver defaults.
        Eq("polling 1000", Polling.Build(1, 1000), "06090101FE00000000");
        Eq("profile 1/1", ProfileSettings.Build(1, 1), "0C0A01FE01FE00000000");
        Eq("lighting default", new LightingSettings().Build(), "050F0100" + "03A8" + "00FF00" + "01" + "04" + "01AF" + "0000");
        var dpi = new DpiSettings { Indicator = 3 }.Build();
        Eq("dpi default", dpi[..52], "04380100013F2020" + "1225384B758100000000000000010000" + "02" + "FF000000FF000000FFFFFF0000FFFFFF00FFFF4000FFFFFF" + "03" + "0F69"); // sum(3..49); the driver's hard-coded 0F68 is overwritten by its own build()
        // DPI round trip for every supported value
        foreach (var v in Dpi.Candidates())
        {
            var (lo, hi, d) = Dpi.Encode(v);
            int back = Dpi.Decode(lo, hi, d);
            if (back != v) { fail++; Console.WriteLine($"FAIL dpi decode {v} -> {back}"); }
        }
        Console.WriteLine("ok   dpi round trip");
        // Macro checksum: sum of page bytes as documented
        var mac = new FwMacro { Id = 1, Name = "t", Steps = { new(false, 0x04, 10), new(true, 0x04, 1500) } }.Build();
        int sum = 0; for (int i = 4; i < 64; i++) sum += mac[0][i] + mac[1][i]; for (int i = 4; i < 9; i++) sum += mac[2][i];
        if ((mac[2][10] << 8 | mac[2][11]) != (sum & 0xFFFF) || mac[0][29] != 3) { fail++; Console.WriteLine("FAIL macro"); } else Console.WriteLine("ok   macro");
        Console.WriteLine(fail == 0 ? "ALL OK" : $"{fail} FAILED");
        return fail == 0 ? 0 : 1;
    }
}
