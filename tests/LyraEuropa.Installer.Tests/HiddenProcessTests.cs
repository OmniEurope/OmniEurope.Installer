using Shouldly;

namespace LyraEuropa.Installer.Tests;

/// <summary>The refusals that <see cref="RunningApplicationTests"/> relies on come from Windows, whoever runs the tests.</summary>
public sealed class HiddenProcessTests
{
    // Every user has it by default on a workstation and on a server, turned off, and no test needs it.
    private const string Harmless = "SeIncreaseWorkingSetPrivilege";

    [WindowsFact]
    public void A_privilege_given_up_is_gone_and_cannot_be_turned_on_again()
    {
        ProcessPrivilege.TryEnable(Harmless).ShouldBeTrue("the test needs a privilege to give up");
        ProcessPrivilege.IsHeld(Harmless).ShouldBeTrue();

        ProcessPrivilege.GiveUp(Harmless);

        ProcessPrivilege.IsHeld(Harmless).ShouldBeFalse();
        ProcessPrivilege.TryEnable(Harmless).ShouldBeFalse();
    }

    [WindowsFact]
    public void The_debug_privilege_is_gone_once_given_up_and_giving_it_up_again_changes_nothing()
    {
        ProcessPrivilege.GiveUp(ProcessPrivilege.Debug);
        ProcessPrivilege.GiveUp(ProcessPrivilege.Debug);

        ProcessPrivilege.IsHeld(ProcessPrivilege.Debug).ShouldBeFalse();
        ProcessPrivilege.TryEnable(ProcessPrivilege.Debug).ShouldBeFalse();
    }

    [WindowsTheory]
    [InlineData(HiddenProcess.WaitOnly, "to read its path")]
    [InlineData(HiddenProcess.Nothing, "to read its path")]
    [InlineData(HiddenProcess.PathOnly, "to wait for its end")]
    [InlineData(HiddenProcess.PathAndWait, "to end it")]
    public void A_refusal_that_Windows_does_not_apply_is_reported_as_such(string access, string right)
    {
        // The test process itself: its access rules are left alone, so Windows refuses nothing.
        InvalidOperationException error = Should.Throw<InvalidOperationException>(() => HiddenProcess.Verify(Environment.ProcessId, access));

        error.Message.ShouldContain(right);
        error.Message.ShouldContain("is granted, expected refused (error 5)");
        error.Message.ShouldContain("not in effect");
    }

    [WindowsFact]
    public void Access_rules_that_refuse_nothing_are_in_effect_on_an_ordinary_process() =>
        Should.NotThrow(() => HiddenProcess.Verify(Environment.ProcessId, HiddenProcess.Everything));
}
