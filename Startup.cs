using Microsoft.Win32;

namespace MrController;

internal static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "mrController";
    private static string Command => $"\"{Environment.ProcessPath}\" --inicio";

    public static bool Enabled
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            return string.Equals(run?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void SetEnabled(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
            run.SetValue(Name, Command);
        else if (string.Equals(run.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase))
            run.DeleteValue(Name, throwOnMissingValue: false);
    }
}
