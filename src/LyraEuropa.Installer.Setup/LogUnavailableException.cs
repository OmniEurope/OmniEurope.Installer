using System;
using System.IO;

namespace LyraEuropa.Installer.Setup;

/// <summary>The log of the operation cannot be written: found before Windows Installer is called, so nothing is installed or removed.</summary>
internal sealed class LogUnavailableException : IOException
{
    public LogUnavailableException(string logPath, Exception cause)
        : base($"The log file {logPath} cannot be written, so the operation was not started: {cause.Message}", cause)
    {
    }
}
