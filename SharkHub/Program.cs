using SharkHub.Core;

namespace SharkHub;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        using var single = new Mutex(true, "SharkHub.SingleInstance", out bool first);
        if (!first)
        {
            NativeUi.ShowExisting();
            return;
        }
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        // Stop the official app: two programs on the same HID channel steal each other's acknowledgments.
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("AttackShark"))
            try { p.Kill(); } catch { }

        using var controller = new Controller();
        var form = new MainForm(controller, startHidden: args.Contains("--tray") || (controller.Config.StartMinimized && args.Contains("--autostart")));
        Application.Run(form);
    }
}
