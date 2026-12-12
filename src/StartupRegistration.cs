using System;
using System.Runtime.InteropServices;
using System.Security.Principal;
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

    // An installed per-user logon task replaces the Run entry. Only manage the
    // task for this account, this executable and its interactive, limited action.
    private static dynamic FindLogonTask()
    {
        try
        {
            string sid, user;
            using (var identity = WindowsIdentity.GetCurrent())
            {
                sid = identity.User.Value;
                user = identity.Name;
            }
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type == null) return null;
            dynamic service = Activator.CreateInstance(type);
            service.Connect();
            dynamic task = service.GetFolder(@"\").GetTask(ValueName + "-" + sid);
            dynamic definition = task.Definition;
            if (definition.Principal.RunLevel != 0 || definition.Principal.LogonType != 3 ||
                definition.Actions.Count != 1 || definition.Triggers.Count != 1 ||
                definition.Triggers.Item(1).Type != 9 || !definition.Triggers.Item(1).Enabled) return null;
            string triggerUser = definition.Triggers.Item(1).UserId;
            if (!string.Equals(triggerUser, user, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(triggerUser, sid, StringComparison.OrdinalIgnoreCase)) return null;
            dynamic action = definition.Actions.Item(1);
            if (action.Type != 0 || !string.Equals((string)action.Path, Application.ExecutablePath,
                StringComparison.OrdinalIgnoreCase) || (string)action.Arguments != "--startup") return null;
            return task;
        }
        catch (COMException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return null; }
    }

    public static bool Enabled
    {
        get
        {
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey))
                if (run != null && string.Equals(run.GetValue(ValueName) as string,
                    Command, StringComparison.OrdinalIgnoreCase)) return true;
            dynamic task = FindLogonTask();
            try { return task != null && (bool)task.Enabled; }
            catch (COMException error) { throw new System.IO.IOException("无法读取登录启动任务。", error); }
        }
    }

    public static void SetEnabled(bool enabled)
    {
        dynamic task = FindLogonTask();
        if (task != null)
        {
            try { task.Enabled = enabled; }
            catch (COMException error) { throw new System.IO.IOException("无法更新登录启动任务。", error); }
        }
        if (!enabled || task != null)
        {
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (run != null && string.Equals(run.GetValue(ValueName) as string, Command,
                    StringComparison.OrdinalIgnoreCase)) run.DeleteValue(ValueName, false);
            return;
        }

        using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
            run.SetValue(ValueName, Command, RegistryValueKind.String);
    }
}
