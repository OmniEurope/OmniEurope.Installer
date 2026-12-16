using System.Runtime.CompilerServices;
using OmniEurope.Installer.Tests;

namespace OmniEurope.Installer.IntegrationTests;

/// <summary>
/// The condition behind <see cref="IntegrationFactAttribute"/>: a Windows machine on which the user opted in with
/// <see cref="FixtureProduct.OptInVariable"/>=1 (CI, Windows Sandbox). Opting in without administrator rights is not
/// a reason to skip: the fixture then fails the run, because the opt-in states that this machine is disposable.
/// </summary>
public static class IntegrationOptIn
{
    public const string Reason =
        $"Installs a product machine-wide and needs Windows: set {FixtureProduct.OptInVariable}=1 on a disposable Windows machine (CI, Windows Sandbox) to run it.";

    public static bool IsEnabled =>
        WindowsOnly.IsWindows && Environment.GetEnvironmentVariable(FixtureProduct.OptInVariable) == "1";
}

/// <summary>A scenario that really installs the fixture: reported as skipped, with its reason, unless opted in on Windows.</summary>
public sealed class IntegrationFactAttribute : FactAttribute
{
    public IntegrationFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        Skip = IntegrationOptIn.Reason;
        SkipUnless = nameof(IntegrationOptIn.IsEnabled);
        SkipType = typeof(IntegrationOptIn);
    }
}
