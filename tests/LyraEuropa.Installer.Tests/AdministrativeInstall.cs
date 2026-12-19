using System.Globalization;
using LyraEuropa.Installer.Msi;

namespace LyraEuropa.Installer.Tests;

/// <summary>
/// The administrative image of a package (what <c>msiexec /a</c> writes), two ways: through the Windows Installer
/// service (<see cref="RunMsiexec"/>), and without it (<see cref="Lay"/>): msi.dll reads the package tables, the
/// documented Directory table rules give each folder, and the Windows cabinet tool (<c>expand.exe</c>) extracts each
/// file from the cabinet its Media row names.
/// </summary>
/// <remarks>
/// <para>Why two ways: msiexec.exe and <c>MsiInstallProduct</c> hand every quiet installation, administrative ones
/// included, to the Windows Installer service ("Running entire install on the server"). The client activates the
/// MSIServer COM class ({000C101C-0000-0000-C000-000000000046}); that AppID sets no launch permission of its own, so
/// the machine default applies, and it grants Local Activation to administrators, interactive users and SYSTEM, not to
/// a virtual service account (<c>NT SERVICE\name</c>) such as a pipeline agent: System event 10016 (DCOM), MsiInstaller
/// event 1015 ("cannot connect to the server, 0x80070005"), msiexec exit code 1601.</para>
/// <para>The engine cannot do it in-process either (observed): a package opened with <c>MsiOpenPackageEx</c> runs
/// the costing actions, but <c>MsiSequence</c> of AdminExecuteSequence ends InstallAdminPackage, InstallFiles and
/// InstallFinalize with return value 0 (not run) and writes nothing, and its target paths stay the per-machine ones
/// (C:\Program Files\...), not the administrative layout.</para>
/// </remarks>
internal static class AdministrativeInstall
{
    /// <summary>Text of a verbose Windows Installer log when the client could not reach the service.</summary>
    public const string ServiceUnreachable = "Failed to connect to server.";

    /// <summary>msiexec exit code when the Windows Installer service could not be accessed.</summary>
    public const int ErrorInstallServiceFailure = 1601;

    /// <summary>Runs <c>msiexec /a</c> quietly and returns its exit code; the verbose log goes to <paramref name="log"/>.</summary>
    public static int RunMsiexec(string package, string target, string log) =>
        ProcessRunner.Run("msiexec.exe", "/a", package, "/qn", $"TARGETDIR={target}", "/l*v", log).ExitCode;

    /// <summary>
    /// Writes the administrative image of <paramref name="package"/> under <paramref name="target"/> without the
    /// Windows Installer service and returns the path of every file written, keyed by its File table key.
    /// <paramref name="work"/> receives the extracted cabinets.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Lay(string package, string target, string work)
    {
        using MsiDatabase database = MsiDatabase.OpenReadOnly(package);
        var directories = database.Query("SELECT `Directory`, `Directory_Parent`, `DefaultDir` FROM `Directory`")
            .ToDictionary(row => row[0]!, row => (Parent: row[1], DefaultDir: row[2]!), StringComparer.Ordinal);
        var files = database.Query(
                "SELECT `File`.`File`, `File`.`FileName`, `File`.`Sequence`, `Component`.`Directory_` FROM `File`, `Component` " +
                "WHERE `File`.`Component_` = `Component`.`Component`")
            .Select(row => (Key: row[0]!, Name: LongName(row[1]!), Sequence: int.Parse(row[2]!, CultureInfo.InvariantCulture), Directory: row[3]!))
            .ToList();
        var media = database.Query("SELECT `LastSequence`, `Cabinet` FROM `Media`")
            .Select(row => (LastSequence: int.Parse(row[0]!, CultureInfo.InvariantCulture), Cabinet: row[1]))
            .OrderBy(row => row.LastSequence)
            .ToList();

        var extracted = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string? cabinet in media.Select(row => row.Cabinet).Distinct())
        {
            extracted[cabinet ?? string.Empty] = Extract(database, cabinet, work);
        }

        var written = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            // The file lives in the cabinet of the first Media row whose LastSequence covers its Sequence.
            var medium = media.First(row => row.LastSequence >= file.Sequence);
            string destination = Path.Combine(Folder(directories, file.Directory, target), file.Name);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(Path.Combine(extracted[medium.Cabinet ?? string.Empty], file.Key), destination);
            written[file.Key] = destination;
        }

        return written;
    }

    private static string Extract(MsiDatabase database, string? cabinet, string work)
    {
        if (cabinet is null || !cabinet.StartsWith('#'))
        {
            throw new InvalidDataException($"Media cabinet '{cabinet}' is not embedded in the package.");
        }

        string stream = cabinet[1..];
        string folder = Path.Combine(work, stream);
        Directory.CreateDirectory(folder);
        string cabinetPath = Path.Combine(work, stream + ".cab");
        File.WriteAllBytes(cabinetPath, database.ReadStream("SELECT `Data` FROM `_Streams` WHERE `Name` = ?", stream));
        (int exitCode, string output) = ProcessRunner.Run("expand.exe", cabinetPath, "-F:*", folder);
        return exitCode == 0 ? folder : throw new InvalidOperationException($"expand.exe failed ({exitCode}) on {cabinet}: {output}");
    }

    // Directory table rules: the root (no parent) is TARGETDIR; every other row adds the source part of its DefaultDir
    // ("target:source", else the single value), the long name of "short|long", and "." adds nothing. An administrative
    // image is laid out by the source names.
    private static string Folder(Dictionary<string, (string? Parent, string DefaultDir)> directories, string directory, string target)
    {
        (string? parent, string defaultDir) = directories[directory];
        if (parent is null || parent == directory)
        {
            return target;
        }

        string name = LongName(defaultDir[(defaultDir.IndexOf(':', StringComparison.Ordinal) + 1)..]);
        string parentFolder = Folder(directories, parent, target);
        return name == "." ? parentFolder : Path.Combine(parentFolder, name);
    }

    // A file or folder name is "short|long" or a single name.
    private static string LongName(string name) => name[(name.IndexOf('|', StringComparison.Ordinal) + 1)..];
}
