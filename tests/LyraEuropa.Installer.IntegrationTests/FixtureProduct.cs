using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using LyraEuropa.Installer.Building;
using LyraEuropa.Installer.Product;
using LyraEuropa.Installer.Setup;
using LyraEuropa.Installer.Tests;
using LyraEuropa.Installer.Tests.Guards;

namespace LyraEuropa.Installer.IntegrationTests;

/// <summary>
/// A throwaway product with its own UpgradeCode, folder, Start menu entry and settings key,
/// built in versions 1.0.0, 2.0.0 and 3.0.0 as real setup executables. The scenarios install it machine-wide
/// or for the current user, so they run only elevated and on request (CI, or a disposable machine): without the
/// opt-in they are skipped (<see cref="IntegrationFactAttribute"/>), opted in without administrator rights they fail.
/// </summary>
public sealed class FixtureProduct : IDisposable
{
    public const string Name = "LyraEuropa Installer Fixture";
    public const string MainExecutable = "FixtureApp.exe";
    public const string DataFile = "data.txt";
    public const string AddedFile = "added.txt";
    public const string ShortcutOption = "INSTALL_SHORTCUT";

    /// <summary>An option, checked by default, that the package of <see cref="PublishedToolVersion"/> does not have; it only records its value.</summary>
    public const string AddedOption = "INSTALL_ADDED";

    /// <summary>The last version published before the MSI recorded the list of its options.</summary>
    public const string PublishedToolVersion = "1.0.2";

    public const string SettingsKey = @"Software\LyraEuropa\InstallerFixture\Installer";
    public const string OptInVariable = IsolatedMachine.OptInVariable;

    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string LegacyEntryName = "LyraEuropa.Installer.Fixture.FormerBundle";
    private const int ContextUserManaged = 1;
    private const int ContextUserUnmanaged = 2;

    private static readonly Guid UpgradeCode = Guid.Parse("8F3B6C41-2D7E-4A95-B1C8-5E0F9A7D3C26");
    private static readonly Guid LegacyBundleCode = Guid.Parse("2E9A7C50-1B4D-4F83-96E2-7D0C5A3B8F14");

    private readonly TempFolder _temp = new();
    private readonly bool _inert;
    private readonly Lazy<string> _publishedToolSetup;

    public FixtureProduct()
    {
        _publishedToolSetup = new Lazy<string>(BuildSetupWithPublishedTool);
        if (!IntegrationOptIn.IsEnabled)
        {
            // xunit builds the class fixture even when every scenario is skipped (see IntegrationFactAttribute):
            // an inert fixture, which no scenario can reach, keeps those runs reported as skipped, not failed.
            HostExecutable = SetupV1 = SetupV2 = SetupV3 = MsiV1 = MsiV2 = string.Empty;
            _inert = true;
            return;
        }

        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            throw new InvalidOperationException("These tests install a per-machine MSI: run them elevated.");
        }

        HostExecutable = typeof(FixtureProduct).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "SetupHost").Value!;
        if (!File.Exists(HostExecutable))
        {
            throw new FileNotFoundException("Build the solution first: the setup host is missing.", HostExecutable);
        }

        RemoveLeftovers();
        (MsiV1, SetupV1) = BuildSetup("1.0.0");
        (MsiV2, SetupV2) = BuildSetup("2.0.0");
        (_, SetupV3) = BuildSetup("3.0.0", AddedFile);
    }

    public string HostExecutable { get; }

    public string SetupV1 { get; }

    public string SetupV2 { get; }

    /// <summary>
    /// Version 3.0.0, which adds <see cref="AddedFile"/>: a folder of that name in the install folder makes its
    /// installation fail (Windows Installer error 1301) once the former version is already removed.
    /// </summary>
    public string SetupV3 { get; }

    /// <summary>The MSI of version 1.0.0 alone, as a Group Policy assignment deploys it.</summary>
    public string MsiV1 { get; }

    /// <summary>The MSI of version 2.0.0 alone, for an update without the setup.</summary>
    public string MsiV2 { get; }

    /// <summary>
    /// Version 1.0.0 of the fixture, without <see cref="AddedOption"/>, built by the tool <see cref="PublishedToolVersion"/>
    /// of nuget.org. Built on first use, so that a nuget.org that does not answer fails only the scenarios that need it.
    /// </summary>
    public string PublishedToolSetup => _publishedToolSetup.Value;

    public static string InstallFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LyraEuropa.Tests", "Fixture");

    public static string StartMenuShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), Name, $"{Name}.lnk");

    /// <summary>Where Windows Installer puts a per-user installation of the fixture: the user's Programs folder.</summary>
    public static string UserInstallFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "LyraEuropa.Tests", "Fixture");

    public static string UserStartMenuShortcut =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Name, $"{Name}.lnk");

    /// <summary>The "Installed apps" entries of the fixture, per machine and for the current user, as (ProductCode, DisplayVersion, PerUser).</summary>
    public static IReadOnlyList<(string ProductCode, string Version, bool PerUser)> Entries()
    {
        var entries = new List<(string, string, bool)>();
        foreach ((RegistryHive hive, RegistryView view) in new[]
        {
            (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default),
        })
        {
            using RegistryKey root = RegistryKey.OpenBaseKey(hive, view);
            using RegistryKey? uninstall = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            foreach (string name in uninstall?.GetSubKeyNames() ?? [])
            {
                using RegistryKey? entry = uninstall!.OpenSubKey(name);
                if (entry?.GetValue("DisplayName") as string == Name)
                {
                    entries.Add((name, entry.GetValue("DisplayVersion") as string ?? string.Empty, IsPerUser(name)));
                }
            }
        }

        return entries;
    }

    /// <summary>The install folder recorded by the MSI in the installation's hive: HKCU per user, HKLM per machine.</summary>
    public static string? RecordedInstallFolder(bool perUser = false) => RecordedSetting("InstallFolder", perUser);

    /// <summary>A value recorded by the MSI in the installation's hive; null when there is none.</summary>
    public static string? RecordedSetting(string name, bool perUser)
    {
        using RegistryKey root = perUser
            ? RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default)
            : RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? settings = root.OpenSubKey(SettingsKey);
        return settings?.GetValue(name) as string;
    }

    /// <summary>
    /// Records an install folder under the settings of the current user, as an older per-machine installation did, or as
    /// any program of that user can without administrator rights.
    /// </summary>
    public static void RecordUserInstallFolder(string folder)
    {
        using RegistryKey settings = Registry.CurrentUser.CreateSubKey(SettingsKey);
        settings.SetValue("InstallFolder", folder);
    }

    /// <summary>Removes the settings of the fixture: the current user's, or the machine's (as before they were recorded there).</summary>
    public static void RemoveSettings(bool perUser)
    {
        using RegistryKey root = perUser
            ? RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default)
            : RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        root.DeleteSubKeyTree(SettingsKey, throwOnMissingSubKey: false);
    }

    /// <summary>
    /// An Installed apps entry as a former setup bundle leaves it: the fixture's legacy BundleUpgradeCode and
    /// a quiet uninstall command that, as the real one would, removes the entry itself.
    /// </summary>
    public static void CreateLegacyEntry()
    {
        using RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey entry = root.CreateSubKey($@"{UninstallKey}\{LegacyEntryName}");
        entry.SetValue("DisplayName", $"{Name} (former setup)");
        entry.SetValue("BundleUpgradeCode", new[] { LegacyBundleCode.ToString("B").ToUpperInvariant() }, RegistryValueKind.MultiString);
        string reg = Path.Combine(Environment.SystemDirectory, "reg.exe");
        entry.SetValue("QuietUninstallString", $"\"{reg}\" delete \"HKLM\\{UninstallKey}\\{LegacyEntryName}\" /f /reg:64");
    }

    public static bool LegacyEntryExists()
    {
        using RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? entry = root.OpenSubKey($@"{UninstallKey}\{LegacyEntryName}");
        return entry is not null;
    }

    /// <summary>Runs a setup quietly; returns its exit code and its log (UTF-16, as Windows Installer writes it).</summary>
    public (int ExitCode, string Log) Run(string setup, params string[] arguments)
    {
        string log = _temp.Combine($"setup-{Guid.NewGuid():N}.log");
        (int exitCode, _) = ProcessRunner.Run(setup, ["/quiet", "/log", log, .. arguments]);
        string text = File.Exists(log) ? File.ReadAllText(log, Encoding.Unicode) : string.Empty;
        return (exitCode, text);
    }

    public void Dispose()
    {
        if (!_inert)
        {
            RemoveLeftovers();
        }

        _temp.Dispose();
    }

    private static string FixtureAppSource => Path.Combine(Environment.SystemDirectory, "cmd.exe");

    // Windows Installer can write a per-user product's entry under HKLM: only its own record tells the context.
    private static bool IsPerUser(string productCode) => new[] { ContextUserManaged, ContextUserUnmanaged }.Any(context =>
    {
        uint length = 0;
        return MsiGetProductInfoEx(productCode, null, context, "VersionString", null, ref length) == 0;
    });

    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiGetProductInfoExW")]
    private static extern uint MsiGetProductInfoEx(string productCode, string? userSid, int context, string property, StringBuilder? value, ref uint length);

    private (string Msi, string Setup) BuildSetup(string version, params string[] addedFiles)
    {
        string source = Publish($"publish-{version}", version, addedFiles);
        ProductDefinition definition = Definition(ShortcutOption, AddedOption);
        MsiBuildResult msi = MsiPackageBuilder.Build(definition, new MsiBuildRequest(source, version, _temp.Combine($"fixture-{version}.msi")));
        string setup = _temp.Combine($"fixture-{version}-Setup.exe");
        SetupPackageBuilder.Build(definition, new SetupBuildRequest(HostExecutable, msi.OutputPath, null, IconSource, setup));
        return (msi.OutputPath, setup);
    }

    private string BuildSetupWithPublishedTool()
    {
        const string version = "1.0.0";
        string folder = _temp.Combine("published-tool");
        string source = Publish("publish-by-published-tool", version);
        string definition = _temp.Combine("published-tool.json");
        DefinitionJson.Write(Definition(ShortcutOption), definition);
        // The configuration of the repository names nuget.org alone.
        Build("dotnet", "tool", "install", "LyraEuropa.Installer.Tool", "--version", PublishedToolVersion, "--tool-path", folder,
            "--configfile", Path.Combine(RepositoryScan.Root, "NuGet.Config"));

        string tool = Path.Combine(folder, "lyra-installer.exe");
        string msi = _temp.Combine("published-tool.msi");
        string setup = _temp.Combine("published-tool-Setup.exe");
        Build(tool, "msi", "--definition", definition, "--source", source, "--version", version, "--output", msi);
        Build(tool, "setup", "--definition", definition, "--msi", msi, "--icon", IconSource, "--output", setup);
        return setup;

        static void Build(string program, params string[] arguments)
        {
            (int exitCode, string output) = ProcessRunner.Run(program, arguments);
            if (exitCode != 0)
            {
                throw new InvalidOperationException($"{program} {arguments[0]} failed ({exitCode}): {output}");
            }
        }
    }

    private static string IconSource => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    /// <summary>The published folder of <paramref name="version"/>: the application and its data files.</summary>
    private string Publish(string folder, string version, params string[] addedFiles)
    {
        // The application is a renamed copy of cmd.exe: it can run, hold its own image and be closed.
        string source = _temp.Combine(folder);
        Directory.CreateDirectory(source);
        File.Copy(FixtureAppSource, Path.Combine(source, MainExecutable));
        foreach (string file in addedFiles.Prepend(DataFile))
        {
            File.WriteAllText(Path.Combine(source, file), $"version {version}");
        }

        return source;
    }

    /// <summary>The fixture with these options, all checked by default; the first one creates the Start menu shortcut.</summary>
    private static ProductDefinition Definition(params string[] options) => new()
    {
        Name = Name,
        Manufacturer = "LyraEuropa",
        UpgradeCode = UpgradeCode,
        MainExecutable = MainExecutable,
        InstallDirectory = ["LyraEuropa.Tests", "Fixture"],
        DowngradeErrorMessage = "A newer version of the fixture is already installed.",
        Shortcuts =
        [
            new ShortcutDefinition
            {
                Id = "StartMenuShortcut",
                Location = ShortcutLocation.ProgramMenu,
                Folder = Name,
                Name = Name,
                RegistryKey = @"Software\LyraEuropa\InstallerFixture",
                RegistryName = "StartMenuShortcut",
                Condition = ShortcutOption,
            },
        ],
        RegistryComponents =
        [
            new RegistryComponentDefinition
            {
                Id = "InstallerSettings",
                Root = RegistryRoot.Installation,
                Key = SettingsKey,
                Values =
                [
                    new RegistryValueDefinition { Name = "InstallFolder", Type = RegistryValueType.String, Value = "[INSTALLFOLDER]" },
                    .. options.Select(option => new RegistryValueDefinition { Name = option, Type = RegistryValueType.String, Value = $"[{option}]" }),
                ],
            },
        ],
        Properties = options.ToDictionary(option => option, _ => "1"),
        Setup = new SetupDefinition
        {
            SettingsKey = SettingsKey,
            LegacyBundleUpgradeCodes = [LegacyBundleCode],
            Options = [.. options.Select(option => new SetupOptionDefinition { Property = option, SettingName = option, LabelFr = option, LabelEn = option })],
        },
    };

    // A previous run that stopped half-way must not leave the fixture installed for the next scenario.
    private void RemoveLeftovers()
    {
        string[] folders = [InstallFolder + Path.DirectorySeparatorChar, UserInstallFolder + Path.DirectorySeparatorChar];
        foreach (Process process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(MainExecutable)))
        {
            using (process)
            {
                // Only the fixture's own instances: a program of the same name elsewhere is left alone.
                string? path;
                try
                {
                    path = process.MainModule?.FileName;
                }
                catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Already gone, or not ours to inspect: either way not a fixture instance to stop.
                    continue;
                }

                if (path is not null && folders.Any(folder => path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) && !process.HasExited)
                {
                    process.Kill();
                    process.WaitForExit();
                }
            }
        }

        foreach ((string productCode, _, _) in Entries())
        {
            ProcessRunner.Run("msiexec.exe", "/x", productCode, "/qn", "REBOOT=ReallySuppress");
        }

        using RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        root.DeleteSubKeyTree($@"{UninstallKey}\{LegacyEntryName}", throwOnMissingSubKey: false);
    }
}
