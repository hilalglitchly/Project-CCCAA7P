using System.ComponentModel;
using System.Diagnostics;

namespace ClevoCore.Windows;

/// <summary>
/// Manages optional Windows Task Scheduler logon auto-start (HighestPrivileges, no UAC prompt on login).
/// Defaults to OFF; only creates/removes the scheduled task when toggled explicitly by the user.
/// </summary>
public static class StartupManager
{
    public const string TaskName = "ProjectCCCAA7P";
    public const string QuitEventName = @"Local\ProjectCCCAA7P_QuitEvent";

    /// <summary>
    /// Signals a running ProjectCCCAA7P instance to exit gracefully (triggering OnExit fan/WinKey fail-safes).
    /// </summary>
    public static bool TrySignalQuit(string eventName = QuitEventName)
    {
        try
        {
            using EventWaitHandle quitEvent = EventWaitHandle.OpenExisting(eventName);
            return quitEvent.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static bool IsAutoStartEnabled()
    {
        try
        {
            var (exit, _) = RunSchtasks($"/Query /TN \"{TaskName}\"", elevated: false);
            return exit == 0;
        }
        catch
        {
            return false;
        }
    }

    public static (bool Success, string Message) SetAutoStart(bool enable, string? exePath = null, bool highestPrivileges = true)
    {
        if (!enable)
        {
            return DisableAutoStart();
        }

        string targetExe = string.IsNullOrWhiteSpace(exePath)
            ? (Environment.ProcessPath ?? string.Empty)
            : exePath;

        if (!IsValidExecutablePath(targetExe))
        {
            return (false, "Cannot enable auto-start: executable path not found.");
        }

        string args = BuildCreateArguments(targetExe, highestPrivileges);
        var (exit, err) = RunSchtasks(args, elevated: false);
        if (exit == 0)
        {
            return (true, "Auto-start enabled (Task Scheduler).");
        }

        // Creating an /RL HIGHEST task requires a one-time UAC elevation if currently non-admin.
        if (highestPrivileges)
        {
            var (elevExit, elevErr) = RunSchtasks(args, elevated: true);
            if (elevExit == 0)
            {
                return (true, "Auto-start enabled (elevated Task Scheduler).");
            }
            return (false, string.IsNullOrWhiteSpace(elevErr) ? "Auto-start elevation cancelled." : elevErr);
        }

        return (false, string.IsNullOrWhiteSpace(err) ? $"schtasks failed (exit {exit})." : err);
    }

    public static bool IsValidExecutablePath(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        && !path.Contains('"')
        && File.Exists(path);

    public static string BuildCreateArguments(string exePath, bool highestPrivileges)
    {
        string sanitized = exePath.Replace("\"", string.Empty);
        string runLevel = highestPrivileges ? "HIGHEST" : "LIMITED";
        // /TR wraps the exe path in escaped quotes so paths with spaces launch cleanly.
        return $"/Create /F /SC ONLOGON /TN \"{TaskName}\" /TR \"\\\"{sanitized}\\\" --minimized\" /RL {runLevel}";
    }

    private static (bool Success, string Message) DisableAutoStart()
    {
        string args = $"/Delete /F /TN \"{TaskName}\"";
        var (exit, err) = RunSchtasks(args, elevated: false);
        if (exit == 0)
        {
            return (true, "Auto-start disabled.");
        }

        if (!IsAutoStartEnabled())
        {
            return (true, "Auto-start already disabled.");
        }

        var (elevExit, elevErr) = RunSchtasks(args, elevated: true);
        return elevExit == 0
            ? (true, "Auto-start disabled.")
            : (false, string.IsNullOrWhiteSpace(elevErr) ? err : elevErr);
    }

    private static (int ExitCode, string Error) RunSchtasks(string arguments, bool elevated)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = arguments,
                UseShellExecute = elevated,
                CreateNoWindow = !elevated,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardError = !elevated,
                RedirectStandardOutput = !elevated,
            };

            if (elevated)
            {
                psi.Verb = "runas";
            }

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return (-1, "Failed to start schtasks.exe.");
            }

            string stderr = elevated ? string.Empty : proc.StandardError.ReadToEnd().Trim();
            proc.WaitForExit(10_000);
            return (proc.ExitCode, stderr);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (1223, "UAC prompt cancelled.");
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
