using Shouldly;

namespace OmniEurope.Installer.Tests;

public sealed class IsolatedMachineTests
{
    private const string Developer = "developer";

    private static Func<string, string?> Environment(params (string Name, string Value)[] variables) =>
        name => variables.Where(variable => variable.Name == name).Select(variable => variable.Value).FirstOrDefault();

    [Fact]
    public void Nothing_is_enabled_on_a_machine_without_the_opt_in()
    {
        IsolatedMachine.Decide(Environment(), Developer).ShouldBeFalse();
    }

    [Theory]
    [InlineData("0")]
    [InlineData("true")]
    [InlineData("")]
    public void Only_the_value_1_opts_in(string value)
    {
        IsolatedMachine.Decide(Environment((IsolatedMachine.OptInVariable, value), (IsolatedMachine.DisposableVariable, "1")), Developer)
            .ShouldBeFalse();
    }

    [Fact]
    public void The_opt_in_alone_is_refused_because_it_does_not_prove_the_machine_is_disposable()
    {
        IsolatedMachine.Decide(Environment((IsolatedMachine.OptInVariable, "1")), Developer).ShouldBeFalse();
    }

    [Fact]
    public void A_proof_of_isolation_alone_does_not_opt_in()
    {
        IsolatedMachine.Decide(Environment((IsolatedMachine.DisposableVariable, "1")), "WDAGUtilityAccount").ShouldBeFalse();
    }

    [Fact]
    public void A_hosted_runner_that_is_not_github_hosted_is_not_disposable()
    {
        IsolatedMachine.Decide(
                Environment((IsolatedMachine.OptInVariable, "1"), ("GITHUB_ACTIONS", "true"), ("RUNNER_ENVIRONMENT", "self-hosted")), Developer)
            .ShouldBeFalse();
    }

    [Theory]
    [InlineData("WDAGUtilityAccount")]
    [InlineData("wdagutilityaccount")]
    public void Windows_Sandbox_is_recognised_by_its_account(string user)
    {
        IsolatedMachine.Decide(Environment((IsolatedMachine.OptInVariable, "1")), user).ShouldBeTrue();
    }

    [Fact]
    public void A_github_hosted_runner_is_recognised()
    {
        IsolatedMachine.Decide(
                Environment((IsolatedMachine.OptInVariable, "1"), ("GITHUB_ACTIONS", "true"), ("RUNNER_ENVIRONMENT", "github-hosted")), Developer)
            .ShouldBeTrue();
    }

    [Fact]
    public void A_throwaway_vm_declares_itself_with_the_disposable_variable()
    {
        IsolatedMachine.Decide(Environment((IsolatedMachine.OptInVariable, "1"), (IsolatedMachine.DisposableVariable, "1")), Developer)
            .ShouldBeTrue();
    }
}
