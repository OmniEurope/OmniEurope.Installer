using System.ComponentModel;
using System.Security;
using System.Text;
using LyraEuropa.Installer.Setup;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

/// <summary>What the setup host writes in its log, and what a log or a housekeeping step that fails does to the result.</summary>
public sealed class SetupLogTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void A_log_that_cannot_be_written_stops_the_operation_before_it_starts_with_1622()
    {
        string path = _temp.Combine("missing", "setup.log");

        LogUnavailableException failure = Should.Throw<LogUnavailableException>(() => new SetupLog(path).Open("Install App"));

        failure.Message.ShouldContain(path);
        failure.InnerException.ShouldBeOfType<DirectoryNotFoundException>();
        MsiCommandLines.FailureCode(failure).ShouldBe(1622u);
        MsiCommandLines.FailureCode(new IOException("disk full")).ShouldBe(1603u);
    }

    [Fact]
    public void A_line_that_cannot_be_written_once_the_operation_runs_is_not_an_error()
    {
        var log = new SetupLog(_temp.Combine("folder", "setup.log"));
        Directory.CreateDirectory(_temp.Combine("folder"));
        log.Open("Install App");
        Directory.Delete(_temp.Combine("folder"), recursive: true);

        log.Write("Windows Installer result: 0").ShouldBeFalse();
    }

    [Fact]
    public void A_failure_is_written_with_its_cause_and_code_but_no_stack()
    {
        var log = new SetupLog(_temp.Combine("setup.log"));
        log.Open("Install App");

        log.WriteFailure(Thrown()).ShouldBeTrue();

        string text = File.ReadAllText(log.FilePath, Encoding.Unicode);
        text.ShouldContain("Install App");
        text.ShouldContain("Setup failed: InvalidDataException: package changed (0x80131501) <- IOException: disk full (0x80131620)");
        text.ShouldNotContain(nameof(Thrown));
    }

    [Fact]
    public void The_default_log_is_a_log_file_in_the_temporary_folder()
    {
        string path = SetupLog.DefaultPath("Acme/App-Setup");

        Path.GetDirectoryName(path).ShouldBe(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar));
        Path.GetFileName(path).ShouldMatch(@"^Acme_App-Setup-\d{8}-\d{6}\.log$");
    }

    public static TheoryData<Exception> HousekeepingFailures =>
        [new IOException("denied"), new UnauthorizedAccessException("denied"), new SecurityException("denied"), new Win32Exception(5, "denied"), new InvalidOperationException("denied")];

    [Theory]
    [MemberData(nameof(HousekeepingFailures), DisableDiscoveryEnumeration = true)]
    public void A_step_that_fails_after_the_installation_succeeded_is_reported_not_thrown(Exception failure)
    {
        var reported = new List<string>();

        AfterSuccess.Run("Removing the former setup entries", () => throw failure, reported.Add);

        reported.ShouldBe(["Removing the former setup entries failed, the operation itself succeeded: denied"]);
    }

    [Fact]
    public void A_failure_names_its_cause_and_where_the_log_is()
    {
        var text = new WizardText("App") { French = false };

        text.Failed(1603, "disk full", @"C:\t\s.log").ShouldBe("Code 1603. disk full\nThe log has the details:\n" + @"C:\t\s.log");
        text.Failed(1603, null, null).ShouldBe("Code 1603.\nNo log could be written.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Only_a_declined_prompt_reads_as_refused_rights(bool french)
    {
        var text = new WizardText("App") { French = french };

        text.ElevationProblem(null, null).ShouldBe(text.ElevationDeclined);
        string failed = text.ElevationProblem("There is not enough space on the disk.", @"C:\t\s.log");
        failed.ShouldNotContain(text.ElevationDeclined);
        failed.ShouldContain("There is not enough space on the disk.");
        failed.ShouldEndWith(@"C:\t\s.log");
    }

    private static InvalidDataException Thrown()
    {
        try
        {
            throw new InvalidDataException("package changed", new IOException("disk full"));
        }
        catch (InvalidDataException exception)
        {
            return exception;
        }
    }
}
