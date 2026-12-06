using System;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DesktopLayoutOrganizer";

    private static string Command
    {
        get { return "\"" + Application.ExecutablePath + "\" --startup"; }
    }

    public static bool Enabled
    {
        get
        {
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey))
                return run != null && string.Equals(run.GetValue(ValueName) as string,
                    Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (run != null) run.DeleteValue(ValueName, false);
            return;
        }

        using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
            run.SetValue(ValueName, Command, RegistryValueKind.String);
    }
}
