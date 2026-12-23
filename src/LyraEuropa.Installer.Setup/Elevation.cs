using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Windows.Forms;

namespace LyraEuropa.Installer.Setup;

/// <summary>
/// Administrator rights: the setup starts without them, and runs again with them (UAC prompt) only for a per-machine
/// operation.
/// </summary>
internal static class Elevation
{
    private const int Cancelled = 1223;

    /// <summary>Whether this process runs with administrator rights (an elevated token, not just an administrator account).</summary>
    public static bool IsElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>
    /// Runs this setup again with administrator rights, from a private copy (see <see cref="PrivateCopy"/>), and waits for
    /// it; its exit code, or null when the UAC prompt was declined. Any other failure is thrown.
    /// </summary>
    /// <exception cref="Win32Exception">Windows refused to start the elevated instance for another reason than a declined prompt.</exception>
    public static int? Relaunch(IReadOnlyList<string> arguments)
    {
        using PrivateCopy copy = PrivateCopy.Create(Application.ExecutablePath, Path.GetTempPath());
        try
        {
            using Process process = Process.Start(copy.StartInfo(SetupCommandLine.Format(arguments)))
                ?? throw new IOException("Windows did not start the setup with administrator rights.");
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == Cancelled)
        {
            return null;
        }
    }
}
