using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace LyraEuropa.Installer.Setup;

/// <summary>
/// One run of the setup program: the carried MSI extracted to a private temporary folder (see
/// <see cref="PrivateFolder"/>) and held locked until the end of the run (see <see cref="LockedFile"/>), the product found
/// on the machine, and the operation itself (close the product, run the MSI, remove a former setup's
/// entry). Shared by the wizard and the quiet mode.
/// </summary>
internal sealed class SetupSession : IDisposable
{
    private readonly string _workFolder;
    private readonly LockedFile _msi;
    private readonly LockedFile? _license;
    private bool _insideMsi;

    private SetupSession(SetupConfig config, LockedFile msi, LockedFile? license, string workFolder, SetupLog log)
    {
        Config = config;
        _msi = msi;
        _license = license;
        MsiPath = msi.Path;
        LicensePath = license?.Path;
        _workFolder = workFolder;
        Log = log;
        Installed = InstalledProduct.Find(config.UpgradeCode);
        Mode = SetupDecision.Decide(Installed?.ProductCode, Installed?.Version, config.ProductCode, config.ProductVersion);
        Scope = Installed?.Scope;
    }

    public SetupConfig Config { get; }

    public string MsiPath { get; }

    public string? LicensePath { get; }

    public SetupLog Log { get; }

    public InstalledProduct? Installed { get; }

    public SetupMode Mode { get; }

    /// <summary>
    /// Who the operation is for: the installed product's context, or the one chosen for a first installation (command
    /// line or wizard); null until chosen.
    /// </summary>
    public InstallScope? Scope { get; set; }

    /// <summary>Raised from the operation's thread with the overall percentage.</summary>
    public event Action<int?>? ProgressChanged;

    /// <summary>Raised from the operation's thread with each step, error and setup message.</summary>
    public event Action<string>? Message;

    /// <summary>
    /// Asks the user what to do with the running application that does not close, from the operation's thread; null in
    /// quiet mode, where it is ended after <see cref="RunningApplication.GracePeriod"/>.
    /// </summary>
    public Func<RunningAnswer>? ApplicationStillOpen { get; set; }

    /// <summary>
    /// Reads the payload of <paramref name="setupExecutable"/>, extracts the MSI and license into a private folder and
    /// locks them; the MSI must match the SHA-256 the payload carries.
    /// </summary>
    /// <exception cref="InvalidDataException">The payload is damaged or the extracted MSI does not match its hash.</exception>
    public static SetupSession Open(string setupExecutable, string? logPath)
    {
        string workFolder = PrivateFolder.Create(Path.GetTempPath());
        LockedFile? msi = null;
        LockedFile? license = null;
        try
        {
            using var input = new FileStream(setupExecutable, FileMode.Open, FileAccess.Read, FileShare.Read);
            SetupPayload payload = SetupPayload.Read(input);
            SetupConfig config = payload.Config;
            string fileName = SetupFileNames.Safe(config.ProductName);
            string msiPath = Path.Combine(workFolder, $"{fileName}-{config.ProductVersion}.msi");
            SetupPayload.Extract(input, payload.MsiOffset, payload.MsiLength, msiPath);
            msi = LockedFile.Lock(msiPath, payload.MsiSha256);
            if (payload.LicenseLength > 0)
            {
                string licensePath = Path.Combine(workFolder, "license.rtf");
                SetupPayload.Extract(input, payload.LicenseOffset, payload.LicenseLength, licensePath);
                license = LockedFile.Lock(licensePath, null);
            }

            // A relative path is resolved here, once: the elevated instance starts from another folder.
            var log = new SetupLog(logPath is null ? SetupLog.DefaultPath($"{config.ProductName}-Setup") : SetupLog.FullPath(logPath));
            return new SetupSession(config, msi, license, workFolder, log);
        }
        catch
        {
            // No session owns the folder yet: a damaged payload or a full disk must not leave a half MSI behind.
            license?.Dispose();
            msi?.Dispose();
            PrivateFolder.Remove(workFolder);
            throw;
        }
    }

    /// <summary>The defaults of <paramref name="scope"/>, overridden by what the installation in that context recorded (see <see cref="RecordedChoices"/>).</summary>
    public InstallChoices InitialChoices(InstallScope scope)
    {
        // The MSI records the choices in the installation's hive: HKCU per user, HKLM per machine (64-bit view, as its
        // 64-bit components write them).
        using RegistryKey localMachine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? machine = localMachine.OpenSubKey(Config.SettingsKey);
        using RegistryKey? user = Registry.CurrentUser.OpenSubKey(Config.SettingsKey);
        return RecordedChoices.Read(Config, scope, Installed?.Scope, ProgramsFolder(scope), InstalledFolder(), Reader(machine), Reader(user));

        static Func<string, string?>? Reader(RegistryKey? key) => key is null ? null : name => key.GetValue(name) as string;
    }

    /// <summary>The user's file that installing with these choices would replace, or null (see <see cref="TargetFolder"/>).</summary>
    public string? FileInTheWay(SetupAction action, InstallChoices choices, IDictionary<string, string> overrides) => action == SetupAction.Install
        ? TargetFolder.FileInTheWay(choices.TargetFolder(overrides), Config.Files, Installed is not null, InstalledFolder())
        : null;

    /// <summary>
    /// Runs <paramref name="action"/>; returns the Windows Installer result (0 or 3010 on success, see
    /// <see cref="MsiCommandLines"/>), or 1602 when the user stopped before anything was changed.
    /// </summary>
    /// <exception cref="LogUnavailableException">The log cannot be written: nothing was changed.</exception>
    /// <exception cref="FileInTheWayException">The install folder holds a file of the user under the name of a product file: nothing was changed.</exception>
    public uint Run(SetupAction action, InstallChoices choices, IDictionary<string, string> overrides)
    {
        InstallScope scope = Scope ?? throw new InvalidOperationException("The installation context is not chosen.");
        // Before anything is touched: a log that cannot be written must not be found out once the product is installed.
        Log.Open($"{action} {Config.ProductName} {Config.ProductVersion} ({scope})");
        if (FileInTheWay(action, choices, overrides) is string file)
        {
            throw new FileInTheWayException(file);
        }

        if (action != SetupAction.Uninstall)
        {
            // The package Windows Installer is about to read is still the one the setup carries; checked before the
            // running application is closed, so a damaged package does not close it for nothing. The lock keeps it
            // unchanged until Windows Installer reads it.
            _msi.Verify();
        }

        string? installFolder = InstalledFolder() ?? choices.InstallFolder;
        if (!RunningApplication.Close(installFolder, Config.MainExecutable, RunningApplication.GracePeriod, ApplicationStillOpen, Report))
        {
            return MsiApi.UserExit;
        }

        var operation = new MsiOperation(Log.FilePath);
        operation.ProgressChanged += percent => ProgressChanged?.Invoke(percent);
        operation.Message += Report;
        _insideMsi = true;
        uint result;
        try
        {
            result = action switch
            {
                SetupAction.Uninstall => operation.Uninstall(Installed?.ProductCode ?? Config.ProductCode),
                SetupAction.Repair => operation.Repair(MsiPath, choices.ToCommandLine(Config, overrides), scope),
                _ => operation.Install(MsiPath, choices.ToCommandLine(Config, overrides), scope),
            };
        }
        finally
        {
            _insideMsi = false;
        }

        Report($"Windows Installer result: {result}");
        return AfterSuccess.Run(result, "Removing the former setup entries", RemoveLegacyBundles, Report);
    }

    /// <summary>The installed main executable, resolved by Windows Installer; null when not installed.</summary>
    public string? InstalledExecutable() =>
        Config.MainComponentId.Length == 0 ? null : InstalledProduct.ComponentPath(Config.ProductCode, Config.MainComponentId);

    /// <summary>Starts the installed product through Explorer, so it runs without the setup's administrator rights.</summary>
    public bool LaunchProduct()
    {
        string? executable = InstalledExecutable();
        if (executable is null || !File.Exists(executable))
        {
            return false;
        }

        Process.Start(new ProcessStartInfo(WindowsPrograms.Explorer, $"\"{executable}\"") { UseShellExecute = false })?.Dispose();
        return true;
    }

    /// <summary>Releases the extracted files, then deletes the work folder.</summary>
    public void Dispose()
    {
        _license?.Dispose();
        _msi.Dispose();
        PrivateFolder.Remove(_workFolder);
    }

    private string? InstalledFolder()
    {
        if (Installed is null || Config.MainComponentId.Length == 0)
        {
            return null;
        }

        return RecordedChoices.InstallFolder(InstalledProduct.ComponentPath(Installed.ProductCode, Config.MainComponentId), Config.MainExecutable);
    }

    private static string ProgramsFolder(InstallScope scope) => scope == InstallScope.PerUser
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs")
        : Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

    // A former setup's entry lives under HKLM: removing it needs administrator rights, which only a per-machine run has.
    private void RemoveLegacyBundles()
    {
        if (Config.LegacyBundleUpgradeCodes.Length == 0)
        {
            return;
        }

        if (Elevation.IsElevated())
        {
            LegacyBundles.Remove(Config.LegacyBundleUpgradeCodes, Report);
        }
        else
        {
            Report("Former setup entries are left: removing them needs administrator rights.");
        }
    }

    // The setup's own lines go to the log too; while Windows Installer runs, it writes the log itself.
    private void Report(string message)
    {
        Message?.Invoke(message);
        if (!_insideMsi)
        {
            Log.Write(message);
        }
    }
}
