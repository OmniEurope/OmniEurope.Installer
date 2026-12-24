using LyraEuropa.Installer.Building;
using LyraEuropa.Installer.Database;
using LyraEuropa.Installer.Msi;
using LyraEuropa.Installer.Product;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

public sealed class MsiPackageBuilderTests : IDisposable
{
    internal static readonly Guid UpgradeCode = Guid.Parse("6D1C2B6E-4F0A-4C47-9C4E-0E0F3C2D1A55");

    private readonly TempFolder _temp = new();
    private readonly string _source;

    public MsiPackageBuilderTests()
    {
        _source = _temp.Combine("publish");
        Directory.CreateDirectory(_source);
        // A real PE file with a version resource on every platform: this test assembly.
        File.Copy(typeof(MsiPackageBuilderTests).Assembly.Location, Path.Combine(_source, "Sample.exe"));
        _temp.WriteFile(Path.Combine("publish", "readme.txt"), "read me"u8.ToArray());
        _temp.WriteFile(Path.Combine("publish", "wwwroot", "css", "app.css"), "body { color: red; }"u8.ToArray());
        byte[] satellite = new byte[100_000];
        new Random(3).NextBytes(satellite);
        _temp.WriteFile(Path.Combine("publish", "fr", "Sample.resources.dll"), satellite);
        _temp.WriteFile(Path.Combine("publish", "old.msi"), "excluded"u8.ToArray());
    }

    public void Dispose() => _temp.Dispose();

    [WindowsFact]
    public void The_database_holds_the_product_identity_files_and_major_upgrade()
    {
        MsiBuildResult result = Build("1.2.3");

        result.FileCount.ShouldBe(4);
        using MsiDatabase database = MsiDatabase.OpenReadOnly(result.OutputPath);
        Property(database, "ProductVersion").ShouldBe("1.2.3");
        Property(database, "UpgradeCode").ShouldBe("{6D1C2B6E-4F0A-4C47-9C4E-0E0F3C2D1A55}");
        Property(database, "ProductCode").ShouldBe(result.ProductCode.ToString("B").ToUpperInvariant());
        Property(database, "ALLUSERS").ShouldBe("2");
        Property(database, "INSTALL_STARTUP").ShouldBe("1");
        Property(database, "REINSTALLMODE").ShouldBe("amus");
        Property(database, "ARPNOREPAIR").ShouldBe("1");
        database.Query("SELECT `File` FROM `File`").Count.ShouldBe(4);
        database.Query("SELECT `Version` FROM `File` WHERE `FileName` = ?", "Sample.exe").ShouldHaveSingleItem()[0].ShouldNotBeNull();

        var upgrade = database.Query("SELECT `VersionMin`, `VersionMax`, `Attributes`, `ActionProperty` FROM `Upgrade`")
            .OrderBy(row => row[3]).ToList();
        upgrade[0].ShouldBe(["1.2.3", null, "2", "OE_DOWNGRADE_DETECTED"], ignoreOrder: false);
        upgrade[1].ShouldBe([null, "1.2.3", "513", "OE_UPGRADE_DETECTED"], ignoreOrder: false);
    }

    [Fact]
    public void The_former_version_is_removed_inside_the_transaction_so_that_a_failed_upgrade_restores_it()
    {
        MsiBuildResult result = Build("1.2.3");

        using FileStream file = File.OpenRead(result.OutputPath);
        List<string> actions = [.. ManagedMsiReader.Open(file, result.OutputPath).Select("InstallExecuteSequence", "Action", "Sequence")
            .OrderBy(row => int.Parse(row[1]!, System.Globalization.CultureInfo.InvariantCulture)).Select(row => row[0]!)];

        // Right after InstallInitialize, before any action that generates execution script: a position Windows Installer allows.
        actions[actions.IndexOf("InstallInitialize") + 1].ShouldBe("RemoveExistingProducts");
        actions.IndexOf("InstallFinalize").ShouldBeGreaterThan(actions.IndexOf("RemoveExistingProducts"));
    }

    [WindowsFact]
    public void Shortcuts_registry_and_summary_follow_the_definition()
    {
        MsiBuildResult result = Build("1.2.3");

        using MsiDatabase database = MsiDatabase.OpenReadOnly(result.OutputPath);
        database.Query("SELECT `Target`, `WkDir`, `Icon_` FROM `Shortcut` WHERE `Shortcut` = ?", "Menu_Shortcut")
            .ShouldHaveSingleItem().ShouldBe(["[INSTALLFOLDER]Sample.exe", "INSTALLFOLDER", "ProductIcon.exe"], ignoreOrder: false);
        database.Query("SELECT `Condition` FROM `Component` WHERE `Component` = ?", "Desktop").ShouldHaveSingleItem()[0].ShouldBe("WANT_DESKTOP");
        database.Query("SELECT `Value` FROM `Registry` WHERE `Registry` = ?", "Settings_0").ShouldHaveSingleItem()[0].ShouldBe("[INSTALLFOLDER]");
        database.Query("SELECT `Value` FROM `Registry` WHERE `Registry` = ?", "Settings_1").ShouldHaveSingleItem()[0].ShouldBe("#7");
        database.Query("SELECT `Root` FROM `Registry` WHERE `Registry` = ?", "Menu_KeyPath").ShouldHaveSingleItem()[0].ShouldBe("-1");
        database.Query("SELECT `Root` FROM `Registry` WHERE `Registry` = ?", "Settings_0").ShouldHaveSingleItem()[0].ShouldBe("-1");
        database.Query("SELECT `Root`, `Value` FROM `Registry` WHERE `Registry` = ?", "Machine_0").ShouldHaveSingleItem().ShouldBe(["2", "##literal"], ignoreOrder: false);
        database.Query("SELECT `Root` FROM `Registry` WHERE `Registry` = ?", "User_0").ShouldHaveSingleItem()[0].ShouldBe("1");
        database.Query("SELECT `FileKey` FROM `RemoveFile`").ShouldHaveSingleItem()[0].ShouldBe("Menu_Folder");
        database.GetSummaryProperty(7).ShouldBe("x64;1033");
        database.GetSummaryProperty(15).ShouldBe(2);
        database.GetSummaryProperty(1).ShouldBe(1252);
    }

    // msiexec /a hands the work to the Windows Installer service of the machine (it logs an installation of the product
    // in the Application event log, and can fail on an account that cannot reach the service). So it never runs on a
    // developer machine: only where IsolatedMachine allows it. The next test proves the same image without the service.
    [IsolatedMachineFact]
    public void An_administrative_install_extracts_every_file_unchanged()
    {
        MsiBuildResult result = Build("1.2.3");
        string target = _temp.Combine("admin");
        string log = _temp.Combine("admin.log");

        int exitCode = AdministrativeInstall.RunMsiexec(result.OutputPath, target, log);

        string logText = File.Exists(log) ? File.ReadAllText(log) : "no msiexec log";
        if (exitCode == AdministrativeInstall.ErrorInstallServiceFailure && logText.Contains(AdministrativeInstall.ServiceUnreachable, StringComparison.Ordinal))
        {
            // Only this precondition, read from the log, skips: the account cannot reach the Windows Installer service
            // (a virtual service account, see AdministrativeInstall). Registered in docs/tests/disabled-tests.md; the
            // next test proves the same image without the service on every Windows account.
            Assert.Skip($"The Windows Installer service is not reachable from {Environment.UserDomainName}\\{Environment.UserName} "
                + "(msiexec 1601, 'Failed to connect to server'): the image is proved by "
                + nameof(The_administrative_image_laid_without_the_installer_service_holds_every_file_unchanged) + ".");
        }

        exitCode.ShouldBe(0, logText);
        ShouldHoldEveryPublishedFile(target, result.FileCount);

        // The service-free layout is checked against the real one: same files at the same places, same bytes.
        string laid = _temp.Combine("laid");
        AdministrativeInstall.Lay(result.OutputPath, laid, _temp.Combine("cabinets"));
        Relative(laid).ShouldBe(Relative(target), ignoreOrder: true);
        foreach (string relative in Relative(target))
        {
            File.ReadAllBytes(Path.Combine(laid, relative)).ShouldBe(File.ReadAllBytes(Path.Combine(target, relative)), relative);
        }
    }

    [WindowsFact]
    public void The_administrative_image_laid_without_the_installer_service_holds_every_file_unchanged()
    {
        // msi.dll reads the tables, expand.exe the cabinet: no Windows Installer service, so it runs under any account.
        MsiBuildResult result = Build("1.2.3");
        string target = _temp.Combine("laid");

        IReadOnlyDictionary<string, string> written = AdministrativeInstall.Lay(result.OutputPath, target, _temp.Combine("cabinets"));

        written.Count.ShouldBe(result.FileCount);
        ShouldHoldEveryPublishedFile(target, result.FileCount);
    }

    private void ShouldHoldEveryPublishedFile(string target, int fileCount)
    {
        string installRoot = Path.GetDirectoryName(Directory.GetFiles(target, "Sample.exe", SearchOption.AllDirectories).ShouldHaveSingleItem())!;
        installRoot.ShouldEndWith(@"LyraEuropa\App");
        foreach (string relative in new[] { "Sample.exe", "readme.txt", @"wwwroot\css\app.css", @"fr\Sample.resources.dll" })
        {
            File.ReadAllBytes(Path.Combine(installRoot, relative)).ShouldBe(File.ReadAllBytes(Path.Combine(_source, relative)), relative);
        }

        File.Exists(Path.Combine(installRoot, "old.msi")).ShouldBeFalse();
        Directory.GetFiles(installRoot, "*", SearchOption.AllDirectories).Length.ShouldBe(fileCount);
    }

    private static string[] Relative(string root) =>
        [.. Directory.GetFiles(root, "*", SearchOption.AllDirectories).Where(path => !path.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
            .Select(path => Path.GetRelativePath(root, path))];

    [WindowsFact]
    public void Component_guids_do_not_change_between_versions()
    {
        MsiBuildResult first = Build("1.0.0", "first.msi");
        MsiBuildResult second = Build("1.0.1", "second.msi");

        ComponentGuids(first.OutputPath).ShouldBe(ComponentGuids(second.OutputPath));
        first.ProductCode.ShouldNotBe(second.ProductCode);
    }

    [Theory]
    [InlineData("1.2")]
    [InlineData("256.0.0")]
    [InlineData("1.0.65536")]
    [InlineData("1.0.0-beta")]
    [InlineData("١.٢.٣")]
    public void An_invalid_product_version_is_refused(string version)
    {
        Should.Throw<ArgumentException>(() => Build(version));
    }

    [WindowsFact]
    public void Shortcuts_in_the_same_start_menu_folder_share_it_and_a_folderless_one_goes_to_the_menu_root()
    {
        ProductDefinition definition = Definition() with
        {
            Shortcuts =
            [
                new ShortcutDefinition { Id = "Menu", Location = ShortcutLocation.ProgramMenu, Folder = "App", Name = "App", RegistryKey = @"Software\LyraEuropa\App", RegistryName = "Menu" },
                new ShortcutDefinition { Id = "Help", Location = ShortcutLocation.ProgramMenu, Folder = "App", Name = "App Help", RegistryKey = @"Software\LyraEuropa\App", RegistryName = "Help" },
                new ShortcutDefinition { Id = "Top", Location = ShortcutLocation.ProgramMenu, Name = "App Top", RegistryKey = @"Software\LyraEuropa\App", RegistryName = "Top" },
            ],
        };

        MsiBuildResult result = MsiPackageBuilder.Build(definition, new MsiBuildRequest(_source, "1.0.0", _temp.Combine("out", "menu.msi")));

        using MsiDatabase database = MsiDatabase.OpenReadOnly(result.OutputPath);
        var directories = database.Query("SELECT `Shortcut`, `Directory_` FROM `Shortcut`").ToDictionary(row => row[0]!, row => row[1]);
        directories["Menu_Shortcut"].ShouldBe(directories["Help_Shortcut"]);
        directories["Top_Shortcut"].ShouldBe("ProgramMenuFolder");
        database.Query("SELECT `Directory` FROM `Directory` WHERE `Directory_Parent` = ?", "ProgramMenuFolder").ShouldHaveSingleItem();
    }

    [Fact]
    public void An_unknown_registry_root_is_refused_rather_than_mapped_to_a_hive()
    {
        ProductDefinition definition = Definition() with
        {
            RegistryComponents = [Definition().RegistryComponents[0] with { Root = (RegistryRoot)99 }],
        };

        Should.Throw<InvalidDataException>(() => MsiPackageBuilder.Build(definition, new MsiBuildRequest(_source, "1.0.0", _temp.Combine("out", "x.msi"))))
            .Message.ShouldContain("unknown root");
    }

    [Fact]
    public void A_property_named_like_the_ones_that_receive_the_recorded_values_is_refused()
    {
        ProductDefinition definition = Definition() with { Properties = new Dictionary<string, string> { ["OE_RECORDED_CHOICE"] = "1" } };

        Should.Throw<InvalidDataException>(() => MsiPackageBuilder.Build(definition, new MsiBuildRequest(_source, "1.0.0", _temp.Combine("out", "x.msi"))))
            .Message.ShouldContain("property 'OE_RECORDED_CHOICE' is set by the package itself");
    }

    [Fact]
    public void The_public_builder_rejects_the_same_invalid_definition_as_json_without_writing_output()
    {
        ProductDefinition definition = Definition() with { InstallDirectory = [] };
        string output = _temp.Combine("out", "invalid.msi");

        AssertRefusedForItsInstallDirectory(_temp, definition, output,
            () => MsiPackageBuilder.Build(definition, new MsiBuildRequest(_source, "1.0.0", output)));
    }

    /// <summary>
    /// <paramref name="definition"/> is refused for its install directory both as JSON and as an object handed to
    /// <paramref name="build"/>, which creates neither <paramref name="output"/> nor its folder.
    /// </summary>
    internal static void AssertRefusedForItsInstallDirectory(TempFolder temp, ProductDefinition definition, string output, Action build)
    {
        string json = temp.Combine("invalid.json");
        DefinitionJson.Write(definition, json);

        Should.Throw<InvalidDataException>(() => ProductDefinition.Load(json)).Message.ShouldContain("installDirectory");
        Should.Throw<InvalidDataException>(build).Message.ShouldContain("installDirectory");
        File.Exists(output).ShouldBeFalse();
        Directory.Exists(Path.GetDirectoryName(output)).ShouldBeFalse();
    }

    [Fact]
    public void A_missing_or_empty_published_folder_is_refused()
    {
        string empty = _temp.Combine("empty");
        Directory.CreateDirectory(empty);

        Should.Throw<DirectoryNotFoundException>(() => MsiPackageBuilder.Build(Definition(), new MsiBuildRequest(_temp.Combine("missing"), "1.0.0", _temp.Combine("out", "x.msi"))));
        Should.Throw<InvalidOperationException>(() => MsiPackageBuilder.Build(Definition(), new MsiBuildRequest(empty, "1.0.0", _temp.Combine("out", "y.msi"))))
            .Message.ShouldContain("No file to install");
    }

    [Fact]
    public void A_missing_main_executable_is_refused()
    {
        File.Delete(Path.Combine(_source, "Sample.exe"));

        Should.Throw<FileNotFoundException>(() => Build("1.0.0")).Message.ShouldContain("Sample.exe");
    }

    [Theory]
    [InlineData("Ελληνικά")]
    [InlineData("日本語")]
    [InlineData("App €Ł")]
    public void Text_outside_the_msi_code_page_is_refused_not_stored_as_garbage(string text)
    {
        // Observed before the check: the build succeeded and every such character was stored as U+007F (DEL).
        foreach (ProductDefinition definition in new[]
        {
            Definition() with { Name = text },
            Definition() with { Manufacturer = text },
            Definition() with { DowngradeErrorMessage = text },
            Definition() with { Properties = new Dictionary<string, string> { ["P"] = text } },
            Definition() with { Shortcuts = [Definition().Shortcuts[0] with { Description = text }] },
            Definition() with { InstallDirectory = ["LyraEuropa", text] },
            Definition() with { Shortcuts = [Definition().Shortcuts[0] with { Name = text }] },
            Definition() with { RegistryComponents = [Definition().RegistryComponents[1] with { Key = @"Software\" + text }] },
            Definition() with
            {
                RegistryComponents = [Definition().RegistryComponents[1] with { Values = [Definition().RegistryComponents[1].Values[0] with { Value = text }] }],
            },
        })
        {
            string message = Should.Throw<InvalidDataException>(() => MsiPackageBuilder.Build(definition, new MsiBuildRequest(_source, "1.0.0", _temp.Combine("out", "cp.msi")))).Message;
            message.ShouldContain("Windows-1252");
        }
    }

    [WindowsFact]
    public void Windows_1252_text_outside_ascii_round_trips()
    {
        MsiBuildResult result = MsiPackageBuilder.Build(Definition() with { Name = "Café € “App”", Manufacturer = "Éditeur" },
            new MsiBuildRequest(_source, "1.0.0", _temp.Combine("out", "latin.msi")));

        using MsiDatabase database = MsiDatabase.OpenReadOnly(result.OutputPath);
        Property(database, "ProductName").ShouldBe("Café € “App”");
        Property(database, "Manufacturer").ShouldBe("Éditeur");
    }

    [WindowsTheory]
    [InlineData("中.txt")]
    [InlineData("Łódź\\data.txt")]
    public void A_published_file_or_folder_named_outside_the_msi_code_page_is_refused(string relativePath)
    {
        // Observed before the check: the build succeeded and the File and Directory tables held U+007F instead.
        _temp.WriteFile(Path.Combine("publish", relativePath), "data"u8.ToArray());

        string message = Should.Throw<InvalidDataException>(() => Build("1.0.0")).Message;

        message.ShouldContain(relativePath);
        message.ShouldContain("Windows-1252");
    }

    [WindowsFact]
    public void A_published_file_named_inside_the_msi_code_page_keeps_its_name()
    {
        _temp.WriteFile(@"publish\Café.txt", "data"u8.ToArray());

        MsiBuildResult result = Build("1.0.0");

        using MsiDatabase database = MsiDatabase.OpenReadOnly(result.OutputPath);
        database.Query("SELECT `FileName` FROM `File`").Select(row => row[0]!.Split('|')[^1]).ShouldContain("Café.txt");
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("COM1")]
    [InlineData("lpt9")]
    [InlineData("COM¹")]
    [InlineData("lpt³.log")]
    [InlineData("App.")]
    [InlineData("App ")]
    [InlineData("A:B")]
    [InlineData("A*B")]
    [InlineData("A/B")]
    public void A_shortcut_name_or_folder_that_is_not_a_windows_file_name_is_refused(string name)
    {
        ProductDefinition byName = Definition() with { Shortcuts = [Definition().Shortcuts[0] with { Name = name }] };
        ProductDefinition byFolder = Definition() with { Shortcuts = [Definition().Shortcuts[1] with { Folder = name }] };

        Should.Throw<InvalidDataException>(() => MsiPackageBuilder.Build(byName, new MsiBuildRequest(_source, "1.0.0", _temp.Combine("out", "n.msi"))))
            .Message.ShouldContain("invalid name");
        Should.Throw<InvalidDataException>(() => MsiPackageBuilder.Build(byFolder, new MsiBuildRequest(_source, "1.0.0", _temp.Combine("out", "f.msi"))))
            .Message.ShouldContain("invalid folder name");
    }

    [Fact]
    public void A_shortcut_name_longer_than_a_reasonable_file_name_is_refused()
    {
        ProductDefinition definition = Definition() with { Shortcuts = [Definition().Shortcuts[0] with { Name = new string('a', 101) }] };

        Should.Throw<InvalidDataException>(() => MsiPackageBuilder.Build(definition, new MsiBuildRequest(_source, "1.0.0", _temp.Combine("out", "l.msi"))))
            .Message.ShouldContain("invalid name");
    }

    private MsiBuildResult Build(string version, string fileName = "app.msi") =>
        MsiPackageBuilder.Build(Definition(), new MsiBuildRequest(_source, version, _temp.Combine("out", fileName)));

    private static Dictionary<string, string?> ComponentGuids(string msi)
    {
        using MsiDatabase database = MsiDatabase.OpenReadOnly(msi);
        return database.Query("SELECT `Component`, `ComponentId` FROM `Component`").ToDictionary(row => row[0]!, row => row[1]);
    }

    private static string? Property(MsiDatabase database, string name) =>
        database.Query("SELECT `Value` FROM `Property` WHERE `Property` = ?", name).ShouldHaveSingleItem()[0];

    internal static ProductDefinition Definition() => new()
    {
        Name = "App",
        Manufacturer = "LyraEuropa",
        UpgradeCode = UpgradeCode,
        MainExecutable = "Sample.exe",
        InstallDirectory = ["LyraEuropa", "App"],
        DowngradeErrorMessage = "A newer version of App is already installed.",
        Exclude = ["*.msi"],
        Properties = new Dictionary<string, string> { ["INSTALL_STARTUP"] = "1", ["WANT_DESKTOP"] = "1" },
        Shortcuts =
        [
            new ShortcutDefinition { Id = "Desktop", Location = ShortcutLocation.Desktop, Name = "App", Condition = "WANT_DESKTOP", RegistryKey = @"Software\LyraEuropa\App", RegistryName = "Desktop" },
            new ShortcutDefinition { Id = "Menu", Location = ShortcutLocation.ProgramMenu, Folder = "App", Name = "App", RegistryKey = @"Software\LyraEuropa\App", RegistryName = "Menu" },
        ],
        RegistryComponents =
        [
            new RegistryComponentDefinition
            {
                Id = "Settings",
                Root = RegistryRoot.Installation,
                Key = @"Software\LyraEuropa\App\Installer",
                Values =
                [
                    new RegistryValueDefinition { Name = "InstallFolder", Type = RegistryValueType.String, Value = "[INSTALLFOLDER]" },
                    new RegistryValueDefinition { Name = "Count", Type = RegistryValueType.Integer, Value = "7" },
                ],
            },
            new RegistryComponentDefinition
            {
                Id = "Machine",
                Root = RegistryRoot.LocalMachine,
                Key = @"Software\LyraEuropa\App\Machine",
                Values = [new RegistryValueDefinition { Name = "Tag", Type = RegistryValueType.String, Value = "#literal" }],
            },
            new RegistryComponentDefinition
            {
                Id = "User",
                Root = RegistryRoot.CurrentUser,
                Key = @"Software\LyraEuropa\App\User",
                Values = [new RegistryValueDefinition { Type = RegistryValueType.String, Value = "on" }],
            },
        ],
    };
}
