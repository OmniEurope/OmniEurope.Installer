using System.Diagnostics;
using LyraEuropa.Installer.Setup;
using LyraEuropa.Installer.Tests;
using LyraEuropa.Installer.Tests.Guards;
using Shouldly;

namespace LyraEuropa.Installer.IntegrationTests;

/// <summary>
/// The setup executable run for real, quietly, on the fixture product: each scenario starts from a
/// machine without the fixture and leaves it that way. Tests of one class run one after the other.
/// </summary>
public sealed class SetupScenarioTests : IClassFixture<FixtureProduct>, IDisposable
{
    private const int Success = 0;
    private const int SuccessRestartRequired = 3010;
    private const int InstallFailure = 1603;
    private const int LogFailure = 1622;
    private const int AnotherVersionInstalled = 1638;

    private const string Checked = "1";
    private const string Unchecked = "";

    private readonly FixtureProduct _fixture;

    public SetupScenarioTests(FixtureProduct fixture)
    {
        _fixture = fixture;
        FixtureProduct.Entries().ShouldBeEmpty("a previous scenario left the fixture installed");
        Leftovers(FixtureProduct.InstallFolder).ShouldBeEmpty("a previous scenario left files under Program Files");
    }

    public void Dispose()
    {
        if (FixtureProduct.Entries().Count > 0)
        {
            _fixture.Run(_fixture.SetupV2, "/uninstall");
        }
    }

    [IntegrationFact]
    public void A_quiet_install_then_uninstall_leaves_nothing_behind()
    {
        _fixture.Run(_fixture.SetupV1).ExitCode.ShouldBe(Success);

        AssertInstalled("1.0.0");
        FixtureProduct.RecordedInstallFolder().ShouldNotBeNullOrEmpty();

        _fixture.Run(_fixture.SetupV1, "/uninstall").ExitCode.ShouldBe(Success);

        FixtureProduct.Entries().ShouldBeEmpty();
        Directory.Exists(FixtureProduct.InstallFolder).ShouldBeFalse();
        Directory.Exists(Path.GetDirectoryName(FixtureProduct.InstallFolder)).ShouldBeFalse("the manufacturer folder created by the install");
        File.Exists(FixtureProduct.StartMenuShortcut).ShouldBeFalse();
        Directory.Exists(Path.GetDirectoryName(FixtureProduct.StartMenuShortcut)).ShouldBeFalse("the Start menu folder created by the install");
        FixtureProduct.RecordedInstallFolder().ShouldBeNull();
    }

    [IntegrationFact]
    public void An_update_keeps_a_single_entry_and_an_older_version_is_refused()
    {
        _fixture.Run(_fixture.SetupV1).ExitCode.ShouldBe(Success);
        string firstProductCode = FixtureProduct.Entries().ShouldHaveSingleItem().ProductCode;

        _fixture.Run(_fixture.SetupV2).ExitCode.ShouldBe(Success);

        var updated = FixtureProduct.Entries().ShouldHaveSingleItem();
        updated.Version.ShouldBe("2.0.0");
        updated.ProductCode.ShouldNotBe(firstProductCode);
        File.ReadAllText(Path.Combine(FixtureProduct.InstallFolder, FixtureProduct.DataFile)).ShouldBe("version 2.0.0");

        _fixture.Run(_fixture.SetupV1).ExitCode.ShouldBe(AnotherVersionInstalled);
        FixtureProduct.Entries().ShouldHaveSingleItem().Version.ShouldBe("2.0.0");
    }

    [IntegrationFact]
    public void Running_the_same_setup_again_repairs_the_installation()
    {
        _fixture.Run(_fixture.SetupV1).ExitCode.ShouldBe(Success);
        string productCode = FixtureProduct.Entries().ShouldHaveSingleItem().ProductCode;
        string executable = Path.Combine(FixtureProduct.InstallFolder, FixtureProduct.MainExecutable);
        string data = Path.Combine(FixtureProduct.InstallFolder, FixtureProduct.DataFile);
        File.Delete(executable);
        File.Delete(FixtureProduct.StartMenuShortcut);
        File.WriteAllText(data, "damaged");

        // The second run extracts its MSI into a new folder; the one the first run installed from no longer exists.
        (int exitCode, string log) = _fixture.Run(_fixture.SetupV1);

        exitCode.ShouldBe(Success, Tail(log));
        AssertInstalled("1.0.0").ProductCode.ShouldBe(productCode);
    }

    [IntegrationFact]
    public void A_failed_update_keeps_the_installed_version()
    {
        _fixture.Run(_fixture.SetupV1).ExitCode.ShouldBe(Success);
        string productCode = FixtureProduct.Entries().ShouldHaveSingleItem().ProductCode;
        string? recordedFolder = FixtureProduct.RecordedInstallFolder();
        recordedFolder.ShouldNotBeNullOrEmpty();
        // Version 3.0.0 installs a file of this name: a folder in its place stops the copy, administrator or not.
        Directory.CreateDirectory(Path.Combine(FixtureProduct.InstallFolder, FixtureProduct.AddedFile));
        try
        {
            (int exitCode, string log) = _fixture.Run(_fixture.SetupV3);

            exitCode.ShouldBe(InstallFailure, Tail(log));
            // The failure came after the removal of the former version: without a rollback, no version would be left.
            log.ShouldContain("RemoveExistingProducts. Return value 1");
            AssertInstalled("1.0.0").ProductCode.ShouldBe(productCode);
            FixtureProduct.RecordedInstallFolder().ShouldBe(recordedFolder);
        }
        finally
        {
            UninstallAndRemoveFolder();
        }
    }

    [IntegrationFact]
    public void The_running_application_is_closed_before_its_files_are_replaced()
    {
        _fixture.Run(_fixture.SetupV1).ExitCode.ShouldBe(Success);
        string executable = Path.Combine(FixtureProduct.InstallFolder, FixtureProduct.MainExecutable);
        using Process running = Process.Start(new ProcessStartInfo(executable, "/d /c ping -n 300 127.0.0.1 >nul") { CreateNoWindow = true })!;
        try
        {
            (int exitCode, string log) = _fixture.Run(_fixture.SetupV2);

            exitCode.ShouldBe(Success);
            log.ShouldContain($"Closing FixtureApp (PID {running.Id})");
            log.ShouldContain("its unsaved work is lost");
            log.ShouldNotContain("left running");
            running.HasExited.ShouldBeTrue();
            File.ReadAllText(Path.Combine(FixtureProduct.InstallFolder, FixtureProduct.DataFile)).ShouldBe("version 2.0.0");
        }
        finally
        {
            Stop(running);
        }
    }

    [IntegrationFact]
    public void The_entry_left_by_a_former_setup_is_removed_after_installing()
    {
        FixtureProduct.CreateLegacyEntry();
        FixtureProduct.LegacyEntryExists().ShouldBeTrue();

        (int exitCode, string log) = _fixture.Run(_fixture.SetupV1);

        exitCode.ShouldBe(Success);
        log.ShouldContain("Removing the former setup entry");
        log.ShouldContain("Former setup removal exit code 0");
        FixtureProduct.LegacyEntryExists().ShouldBeFalse();
        FixtureProduct.Entries().ShouldHaveSingleItem();
    }

    [IntegrationFact]
    public void A_file_held_by_another_program_gives_3010_and_never_restarts_the_computer()
    {
        _fixture.Run(_fixture.SetupV1).ExitCode.ShouldBe(Success);
        string data = Path.Combine(FixtureProduct.InstallFolder, FixtureProduct.DataFile);

        // Another program, outside the install folder, keeps the file open without delete sharing:
        // Windows Installer can replace it only at the next restart.
        string held = Path.Combine(Path.GetTempPath(), $"oe-fixture-held-{Guid.NewGuid():N}");
        string holder = $"$s = [IO.File]::Open({Quoted(data)}, 'Open', 'Read', 'Read'); New-Item -ItemType File {Quoted(held)} | Out-Null; Start-Sleep -Seconds 300";
        using Process holding = Process.Start(new ProcessStartInfo("powershell.exe", ["-NoProfile", "-Command", holder]) { CreateNoWindow = true })!;
        try
        {
            WaitForFile(held, holding);
            (int exitCode, string log) = _fixture.Run(_fixture.SetupV2);

            exitCode.ShouldBe(SuccessRestartRequired, Tail(log));
            FixtureProduct.Entries().ShouldHaveSingleItem().Version.ShouldBe("2.0.0");
        }
        finally
        {
            Stop(holding);
            File.Delete(held);
            UninstallAndRemoveFolder();
        }
    }

    /// <summary>
    /// Uninstalls, then removes what the uninstall leaves: files that Windows Installer replaces or deletes only at the
    /// next restart (CI never restarts), or a folder the scenario itself put there. The next scenario starts clean.
    /// </summary>
    private void UninstallAndRemoveFolder()
    {
        if (FixtureProduct.Entries().Count > 0)
        {
            _fixture.Run(_fixture.SetupV2, "/uninstall");
        }

        string manufacturer = Path.GetDirectoryName(FixtureProduct.InstallFolder)!;
        if (Directory.Exists(FixtureProduct.InstallFolder))
        {
            Directory.Delete(FixtureProduct.InstallFolder, recursive: true);
        }

        if (Directory.Exists(manufacturer) && !Directory.EnumerateFileSystemEntries(manufacturer).Any())
        {
            Directory.Delete(manufacturer);
        }
    }

    /// <summary>One entry, of <paramref name="version"/>, with its data file, executable and Start menu shortcut.</summary>
    private static (string ProductCode, string Version, bool PerUser) AssertInstalled(string version)
    {
        var entry = FixtureProduct.Entries().ShouldHaveSingleItem();
        entry.Version.ShouldBe(version);
        File.ReadAllText(Path.Combine(FixtureProduct.InstallFolder, FixtureProduct.DataFile)).ShouldBe($"version {version}");
        File.Exists(Path.Combine(FixtureProduct.InstallFolder, FixtureProduct.MainExecutable)).ShouldBeTrue();
        File.Exists(FixtureProduct.StartMenuShortcut).ShouldBeTrue();
        return entry;
    }

    private static string[] Leftovers(string folder) => Directory.Exists(folder)
        ? [folder, .. Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories)]
        : [];

    [IntegrationFact]
    public void A_per_user_install_lands_in_the_user_profile_and_its_uninstall_leaves_nothing()
    {
        _fixture.Run(_fixture.SetupV1, "/peruser").ExitCode.ShouldBe(Success);

        var entry = FixtureProduct.Entries().ShouldHaveSingleItem();
        entry.PerUser.ShouldBeTrue();
        File.ReadAllText(Path.Combine(FixtureProduct.UserInstallFolder, FixtureProduct.DataFile)).ShouldBe("version 1.0.0");
        Directory.Exists(FixtureProduct.InstallFolder).ShouldBeFalse("a per-user install writes nothing under Program Files");
        File.Exists(FixtureProduct.UserStartMenuShortcut).ShouldBeTrue();
        File.Exists(FixtureProduct.StartMenuShortcut).ShouldBeFalse();
        FixtureProduct.RecordedInstallFolder(perUser: true).ShouldNotBeNullOrEmpty();
        FixtureProduct.RecordedInstallFolder().ShouldBeNull();

        _fixture.Run(_fixture.SetupV1, "/uninstall").ExitCode.ShouldBe(Success);

        FixtureProduct.Entries().ShouldBeEmpty();
        Directory.Exists(FixtureProduct.UserInstallFolder).ShouldBeFalse();
        File.Exists(FixtureProduct.UserStartMenuShortcut).ShouldBeFalse();
        Directory.Exists(Path.GetDirectoryName(FixtureProduct.UserStartMenuShortcut)).ShouldBeFalse("the Start menu folder created by the install");
        FixtureProduct.RecordedInstallFolder(perUser: true).ShouldBeNull();
    }

    [IntegrationFact]
    public void An_update_keeps_the_context_of_the_installed_product()
    {
        _fixture.Run(_fixture.SetupV1, "/peruser").ExitCode.ShouldBe(Success);

        // No /peruser: a quiet first install would be per machine, but the installed product's context wins.
        _fixture.Run(_fixture.SetupV2).ExitCode.ShouldBe(Success);

        var updated = FixtureProduct.Entries().ShouldHaveSingleItem();
        updated.Version.ShouldBe("2.0.0");
        updated.PerUser.ShouldBeTrue();
        File.ReadAllText(Path.Combine(FixtureProduct.UserInstallFolder, FixtureProduct.DataFile)).ShouldBe("version 2.0.0");
        Directory.Exists(FixtureProduct.InstallFolder).ShouldBeFalse();
    }

    [IntegrationFact]
    public void A_real_standard_user_installs_updates_and_uninstalls_without_administrator_membership()
    {
        (int code, string output) = ProcessRunner.Run("pwsh", "-NoProfile", "-File",
            Path.Combine(RepositoryScan.Root, ".github", "scripts", "test-standard-user.ps1"),
            "-SetupV1", _fixture.SetupV1, "-SetupV2", _fixture.SetupV2);

        code.ShouldBe(0, output);
        output.ShouldContain("Standard-user install, update and uninstall verified.");
        FixtureProduct.Entries().ShouldBeEmpty("the standard user's installation must not affect the controller's context");
        Directory.Exists(FixtureProduct.InstallFolder).ShouldBeFalse();
        FixtureProduct.RecordedInstallFolder().ShouldBeNull();
    }

    [IntegrationFact]
    public void The_msi_alone_installs_per_machine_as_a_group_policy_assignment_does()
    {
        string log = Path.Combine(Path.GetTempPath(), $"oe-fixture-msi-{Guid.NewGuid():N}.log");
        try
        {
            (int exitCode, _) = ProcessRunner.Run("msiexec.exe", "/i", _fixture.MsiV1, "/qn", "REBOOT=ReallySuppress", "/l*v", log);

            exitCode.ShouldBe(Success);
            FixtureProduct.Entries().ShouldHaveSingleItem().PerUser.ShouldBeFalse();
            File.Exists(Path.Combine(FixtureProduct.InstallFolder, FixtureProduct.MainExecutable)).ShouldBeTrue();
            File.Exists(FixtureProduct.StartMenuShortcut).ShouldBeTrue();
            FixtureProduct.RecordedInstallFolder().ShouldNotBeNullOrEmpty();

            // The setup then finds that per-machine installation and updates it in place.
            _fixture.Run(_fixture.SetupV2).ExitCode.ShouldBe(Success);
            var updated = FixtureProduct.Entries().ShouldHaveSingleItem();
            updated.Version.ShouldBe("2.0.0");
            updated.PerUser.ShouldBeFalse();
        }
        finally
        {
            File.Delete(log);
        }
    }

    [IntegrationFact]
    public void An_update_by_the_msi_alone_keeps_the_folder_and_the_options_for_all_users() => UpdateByTheMsiAlone(_fixture.SetupV1, "/permachine", Checked, "ALLUSERS=1");

    [IntegrationFact]
    public void An_update_by_the_msi_alone_keeps_the_folder_and_the_options_of_one_user() => UpdateByTheMsiAlone(_fixture.SetupV1, "/peruser", Checked, "ALLUSERS=2", "MSIINSTALLPERUSER=1");

    // The installed package does not list its options: Windows Installer cannot tell a new option from an unchecked one.
    [IntegrationFact]
    public void An_update_by_the_msi_alone_from_the_published_version_keeps_its_choices_and_leaves_a_new_option_unchecked() =>
        UpdateByTheMsiAlone(_fixture.PublishedToolSetup, "/permachine", Unchecked, "ALLUSERS=1");

    [IntegrationFact]
    public void An_update_by_the_msi_alone_from_the_published_version_checks_the_new_option_given_on_the_command_line() =>
        UpdateByTheMsiAlone(_fixture.PublishedToolSetup, "/permachine", Checked, "ALLUSERS=1", $"{FixtureProduct.AddedOption}=1");

    /// <summary>
    /// Installs <paramref name="setup"/> in a chosen folder with the shortcut unchecked, then version 2.0.0 with its MSI:
    /// both choices are kept, and <see cref="FixtureProduct.AddedOption"/> is recorded as <paramref name="addedOption"/>.
    /// </summary>
    private void UpdateByTheMsiAlone(string setup, string scope, string addedOption, params string[] msiArguments)
    {
        string root = Path.Combine(Path.GetTempPath(), $"oe-fixture-chosen-{Guid.NewGuid():N}");
        string chosen = Path.Combine(root, "Chosen");
        try
        {
            _fixture.Run(setup, scope, $"INSTALLFOLDER={chosen}", $"{FixtureProduct.ShortcutOption}=").ExitCode.ShouldBe(Success);

            (int exitCode, string output) = ProcessRunner.Run("msiexec.exe", ["/i", _fixture.MsiV2, "/qn", "REBOOT=ReallySuppress", .. msiArguments]);

            exitCode.ShouldBe(Success, output);
            FixtureProduct.Entries().ShouldHaveSingleItem().Version.ShouldBe("2.0.0");
            File.ReadAllText(Path.Combine(chosen, FixtureProduct.DataFile)).ShouldBe("version 2.0.0");
            File.Exists(FixtureProduct.StartMenuShortcut).ShouldBeFalse("the option left unchecked");
            File.Exists(FixtureProduct.UserStartMenuShortcut).ShouldBeFalse("the option left unchecked");
            // Unchecked is an empty value.
            (FixtureProduct.RecordedSetting(FixtureProduct.AddedOption, perUser: scope == "/peruser") ?? Unchecked).ShouldBe(addedOption);
        }
        finally
        {
            UninstallAndRemoveFolder();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [IntegrationFact]
    public void A_log_that_cannot_be_written_stops_the_setup_before_it_installs()
    {
        string missing = Path.Combine(Path.GetTempPath(), $"oe-fixture-missing-{Guid.NewGuid():N}", "setup.log");
        string malformed = Path.Combine(Path.GetTempPath(), "a|b.log");

        foreach (string log in new[] { missing, malformed })
        {
            (int exitCode, string output) = ProcessRunner.Run(_fixture.SetupV1, "/quiet", "/log", log);

            exitCode.ShouldBe(LogFailure, output);
            output.ShouldContain(log);
        }

        FixtureProduct.Entries().ShouldBeEmpty();
        Directory.Exists(FixtureProduct.InstallFolder).ShouldBeFalse();
    }

    [IntegrationFact]
    public void A_first_install_for_all_users_ignores_the_folder_recorded_by_the_user()
    {
        string planted = Path.Combine(Path.GetTempPath(), $"oe-fixture-planted-{Guid.NewGuid():N}");
        FixtureProduct.RecordUserInstallFolder(planted);
        try
        {
            (int exitCode, string log) = _fixture.Run(_fixture.SetupV1);

            exitCode.ShouldBe(Success, Tail(log));
            File.Exists(Path.Combine(FixtureProduct.InstallFolder, FixtureProduct.MainExecutable)).ShouldBeTrue();
            Directory.Exists(planted).ShouldBeFalse();
        }
        finally
        {
            FixtureProduct.RemoveSettings(perUser: true);
        }
    }

    [IntegrationFact]
    public void A_file_of_the_user_is_never_replaced_and_the_others_survive_the_uninstall()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"oe-fixture-documents-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        string sameName = Path.Combine(folder, FixtureProduct.DataFile);
        string other = Path.Combine(folder, "letter.txt");
        File.WriteAllText(sameName, "mine");
        File.WriteAllText(other, "mine too");
        try
        {
            (int refused, string log) = _fixture.Run(_fixture.SetupV1, $"INSTALLFOLDER={folder}");

            refused.ShouldBe(InstallFailure, Tail(log));
            log.ShouldContain(sameName);
            File.ReadAllText(sameName).ShouldBe("mine");
            FixtureProduct.Entries().ShouldBeEmpty();

            File.Delete(sameName);
            _fixture.Run(_fixture.SetupV1, $"INSTALLFOLDER={folder}").ExitCode.ShouldBe(Success);
            _fixture.Run(_fixture.SetupV2).ExitCode.ShouldBe(Success);
            File.ReadAllText(sameName).ShouldBe("version 2.0.0", "an update replaces its own files");
            _fixture.Run(_fixture.SetupV2, "/uninstall").ExitCode.ShouldBe(Success);

            Directory.GetFileSystemEntries(folder).ShouldBe([other]);
            File.ReadAllText(other).ShouldBe("mine too");
        }
        finally
        {
            UninstallAndRemoveFolder();
            Directory.Delete(folder, recursive: true);
        }
    }

    [IntegrationFact]
    public void An_update_of_an_older_install_for_all_users_stays_in_the_folder_windows_installer_knows()
    {
        string root = Path.Combine(Path.GetTempPath(), $"oe-fixture-older-{Guid.NewGuid():N}");
        string chosen = Path.Combine(root, "Chosen");
        string planted = Path.Combine(root, "Planted");
        try
        {
            _fixture.Run(_fixture.SetupV1, $"INSTALLFOLDER={chosen}").ExitCode.ShouldBe(Success);
            // As an older installation left it: nothing under HKLM, a folder under HKCU.
            FixtureProduct.RemoveSettings(perUser: false);
            FixtureProduct.RecordUserInstallFolder(planted);

            (int exitCode, string log) = _fixture.Run(_fixture.SetupV2);

            exitCode.ShouldBe(Success, Tail(log));
            File.ReadAllText(Path.Combine(chosen, FixtureProduct.DataFile)).ShouldBe("version 2.0.0");
            Directory.Exists(planted).ShouldBeFalse();
        }
        finally
        {
            FixtureProduct.RemoveSettings(perUser: true);
            UninstallAndRemoveFolder();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [IntegrationFact]
    public void The_elevated_copy_installs_without_loading_what_lies_beside_the_downloaded_setup()
    {
        string downloads = Path.Combine(Path.GetTempPath(), $"oe-fixture-downloads-{Guid.NewGuid():N}");
        Directory.CreateDirectory(downloads);
        try
        {
            string setup = Path.Combine(downloads, "Fixture-Setup.exe");
            File.Copy(_fixture.SetupV1, setup);
            PlantedFiles.Beside(setup);

            // The run is already elevated, so the setup would not start its copy itself: started here as it does.
            using PrivateCopy copy = PrivateCopy.Create(setup, Path.GetTempPath());
            using Process elevated = Process.Start(copy.StartInfo("/quiet /permachine"))!;
            elevated.WaitForExit();

            elevated.ExitCode.ShouldBe(Success);
            FixtureProduct.Entries().ShouldHaveSingleItem().PerUser.ShouldBeFalse();
            File.Exists(PlantedFiles.Witness(setup)).ShouldBeFalse();
        }
        finally
        {
            Directory.Delete(downloads, recursive: true);
        }
    }

    private static string Tail(string log) => log.Length > 4000 ? log[^4000..] : log;

    // A PowerShell single-quoted literal: a quote inside the path is doubled.
    private static string Quoted(string path) => $"'{path.Replace("'", "''")}'";

    private static void Stop(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill();
            process.WaitForExit();
        }
    }

    // The holder creates the marker only once the file is open, so the setup never starts too early.
    private static void WaitForFile(string path, Process holder)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!File.Exists(path))
        {
            if (holder.HasExited || DateTime.UtcNow > deadline)
            {
                throw new InvalidOperationException($"The file holder never started (exited: {holder.HasExited}).");
            }

            Thread.Sleep(200);
        }
    }
}
