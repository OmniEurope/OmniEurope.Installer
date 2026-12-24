using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using LyraEuropa.Installer.Building;
using LyraEuropa.Installer.Msi;
using LyraEuropa.Installer.Product;
using Microsoft.Win32;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

/// <summary>
/// What the MSI used alone reads back at an update. Windows Installer itself opens the package and runs its search and its
/// property actions, one by one, in a session that ignores the state of the machine: nothing is installed. The only
/// registry key written is a throwaway one of the current user.
/// </summary>
public sealed class RecordedSettingsTests : IDisposable
{
    private const string Folder = @"D:\Apps\Sample\";
    private const string Unchecked = "";
    private const string DefaultLanguage = "en";

    // What the wizard of the sample offers: its [bracket] shows that a default value is taken as it is.
    private const string DefaultChannel = "stable [x64]";

    private readonly TempFolder _temp = new();
    private readonly string _key = $@"Software\zz-lyra-installer-tests-{Guid.NewGuid():N}";
    private readonly string _msi;

    public RecordedSettingsTests()
    {
        _temp.WriteFile(Path.Combine("publish", "SampleApp.exe"), File.ReadAllBytes(typeof(RecordedSettingsTests).Assembly.Location));
        ProductDefinition sample = ProductDefinition.Load(Path.Combine(AppContext.BaseDirectory, "Samples", "product.json"));
        ProductDefinition definition = sample with
        {
            Setup = sample.Setup! with { SettingsKey = _key },
            RegistryComponents = [.. sample.RegistryComponents.Select(component => component.Id == "InstallerSettings" ? component with { Key = _key } : component)],
        };
        _msi = Build(definition, "app.msi");
    }

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            Registry.CurrentUser.DeleteSubKeyTree(_key, throwOnMissingSubKey: false);
        }

        _temp.Dispose();
    }

    [WindowsFact]
    public void An_update_for_one_user_keeps_the_recorded_folder_language_and_unchecked_option()
    {
        Record(("InstallFolder", Folder), ("Language", "fr"), ("DesktopShortcut", Unchecked), ("Startup", "1"),
            ("RecordedOptions", ";INSTALL_DESKTOP_SHORTCUT;INSTALL_STARTUP;"));

        Resolve(PerUserUpdate).ShouldBe((Folder, "fr", Unchecked, "1"));
    }

    [WindowsFact]
    public void An_option_the_installed_version_did_not_have_gets_its_default()
    {
        Record(("InstallFolder", Folder), ("DesktopShortcut", Unchecked), ("RecordedOptions", ";INSTALL_DESKTOP_SHORTCUT;"));

        Resolve(PerUserUpdate).ShouldBe((Folder, DefaultLanguage, Unchecked, "1"));
    }

    [WindowsFact]
    public void A_version_that_did_not_list_its_options_keeps_the_unchecked_ones()
    {
        Record(("InstallFolder", Folder), ("DesktopShortcut", Unchecked), ("Startup", "1"));

        Resolve(PerUserUpdate).ShouldBe((Folder, DefaultLanguage, Unchecked, "1"));
    }

    [WindowsFact]
    public void A_new_option_is_unchecked_after_a_version_that_did_not_list_its_options_unless_it_is_given()
    {
        Record(("InstallFolder", Folder), ("DesktopShortcut", "1"));

        Resolve(PerUserUpdate).ShouldBe((Folder, DefaultLanguage, "1", Unchecked));
        Resolve([.. PerUserUpdate, ("INSTALL_STARTUP", "1")]).ShouldBe((Folder, DefaultLanguage, "1", "1"));
    }

    [WindowsFact]
    public void The_command_line_wins_even_when_it_gives_the_default_value()
    {
        Record(("InstallFolder", Folder), ("Language", "fr"), ("DesktopShortcut", Unchecked), ("Startup", "1"));

        Resolve([.. PerUserUpdate, ("INSTALLFOLDER", @"E:\Given"), ("INSTALL_LANGUAGE", "en"), ("INSTALL_DESKTOP_SHORTCUT", "1"), ("INSTALL_STARTUP", "")])
            .ShouldBe((@"E:\Given", "en", "1", Unchecked));
    }

    [WindowsFact]
    public void The_settings_of_the_user_serve_neither_all_users_nor_a_first_installation()
    {
        Record(("InstallFolder", Folder), ("Language", "fr"), ("DesktopShortcut", Unchecked), ("Startup", Unchecked));

        Resolve(Context("{A}", "1", "")).ShouldBe(("", DefaultLanguage, "1", "1"));
        Resolve(Context("", "2", "1")).ShouldBe(("", DefaultLanguage, "1", "1"));
    }

    [WindowsFact]
    public void An_update_for_all_users_keeps_what_the_machine_recorded()
    {
        // Writing in the machine's hive needs administrator rights: the values are given as the search would find them.
        using MsiDatabase database = MsiDatabase.OpenReadOnly(_msi);
        const string localMachine = "2";
        Dictionary<string, string> found = database.Query("SELECT `Signature_`, `Name`, `Root` FROM `RegLocator`")
            .Where(row => row[2] == localMachine).ToDictionary(row => row[1]!, row => row[0]!);

        Resolve([.. Context("{A}", "2", ""), (found["InstallFolder"], Folder), (found["RecordedOptions"], ";INSTALL_STARTUP;")])
            .ShouldBe((Folder, DefaultLanguage, "1", Unchecked));
    }

    [WindowsFact]
    public void The_options_of_this_version_are_listed_for_the_next_one()
    {
        using MsiDatabase database = MsiDatabase.OpenReadOnly(_msi);

        database.Query("SELECT `Value` FROM `Registry` WHERE `Name` = ?", "RecordedOptions").ShouldHaveSingleItem()[0]
            .ShouldBe(";INSTALL_DESKTOP_SHORTCUT;INSTALL_STARTUP;");
    }

    [WindowsFact]
    public void A_default_value_with_brackets_is_taken_as_it_is_and_an_empty_one_stays_empty()
    {
        ProductDefinition sample = ProductDefinition.Load(Path.Combine(AppContext.BaseDirectory, "Samples", "product.json"));
        string msi = Build(sample with
        {
            Properties = new Dictionary<string, string> { ["INSTALL_LANGUAGE"] = DefaultChannel, ["INSTALL_DESKTOP_SHORTCUT"] = "", ["INSTALL_STARTUP"] = "1" },
        }, "defaults.msi");

        Resolve(Context("", "2", "1"), msi).ShouldBe(("", DefaultChannel, Unchecked, "1"));
    }

    [Fact]
    public void A_product_without_recorded_settings_searches_nothing_and_keeps_its_default_values()
    {
        var settings = new RecordedSettings(MsiPackageBuilderTests.Definition(), ProductRows.UpgradeDetected);

        settings.SearchProperties.ShouldBeEmpty();
        settings.InitialValue("INSTALL_STARTUP", "1").ShouldBe("1");
        settings.KnownOptions(MsiPackageBuilderTests.Definition().RegistryComponents[0]).ShouldBeNull();
    }

    private static (string Name, string Value)[] PerUserUpdate => Context("{A}", "2", "1");

    private static (string Name, string Value)[] Context(string detected, string allUsers, string perUser) =>
        [("OE_UPGRADE_DETECTED", detected), ("ALLUSERS", allUsers), ("MSIINSTALLPERUSER", perUser)];

    private string Build(ProductDefinition definition, string fileName) =>
        MsiPackageBuilder.Build(definition, new MsiBuildRequest(_temp.Combine("publish"), "2.0.0", _temp.Combine(fileName))).OutputPath;

    private void Record(params (string Name, string Value)[] values)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(_key);
        foreach ((string name, string value) in values)
        {
            key.SetValue(name, value);
        }
    }

    // The search and the property actions of the package, with their conditions, in the order of the installation.
    private static List<(string Name, string Condition)> OwnActions(string msi)
    {
        using MsiDatabase database = MsiDatabase.OpenReadOnly(msi);
        HashSet<string> own = [.. database.Query("SELECT `Action` FROM `CustomAction`").Select(row => row[0]!), "AppSearch"];
        return [.. database.Query("SELECT `Action`, `Condition`, `Sequence` FROM `InstallExecuteSequence`").Where(row => own.Contains(row[0]!))
            .OrderBy(row => int.Parse(row[2]!, CultureInfo.InvariantCulture)).Select(row => (row[0]!, row[1] ?? string.Empty))];
    }

    /// <summary>Runs <see cref="OwnActions"/>, and nothing else, after giving the package these properties.</summary>
    private (string Folder, string Language, string Desktop, string Startup) Resolve((string Name, string Value)[] properties, string? msi = null)
    {
        const int noWindow = 2;
        const uint ignoreMachineState = 1;
        msi ??= _msi;
        List<(string Name, string Condition)> actions = OwnActions(msi);
        MsiSetInternalUI(noWindow, IntPtr.Zero);
        MsiOpenPackageEx(msi, ignoreMachineState, out uint session).ShouldBe(0u);
        try
        {
            foreach ((string name, string value) in properties)
            {
                MsiSetProperty(session, name, value).ShouldBe(0u);
            }

            foreach ((string name, string condition) in actions)
            {
                const int isFalse = 0;
                const int isInvalid = 3;
                int state = MsiEvaluateCondition(session, condition);
                state.ShouldNotBe(isInvalid, condition);
                if (state != isFalse)
                {
                    MsiDoAction(session, name).ShouldBe(0u, name);
                }
            }

            return (Get(session, "INSTALLFOLDER"), Get(session, "INSTALL_LANGUAGE"), Get(session, "INSTALL_DESKTOP_SHORTCUT"), Get(session, "INSTALL_STARTUP"));
        }
        finally
        {
            MsiCloseHandle(session);
        }
    }

    private static string Get(uint session, string name)
    {
        var value = new StringBuilder(1024);
        int length = value.Capacity;
        MsiGetProperty(session, name, value, ref length).ShouldBe(0u);
        return value.ToString();
    }

    [DllImport("msi.dll")]
    private static extern int MsiSetInternalUI(int level, IntPtr window);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiOpenPackageExW")]
    private static extern uint MsiOpenPackageEx(string path, uint options, out uint session);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiSetPropertyW")]
    private static extern uint MsiSetProperty(uint session, string name, string value);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiGetPropertyW")]
    private static extern uint MsiGetProperty(uint session, string name, StringBuilder value, ref int length);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiEvaluateConditionW")]
    private static extern int MsiEvaluateCondition(uint session, string condition);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiDoActionW")]
    private static extern uint MsiDoAction(uint session, string action);

    [DllImport("msi.dll")]
    private static extern uint MsiCloseHandle(uint handle);
}
