using LyraEuropa.Installer.Msi;
using LyraEuropa.Installer.Product;

namespace LyraEuropa.Installer.Building;

/// <summary>
/// Rows that come from the product definition rather than from the published files: properties,
/// major upgrade, shortcuts and registry values.
/// </summary>
internal sealed class ProductRows
{
    public const string FeatureName = "Main";
    public const string UpgradeDetected = "OE_UPGRADE_DETECTED";
    public const string DowngradeDetected = "OE_DOWNGRADE_DETECTED";

    // Component attributes: 64-bit component, and key path in the Registry table.
    private const int Component64Bit = 256;
    private const int ComponentRegistryKeyPath = 4;
    private const int RemoveOnUninstall = 2;
    private const int UpgradeMigrateFeatures = 1;
    private const int UpgradeOnlyDetect = 2;
    private const int UpgradeVersionMaxInclusive = 0x200;

    // Registry table roots; -1 is HKCU in a per-user installation and HKLM in a per-machine one.
    private const int RootInstallation = -1;
    private const int RootCurrentUser = 1;
    private const int RootLocalMachine = 2;

    private readonly ProductDefinition _definition;
    private readonly string _iconName;
    private readonly RecordedSettings _recorded;

    public ProductRows(ProductDefinition definition)
    {
        _definition = definition;
        _recorded = new RecordedSettings(definition, UpgradeDetected);
        _iconName = "ProductIcon" + Path.GetExtension(definition.MainExecutable);
    }

    public List<string> ComponentIds { get; } = [];

    public void WriteProperties(IMsiDatabaseWriter database, string productCode, string version)
    {
        var secure = new List<string> { UpgradeDetected, DowngradeDetected, DirectoryLayout.InstallFolder };
        secure.AddRange(_definition.Properties.Keys);
        secure.AddRange(_recorded.SearchProperties);
        var properties = new List<(string Name, string Value)>
        {
            ("ProductCode", productCode),
            ("ProductName", _definition.Name),
            ("ProductVersion", version),
            ("ProductLanguage", "1033"),
            ("Manufacturer", _definition.Manufacturer),
            ("UpgradeCode", MsiNames.Format(_definition.UpgradeCode)),
            // Dual-purpose package: per machine unless MSIINSTALLPERUSER=1 asks for the current user only, in which
            // case Windows Installer redirects Program Files, the Start menu, the desktop and the -1 registry root.
            ("ALLUSERS", "2"),
            ("ARPPRODUCTICON", _iconName),
            ("SecureCustomProperties", string.Join(';', secure)),
            // Costing runs before RemoveExistingProducts: with the default "omus", a file already on disk with a
            // higher version (an upgrade that ships an older dependency) is skipped, then deleted with the old
            // product, leaving the install incomplete. "a" copies every file; they are all private to INSTALLFOLDER.
            ("REINSTALLMODE", "amus"),
            // Windows keeps a copy of the MSI without its embedded cabinet: a repair or change started from
            // "Installed apps" would ask for the original file. Those run through the setup program instead.
            ("ARPNOREPAIR", "1"),
            ("ARPNOMODIFY", "1"),
        };
        // The Property table refuses an empty value (error 2210). An empty default is the same as no row: the
        // property stays unset unless the command line sets it, which is what an unchecked option means.
        properties.AddRange(_definition.Properties.Select(pair => (pair.Key, Value: _recorded.InitialValue(pair.Key, pair.Value))).Where(pair => pair.Value.Length > 0));

        using IMsiInsert insert = database.Prepare(MsiSchema.InsertStatement("Property", "Property", "Value"));
        foreach ((string name, string value) in properties)
        {
            insert.Execute(name, value);
        }
    }

    /// <summary>Major upgrade: replace any older or equal version, refuse to install over a newer one.</summary>
    public void WriteUpgrade(IMsiDatabaseWriter database, string version)
    {
        string upgradeCode = MsiNames.Format(_definition.UpgradeCode);
        using (IMsiInsert insert = database.Prepare(MsiSchema.InsertStatement("Upgrade", "UpgradeCode", "VersionMin", "VersionMax", "Language", "Attributes", "Remove", "ActionProperty")))
        {
            insert.Execute(upgradeCode, null, version, null, UpgradeMigrateFeatures | UpgradeVersionMaxInclusive, null, UpgradeDetected);
            insert.Execute(upgradeCode, version, null, null, UpgradeOnlyDetect, null, DowngradeDetected);
        }

        database.Execute(MsiSchema.InsertStatement("LaunchCondition", "Condition", "Description"),
            $"Installed OR NOT {DowngradeDetected}", _definition.DowngradeErrorMessage);
    }

    /// <summary>Reads back what the installed version recorded; returns the rows for the install sequences.</summary>
    public IReadOnlyList<(string Action, string? Condition, int Sequence)> WriteRecordedSettings(IMsiDatabaseWriter database) => _recorded.Write(database);

    public void WriteIcon(IMsiDatabaseWriter database, string mainExecutablePath)
    {
        database.Execute(MsiSchema.InsertStatement("Icon", "Name", "Data"), _iconName, new MsiStream(mainExecutablePath));
    }

    public void WriteShortcuts(IMsiDatabaseWriter database, DirectoryLayout directories)
    {
        string target = $"[{DirectoryLayout.InstallFolder}]{_definition.MainExecutable.Replace('/', '\\')}";
        using IMsiInsert shortcuts = database.Prepare(MsiSchema.InsertStatement("Shortcut",
            "Shortcut", "Directory_", "Name", "Component_", "Target", "Description", "Icon_", "IconIndex", "WkDir"));
        using IMsiInsert removals = database.Prepare(MsiSchema.InsertStatement("RemoveFile", "FileKey", "Component_", "FileName", "DirProperty", "InstallMode"));
        foreach (ShortcutDefinition shortcut in _definition.Shortcuts)
        {
            string directory = directories.ForShortcut(shortcut);
            string keyPath = shortcut.Id + "_KeyPath";
            WriteComponent(database, shortcut.Id, directory, shortcut.Condition, keyPath);
            // The key path follows the shortcut: HKCU beside a per-user shortcut, HKLM beside an all-users one.
            WriteRegistryValue(database, keyPath, RootInstallation, shortcut.RegistryKey, shortcut.RegistryName, "#1", shortcut.Id);
            // Windows Installer appends ".lnk" itself.
            string name = MsiNames.FileName(shortcut.Name, directories.ShortNames(directory));
            string shortcutKey = shortcut.Id + "_Shortcut";
            shortcuts.Execute(shortcutKey, directory, name, shortcut.Id, target, shortcut.Description, _iconName, 0, DirectoryLayout.InstallFolder);
            if (shortcut.Folder is not null)
            {
                string removalKey = shortcut.Id + "_Folder";
                removals.Execute(removalKey, shortcut.Id, null, directory, RemoveOnUninstall);
            }
        }
    }

    public void WriteRegistry(IMsiDatabaseWriter database)
    {
        foreach (RegistryComponentDefinition component in _definition.RegistryComponents)
        {
            int root = component.Root switch
            {
                RegistryRoot.CurrentUser => RootCurrentUser,
                RegistryRoot.LocalMachine => RootLocalMachine,
                RegistryRoot.Installation => RootInstallation,
                _ => throw new InvalidDataException($"Registry component '{component.Id}' has an unknown root."),
            };
            for (int index = 0; index < component.Values.Count; index++)
            {
                RegistryValueDefinition value = component.Values[index];
                WriteRegistryValue(database, $"{component.Id}_{index}", root, component.Key, value.Name, Encode(value), component.Id);
            }

            if (_recorded.KnownOptions(component) is string options)
            {
                WriteRegistryValue(database, $"{component.Id}_{component.Values.Count}", root, component.Key, RecordedSettings.KnownOptionsValue, options, component.Id);
            }

            WriteComponent(database, component.Id, DirectoryLayout.InstallFolder, component.Condition, $"{component.Id}_0");
        }
    }

    public void WriteFeature(IMsiDatabaseWriter database)
    {
        database.Execute(MsiSchema.InsertStatement("Feature", "Feature", "Title", "Display", "Level", "Directory_", "Attributes"),
            FeatureName, _definition.Name, 1, 1, DirectoryLayout.InstallFolder, 0);
        using IMsiInsert insert = database.Prepare(MsiSchema.InsertStatement("FeatureComponents", "Feature_", "Component_"));
        foreach (string component in ComponentIds)
        {
            insert.Execute(FeatureName, component);
        }
    }

    /// <summary>A component holding one installed file, keyed by that file.</summary>
    public void WriteFileComponent(IMsiInsert insert, string componentId, string relativePath, string directory, string fileId)
    {
        insert.Execute(componentId, MsiNames.StableGuid(_definition.UpgradeCode, "file:" + relativePath), directory, Component64Bit, null, fileId);
        ComponentIds.Add(componentId);
    }

    private void WriteComponent(IMsiDatabaseWriter database, string id, string directory, string? condition, string registryKeyPath)
    {
        database.Execute(MsiSchema.InsertStatement("Component", "Component", "ComponentId", "Directory_", "Attributes", "Condition", "KeyPath"),
            id, MsiNames.StableGuid(_definition.UpgradeCode, "component:" + id), directory, Component64Bit | ComponentRegistryKeyPath, condition, registryKeyPath);
        ComponentIds.Add(id);
    }

    private static void WriteRegistryValue(IMsiDatabaseWriter database, string id, int root, string key, string? name, string value, string component)
    {
        database.Execute(MsiSchema.InsertStatement("Registry", "Registry", "Root", "Key", "Name", "Value", "Component_"),
            id, root, key, name, value, component);
    }

    /// <summary>Registry table encoding: "#n" is a DWORD, so a string starting with '#' is escaped as "##".</summary>
    private static string Encode(RegistryValueDefinition value) => value.Type switch
    {
        RegistryValueType.Integer => "#" + value.Value,
        _ => value.Value.StartsWith('#') ? "#" + value.Value : value.Value,
    };
}
