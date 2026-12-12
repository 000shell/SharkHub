using System.Runtime.InteropServices;

namespace SharkHub;

static class NativeUi
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string? cls, string title);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
    [DllImport("user32.dll")] public static extern bool ReleaseCapture();
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

    public const string Title = "SharkHub";

    public static void ShowExisting()
    {
        var h = FindWindow(null, Title);
        if (h == IntPtr.Zero) return;
        ShowWindow(h, 9);
        SetForegroundWindow(h);
    }

    public static void DarkTitleBar(IntPtr h)
    {
        int on = 1;
        DwmSetWindowAttribute(h, 20, ref on, 4); // DWMWA_USE_IMMERSIVE_DARK_MODE
        int color = 0x000F0D0D;                  // caption color (BGR)
        DwmSetWindowAttribute(h, 35, ref color, 4);
    }

    // ---- Raw input (passive listening, no hooks): button edges of the X11 for Lua scripts
    [StructLayout(LayoutKind.Sequential)] struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public int Flags; public IntPtr Target; }
    [StructLayout(LayoutKind.Sequential)] struct RAWINPUTHEADER { public int Type, Size; public IntPtr Device, wParam; }
    [StructLayout(LayoutKind.Sequential)] struct RAWMOUSE { public ushort Flags; public ushort pad; public ushort ButtonFlags, ButtonData; public uint RawButtons; public int LastX, LastY; public uint Extra; }

    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] d, int n, int size);
    [DllImport("user32.dll")] static extern int GetRawInputData(IntPtr h, int cmd, IntPtr data, ref int size, int headerSize);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetRawInputDeviceInfo(IntPtr dev, int cmd, IntPtr data, ref int size);

    public const int WM_INPUT = 0x00FF;
    static readonly Dictionary<IntPtr, bool> IsX11 = new();

    public static bool RegisterMouse(IntPtr hwnd, bool on)
    {
        var d = new[] { new RAWINPUTDEVICE { UsagePage = 1, Usage = 2, Flags = on ? 0x100 : 0x1, Target = on ? hwnd : IntPtr.Zero } }; // INPUTSINK / REMOVE
        return RegisterRawInputDevices(d, 1, Marshal.SizeOf<RAWINPUTDEVICE>());
    }

    static bool DeviceIsX11(IntPtr dev)
    {
        if (IsX11.TryGetValue(dev, out var v)) return v;
        int size = 0;
        GetRawInputDeviceInfo(dev, 0x20000007, IntPtr.Zero, ref size); // RIDI_DEVICENAME
        var buf = Marshal.AllocHGlobal(size * 2 + 2);
        try
        {
            GetRawInputDeviceInfo(dev, 0x20000007, buf, ref size);
            var name = Marshal.PtrToStringUni(buf) ?? "";
            v = name.Contains("VID_1D57", StringComparison.OrdinalIgnoreCase);
        }
        finally { Marshal.FreeHGlobal(buf); }
        IsX11[dev] = v;
        return v;
    }

    static readonly (ushort down, ushort up, string id)[] Flags =
    {
        (0x0001, 0x0002, "left"), (0x0004, 0x0008, "right"), (0x0010, 0x0020, "middle"), (0x0040, 0x0080, "back"), (0x0100, 0x0200, "forward"),
    };

    public static IEnumerable<(string id, bool down)> ReadButtons(IntPtr lParam)
    {
        int hs = Marshal.SizeOf<RAWINPUTHEADER>(), size = 0;
        GetRawInputData(lParam, 0x10000003, IntPtr.Zero, ref size, hs);
        if (size == 0) yield break;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetRawInputData(lParam, 0x10000003, buf, ref size, hs) != size) yield break;
            var hdr = Marshal.PtrToStructure<RAWINPUTHEADER>(buf);
            if (hdr.Type != 0 || !DeviceIsX11(hdr.Device)) yield break;
            var m = Marshal.PtrToStructure<RAWMOUSE>(buf + hs);
            if (m.ButtonFlags == 0) yield break;
            var list = new List<(string, bool)>();
            foreach (var (dn, up, id) in Flags)
            {
                if ((m.ButtonFlags & dn) != 0) list.Add((id, true));
                if ((m.ButtonFlags & up) != 0) list.Add((id, false));
            }
            foreach (var e in list) yield return e;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }
}
