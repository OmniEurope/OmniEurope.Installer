using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace LyraEuropa.Installer.Setup;

/// <summary>
/// Closes the product before its files are replaced: ask its windows to close, wait, then let the user decide. Without
/// anybody to ask (quiet mode), the process is ended and the log says so. Only instances started from the install folder
/// are touched (a development build running elsewhere is left alone). Windows can refuse the path of a process, that of an
/// application that is closing included: such a process is waited for, within the same limit, and never ended.
/// </summary>
internal static class RunningApplication
{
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
        string name = Path.GetFileNameWithoutExtension(mainExecutable);
        while (true)
        {
            List<ApplicationProcess> open = Instances(installFolder, name, gracePeriod, log);
            try
            {
                open.ForEach(process => AskToClose(process, name, log));
                DateTime deadline = DateTime.UtcNow + gracePeriod;
                // Those that ended stay held too, until the finally block: none is dropped without being disposed.
                List<ApplicationProcess> stayed = open.FindAll(process => !process.HasExited(deadline));
                if (stayed.Count == 0)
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
                    stayed.ForEach(process => End(process, gracePeriod, log));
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
    private static List<ApplicationProcess> Instances(string installFolder, string name, TimeSpan gracePeriod, Action<string> log)
    {
        var instances = new List<ApplicationProcess>();
        string folder = Path.GetFullPath(installFolder).TrimEnd('\\') + "\\";
        DateTime deadline = DateTime.UtcNow + gracePeriod;
        foreach (Process listed in Process.GetProcessesByName(name))
        {
            var process = new ApplicationProcess(listed, name);
            string? path = process.ImagePath(out int error);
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
    private static string? WaitForPath(ApplicationProcess process, DateTime deadline, out bool ended)
    {
        while (true)
        {
            ended = process.HasExited(DateTime.UtcNow + PathRetry);
            string? path = ended ? null : process.ImagePath(out _);
            if (ended || path is not null || DateTime.UtcNow >= deadline)
            {
                return path;
            }
        }
    }

    private static void AskToClose(ApplicationProcess process, string name, Action<string> log)
    {
        log($"Closing {name} (PID {process.Id})");
        try
        {
            process.AskToClose();
        }
        catch (InvalidOperationException exception)
        {
            log($"PID {process.Id} closed by itself: {exception.Message}");
        }
    }

    private static void End(ApplicationProcess process, TimeSpan gracePeriod, Action<string> log)
    {
        // The question can stay on the screen for long: the application may have closed by itself meanwhile.
        if (process.HasExited(DateTime.UtcNow))
        {
            log($"PID {process.Id} ended");
            return;
        }

        log($"PID {process.Id} did not close within {gracePeriod.TotalSeconds:0} s: ending it, its unsaved work is lost");
        string? refusal = process.End();
        if (refusal is not null)
        {
            log($"Could not end PID {process.Id}: {refusal}");
        }

        // Even when it could not be ended: an application that is already closing refuses it.
        if (!process.HasExited(DateTime.UtcNow + gracePeriod))
        {
            log($"PID {process.Id} is still running: the files it holds are replaced at the next restart");
        }
    }
}
