using System.Drawing.Imaging;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;
using SharkHub.Core;

namespace SharkHub;

sealed class MainForm : Form
{
    readonly Controller _c;
    readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(13, 13, 15) };
    readonly NotifyIcon _tray = new();
    readonly NotifyIcon _batt = new(); // battery % drawn as a number, next to the clock
    readonly bool _startHidden;
    bool _ready, _exiting, _rawOn;
    readonly System.Windows.Forms.Timer _stateTimer = new() { Interval = 1000 };

    public MainForm(Controller c, bool startHidden)
    {
        _c = c; _startHidden = startHidden;
        Text = NativeUi.Title;
        Icon = LoadIcon();
        BackColor = Color.FromArgb(13, 13, 15);
        MinimumSize = new Size(1100, 700);
        Size = new Size(1320, 840);
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(_web);

        _tray.Icon = Icon;
        _tray.Text = "SharkHub";
        _tray.Visible = true;
        _tray.DoubleClick += (_, _) => ShowMain();
        _tray.ContextMenuStrip = BuildTrayMenu();

        _c.StateChanged += () => Ui(PushState);
        _c.Log += line => Ui(() => Post(new { type = "log", line }));
        _c.ScriptLog += line => Ui(() => Post(new { type = "scriptlog", line }));
        _c.ButtonEdge += (id, down) => Ui(() => Post(new { type = "button", id, down }));
        _c.Guard.Changed += (_, _) => Ui(UpdateRawInput);
        _batt.DoubleClick += (_, _) => ShowMain();
        _batt.ContextMenuStrip = _tray.ContextMenuStrip;
        _stateTimer.Tick += (_, _) => { PushState(); UpdateRawInput(); UpdateBatteryIcon(); };
        _stateTimer.Start();
    }

    static Icon LoadIcon()
    {
        using var s = typeof(MainForm).Assembly.GetManifestResourceStream("SharkHub.app.ico");
        return s != null ? new Icon(s) : SystemIcons.Application;
    }

    protected override void SetVisibleCore(bool value)
    {
        if (_startHidden && !IsHandleCreated) { CreateHandle(); value = false; _ = InitWebAsync(); }
        base.SetVisibleCore(value);
    }

    protected override async void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeUi.DarkTitleBar(Handle);
        if (!_startHidden) await InitWebAsync();
    }

    int _initStarted;
    async Task InitWebAsync()
    {
        if (Interlocked.Exchange(ref _initStarted, 1) == 1) return;
        var dataDir = Path.Combine(AppConfig.Dir, "webview");
        var env = await CoreWebView2Environment.CreateAsync(null, dataDir);
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;
        core.SetVirtualHostNameToFolderMapping("app.sharkhub", Path.Combine(AppContext.BaseDirectory, "wwwroot"), CoreWebView2HostResourceAccessKind.Allow);
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
#if !DEBUG
        core.Settings.AreDevToolsEnabled = false;
#endif
        core.WebMessageReceived += (_, a) => _ = HandleAsync(a.WebMessageAsJson);
        core.NavigationCompleted += (_, _) => { _ready = true; PushState(); };
        core.Navigate("https://app.sharkhub/index.html");
    }

    // ------------------------------------------------------------------ tray
    ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("..."); // Opening only fires on a non-empty menu
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            menu.Items.Add("Abrir SharkHub", null, (_, _) => ShowMain());
            var profiles = new ToolStripMenuItem("Perfil");
            foreach (var p in _c.Config.Profiles)
            {
                var item = new ToolStripMenuItem(p.Name) { Checked = p == _c.Active };
                item.Click += (_, _) => { _c.Config.PersistentProfile = p.Id; _c.Config.Save(); _ = _c.ActivateAsync(p.Id); };
                profiles.DropDownItems.Add(item);
            }
            profiles.DropDownItems.Add(new ToolStripSeparator());
            profiles.DropDownItems.Add(new ToolStripMenuItem("Troca automática por jogo", null, (_, _) => { _c.Config.PersistentProfile = null; _c.Config.Save(); })
                { Checked = _c.Config.PersistentProfile == null });
            menu.Items.Add(profiles);
            menu.Items.Add(new ToolStripMenuItem("Modo seguro (só firmware)", null, (_, _) => { _c.Config.ForceSafeMode = !_c.Config.ForceSafeMode; _c.Config.Save(); _c.Guard.Check(); })
                { Checked = _c.Config.ForceSafeMode });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Sair", null, async (_, _) => await ExitAsync());
        };
        return menu;
    }

    void ShowMain()
    {
        if (!IsHandleCreated) CreateHandle();
        _ = InitWebAsync();
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            _tray.ShowBalloonTip(1500, "SharkHub", "Continua rodando na bandeja.", ToolTipIcon.None);
            return;
        }
        base.OnFormClosing(e);
    }

    async Task ExitAsync()
    {
        _exiting = true;
        _tray.Visible = false;
        _batt.Visible = false;
        try { await _c.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(8)); } catch { }
        Close();
        Application.Exit();
    }

    // ------------------------------------------------------------------ raw input
    void UpdateRawInput()
    {
        // Listen only when a Lua script could use it and no anti-cheat is around.
        bool want = _c.NeedsRawInput;
        if (want == _rawOn || !IsHandleCreated) return;
        if (NativeUi.RegisterMouse(Handle, want)) _rawOn = want;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeUi.WM_INPUT && _rawOn)
            foreach (var (id, down) in NativeUi.ReadButtons(m.LParam))
                _c.OnRawButton(id, down);
        base.WndProc(ref m);
    }

    // ------------------------------------------------------------------ bridge
    void Ui(Action a)
    {
        if (!IsHandleCreated || IsDisposed) return;
        try { BeginInvoke(a); } catch { }
    }

    void Post(object o)
    {
        if (!_ready || _web.CoreWebView2 == null) return;
        _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(o, AppConfig.Options));
    }

    object State()
    {
        var m = _c.Mouse;
        return new
        {
            connected = m is { Connected: true },
            mode = m?.Mode == ConnectionMode.Wired ? "cabo" : "2.4 GHz",
            battery = m?.BatteryPercent ?? -1,
            charging = m?.Battery is BatteryState.Charging,
            activeId = _c.Active.Id,
            fg = _c.ForegroundExe,
            guard = _c.Guard.Active,
            guardReason = _c.Guard.Detected ?? (_c.Config.ForceSafeMode ? "modo seguro forçado" : null),
            busy = _c.Busy,
            error = _c.LastError,
            scriptRunning = _c.Lua.Running,
            persistent = _c.Config.PersistentProfile,
            hasBackup = MouseBackup.Oldest() != null,
        };
    }

    void PushState() => Post(new { type = "state", state = State() });

    async Task HandleAsync(string json)
    {
        _ready = true; // the page is alive once it talks to us (can happen before NavigationCompleted)
        var msg = JsonNode.Parse(json)!.AsObject();
        var rid = msg["rid"]?.GetValue<int>() ?? 0;
        var cmd = msg["cmd"]?.GetValue<string>() ?? "";
        try
        {
            object? data = await RunAsync(cmd, msg);
            Post(new { type = "reply", rid, data });
        }
        catch (Exception e)
        {
            Post(new { type = "reply", rid, error = e.Message });
        }
    }

    async Task<object?> RunAsync(string cmd, JsonObject msg)
    {
        switch (cmd)
        {
            case "init":
                return new
                {
                    config = JsonNode.Parse(_c.Config.ToJson()),
                    state = State(),
                    keys = SharkHub.Core.Keys.List.Select(k => new { k.Name, k.Label }),
                    dpiMax = Dpi.Max,
                    startup = IsStartupEnabled(),
                };
            case "saveConfig":
            {
                var cfg = AppConfig.FromJson(msg["config"]!.ToJsonString());
                await _c.ReplaceConfigAsync(cfg);
                return null;
            }
            case "activate":
            {
                var id = msg["id"]!.GetValue<string>();
                _c.Config.PersistentProfile = msg["persistent"]?.GetValue<bool>() == true ? id : null;
                _c.Config.Save();
                await _c.ActivateAsync(id);
                return null;
            }
            case "pickExe":
            {
                using var dlg = new OpenFileDialog { Filter = "Programas (*.exe)|*.exe", Title = "Escolha o executável do jogo" };
                return dlg.ShowDialog(this) == DialogResult.OK ? AppInfo(dlg.FileName) : null;
            }
            case "runningApps":
                return await Task.Run(RunningApps);
            case "restore": return await _c.RestoreOriginalAsync();
            case "factory": return await _c.FactoryResetAsync();
            case "backupNow":
            {
                var m = _c.Mouse ?? throw new InvalidOperationException("mouse não conectado");
                return "Backup salvo: " + (await MouseBackup.TakeAsync(m)).Save();
            }
            case "openBackups":
                System.Diagnostics.Process.Start("explorer.exe", MouseBackup.Folder);
                return null;
            case "reapply":
                await _c.ApplyAsync(_c.Active, restartScript: true, force: true);
                return null;
            case "stopScript":
                _c.Lua.Stop();
                PushState();
                return null;
            case "startup":
                SetStartup(msg["on"]!.GetValue<bool>());
                return IsStartupEnabled();
            default:
                throw new InvalidOperationException("comando desconhecido: " + cmd);
        }
    }

    static object AppInfo(string path)
    {
        string? icon = null;
        try
        {
            using var ico = Icon.ExtractAssociatedIcon(path);
            if (ico != null)
            {
                using var bmp = ico.ToBitmap();
                using var ms = new MemoryStream();
                bmp.Save(ms, ImageFormat.Png);
                icon = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
            }
        }
        catch { }
        var name = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription;
        if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileNameWithoutExtension(path);
        return new { exe = Path.GetFileName(path).ToLowerInvariant(), name, icon, path };
    }

    static List<object> RunningApps()
    {
        var list = new List<object>();
        var seen = new HashSet<string>();
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var p in System.Diagnostics.Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.MainWindowHandle == IntPtr.Zero || p.Id == Environment.ProcessId) continue;
                    var path = p.MainModule?.FileName;
                    if (path == null || !seen.Add(path.ToLowerInvariant())) continue;
                    if (path.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(AppInfo(path));
                }
                catch { }
            }
        }
        return list;
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static bool IsStartupEnabled() => Registry.CurrentUser.OpenSubKey(RunKey)?.GetValue("SharkHub") != null;
    static void SetStartup(bool on)
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey, true)!;
        if (on) k.SetValue("SharkHub", $"\"{Environment.ProcessPath}\" --autostart");
        else k.DeleteValue("SharkHub", false);
    }

    // ------------------------------------------------------------------ battery tray icon
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    string? _battKey;
    IntPtr _battHandle;
    int _themeTick;
    bool _taskbarLight;

    /// <summary>Samples the real taskbar colour (the registry theme flag can disagree with what is on screen).</summary>
    static bool TaskbarLooksLight()
    {
        try
        {
            var s = Screen.PrimaryScreen!;
            var b = s.Bounds; var w = s.WorkingArea;
            Point p = w.Bottom < b.Bottom ? new(b.Right - 3, b.Bottom - 3)    // taskbar at the bottom (corner = show-desktop strip)
                    : w.Top > b.Top ? new(b.Right - 3, b.Top + 2)
                    : w.Right < b.Right ? new(b.Right - 3, b.Bottom - 3)
                    : new(b.Left + 2, b.Bottom - 3);
            using var px = new Bitmap(1, 1);
            using (var g = Graphics.FromImage(px)) g.CopyFromScreen(p, Point.Empty, new Size(1, 1));
            return px.GetPixel(0, 0).GetBrightness() > 0.5f;
        }
        catch { return BatteryIcon.TaskbarIsLight(); }
    }

    void UpdateBatteryIcon()
    {
        var m = _c.Mouse;
        int pct = m is { Connected: true } ? m.BatteryPercent : -1;
        bool charging = m?.Battery is BatteryState.Charging;
        bool show = _c.Config.ShowBatteryTray && !_exiting;
        if (++_themeTick % 10 == 1) _taskbarLight = TaskbarLooksLight(); // follow theme changes, cheaply
        string key = $"{show}|{pct}|{charging}|{_taskbarLight}";
        if (key == _battKey) return;
        _battKey = key;
        if (!show) { _batt.Visible = false; return; }

        int size = SystemInformation.SmallIconSize.Width; // 16 at 100% scale, 24 at 150%...
        using var bmp = BatteryIcon.Render(size, pct, charging, _taskbarLight);
        var h = bmp.GetHicon();
        _batt.Icon = Icon.FromHandle(h);
        if (_battHandle != IntPtr.Zero) DestroyIcon(_battHandle);
        _battHandle = h;
        _batt.Text = pct < 0 ? "X11: bateria desconhecida (mouse dormindo ou desconectado)" : $"X11: {pct}%{(charging ? " (carregando)" : "")}";
        _batt.Visible = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _tray.Dispose(); _batt.Dispose(); _stateTimer.Dispose(); }
        base.Dispose(disposing);
    }
}
