using System.Runtime.CompilerServices;
using Xunit.v3;
using LyraEuropa.Installer.Tests;

namespace LyraEuropa.Installer.IntegrationTests;

/// <summary>
/// The condition behind <see cref="IntegrationFactAttribute"/>: a Windows machine that opted in with
/// <see cref="FixtureProduct.OptInVariable"/>=1 and proves it is disposable (<see cref="IsolatedMachine.Decide"/>:
/// CI runner, Windows Sandbox, or a throwaway VM that sets <see cref="IsolatedMachine.DisposableVariable"/>=1). Opting in
/// without administrator rights is not a reason to skip: the fixture then fails the run, because the opt-in states that
/// this machine is disposable.
/// </summary>
public static class IntegrationOptIn
{
    public const string Reason = IsolatedMachine.Reason;

    public static bool IsEnabled => IsolatedMachine.IsEnabled;
}

/// <summary>A scenario that really installs the fixture: reported as skipped, with its reason, unless on an isolated Windows machine.</summary>
public sealed class IntegrationFactAttribute : FactAttribute, ITraitAttribute
{
    public IntegrationFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        Skip = IntegrationOptIn.Reason;
        SkipUnless = nameof(IntegrationOptIn.IsEnabled);
        SkipType = typeof(IntegrationOptIn);
    }

    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
        [new KeyValuePair<string, string>("Category", "Isolated")];
}
