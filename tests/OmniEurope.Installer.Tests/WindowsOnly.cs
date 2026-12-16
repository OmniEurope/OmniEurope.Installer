using System.Runtime.CompilerServices;

namespace OmniEurope.Installer.Tests;

/// <summary>
/// The condition behind <see cref="WindowsFactAttribute"/> and <see cref="WindowsTheoryAttribute"/>: the test needs
/// Windows (msi.dll, cmd.exe, ACLs, Windows file names and paths).
/// </summary>
public static class WindowsOnly
{
    public const string Reason =
        "Needs Windows (msi.dll, Windows processes, ACLs or Windows path rules): not applicable on this platform.";

    public static bool IsWindows => OperatingSystem.IsWindows();
}

/// <summary>A fact that needs Windows: reported as skipped, with its reason, on any other platform.</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        Skip = WindowsOnly.Reason;
        SkipUnless = nameof(WindowsOnly.IsWindows);
        SkipType = typeof(WindowsOnly);
    }
}

/// <summary>A theory that needs Windows: reported as skipped, with its reason, on any other platform.</summary>
public sealed class WindowsTheoryAttribute : TheoryAttribute
{
    public WindowsTheoryAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        Skip = WindowsOnly.Reason;
        SkipUnless = nameof(WindowsOnly.IsWindows);
        SkipType = typeof(WindowsOnly);
    }
}
