using System.Diagnostics;

namespace SharkHub.Core;

/// <summary>
/// Watches for anti-cheat software. While one runs, the software layer (Lua, software macros, SendInput, raw input)
/// is switched off and the mouse falls back to firmware-only settings.
/// </summary>
public sealed class AntiCheatGuard : IDisposable
{
    public static readonly string[] DefaultList =
    {
        // Riot Vanguard
        "vgc", "vgtray", "vgk",
        // FACEIT / ESEA
        "faceit", "faceitservice", "faceitclient", "eseaclient", "esea",
        // Easy Anti-Cheat / EA
        "easyanticheat", "easyanticheat_eos", "eaanticheat.gameservice", "eaanticheat.installer",
        // BattlEye
        "beservice", "beservice_x64", "bedaisy",
        // nProtect, XIGNCODE, Wellbia, PunkBuster, mhyprot, ACE (Tencent)
        "gamemon", "gamemon64", "gameguard", "xxd-0.xem", "x3", "pnkbstra", "pnkbstrb", "mhyprot2", "ace-tray", "sguard64", "acebasesvc",
        // Games with built-in kernel anti-cheat or strict input policy (Ricochet / VAC input rules / Javelin)
        "cod", "cod_hq", "blackops6", "modernwarfare", "cs2", "bf6",
    };

    readonly Func<IEnumerable<string>> _list;
    readonly Func<bool> _forced;
    readonly Timer _timer;
    public string? Detected { get; private set; }
    public bool Active => Detected != null || _forced();
    public event Action<bool, string?>? Changed;

    public AntiCheatGuard(Func<IEnumerable<string>> list, Func<bool> forced)
    {
        _list = list; _forced = forced;
        _timer = new Timer(_ => Check(), null, 0, 2000);
    }

    bool _last;
    public void Check()
    {
        string? found = null;
        try
        {
            var watch = new HashSet<string>(_list().Select(s => s.ToLowerInvariant().Replace(".exe", "")));
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                    if (watch.Contains(p.ProcessName.ToLowerInvariant())) { found = p.ProcessName; break; }
            }
        }
        catch { }
        Detected = found;
        bool now = Active;
        InputSender.Enabled = !now;
        if (now != _last) { _last = now; Changed?.Invoke(now, found ?? (now ? "modo seguro forçado" : null)); }
    }

    public void Dispose() => _timer.Dispose();
}
