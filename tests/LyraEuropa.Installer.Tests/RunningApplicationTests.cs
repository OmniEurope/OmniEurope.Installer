using System.Diagnostics;
using LyraEuropa.Installer.Setup;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

/// <summary>
/// The application found running before its files are replaced. It is a renamed copy of cmd.exe without a window, started
/// by the test from its own temporary folder: it closes only when its input ends, or when it is ended.
/// </summary>
public sealed class RunningApplicationTests : IDisposable
{
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(1);

    private readonly TempFolder _temp = new();
    private readonly List<string> _log = [];
    private readonly string _executable = $"zz-app-{Guid.NewGuid():N}.exe";
    private Process? _started;

    public void Dispose()
    {
        if (_started is not null)
        {
            _started.StandardInput.Close();
            _started.WaitForExit();
            _started.Dispose();
        }

        _temp.Dispose();
    }

    [WindowsFact]
    public void The_user_who_cancels_keeps_the_application_open_and_stops_the_setup()
    {
        Process application = StartApplication();

        Close(() => RunningAnswer.Cancel).ShouldBeFalse();

        application.HasExited.ShouldBeFalse();
        _log.ShouldContain(line => line.Contains("nothing was changed"));
        _log.ShouldNotContain(line => line.Contains("ending it"));
    }

    [WindowsFact]
    public void The_user_who_closes_the_application_is_asked_once_and_nothing_is_ended()
    {
        Process application = StartApplication();
        int questions = 0;

        Close(() =>
        {
            questions++;
            application.HasExited.ShouldBeFalse("the question comes before anything is ended");
            _started!.StandardInput.Close();
            return RunningAnswer.CheckAgain;
        }).ShouldBeTrue();

        questions.ShouldBe(1);
        application.WaitForExit(0).ShouldBeTrue();
        _log.ShouldNotContain(line => line.Contains("ending it"));
    }

    [WindowsFact]
    public void The_application_is_ended_when_the_user_says_so()
    {
        Process application = StartApplication();

        Close(() => RunningAnswer.ForceClose).ShouldBeTrue();

        application.WaitForExit(0).ShouldBeTrue();
        _log.ShouldContain($"PID {application.Id} did not close within 1 s: ending it, its unsaved work is lost");
    }

    [WindowsFact]
    public void Without_anybody_to_ask_the_application_is_ended_and_the_log_says_so()
    {
        Process application = StartApplication();

        Close(null).ShouldBeTrue();

        application.WaitForExit(0).ShouldBeTrue();
        _log.ShouldContain(line => line.Contains("its unsaved work is lost"));
    }

    [WindowsFact]
    public void An_instance_started_from_another_folder_is_left_running_without_a_question()
    {
        Process application = StartApplication();

        RunningApplication.Close(_temp.Combine("elsewhere"), _executable, Grace, () => throw new InvalidOperationException("asked"), _log.Add).ShouldBeTrue();

        application.HasExited.ShouldBeFalse();
        _log.ShouldHaveSingleItem().ShouldEndWith("left running");
    }

    [WindowsTheory]
    [InlineData(HiddenProcess.WaitOnly)]
    [InlineData(HiddenProcess.Nothing)]
    public async Task An_instance_that_is_closing_is_waited_for_though_its_path_is_unreadable(string access)
    {
        using Process application = StartApplication();
        HiddenProcess.Restrict(application.Id, access);
        Task closing = Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken)
            .ContinueWith(_ => _started!.StandardInput.Close(), TaskScheduler.Default);

        RunningApplication.Close(_temp.Path, _executable, TimeSpan.FromSeconds(30), () => throw new InvalidOperationException("asked"), _log.Add).ShouldBeTrue();

        IsRunning().ShouldBeFalse("the files are replaced while the application still holds them");
        _log.ShouldContain(line => line.Contains("image path unreadable (5)"));
        _log.ShouldNotContain(line => line.Contains("left running"));
        await closing;
    }

    [WindowsFact]
    public void An_instance_whose_path_becomes_readable_is_closed_like_any_other()
    {
        using Process application = StartApplication();
        HiddenProcess.Restrict(application.Id, HiddenProcess.WaitOnly);

        RunningApplication.Close(_temp.Path, _executable, Grace, () => RunningAnswer.Cancel, line =>
        {
            _log.Add(line);
            if (line.Contains("image path unreadable"))
            {
                HiddenProcess.Restrict(application.Id, HiddenProcess.Everything);
            }
        }).ShouldBeFalse();

        _log.ShouldContain($"Closing {application.ProcessName} (PID {application.Id})");
        IsRunning().ShouldBeTrue();
    }

    [WindowsTheory]
    [InlineData(HiddenProcess.WaitOnly)]
    [InlineData(HiddenProcess.Nothing)]
    public void A_process_whose_path_stays_unreadable_is_neither_ended_nor_waited_for_beyond_the_grace_period(string access)
    {
        using Process application = StartApplication();
        HiddenProcess.Restrict(application.Id, access);
        var elapsed = Stopwatch.StartNew();

        Close(() => throw new InvalidOperationException("asked")).ShouldBeTrue();

        elapsed.Elapsed.ShouldBeInRange(Grace, TimeSpan.FromSeconds(20));
        IsRunning().ShouldBeTrue();
        _log.Count.ShouldBe(2);
        _log[1].ShouldEndWith("image path still unreadable after 1 s, so it may run from the install folder: left running, the files it holds are replaced at the next restart");
    }

    [Fact]
    public void The_question_names_the_application_and_what_each_answer_does_in_both_languages()
    {
        var text = new WizardText("Sample App");
        text.ApplicationStillOpen.ShouldContain("Sample App est encore ouvert");
        text.ApplicationStillOpen.ShouldContain("le travail non enregistré est perdu");
        text.French = false;
        text.ApplicationStillOpen.ShouldContain("Sample App is still open");
        text.ApplicationStillOpen.ShouldContain("unsaved work is lost");
    }

    private bool Close(Func<RunningAnswer>? ask) => RunningApplication.Close(_temp.Path, _executable, Grace, ask, _log.Add);

    // The process list needs no right on the process, unlike Process.HasExited.
    private bool IsRunning()
    {
        Process[] running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(_executable));
        Array.ForEach(running, process => process.Dispose());
        return running.Length > 0;
    }

    private Process StartApplication()
    {
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), _temp.Combine(_executable));
        _started = Process.Start(new ProcessStartInfo("cmd.exe", $@"/d /c .\{_executable} /d /k")
        {
            WorkingDirectory = _temp.Path,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        Process? application = null;
        SpinWait.SpinUntil(() => (application = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(_executable)).SingleOrDefault()) is not null, TimeSpan.FromSeconds(30))
            .ShouldBeTrue("the application did not start");
        return application!;
    }
}
