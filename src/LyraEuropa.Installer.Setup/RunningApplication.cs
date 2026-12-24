using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LyraEuropa.Installer.Setup;

/// <summary>
/// Closes the product before its files are replaced: ask its windows to close, wait, then let the user decide. Without
/// anybody to ask (quiet mode), the process is ended and the log says so. Only instances started from the install folder
/// are touched (a development build running elsewhere is left alone).
/// </summary>
internal static class RunningApplication
{
    private const uint QueryLimitedInformation = 0x1000;

    /// <summary>How long an application has to close, saving included, before the user is asked or the process is ended.</summary>
    public static readonly TimeSpan GracePeriod = TimeSpan.FromSeconds(5);

    /// <summary>Closes every instance of the product started from <paramref name="installFolder"/>; false when the user prefers to stop there.</summary>
    /// <param name="installFolder">The folder the product is installed in.</param>
    /// <param name="mainExecutable">The product's executable, relative to that folder.</param>
    /// <param name="gracePeriod">How long the instances have to close by themselves.</param>
    /// <param name="ask">Asks the user what to do with an instance that stays open; null when there is nobody to ask.</param>
    /// <param name="log">Receives what is done.</param>
    public static bool Close(string installFolder, string mainExecutable, TimeSpan gracePeriod, Func<RunningAnswer>? ask, Action<string> log)
    {
        while (true)
        {
            List<Process> open = Instances(installFolder, mainExecutable, log);
            try
            {
                open.ForEach(process => AskToClose(process, log));
                DateTime deadline = DateTime.UtcNow + gracePeriod;
                open.RemoveAll(process => HasExited(process, deadline));
                if (open.Count == 0)
                {
                    return true;
                }

                RunningAnswer answer = ask?.Invoke() ?? RunningAnswer.ForceClose;
                if (answer == RunningAnswer.Cancel)
                {
                    log("The application is still open and the user stopped the setup: nothing was changed");
                    return false;
                }

                if (answer == RunningAnswer.ForceClose)
                {
                    open.ForEach(process => End(process, gracePeriod, log));
                    return true;
                }
            }
            finally
            {
                open.ForEach(process => process.Dispose());
            }
        }
    }

    // The instances started from the install folder; the others are left running, and the log says why.
    private static List<Process> Instances(string installFolder, string mainExecutable, Action<string> log)
    {
        var instances = new List<Process>();
        string name = Path.GetFileNameWithoutExtension(mainExecutable);
        string folder = Path.GetFullPath(installFolder).TrimEnd('\\') + "\\";
        foreach (Process process in Process.GetProcessesByName(name))
        {
            string? path = ImagePath(process.Id);
            if (path is not null && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
            {
                instances.Add(process);
                continue;
            }

            // Left running: its files may then be replaced only after a restart (3010).
            log(path is null
                ? $"{name} (PID {process.Id}): image path unreadable ({Marshal.GetLastWin32Error()}), left running"
                : $"{name} (PID {process.Id}) runs from {path}, outside {folder}: left running");
            process.Dispose();
        }

        return instances;
    }

    private static void AskToClose(Process process, Action<string> log)
    {
        log($"Closing {process.ProcessName} (PID {process.Id})");
        try
        {
            process.CloseMainWindow();
        }
        catch (InvalidOperationException exception)
        {
            log($"PID {process.Id} closed by itself: {exception.Message}");
        }
    }

    // An application started with administrator rights does not let a setup without them wait for it: it counts as open.
    private static bool HasExited(Process process, DateTime deadline)
    {
        try
        {
            return process.WaitForExit((int)Math.Max(0, (deadline - DateTime.UtcNow).TotalMilliseconds));
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    private static void End(Process process, TimeSpan gracePeriod, Action<string> log)
    {
        log($"PID {process.Id} did not close within {gracePeriod.TotalSeconds:0} s: ending it, its unsaved work is lost");
        try
        {
            process.Kill();
            process.WaitForExit((int)gracePeriod.TotalMilliseconds);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            log($"Could not end PID {process.Id}: {exception.Message}");
        }
    }

    // QueryFullProcessImageName needs only the limited query right, granted on processes of other
    // sessions and integrity levels where Process.MainModule (which reads the process memory) fails.
    private static string? ImagePath(int processId)
    {
        IntPtr handle = OpenProcess(QueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var buffer = new StringBuilder(32768);
            int size = buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString(0, size) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
