using LyraEuropa.Installer.Building;
using LyraEuropa.Installer.Database;
using LyraEuropa.Installer.Product;

namespace LyraEuropa.Installer.Setup;

/// <summary>Assembles a setup executable: the host program, the product's icon, then the MSI and its configuration.</summary>
public static class SetupPackageBuilder
{
    /// <summary>Writes the setup executable described by <paramref name="request"/>.</summary>
    /// <exception cref="InvalidDataException">
    /// The definition is invalid or has no setup section, the MSI is not the one of the definition or does not install its
    /// main executable, the license is not RTF, or the host does not read the current setup format.
    /// </exception>
    public static void Build(ProductDefinition definition, SetupBuildRequest request)
    {
        ProductDefinitionValidator.Validate(definition, nameof(definition));
        SetupDefinition setup = definition.Setup
            ?? throw new InvalidDataException($"The definition of {definition.Name} has no 'setup' section.");
        SetupConfig config = CreateConfig(definition, setup, request.MsiPath);
        EnsureHostReadsCurrentFormat(request.HostExecutable);
        EnsureLicenseIsRtf(request.LicensePath);

        string outputPath = Path.GetFullPath(request.OutputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        string workPath = outputPath + ".tmp";
        try
        {
            File.Copy(request.HostExecutable, workPath, overwrite: true);
            // Icon first: rewriting the resources drops any data appended after the PE image.
            IconResources.Copy(request.IconSource, workPath);
            using (var output = new FileStream(workPath, FileMode.Append, FileAccess.Write, FileShare.None))
            {
                SetupPayload.Append(output, config, request.MsiPath, request.LicensePath);
            }

            File.Move(workPath, outputPath, overwrite: true);
        }
        finally
        {
            File.Delete(workPath);
        }
    }

    // The host compiles SetupPayload by file link, so its string heap holds the format magic as UTF-16LE. A host built
    // for another payload format (or any other program) lacks it and would only fail on the end user's machine.
    private static void EnsureHostReadsCurrentFormat(string hostExecutable)
    {
        byte[] marker = System.Text.Encoding.Unicode.GetBytes(SetupPayload.FormatMagic);
        if (File.ReadAllBytes(hostExecutable).AsSpan().IndexOf(marker) < 0)
        {
            throw new InvalidDataException(
                $"{hostExecutable} is not a setup host that reads the setup format {SetupPayload.FormatMagic}; use the LyraEuropa.Installer.Setup.exe of this version.");
        }
    }

    // The wizard's text box refuses a file that does not start with this exact header: the setup would stop on the end
    // user's machine, and an empty license would silently drop the license page.
    private static void EnsureLicenseIsRtf(string? licensePath)
    {
        if (licensePath is null)
        {
            return;
        }

        ReadOnlySpan<byte> header = @"{\rtf"u8;
        Span<byte> start = stackalloc byte[header.Length];
        using FileStream license = File.OpenRead(licensePath);
        int read = license.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        if (!start[..read].SequenceEqual(header))
        {
            throw new InvalidDataException($"{licensePath} is empty or is not an RTF document: the license must start with {{\\rtf.");
        }
    }

    internal static SetupConfig CreateConfig(ProductDefinition definition, SetupDefinition setup, string msiPath)
    {
        // Read by the managed reader, so building the setup needs no Windows Installer (msi.dll) and runs on every platform.
        using FileStream file = File.OpenRead(msiPath);
        ManagedMsiReader msi = ManagedMsiReader.Open(file, msiPath);
        string upgradeCode = MsiNames.Format(definition.UpgradeCode);
        string? msiUpgradeCode = ReadProperty(msi, "UpgradeCode");
        if (msiUpgradeCode != upgradeCode)
        {
            throw new InvalidDataException($"{msiPath} was not built from the {definition.Name} definition (UpgradeCode {msiUpgradeCode}).");
        }

        return new SetupConfig
        {
            ProductName = definition.Name,
            Manufacturer = definition.Manufacturer,
            ProductVersion = ReadProperty(msi, "ProductVersion") ?? string.Empty,
            ProductCode = ReadProperty(msi, "ProductCode") ?? string.Empty,
            UpgradeCode = upgradeCode,
            MainExecutable = definition.MainExecutable.Replace('/', '\\'),
            InstallDirectory = [.. definition.InstallDirectory],
            SettingsKey = setup.SettingsKey,
            LanguageProperty = setup.LanguageProperty ?? string.Empty,
            Options = [.. setup.Options.Select(option => new SetupOption
            {
                Property = option.Property,
                SettingName = option.SettingName,
                LabelFr = option.LabelFr,
                LabelEn = option.LabelEn,
                DefaultChecked = definition.Properties.TryGetValue(option.Property, out string? value) && value == "1",
            })],
            LegacyBundleUpgradeCodes = [.. setup.LegacyBundleUpgradeCodes.Select(MsiNames.Format)],
            LicenseNoticeFr = setup.LicenseNoticeFr ?? string.Empty,
            MainComponentId = MainComponentId(msi, msiPath, definition.MainExecutable),
            Files = InstalledFiles(msi),
        };
    }

    // The setup finds, closes and starts the installed product through this component.
    private static string MainComponentId(ManagedMsiReader msi, string msiPath, string mainExecutable)
    {
        string fileId = MsiNames.Identifier('f', mainExecutable.Replace('/', '\\'));
        string component = msi.Select("File", "File", "Component_").SingleOrDefault(row => row[0] == fileId)?[1]
            ?? throw new InvalidDataException($"{msiPath} does not install the main executable '{mainExecutable}' of the definition.");
        return msi.Select("Component", "Component", "ComponentId").Single(row => row[0] == component)[1] ?? string.Empty;
    }

    // The path of each file, from the tables of the MSI: its long name, then the folders up to INSTALLFOLDER.
    private static string[] InstalledFiles(ManagedMsiReader msi)
    {
        Dictionary<string, string> folders = msi.Select("Component", "Component", "Directory_").ToDictionary(row => row[0]!, row => row[1]!);
        Dictionary<string, (string? Parent, string Name)> directories = msi.Select("Directory", "Directory", "Directory_Parent", "DefaultDir")
            .ToDictionary(row => row[0]!, row => (row[1], LongName(row[2]!)));
        return [.. msi.Select("File", "Component_", "FileName").Select(row => Prefix(folders[row[0]!]) + LongName(row[1]!))];

        string Prefix(string directory) => directory == DirectoryLayout.InstallFolder || directories[directory].Parent is not string parent
            ? string.Empty
            : Prefix(parent) + directories[directory].Name + MsiPath.Separator;

        // "SHORT~1.TXT|Long name.txt", or the name alone.
        static string LongName(string name) => name[(name.IndexOf('|') + 1)..];
    }

    private static string? ReadProperty(ManagedMsiReader msi, string name) =>
        msi.Select("Property", "Property", "Value").SingleOrDefault(row => row[0] == name)?[1];
}
