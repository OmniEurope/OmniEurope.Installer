namespace OmniEurope.Installer.Building;

/// <summary>Which writer produces the MSI database.</summary>
public enum MsiDatabaseEngine
{
    /// <summary>Windows Installer (msi.dll) on Windows, the managed writer on every other platform.</summary>
    Automatic,

    /// <summary>Windows Installer's own msi.dll: Windows only.</summary>
    WindowsInstaller,

    /// <summary>The managed writer of this package: no Windows component, so it also runs on Linux and macOS.</summary>
    Managed,
}
