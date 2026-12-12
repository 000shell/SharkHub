using System.Text;

namespace SharkHub.Core;

// Byte layouts of the X11 feature reports. Ported from attack-shark-x11-driver (MIT), docs/protocols/*.md.
// Every builder returns the wireless-length payload; X11Mouse trims it for wired mode where the protocol says so.

public enum ConnectionMode : ushort { Wireless = 0xFA60, Wired = 0xFA55 }

public static class ReportId
{
    public const byte Dpi = 0x04, Lighting = 0x05, Polling = 0x06, Buttons = 0x08, Macro = 0x09,
        Version = 0x0B, ProfileSettings = 0x0C, ReadPermission = 0xA0;
}

public record struct Rgb(byte R, byte G, byte B)
{
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";
    public static Rgb FromHex(string s)
    {
        s = s.TrimStart('#');
        return new Rgb(Convert.ToByte(s[..2], 16), Convert.ToByte(s[2..4], 16), Convert.ToByte(s[4..6], 16));
    }
}

static class Bytes
{
    public static int Sum(byte[] b, int from, int toInclusive)
    {
        int s = 0;
        for (int i = from; i <= toInclusive; i++) s += b[i];
        return s & 0xFFFF;
    }
    public static void PutU16BE(byte[] b, int at, int v) { b[at] = (byte)(v >> 8); b[at + 1] = (byte)v; }
    public static int GetU16BE(byte[] b, int at) => (b[at] << 8) | b[at + 1];
}

// ---------------------------------------------------------------- DPI (0x04, 56 bytes; wired 51)
public sealed class DpiSettings
{
    public byte Profile = 1;
    public byte LiftOff;            // 0..2 (firmware ignores it on X11)
    public bool AngleSnap;
    public bool MotionSync;         // firmware ignores it on X11
    public bool Ripple = true;
    public byte ActiveMask = 0x3F;  // bit n = stage n+1 enabled
    public int[] Stages = { 800, 1600, 2400, 3200, 5000, 22000, 0, 0 };
    public Rgb[] Colors =
    {
        new(0xFF, 0, 0), new(0, 0xFF, 0), new(0, 0, 0xFF), new(0xFF, 0xFF, 0),
        new(0, 0xFF, 0xFF), new(0xFF, 0, 0xFF), new(0xFF, 0x40, 0), new(0xFF, 0xFF, 0xFF),
    };
    public byte CurrentStage = 2;   // 1..8
    public byte Indicator = 2;      // 1 blink, 2 static, 3 off

    public const int Length = 0x38;

    public byte[] Build()
    {
        var b = new byte[Length];
        b[0] = ReportId.Dpi; b[1] = Length; b[2] = Profile;
        b[3] = (byte)((LiftOff << 4) | (AngleSnap ? 1 : 0));
        b[4] = (byte)(((MotionSync ? 1 : 0) << 4) | (Ripple ? 1 : 0));
        b[5] = ActiveMask;
        for (int i = 0; i < 8; i++)
        {
            int dpi = Stages[i];
            if (dpi <= 0) continue; // unused stage: all zero
            var (low, high, dbl) = Dpi.Encode(dpi);
            b[8 + i] = low; b[16 + i] = high;
            // bytes 6/7 = "double range" flag for X and Y; the official software sets both (captured 20 20 for 22000).
            if (dbl) { b[6] |= (byte)(1 << i); b[7] |= (byte)(1 << i); }
        }
        b[24] = CurrentStage;
        for (int i = 0; i < 8; i++) { b[25 + i * 3] = Colors[i].R; b[26 + i * 3] = Colors[i].G; b[27 + i * 3] = Colors[i].B; }
        b[49] = Indicator;
        Bytes.PutU16BE(b, 50, Bytes.Sum(b, 3, 49));
        return b;
    }

    public static DpiSettings Parse(byte[] b)
    {
        if (b.Length < 52 || b[0] != ReportId.Dpi) throw new InvalidDataException("not a DPI report");
        if (Bytes.Sum(b, 3, 49) != Bytes.GetU16BE(b, 50)) throw new InvalidDataException("DPI checksum mismatch");
        var d = new DpiSettings
        {
            Profile = b[2], LiftOff = (byte)(b[3] >> 4), AngleSnap = (b[3] & 1) != 0,
            MotionSync = (b[4] >> 4) != 0, Ripple = (b[4] & 1) != 0, ActiveMask = b[5],
            CurrentStage = b[24], Indicator = b[49],
        };
        for (int i = 0; i < 8; i++)
        {
            d.Stages[i] = Dpi.Decode(b[8 + i], b[16 + i], (b[6] & (1 << i)) != 0);
            d.Colors[i] = new Rgb(b[25 + i * 3], b[26 + i * 3], b[27 + i * 3]);
        }
        return d;
    }
}

public static class Dpi
{
    public const int Max = 22000; // X11 spec maximum (PAW3311 12000 native, doubled range above)

    public static (byte low, byte high, bool dbl) Encode(int value)
    {
        value = Math.Clamp(value, 50, Max);
        bool dbl = value > 12000;
        int dpi = dbl ? (int)Math.Round(value / 2.0) : value;
        dpi = dpi <= 10000 ? Math.Clamp((int)Math.Round(dpi / 50.0) * 50, 50, 10000) : Math.Max(10100, (int)Math.Round(dpi / 100.0) * 100);
        int index = dpi <= 10000 ? (dpi - 50) / 50 : 200 + (dpi - 10100) / 100;
        if (index < 0 || index >= DpiTable.Values.Length) throw new ArgumentOutOfRangeException(nameof(value), $"unsupported DPI {value}");
        return (DpiTable.Values[index], (byte)(dpi <= 10000 ? 0 : 1), dbl);
    }

    // Values the encoder represents exactly: 50-step up to 10000, 100-step to 12000, 100-step (doubled 50-step) above.
    public static IEnumerable<int> Candidates()
    {
        for (int v = 50; v <= 10000; v += 50) yield return v;
        for (int v = 10100; v <= 20000; v += 100) yield return v;
        for (int v = 20200; v <= Max; v += 200) yield return v; // doubled 100-step register range
    }

    static readonly Lazy<Dictionary<(byte, byte, bool), int>> Reverse = new(() =>
    {
        var map = new Dictionary<(byte, byte, bool), int>();
        foreach (var v in Candidates()) map.TryAdd(Encode(v), v);
        return map;
    });

    public static int Decode(byte low, byte high, bool dbl)
    {
        if (low == 0 && high == 0) return 0;
        return Reverse.Value.TryGetValue((low, high, dbl), out var v) ? v : 0;
    }

    public static int Snap(int value) => value <= 0 ? 0 : Candidates().MinBy(c => Math.Abs(c - value));
}

// ---------------------------------------------------------------- Lighting / power (0x05, 15 bytes; wired 13)
public enum LightMode : byte { Off = 0, Static = 1, Breathing = 2, Neon = 3, ColorBreathing = 4, StaticDpi = 5, BreathingDpi = 6 }

public sealed class LightingSettings
{
    public byte Profile = 1;
    public LightMode Mode = LightMode.Off;
    public Rgb Color = new(0, 0xFF, 0);
    public byte Speed = 3;          // 1..5
    public byte Brightness = 8;     // 1..8
    public double SleepMinutes = 0.5; // 0.5..30 step 0.5
    public byte DeepSleepMinutes = 10; // 1..60
    public byte KeyResponseMs = 8;  // debounce 4..50 step 2

    public const int Length = 0x0F;

    public byte[] Build()
    {
        var b = new byte[Length];
        b[0] = ReportId.Lighting; b[1] = Length; b[2] = Profile;
        b[3] = (byte)((byte)Mode << 4);
        b[4] = (byte)((DeepSleepMinutes & 0xF0) | (Speed & 0x0F));
        b[5] = (byte)(((DeepSleepMinutes & 0x0F) << 4) | (Brightness & 0x0F));
        b[6] = Color.R; b[7] = Color.G; b[8] = Color.B;
        b[9] = (byte)Math.Clamp((int)Math.Round(SleepMinutes * 2), 1, 60);
        b[10] = (byte)(Math.Clamp(KeyResponseMs - KeyResponseMs % 2, 4, 50) / 2);
        Bytes.PutU16BE(b, 11, Bytes.Sum(b, 3, 10));
        return b;
    }

    public static LightingSettings Parse(byte[] b)
    {
        if (b.Length < 13 || b[0] != ReportId.Lighting) throw new InvalidDataException("not a lighting report");
        if (Bytes.Sum(b, 3, 10) != Bytes.GetU16BE(b, 11)) throw new InvalidDataException("lighting checksum mismatch");
        return new LightingSettings
        {
            Profile = b[2], Mode = (LightMode)(b[3] >> 4), Speed = (byte)(b[4] & 0x0F), Brightness = (byte)(b[5] & 0x0F),
            DeepSleepMinutes = (byte)((b[4] & 0xF0) | (b[5] >> 4)), Color = new Rgb(b[6], b[7], b[8]),
            SleepMinutes = b[9] / 2.0, KeyResponseMs = (byte)(b[10] * 2),
        };
    }
}

// ---------------------------------------------------------------- Polling rate (0x06, 9 bytes)
public static class Polling
{
    static readonly Dictionary<int, byte> ToByte = new() { [125] = 0x08, [250] = 0x04, [500] = 0x02, [1000] = 0x01 };

    public static byte[] Build(byte profile, int hz)
    {
        if (!ToByte.TryGetValue(hz, out var v)) throw new ArgumentOutOfRangeException(nameof(hz), $"unsupported polling rate {hz}");
        return new byte[] { ReportId.Polling, 0x09, profile, v, (byte)(v ^ 0xFF), 0, 0, 0, 0 };
    }

    public static int Parse(byte[] b)
    {
        if (b.Length < 5 || b[0] != ReportId.Polling) throw new InvalidDataException("not a polling report");
        foreach (var kv in ToByte) if (kv.Value == b[3]) return kv.Key;
        throw new InvalidDataException($"unknown polling byte {b[3]:X2}");
    }
}

// ---------------------------------------------------------------- Button mapping (0x08, 59 bytes)
public static class FwAction
{
    public const byte Disabled = 0x01, Left = 0x02, Right = 0x03, Middle = 0x04, Back = 0x05, Forward = 0x06,
        DoubleClick = 0x07, Fire = 0x08, ScrollUp = 0x09, ScrollDown = 0x0A, DpiCycle = 0x0D, DpiPlus = 0x0E,
        DpiMinus = 0x0F, SniperDpi = 0x10, Keyboard = 0x11, Macro = 0x12, HostEvent = 0x13, StartMenu = 0x14,
        MediaPlayer = 0x15, PrevTrack = 0x16, NextTrack = 0x17, PlayPause = 0x18, Stop = 0x19, Mute = 0x1A,
        VolUp = 0x1B, VolDown = 0x1C, Calculator = 0x1D, Email = 0x1E, MyComputer = 0x23, BrowserHome = 0x25,
        PollingCycle = 0x28, LightCycle = 0x29, LedToggle = 0x30, ProfileCycle = 0x34, ProfileUp = 0x35, ProfileDown = 0x36;
}

public record struct SlotBinding(byte Action, byte Modifiers = 0, byte Key = 0);

public sealed class ButtonMap
{
    public const int Length = 0x3B, Slots = 18;

    // Slot numbers (1-based) of the physical X11 buttons, per the protocol docs.
    public const int SlotLeft = 1, SlotRight = 2, SlotMiddle = 3, SlotDpi = 6, SlotForward = 7, SlotBack = 8,
        SlotScrollUp = 17, SlotScrollDown = 18;

    public byte Profile = 1;
    public SlotBinding[] Slot = Defaults();

    public static SlotBinding[] Defaults()
    {
        var s = Enumerable.Repeat(new SlotBinding(FwAction.Disabled), Slots).ToArray();
        s[0] = new(FwAction.Left); s[1] = new(FwAction.Right); s[2] = new(FwAction.Middle);
        s[5] = new(FwAction.DpiCycle); s[6] = new(FwAction.Forward); s[7] = new(FwAction.Back);
        s[16] = new(FwAction.ScrollUp); s[17] = new(FwAction.ScrollDown);
        return s;
    }

    public byte[] Build()
    {
        var b = new byte[Length];
        b[0] = ReportId.Buttons; b[1] = Length; b[2] = Profile;
        for (int i = 0; i < Slots; i++) { b[3 + i * 3] = Slot[i].Action; b[4 + i * 3] = Slot[i].Modifiers; b[5 + i * 3] = Slot[i].Key; }
        Bytes.PutU16BE(b, 57, Bytes.Sum(b, 3, 56));
        return b;
    }

    public static ButtonMap Parse(byte[] b)
    {
        if (b.Length < Length || b[0] != ReportId.Buttons) throw new InvalidDataException("not a button report");
        if (Bytes.Sum(b, 3, 56) != Bytes.GetU16BE(b, 57)) throw new InvalidDataException("button checksum mismatch");
        var m = new ButtonMap { Profile = b[2] };
        for (int i = 0; i < Slots; i++) m.Slot[i] = new SlotBinding(b[3 + i * 3], b[4 + i * 3], b[5 + i * 3]);
        return m;
    }
}

// ---------------------------------------------------------------- Firmware macro (0x09, 3 x 64 bytes)
public enum FwMacroMode : byte { FixedLoop = 0, UntilKeyPress = 1, WhilePressed = 2 }

public record struct FwMacroStep(bool Release, byte Code, int DelayMs); // Code: HID keyboard usage, or 0xF1..0xF5 mouse L/R/M/Back/Fwd

public sealed class FwMacro
{
    public byte Id = 1;
    public FwMacroMode Mode = FwMacroMode.FixedLoop;
    public Rgb Color = new(0xFF, 0, 0);
    public byte Loops = 1;
    public string Name = "macro";
    public List<FwMacroStep> Steps = new();

    public const int ActionBytes = 100;

    public static int EncodedSize(FwMacroStep s) => s.DelayMs / 10 <= 0x7F ? 2 : 4;

    public byte[][] Build()
    {
        var actions = new byte[ActionBytes];
        int pos = 0, count = 0;
        foreach (var s in Steps)
        {
            int delay = Math.Clamp(s.DelayMs, 10, 50000) / 10 * 10;
            byte dir = (byte)(s.Release ? 0x80 : 0);
            if (delay / 10 <= 0x7F)
            {
                if (pos + 2 > ActionBytes) throw new InvalidOperationException("macro too long for the mouse memory (100 bytes)");
                actions[pos++] = (byte)(dir | (delay / 10)); actions[pos++] = s.Code; count += 1;
            }
            else
            {
                if (pos + 4 > ActionBytes) throw new InvalidOperationException("macro too long for the mouse memory (100 bytes)");
                actions[pos++] = (byte)(dir | (delay % 200 / 10)); actions[pos++] = s.Code;
                actions[pos++] = (byte)(delay / 200); actions[pos++] = 0x03; count += 2;
            }
        }

        var p1 = new byte[64]; var p2 = new byte[64]; var p3 = new byte[64];
        foreach (var (p, page) in new[] { (p1, 0), (p2, 1), (p3, 2) }) { p[0] = ReportId.Macro; p[1] = 0x40; p[2] = Id; p[3] = (byte)page; }
        p1[4] = (byte)Mode; p1[5] = Color.R; p1[6] = Color.G; p1[7] = Color.B; p1[8] = Loops;
        var name = Encoding.UTF8.GetBytes(Name);
        Array.Copy(name, 0, p1, 9, Math.Min(20, name.Length));
        p1[29] = (byte)count;
        Array.Copy(actions, 0, p1, 30, 34);
        Array.Copy(actions, 34, p2, 4, 60);
        Array.Copy(actions, 94, p3, 4, 6);
        int sum = Bytes.Sum(p1, 4, 63) + Bytes.Sum(p2, 4, 63) + Bytes.Sum(p3, 4, 8);
        Bytes.PutU16BE(p3, 10, sum & 0xFFFF);
        return new[] { p1, p2, p3 };
    }
}

// ---------------------------------------------------------------- Profile settings (0x0C, 10 bytes; wired 6)
public static class ProfileSettings
{
    public const int Length = 0x0A;

    public static byte[] Build(byte current, byte count)
    {
        if (current is < 1 or > 5 || count is < 1 or > 5) throw new ArgumentOutOfRangeException(nameof(current));
        var b = new byte[Length];
        b[0] = ReportId.ProfileSettings; b[1] = Length;
        b[2] = current; b[3] = (byte)~current; b[4] = count; b[5] = (byte)~count;
        return b;
    }

    public static (byte current, byte count) Parse(byte[] b)
    {
        if (b.Length < 6 || b[0] != ReportId.ProfileSettings) throw new InvalidDataException("not a profile report");
        if ((byte)~b[2] != b[3] || (byte)~b[4] != b[5]) throw new InvalidDataException("profile checksum mismatch");
        return (b[2], b[4]);
    }
}
