using System.Runtime.InteropServices;

namespace SharkHub.Core;

/// <summary>Synthesized input (SendInput). Only used by the software layer, which the anti-cheat guard turns off.</summary>
public static class InputSender
{
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy, mouseData, dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public int dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit)] struct UNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public int type; public UNION u; }

    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern short GetKeyState(int vk);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }

    const int INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    const int KEYEVENTF_EXTENDEDKEY = 1, KEYEVENTF_KEYUP = 2, KEYEVENTF_SCANCODE = 8;
    const int MOUSEEVENTF_MOVE = 1, MOUSEEVENTF_LEFTDOWN = 2, MOUSEEVENTF_LEFTUP = 4, MOUSEEVENTF_RIGHTDOWN = 8, MOUSEEVENTF_RIGHTUP = 0x10,
        MOUSEEVENTF_MIDDLEDOWN = 0x20, MOUSEEVENTF_MIDDLEUP = 0x40, MOUSEEVENTF_XDOWN = 0x80, MOUSEEVENTF_XUP = 0x100,
        MOUSEEVENTF_WHEEL = 0x800, MOUSEEVENTF_ABSOLUTE = 0x8000, MOUSEEVENTF_VIRTUALDESK = 0x4000;

    /// <summary>Set by the anti-cheat guard. When false every call is dropped.</summary>
    public static volatile bool Enabled = true;

    static void Send(params INPUT[] i) { if (Enabled) SendInput((uint)i.Length, i, Marshal.SizeOf<INPUT>()); }

    public static void Key(ushort scan, bool down)
    {
        int flags = KEYEVENTF_SCANCODE | (down ? 0 : KEYEVENTF_KEYUP);
        if ((scan & 0xFF00) == 0xE000) flags |= KEYEVENTF_EXTENDEDKEY;
        Send(new INPUT { type = INPUT_KEYBOARD, u = new UNION { ki = new KEYBDINPUT { wScan = (ushort)(scan & 0xFF), dwFlags = flags } } });
    }

    /// <summary>G Hub numbering: 1 left, 2 middle, 3 right, 4 back (X1), 5 forward (X2).</summary>
    public static void MouseButton(int button, bool down)
    {
        int f; int data = 0;
        switch (button)
        {
            case 1: f = down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP; break;
            case 2: f = down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP; break;
            case 3: f = down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP; break;
            case 4: f = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP; data = 1; break;
            case 5: f = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP; data = 2; break;
            default: return;
        }
        Send(new INPUT { type = INPUT_MOUSE, u = new UNION { mi = new MOUSEINPUT { dwFlags = f, mouseData = data } } });
    }

    public static void MoveRelative(int dx, int dy) =>
        Send(new INPUT { type = INPUT_MOUSE, u = new UNION { mi = new MOUSEINPUT { dx = dx, dy = dy, dwFlags = MOUSEEVENTF_MOVE } } });

    /// <summary>Absolute move, 0..65535 over the primary monitor (G Hub MoveMouseTo).</summary>
    public static void MoveTo(int x, int y) =>
        Send(new INPUT { type = INPUT_MOUSE, u = new UNION { mi = new MOUSEINPUT { dx = x, dy = y, dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE } } });

    public static void Wheel(int clicks) =>
        Send(new INPUT { type = INPUT_MOUSE, u = new UNION { mi = new MOUSEINPUT { mouseData = clicks * 120, dwFlags = MOUSEEVENTF_WHEEL } } });

    public static POINT CursorPixels() { GetCursorPos(out var p); return p; }

    public static (int x, int y) CursorNormalized()
    {
        GetCursorPos(out var p);
        int w = Math.Max(1, GetSystemMetrics(0) - 1), h = Math.Max(1, GetSystemMetrics(1) - 1);
        return (p.X * 65535 / w, p.Y * 65535 / h);
    }

    public static bool IsVkDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;
    public static bool IsToggled(int vk) => (GetKeyState(vk) & 1) != 0;
}
