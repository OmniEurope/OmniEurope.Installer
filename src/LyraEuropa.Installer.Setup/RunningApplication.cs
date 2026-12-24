using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LyraEuropa.Installer.Setup;

/// <summary>
/// Closes the product before its files are replaced: ask its windows to close, wait, then let the user decide. Without
/// anybody to ask (quiet mode), the process is ended and the log says so. Only instances started from the install folder
/// are touched (a development build running elsewhere is left alone). Windows can refuse the path of a process, that of an
/// application that is closing included: such a process is waited for, within the same limit, and never ended.
/// </summary>
internal static class RunningApplication
{
    private const uint QueryLimitedInformation = 0x1000;
    private const uint Synchronize = 0x100000;
    private const int NoSuchProcess = 87;
    private const uint Signaled = 0;

    // How often a path that cannot be read is tried again.
    private static readonly TimeSpan PathRetry = TimeSpan.FromMilliseconds(100);

    /// <summary>How long an application has to close, saving included, before the user is asked or the process is ended.</summary>
    public static readonly TimeSpan GracePeriod = TimeSpan.FromSeconds(5);

    /// <summary>Closes every instance of the product started from <paramref name="installFolder"/>; false when the user prefers to stop there.</summary>
    /// <param name="installFolder">The folder the product is installed in.</param>
    /// <param name="mainExecutable">The product's executable, relative to that folder.</param>
    /// <param name="gracePeriod">How long the instances have to close by themselves, and a process without a readable path to end or to show it.</param>
    /// <param name="ask">Asks the user what to do with an instance that stays open; null when there is nobody to ask.</param>
    /// <param name="log">Receives what is done.</param>
    public static bool Close(string installFolder, string mainExecutable, TimeSpan gracePeriod, Func<RunningAnswer>? ask, Action<string> log)
    {
        while (true)
        {
            List<Process> open = Instances(installFolder, mainExecutable, gracePeriod, log);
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
    private static List<Process> Instances(string installFolder, string mainExecutable, TimeSpan gracePeriod, Action<string> log)
    {
        var instances = new List<Process>();
        string name = Path.GetFileNameWithoutExtension(mainExecutable);
        string folder = Path.GetFullPath(installFolder).TrimEnd('\\') + "\\";
        DateTime deadline = DateTime.UtcNow + gracePeriod;
        foreach (Process process in Process.GetProcessesByName(name))
        {
            string? path = ImagePath(process.Id, out int error);
            if (path is null)
            {
                log($"{name} (PID {process.Id}): image path unreadable ({error}), waiting for the process to end or for its path");
                path = WaitForPath(process, deadline, out bool ended);
                if (ended)
                {
                    log($"PID {process.Id} ended");
                    process.Dispose();
                    continue;
                }
            }

            if (path is not null && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
            {
                instances.Add(process);
                continue;
            }

            // Left running: its files may then be replaced only after a restart (3010).
            log(path is null
                ? $"{name} (PID {process.Id}): image path still unreadable after {gracePeriod.TotalSeconds:0} s, so it may run from the install folder: left running, the files it holds are replaced at the next restart"
                : $"{name} (PID {process.Id}) runs from {path}, outside {folder}: left running");
            process.Dispose();
        }

        return instances;
    }

    // The path, read again until the process ends or the deadline passes; null when it stays unknown.
    private static string? WaitForPath(Process process, DateTime deadline, out bool ended)
    {
        while (true)
        {
            DateTime next = DateTime.UtcNow + PathRetry;
            ended = HasExited(process, next);
            string? path = ended ? null : ImagePath(process.Id, out _);
            if (ended || path is not null || DateTime.UtcNow >= deadline)
            {
                return path;
            }

            // A process that cannot be waited for is answered at once: keep the pace.
            TimeSpan rest = next - DateTime.UtcNow;
            if (rest > TimeSpan.Zero)
            {
                Thread.Sleep(rest);
            }
        }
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

    // An application started with administrator rights does not let a setup without them wait for it: it is open as long as
    // the process list, which needs no right on it, holds it. Process.WaitForExit does not tell the two cases apart.
    private static bool HasExited(Process process, DateTime deadline)
    {
        IntPtr handle = OpenProcess(Synchronize, false, process.Id);
        if (handle == IntPtr.Zero)
        {
            return Marshal.GetLastWin32Error() == NoSuchProcess || !IsListed(process);
        }

        try
        {
            return WaitForSingleObject(handle, (uint)Math.Max(0, (deadline - DateTime.UtcNow).TotalMilliseconds)) == Signaled;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static bool IsListed(Process process)
    {
        Process[] running = Process.GetProcessesByName(process.ProcessName);
        bool listed = Array.Exists(running, other => other.Id == process.Id);
        Array.ForEach(running, other => other.Dispose());
        return listed;
    }

    private static void End(Process process, TimeSpan gracePeriod, Action<string> log)
    {
        log($"PID {process.Id} did not close within {gracePeriod.TotalSeconds:0} s: ending it, its unsaved work is lost");
        try
        {
            process.Kill();
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            log($"Could not end PID {process.Id}: {exception.Message}");
        }

        // Even when it could not be ended: an application that is already closing refuses it.
        if (!HasExited(process, DateTime.UtcNow + gracePeriod))
        {
            log($"PID {process.Id} is still running: the files it holds are replaced at the next restart");
        }
    }

    // QueryFullProcessImageName needs only the limited query right, granted on processes of other
    // sessions and integrity levels where Process.MainModule (which reads the process memory) fails.
    private static string? ImagePath(int processId, out int error)
    {
        IntPtr handle = OpenProcess(QueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero)
        {
            error = Marshal.GetLastWin32Error();
            return null;
        }

        try
        {
            var buffer = new StringBuilder(32768);
            int size = buffer.Capacity;
            bool read = QueryFullProcessImageName(handle, 0, buffer, ref size);
            error = read ? 0 : Marshal.GetLastWin32Error();
            return read ? buffer.ToString(0, size) : null;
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
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
