using System.Text.Json;
using System.Text.Json.Serialization;

namespace SharkHub.Core;

/// <summary>Physical buttons of the X11 and their firmware slot numbers.</summary>
public static class Physical
{
    public static readonly (string Id, int Slot, string Label, int GhubEvent)[] Buttons =
    {
        ("left", ButtonMap.SlotLeft, "Botão esquerdo", 1),
        ("right", ButtonMap.SlotRight, "Botão direito", 2),
        ("middle", ButtonMap.SlotMiddle, "Clique da roda", 3),
        ("back", ButtonMap.SlotBack, "Lateral traseiro", 4),
        ("forward", ButtonMap.SlotForward, "Lateral dianteiro", 5),
        ("dpi", ButtonMap.SlotDpi, "Botão DPI", 6),
        ("wheelup", ButtonMap.SlotScrollUp, "Roda para cima", 7),
        ("wheeldown", ButtonMap.SlotScrollDown, "Roda para baixo", 8),
    };

    /// <summary>Buttons the OS sees as mouse buttons, so they can be watched without taking over their function.</summary>
    public static bool CanKeep(string id) => id is "left" or "right" or "middle" or "back" or "forward";

    public static SlotBinding DefaultFor(string id) => id switch
    {
        "left" => new(FwAction.Left), "right" => new(FwAction.Right), "middle" => new(FwAction.Middle),
        "back" => new(FwAction.Back), "forward" => new(FwAction.Forward), "dpi" => new(FwAction.DpiCycle),
        "wheelup" => new(FwAction.ScrollUp), "wheeldown" => new(FwAction.ScrollDown), _ => new(FwAction.Disabled),
    };

    // Event 0x30 reports the slot number of the button (verified on device: forward side button = 7).
    public static readonly Dictionary<int, string> HostCodeToId = Buttons.ToDictionary(b => b.Slot, b => b.Id);
}

/// <summary>What a button does. Kind decides which fields matter.</summary>
public sealed class Assignment
{
    // default | mouse | key | media | dpi | system | disabled | fwmacro | macro | script
    public string Kind { get; set; } = "default";
    public byte Action { get; set; }           // mouse/media/dpi/system: FwAction value
    public string? Key { get; set; }           // key: key name
    public List<string> Mods { get; set; } = new(); // key: lctrl/lshift/lalt/lgui
    public string? Macro { get; set; }         // macro / fwmacro: macro name
    public string Trigger { get; set; } = "press"; // macro: press | release | hold | toggle
    public bool KeepOriginal { get; set; } = true; // macro/script: button keeps its normal click, SharkHub only watches it (Raw Input)

    [JsonIgnore] public bool NeedsSoftware => Kind is "macro" or "fwmacro" or "script";
}

public sealed class MacroStep
{
    public string Type { get; set; } = "key";   // key | mouse | delay
    public string? Key { get; set; }
    public int Button { get; set; }             // 1 left 2 middle 3 right 4 back 5 forward
    public bool Down { get; set; } = true;
    public int Ms { get; set; }                 // delay
}

public sealed class MacroDef
{
    public string Name { get; set; } = "Nova macro";
    public List<MacroStep> Steps { get; set; } = new();
    public bool Firmware { get; set; }              // stored on the mouse (no software, works everywhere)
    public string FwMode { get; set; } = "once";    // firmware: once | loop | hold | untilpress
    public int Repeat { get; set; } = 1;
}

public sealed class DpiConfig
{
    public List<int> Stages { get; set; } = new() { 400, 800, 1600, 3200, 6400 };
    public List<string> Colors { get; set; } = new() { "#FF2D2D", "#2DFF6E", "#2D8BFF", "#FFD12D", "#C42DFF" };
    public int Current { get; set; } = 2;        // 1-based
    public bool AngleSnap { get; set; }
    public bool Ripple { get; set; } = true;
    public byte Indicator { get; set; } = 2;
}

public sealed class LightConfig
{
    public LightMode Mode { get; set; } = LightMode.Breathing;
    public string Color { get; set; } = "#00E5FF";
    public byte Speed { get; set; } = 3;
    public byte Brightness { get; set; } = 8;
}

public sealed class Profile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Desktop";
    public string? Exe { get; set; }             // null = default desktop profile
    public string? Icon { get; set; }            // data: url of the exe icon
    public DpiConfig Dpi { get; set; } = new();
    public int Polling { get; set; } = 1000;
    public LightConfig Light { get; set; } = new();
    public Dictionary<string, Assignment> Buttons { get; set; } = new();
    public string Script { get; set; } = "";
    public bool ScriptEnabled { get; set; }

    public Assignment Get(string id) => Buttons.TryGetValue(id, out var a) ? a : new Assignment();
}

public sealed class AppConfig
{
    public List<Profile> Profiles { get; set; } = new() { new Profile { Id = "desktop", Name = "Desktop" } };
    public List<MacroDef> Macros { get; set; } = new();
    public string? PersistentProfile { get; set; }   // fixed profile id, disables auto switching
    public double SleepMinutes { get; set; } = 1;
    public byte DeepSleepMinutes { get; set; } = 10;
    public byte DebounceMs { get; set; } = 8;
    public List<string> AntiCheatProcesses { get; set; } = AntiCheatGuard.DefaultList.ToList();
    public bool ForceSafeMode { get; set; }
    public bool StartMinimized { get; set; } = true;
    public bool ShowBatteryTray { get; set; } = true;   // extra tray icon with the battery % as a number
    public string MouseColor { get; set; } = "black"; // photo shown in the UI: black | white | red
    public Dictionary<string, string> SlotHashes { get; set; } = new(); // "slot:report" -> hash of last written payloads

    public Profile Desktop => Profiles.First(p => p.Exe == null);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SharkHub");
    public static string FilePath => Path.Combine(Dir, "config.json");

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var c = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath), Json);
                if (c != null && c.Profiles.Any(p => p.Exe == null)) return c;
            }
        }
        catch { File.Copy(FilePath, FilePath + ".broken", true); }
        return new AppConfig();
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, FilePath, true); // atomic replace: a crash mid-write never loses the config
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static AppConfig FromJson(string s) => JsonSerializer.Deserialize<AppConfig>(s, Json)!;
    public static JsonSerializerOptions Options => Json;
}
