using System;
using System.Threading.Tasks;

namespace LyraEuropa.Installer.Setup;

/// <summary>What the wizard does once the run it started with administrator rights (<c>Elevation.Relaunch</c>) is over.</summary>
internal static class ElevatedRun
{
    /// <summary>
    /// The exit code of the elevated instance; or no code and the message to show: the prompt was declined, or the setup
    /// could not start the instance, and the cause then goes to the log and to the message.
    /// </summary>
    public static (int? ExitCode, string Problem) Read(Task<int?> run, SetupLog log, WizardText text)
    {
        Exception? failure = run.Exception?.GetBaseException();
        if (failure is null && run.Result is int code)
        {
            return (code, string.Empty);
        }

        string? logPath = failure is not null && log.WriteFailure(failure) ? log.FilePath : null;
        return (null, text.ElevationProblem(failure?.Message, logPath));
    }
}
