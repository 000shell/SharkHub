using System.Text.Json;

namespace SharkHub.Core;

/// <summary>
/// Raw snapshot of everything readable on the mouse, so any change SharkHub makes can be undone byte for byte.
/// </summary>
public sealed class MouseBackup
{
    public DateTime Taken { get; set; } = DateTime.Now;
    public string Mode { get; set; } = "";
    public string? Version { get; set; }
    public string? ProfileSettings { get; set; }
    public Dictionary<int, Dictionary<string, string>> Profiles { get; set; } = new();

    public static string Folder
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SharkHub", "backups");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static async Task<MouseBackup> TakeAsync(X11Mouse m, Action<string>? log = null)
    {
        var b = new MouseBackup { Mode = m.Mode.ToString() };
        try { b.Version = Convert.ToHexString(await m.GetVersionAsync()); } catch (Exception e) { log?.Invoke("version: " + e.Message); }
        var ps = await m.ReadAsync(ReportId.ProfileSettings, SharkHub.Core.ProfileSettings.Length, 0);
        b.ProfileSettings = Convert.ToHexString(ps);
        int count = Math.Clamp((int)ps[4], 1, 5);
        for (byte p = 1; p <= count; p++)
        {
            var d = new Dictionary<string, string>();
            foreach (var (name, id, len) in new[] { ("dpi", ReportId.Dpi, DpiSettings.Length), ("lighting", ReportId.Lighting, LightingSettings.Length), ("polling", ReportId.Polling, 9), ("buttons", ReportId.Buttons, ButtonMap.Length) })
            {
                try { d[name] = Convert.ToHexString(await m.ReadAsync(id, len, p)); }
                catch (Exception e) { log?.Invoke($"profile {p} {name}: {e.Message}"); }
            }
            b.Profiles[p] = d;
        }
        return b;
    }

    public string Save()
    {
        var path = Path.Combine(Folder, $"x11-{Taken:yyyyMMdd-HHmmss}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        return path;
    }

    public static MouseBackup Load(string path) => JsonSerializer.Deserialize<MouseBackup>(File.ReadAllText(path))!;

    public static string? Oldest() => Directory.GetFiles(Folder, "x11-*.json").OrderBy(f => f).FirstOrDefault();
    public static string? Latest() => Directory.GetFiles(Folder, "x11-*.json").OrderBy(f => f).LastOrDefault();

    /// <summary>Writes every saved report back. Payloads are the exact bytes read from the mouse, checksum included.</summary>
    public async Task<bool> RestoreAsync(X11Mouse m, Action<string>? log = null)
    {
        bool ok = true;
        foreach (var (p, reports) in Profiles.OrderBy(k => k.Key))
            foreach (var key in new[] { "dpi", "lighting", "polling", "buttons" })
                if (reports.TryGetValue(key, out var hex))
                {
                    var r = await m.SendAsync(Convert.FromHexString(hex));
                    log?.Invoke($"restore profile {p} {key}: {(r ? "ok" : "FAILED")}");
                    ok &= r;
                }
        if (ProfileSettings != null)
        {
            var ps = Convert.FromHexString(ProfileSettings);
            var r = await m.SendAsync(SharkHub.Core.ProfileSettings.Build(ps[2], ps[4]));
            log?.Invoke($"restore profile settings: {(r ? "ok" : "FAILED")}");
            ok &= r;
        }
        return ok;
    }

    /// <summary>Factory-like defaults for one profile, same values the open-source driver uses to initialize.</summary>
    public static async Task<bool> FactoryResetAsync(X11Mouse m, Action<string>? log = null)
    {
        bool ok = await m.SetProfileSettingsAsync(1, 1);
        ok &= await m.SetDpiAsync(new DpiSettings { Profile = 1 });
        ok &= await m.SetLightingAsync(new LightingSettings { Profile = 1 });
        ok &= await m.SetPollingAsync(1, 1000);
        ok &= await m.SetButtonsAsync(new ButtonMap { Profile = 1 });
        log?.Invoke($"factory reset: {(ok ? "ok" : "some steps FAILED")}");
        return ok;
    }
}
