using LyraEuropa.Installer.Setup;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

/// <summary>Which recorded settings a run starts from: the user's own never choose the folder of an installation for all users.</summary>
public sealed class RecordedChoicesTests
{
    private const string Programs = @"C:\Program Files";
    private const string DefaultFolder = @"C:\Program Files\LyraEuropa\App";
    private const string UserFolder = @"D:\Shared\Planted";

    private static readonly SetupConfig Config = new()
    {
        ProductName = "App",
        InstallDirectory = ["LyraEuropa", "App"],
        Options = [new SetupOption { Property = "INSTALL_STARTUP", SettingName = "Startup", DefaultChecked = true }],
    };

    [WindowsFact]
    public void A_first_installation_for_all_users_ignores_the_settings_of_the_current_user()
    {
        InstallChoices choices = RecordedChoices.Read(Config, InstallScope.PerMachine, null, Programs, null, null, User);

        choices.InstallFolder.ShouldBe(DefaultFolder);
        choices.Options["INSTALL_STARTUP"].ShouldBeTrue();
    }

    [WindowsTheory]
    [InlineData(@"D:\Apps\App", @"D:\Apps\App")]
    [InlineData(null, DefaultFolder)]
    [InlineData(@"D:\", DefaultFolder)]
    public void An_older_installation_for_all_users_keeps_its_options_and_the_folder_windows_installer_knows(string? installedFolder, string expected)
    {
        InstallChoices choices = RecordedChoices.Read(Config, InstallScope.PerMachine, InstallScope.PerMachine, Programs, installedFolder, null, User);

        choices.InstallFolder.ShouldBe(expected);
        choices.Options["INSTALL_STARTUP"].ShouldBeFalse();
    }

    [WindowsFact]
    public void The_settings_of_the_machine_win_for_all_users_and_those_of_the_user_for_one()
    {
        RecordedChoices.Read(Config, InstallScope.PerMachine, InstallScope.PerMachine, Programs, null, name => name == "InstallFolder" ? @"E:\Machine" : null, User)
            .InstallFolder.ShouldBe(@"E:\Machine");
        RecordedChoices.Read(Config, InstallScope.PerUser, null, Programs, null, name => name == "InstallFolder" ? @"E:\Machine" : null, User)
            .InstallFolder.ShouldBe(UserFolder);
        RecordedChoices.Read(Config, InstallScope.PerUser, null, Programs, null, null, null).InstallFolder.ShouldBe(DefaultFolder);
        RecordedChoices.Read(Config, InstallScope.PerMachine, InstallScope.PerMachine, Programs, null, null, null).InstallFolder.ShouldBe(DefaultFolder);
    }

    [WindowsTheory]
    [InlineData(@"D:\App\App.exe", "App.exe", @"D:\App")]
    [InlineData(@"D:\App\bin\app.exe", @"bin\App.exe", @"D:\App")]
    [InlineData(@"D:\App\Other.exe", "App.exe", @"D:\App")]
    [InlineData(null, "App.exe", null)]
    public void The_install_folder_is_read_from_the_installed_main_executable(string? executable, string mainExecutable, string? expected)
    {
        RecordedChoices.InstallFolder(executable, mainExecutable).ShouldBe(expected);
    }

    private static string? User(string name) => name switch { "InstallFolder" => UserFolder, "Startup" => string.Empty, _ => null };
}
