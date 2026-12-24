using LyraEuropa.Installer.TestResultGuard;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

/// <summary>The check the CI runs after each test run, the same source file, called without a shell on every platform.</summary>
public sealed class PipelineGuardTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("0", 0, 0, 0, "Completed", 1)]
    [InlineData("1", 1, 0, 1, "Failed", 1)]
    [InlineData("1", 1, 0, 0, "Completed", 1)]
    [InlineData("1", 1, 1, 0, "Failed", 1)]
    [InlineData("1", 1, 1, 1, "Completed", 1)]
    [InlineData("0", 1, 1, 0, "Completed", 1)]
    [InlineData("-1", 1, 1, 0, "Completed", 1)]
    [InlineData("", 1, 1, 0, "Completed", 1)]
    [InlineData("1", 1, 1, 0, "Completed", 0)]
    [InlineData("3", 2, 2, 0, "Completed", 0)]
    public void The_real_trx_guard_checks_execution_and_success(string total, int executed, int passed, int failed, string outcome, int expectedExit)
    {
        WriteReport("tests.trx", total, executed, passed, failed, outcome);

        (int code, string output) = RunGuard();

        code.ShouldBe(expectedExit, output);
        output.ShouldContain(expectedExit == 0 ? $"tests.trx: {executed} executed, {passed} passed, 0 failed." : _temp.Combine("tests.trx"));
    }

    [Theory]
    [InlineData("", "Invalid XML")]
    [InlineData("<TestRun />", "No test summary")]
    [InlineData("<TestRun><ResultSummary outcome=\"Completed\" /></TestRun>", "No test counters")]
    [InlineData("not XML", "Invalid XML")]
    public void The_real_trx_guard_refuses_empty_or_invalid_reports(string text, string reason)
    {
        File.WriteAllText(_temp.Combine("tests.trx"), text);

        (int code, string output) = RunGuard();

        code.ShouldBe(1);
        output.ShouldStartWith(reason);
    }

    [Fact]
    public void The_real_trx_guard_refuses_a_missing_report()
    {
        WriteReport("other.trx", "1", 1, 1, 0, "Completed");

        RunGuard().ShouldBe((1, $"No tests.trx under {_temp.Path}.{Environment.NewLine}"));
    }

    [Fact]
    public void The_real_trx_guard_refuses_a_missing_folder() =>
        RunGuard(_temp.Combine("missing"), "tests.trx").ExitCode.ShouldBe(1);

    [Fact]
    public void The_real_trx_guard_refuses_missing_arguments() => RunGuard(_temp.Path).ExitCode.ShouldBe(1);

    [Fact]
    public void The_real_trx_guard_refuses_one_failed_report_among_several()
    {
        WriteReport("tests.trx", "1", 1, 1, 0, "Completed");
        Directory.CreateDirectory(_temp.Combine("second"));
        WriteReport(Path.Combine("second", "tests.trx"), "1", 1, 0, 1, "Failed");

        RunGuard().ExitCode.ShouldBe(1);
    }

    private void WriteReport(string name, string total, int executed, int passed, int failed, string outcome) =>
        File.WriteAllText(_temp.Combine(name), $"""
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
              <ResultSummary outcome="{outcome}">
                <Counters total="{total}" executed="{executed}" passed="{passed}" failed="{failed}" />
              </ResultSummary>
            </TestRun>
            """);

    private (int ExitCode, string Output) RunGuard() => RunGuard(_temp.Path, "tests.trx");

    private static (int ExitCode, string Output) RunGuard(params string[] arguments)
    {
        using var output = new StringWriter();
        int code = TestReports.Verify(arguments, output, output);
        return (code, output.ToString());
    }
}
