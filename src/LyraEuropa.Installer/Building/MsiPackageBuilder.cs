using System.Globalization;
using System.Text.RegularExpressions;
using LyraEuropa.Installer.Cabinet;
using LyraEuropa.Installer.Database;
using LyraEuropa.Installer.Msi;
using LyraEuropa.Installer.Pe;
using LyraEuropa.Installer.Product;

namespace LyraEuropa.Installer.Building;

/// <summary>
/// Builds a 64-bit, dual-purpose MSI (<c>ALLUSERS=2</c> with <c>MSIINSTALLPERUSER</c>: per-user or per-machine,
/// chosen at install time) from a product definition and a published folder, with an embedded MSZIP cabinet for the
/// files. The database is written by msi.dll on Windows and by the managed writer elsewhere, or as
/// <see cref="MsiBuildRequest.DatabaseEngine"/> asks. The database uses code page 1252, so the definition's text must
/// fit it.
/// </summary>
public static partial class MsiPackageBuilder
{
    private const int FileVital = 512;
    private const string CabinetName = "product.cab";
    private const int Codepage = 1252;

    // Summary information property ids.
    private const uint PidCodepage = 1;
    private const uint PidTitle = 2;
    private const uint PidSubject = 3;
    private const uint PidAuthor = 4;
    private const uint PidKeywords = 5;
    private const uint PidComments = 6;
    private const uint PidTemplate = 7;
    private const uint PidRevisionNumber = 9;
    private const uint PidCreated = 12;
    private const uint PidLastSaved = 13;
    private const uint PidPageCount = 14;
    private const uint PidWordCount = 15;
    private const uint PidApplicationName = 18;
    private const uint PidSecurity = 19;

    /// <summary>Builds the MSI described by <paramref name="definition"/> for <paramref name="request"/>.</summary>
    /// <exception cref="InvalidDataException">The product definition is invalid.</exception>
    /// <exception cref="ArgumentException">The version is not a valid product version.</exception>
    /// <exception cref="MsiException">Windows Installer rejected the database (only when msi.dll writes it, on Windows).</exception>
    /// <exception cref="PlatformNotSupportedException">msi.dll was asked for on another platform than Windows.</exception>
    public static MsiBuildResult Build(ProductDefinition definition, MsiBuildRequest request) =>
        Build(definition, request, BuildIdentity.New());

    /// <summary>The build with its product code, package code and timestamp given: two builds of the same input are then comparable.</summary>
    internal static MsiBuildResult Build(ProductDefinition definition, MsiBuildRequest request, BuildIdentity identity)
    {
        ProductDefinitionValidator.Validate(definition, nameof(definition));
        ValidateVersion(request.Version);
        MsiDatabaseEngine engine = ResolveEngine(request.DatabaseEngine, OperatingSystem.IsWindows());
        IReadOnlyList<SourceFile> files = SourceTree.Collect(request.SourceDirectory, definition.Exclude);
        ProductDefinitionValidator.ValidatePublishedNames(files.Select(file => file.RelativePath), request.SourceDirectory);
        SourceFile mainExecutable = files.FirstOrDefault(file => string.Equals(file.RelativePath, definition.MainExecutable.Replace('/', MsiPath.Separator), StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException($"Main executable '{definition.MainExecutable}' is not in {request.SourceDirectory}.");

        string outputPath = Path.GetFullPath(request.OutputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        string workFolder = Directory.CreateTempSubdirectory("oe-msi-").FullName;
        try
        {
            string databasePath = Path.Combine(workFolder, "package.msi");
            using (IMsiDatabaseWriter database = OpenWriter(engine, databasePath))
            {
                WriteDatabase(database, definition, request.Version, files, mainExecutable, identity, workFolder);
            }

            File.Move(databasePath, outputPath, overwrite: true);
            return new MsiBuildResult(outputPath, identity.ProductCode, files.Count);
        }
        finally
        {
            Directory.Delete(workFolder, recursive: true);
        }
    }

    /// <summary><see cref="MsiDatabaseEngine.Automatic"/> made concrete for the current platform.</summary>
    internal static MsiDatabaseEngine ResolveEngine(MsiDatabaseEngine requested, bool isWindows) => requested switch
    {
        MsiDatabaseEngine.Automatic => isWindows ? MsiDatabaseEngine.WindowsInstaller : MsiDatabaseEngine.Managed,
        MsiDatabaseEngine.WindowsInstaller when !isWindows =>
            throw new PlatformNotSupportedException("The Windows Installer database engine (msi.dll) needs Windows: use MsiDatabaseEngine.Managed or Automatic."),
        MsiDatabaseEngine.WindowsInstaller or MsiDatabaseEngine.Managed => requested,
        _ => throw new ArgumentOutOfRangeException(nameof(requested), requested, "Unknown MSI database engine."),
    };

    private static IMsiDatabaseWriter OpenWriter(MsiDatabaseEngine engine, string databasePath)
    {
        if (engine == MsiDatabaseEngine.Managed)
        {
            return new ManagedMsiDatabaseFile(databasePath, Codepage);
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("The Windows Installer database engine (msi.dll) needs Windows: use MsiDatabaseEngine.Managed or Automatic.");
        }

        MsiDatabase database = MsiDatabase.Create(databasePath);
        try
        {
            database.SetCodepage(Codepage);
            return database;
        }
        catch
        {
            database.Dispose();
            throw;
        }
    }

    private static void WriteDatabase(IMsiDatabaseWriter database, ProductDefinition definition, string version,
        IReadOnlyList<SourceFile> files, SourceFile mainExecutable, BuildIdentity identity, string workFolder)
    {
        var directories = new DirectoryLayout(definition.InstallDirectory);
        var rows = new ProductRows(definition);
        var cabinetEntries = new List<CabinetEntry>(files.Count);

        foreach (string statement in MsiSchema.CreateStatements)
        {
            database.Execute(statement);
        }

        WriteFiles(database, rows, directories, files, cabinetEntries);
        rows.WriteProperties(database, MsiNames.Format(identity.ProductCode), version);
        rows.WriteUpgrade(database, version);
        rows.WriteIcon(database, mainExecutable.FullPath);
        rows.WriteRegistry(database);
        rows.WriteShortcuts(database, directories);
        rows.WriteFeature(database);
        // Last: files and shortcuts create their directories on first use.
        directories.Write(database);
        StandardSequences.Write(database, rows.WriteRecordedSettings(database));

        string cabinetPath = Path.Combine(workFolder, CabinetName);
        CabinetWriter.Write(cabinetPath, cabinetEntries);
        database.Execute(MsiSchema.InsertStatement("Media", "DiskId", "LastSequence", "Cabinet"), 1, files.Count, "#" + CabinetName);
        database.Execute(MsiSchema.InsertStatement("_Streams", "Name", "Data"), CabinetName, new MsiStream(cabinetPath));

        database.SetSummaryInformation(SummaryInformation(definition, identity));
        database.Save();
    }

    private static void WriteFiles(IMsiDatabaseWriter database, ProductRows rows, DirectoryLayout directories,
        IReadOnlyList<SourceFile> files, List<CabinetEntry> cabinetEntries)
    {
        using IMsiInsert components = database.Prepare(MsiSchema.InsertStatement("Component", "Component", "ComponentId", "Directory_", "Attributes", "Condition", "KeyPath"));
        using IMsiInsert fileRows = database.Prepare(MsiSchema.InsertStatement("File", "File", "Component_", "FileName", "FileSize", "Version", "Attributes", "Sequence"));
        for (int index = 0; index < files.Count; index++)
        {
            SourceFile file = files[index];
            if (file.Length > int.MaxValue)
            {
                throw new InvalidOperationException($"{file.FullPath} is larger than Windows Installer's 2 GiB file limit.");
            }

            string directory = directories.ForSourceDirectory(file.RelativeDirectory);
            string fileId = MsiNames.Identifier('f', file.RelativePath);
            string componentId = MsiNames.Identifier('c', file.RelativePath);
            rows.WriteFileComponent(components, componentId, file.RelativePath, directory, fileId);
            string name = MsiNames.FileName(file.Name, directories.ShortNames(directory));
            fileRows.Execute(fileId, componentId, name, (int)file.Length, FileVersion(file.FullPath), FileVital, index + 1);
            cabinetEntries.Add(new CabinetEntry(fileId, file.FullPath));
        }
    }

    /// <summary>The PE file version (read from the VERSIONINFO resource in managed code, on every platform), or null for an unversioned file (Windows Installer then compares by date and hash).</summary>
    internal static string? FileVersion(string path)
    {
        return VersionResource.ReadFileVersion(path);
    }

    private static Dictionary<uint, object> SummaryInformation(ProductDefinition definition, BuildIdentity identity)
    {
        DateTime now = identity.Timestamp;
        return new Dictionary<uint, object>
        {
            [PidCodepage] = (short)Codepage,
            [PidTitle] = "Installation Database",
            [PidSubject] = definition.Name,
            [PidAuthor] = definition.Manufacturer,
            [PidKeywords] = "Installer",
            [PidComments] = $"This installer database contains the logic and data required to install {definition.Name}.",
            [PidTemplate] = "x64;1033",
            [PidRevisionNumber] = MsiNames.Format(identity.PackageCode),
            [PidCreated] = now,
            [PidLastSaved] = now,
            [PidPageCount] = 500,
            [PidWordCount] = 2,
            [PidApplicationName] = "LyraEuropa.Installer",
            [PidSecurity] = 2,
        };
    }

    private static void ValidateVersion(string version)
    {
        Match match = VersionPattern().Match(version);
        bool valid = match.Success
            && int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) <= 255
            && int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) <= 255
            && int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) <= 65535;
        if (!valid)
        {
            throw new ArgumentException($"'{version}' is not a product version: expected major.minor.build with major and minor up to 255 and build up to 65535.", nameof(version));
        }
    }

    // [0-9], not \d: \d also matches other scripts' digits, which int.Parse rejects.
    [GeneratedRegex(@"^([0-9]{1,3})\.([0-9]{1,3})\.([0-9]{1,5})$")]
    private static partial Regex VersionPattern();
}
