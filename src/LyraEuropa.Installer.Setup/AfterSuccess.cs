using System;
using System.ComponentModel;
using System.IO;
using System.Security;

namespace LyraEuropa.Installer.Setup;

/// <summary>
/// Housekeeping once Windows Installer has succeeded: the product is installed (or removed) whatever happens next, so a
/// step that fails is reported and never turns the result into a failure.
/// </summary>
internal static class AfterSuccess
{
    /// <summary>Runs <paramref name="step"/>; a denied or failed registry, file or process call is reported to <paramref name="report"/>.</summary>
    public static void Run(string description, Action step, Action<string> report)
    {
        try
        {
            step();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException
                                              or Win32Exception or InvalidOperationException)
        {
            report($"{description} failed, the operation itself succeeded: {exception.Message}");
        }
    }
}
