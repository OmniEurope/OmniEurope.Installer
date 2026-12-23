using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;

namespace LyraEuropa.Installer.Setup;

/// <summary>
/// The setup's own lines in the log file that Windows Installer appends its verbose log to. The file is proved writable
/// before anything is changed (<see cref="Open"/>); once the operation runs, a line that cannot be written is traced and
/// never decides the result.
/// </summary>
internal sealed class SetupLog
{
    // UTF-16, like the verbose log Windows Installer appends to this same file.
    private static readonly Encoding LogEncoding = Encoding.Unicode;

    public SetupLog(string filePath)
    {
        FilePath = filePath;
    }

    public string FilePath { get; }

    /// <summary>The log of a run that names none: <paramref name="name"/> and the time, in the user's temporary folder.</summary>
    public static string DefaultPath(string name) =>
        Path.Combine(Path.GetTempPath(), $"{SetupFileNames.Safe(name)}-{DateTime.Now:yyyyMMdd-HHmmss}.log");

    /// <summary>The log path a run was given, made absolute.</summary>
    /// <exception cref="LogUnavailableException">The path is malformed: no log can be written there, the operation must not start.</exception>
    public static string FullPath(string logPath)
    {
        try
        {
            return Path.GetFullPath(logPath);
        }
        catch (Exception exception) when (IsWriteFailure(exception))
        {
            throw new LogUnavailableException(logPath, exception);
        }
    }

    /// <summary>Writes the first line of the operation.</summary>
    /// <exception cref="LogUnavailableException">The file cannot be written: the operation must not start.</exception>
    public void Open(string message)
    {
        try
        {
            Append(message);
        }
        catch (Exception exception) when (IsWriteFailure(exception))
        {
            throw new LogUnavailableException(FilePath, exception);
        }
    }

    /// <summary>Writes one line; false, with a trace, when the file cannot be written.</summary>
    public bool Write(string message)
    {
        try
        {
            Append(message);
            return true;
        }
        catch (Exception exception) when (IsWriteFailure(exception))
        {
            Trace.TraceWarning($"The setup log {FilePath} cannot be written: {exception.Message}");
            return false;
        }
    }

    /// <summary>
    /// Writes the cause of a failure: the type, message and error code of the exception and of the ones it wraps. Neither
    /// the command line (its properties may hold a secret) nor the stack is written. False when the file cannot be written.
    /// </summary>
    public bool WriteFailure(Exception failure)
    {
        var text = new StringBuilder("Setup failed: ");
        for (Exception? cause = failure; cause is not null; cause = cause.InnerException)
        {
            text.Append(cause == failure ? string.Empty : " <- ").Append($"{cause.GetType().Name}: {cause.Message} (0x{cause.HResult:X8})");
        }

        return Write(text.ToString());
    }

    private void Append(string message) =>
        File.AppendAllText(FilePath, $"=== LyraEuropa.Installer.Setup {DateTime.Now:HH:mm:ss}: {message}{Environment.NewLine}", LogEncoding);

    private static bool IsWriteFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException;
}
