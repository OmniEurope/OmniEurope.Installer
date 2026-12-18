using System.Runtime.CompilerServices;
using Xunit.v3;

namespace OmniEurope.Installer.Tests;

/// <summary>
/// The condition behind every test that installs on the machine it runs on (<see cref="IsolatedMachineFactAttribute"/>
/// here, <c>IntegrationFactAttribute</c> in the integration project). Such a test never runs on a developer machine or
/// on a plain build agent: it needs Windows, the opt-in <see cref="OptInVariable"/>=1, and one proof that the machine is
/// disposable (<see cref="Decide"/>). Elsewhere it is reported as skipped with <see cref="Reason"/>, never as passed.
/// </summary>
public static class IsolatedMachine
{
    /// <summary>States that the tests may install here. Not enough on its own: see <see cref="DisposableVariable"/>.</summary>
    public const string OptInVariable = "OE_INSTALLER_INTEGRATION";

    /// <summary>
    /// Set to 1 only in the image of a throwaway machine (virtual machine, Windows container): never in a user or
    /// machine profile of a working PC. Windows Sandbox and GitHub-hosted runners are recognised without it.
    /// </summary>
    public const string DisposableVariable = "OE_INSTALLER_DISPOSABLE_MACHINE";

    public const string Reason =
        "Installs on the machine it runs on, so it runs only on a disposable Windows machine: set "
        + $"{OptInVariable}=1 together with {DisposableVariable}=1 inside a throwaway VM or container "
        + "(Windows Sandbox and GitHub-hosted runners are recognised without the second variable).";

    private const string WindowsSandboxUser = "WDAGUtilityAccount";

    public static bool IsEnabled =>
        WindowsOnly.IsWindows && Decide(Environment.GetEnvironmentVariable, Environment.UserName);

    /// <summary>Opted in, and the machine proves it is disposable (the opt-in alone is refused).</summary>
    public static bool Decide(Func<string, string?> environment, string userName) =>
        environment(OptInVariable) == "1" && IsDisposable(environment, userName);

    private static bool IsDisposable(Func<string, string?> environment, string userName) =>
        string.Equals(userName, WindowsSandboxUser, StringComparison.OrdinalIgnoreCase)
        || (environment("GITHUB_ACTIONS") == "true" && environment("RUNNER_ENVIRONMENT") == "github-hosted")
        || environment(DisposableVariable) == "1";
}

/// <summary>
/// A fact that installs on the host (even an administrative image through <c>msiexec /a</c>): skipped, with its reason,
/// unless <see cref="IsolatedMachine.IsEnabled"/>. Carries the trait <c>Category=Isolated</c> for filtering.
/// </summary>
public sealed class IsolatedMachineFactAttribute : FactAttribute, ITraitAttribute
{
    public IsolatedMachineFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        Skip = IsolatedMachine.Reason;
        SkipUnless = nameof(IsolatedMachine.IsEnabled);
        SkipType = typeof(IsolatedMachine);
    }

    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
        [new KeyValuePair<string, string>("Category", "Isolated")];
}
