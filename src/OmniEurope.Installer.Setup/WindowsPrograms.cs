using System;
using System.IO;

namespace OmniEurope.Installer.Setup;

/// <summary>Windows programs the setup starts, always by their full path.</summary>
internal static class WindowsPrograms
{
    /// <summary>Explorer by its full path: a relative name would first be looked for next to the setup program (planting).</summary>
    public static string Explorer =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
}
