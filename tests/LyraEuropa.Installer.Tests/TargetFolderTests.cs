using LyraEuropa.Installer.Setup;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

/// <summary>An installation never takes the place of a file of the user, and still updates its own.</summary>
public sealed class TargetFolderTests : IDisposable
{
    private static readonly string[] Files = ["App.exe", @"data\settings.txt"];

    private readonly TempFolder _temp = new();
    private readonly string _folder;

    public TargetFolderTests()
    {
        _folder = _temp.Combine("zz-documents");
        Directory.CreateDirectory(_folder);
    }

    public void Dispose() => _temp.Dispose();

    [WindowsFact]
    public void A_file_of_the_user_under_the_name_of_a_product_file_is_in_the_way_of_a_first_installation()
    {
        string own = _temp.WriteFile(@"zz-documents\data\settings.txt", "mine"u8.ToArray());

        TargetFolder.FileInTheWay(_folder, Files, isInstalled: false, installedFolder: null).ShouldBe(own);
    }

    [WindowsFact]
    public void Other_files_of_the_user_and_a_missing_folder_are_not_in_the_way()
    {
        _temp.WriteFile(@"zz-documents\letter.txt", "mine"u8.ToArray());

        TargetFolder.FileInTheWay(_folder, Files, isInstalled: false, installedFolder: null).ShouldBeNull();
        TargetFolder.FileInTheWay(_temp.Combine("zz-missing"), Files, isInstalled: false, installedFolder: null).ShouldBeNull();
    }

    [WindowsFact]
    public void An_update_replaces_the_files_of_its_own_folder_but_not_those_of_a_new_one()
    {
        string file = _temp.WriteFile(@"zz-documents\App.exe", "former version"u8.ToArray());

        TargetFolder.FileInTheWay(_folder, Files, isInstalled: true, _folder.ToUpperInvariant() + @"\").ShouldBeNull();
        TargetFolder.FileInTheWay(_folder, Files, isInstalled: true, installedFolder: null).ShouldBeNull();
        TargetFolder.FileInTheWay(_folder, Files, isInstalled: true, _temp.Combine("zz-elsewhere")).ShouldBe(file);
    }

    [WindowsFact]
    public void A_picked_folder_that_holds_something_gets_a_folder_for_the_product()
    {
        TargetFolder.ForPicked(_folder, "Sample App").ShouldBe(_folder, "an empty folder is taken as it is");

        _temp.WriteFile(@"zz-documents\letter.txt", "mine"u8.ToArray());

        TargetFolder.ForPicked(_folder, "Sample App").ShouldBe(Path.Combine(_folder, "Sample App"));
        TargetFolder.ForPicked(_folder, "ZZ-Documents").ShouldBe(_folder, "the folder of the product itself");
        TargetFolder.ForPicked(_temp.Combine("zz-missing"), "Sample App").ShouldBe(_temp.Combine("zz-missing", "Sample App"));
        TargetFolder.ForPicked(@"D:\", "Sample App").ShouldBe(@"D:\Sample App");
    }

    [Fact]
    public void The_folder_of_the_command_line_wins_unless_it_is_empty()
    {
        var choices = new InstallChoices(@"C:\Chosen", "en");
        var config = new SetupConfig();

        choices.ToCommandLine(config, new Dictionary<string, string> { ["INSTALLFOLDER"] = @"D:\Given\" }).ShouldBe(@"INSTALLFOLDER=""D:\Given""");
        choices.ToCommandLine(config, new Dictionary<string, string> { ["INSTALLFOLDER"] = " " }).ShouldBe(@"INSTALLFOLDER=""C:\Chosen""");
    }

    [Fact]
    public void The_message_names_the_file_in_both_languages()
    {
        var text = new WizardText("App");
        text.FileInTheWay(@"D:\{0}\a.txt").ShouldContain(@"D:\{0}\a.txt");
        text.FileInTheWay("a.txt").ShouldContain("Rien n’a été modifié");
        text.French = false;
        text.FileInTheWay("a.txt").ShouldContain("Nothing was changed");
    }
}
