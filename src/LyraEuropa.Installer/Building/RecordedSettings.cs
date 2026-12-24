using LyraEuropa.Installer.Msi;
using LyraEuropa.Installer.Product;

namespace LyraEuropa.Installer.Building;

/// <summary>
/// Reads back, inside the MSI, the folder, language and options that the installed version recorded, so that an update run
/// without the setup (<c>msiexec</c>, Group Policy) keeps them. Only standard tables: AppSearch reads the registry and
/// custom actions of type 51 set the properties, so the package runs no code of its own.
/// </summary>
/// <remarks>
/// A property given on the command line always wins. Windows Installer does not tell a property given with its default
/// value from one that was not given, so each recorded property starts with <see cref="NotGiven"/> and receives either the
/// recorded value or its default before anything uses it. The machine's settings serve an installation for all users and
/// the user's a per-user one: the settings of a user never choose the folder of an installation for all users.
/// </remarks>
internal sealed class RecordedSettings
{
    /// <summary>The value of a recorded property that nobody gave, until the actions of this class replace it.</summary>
    public const string NotGiven = "OE_NOT_GIVEN";

    /// <summary>The start of the names of the properties that receive the registry values.</summary>
    public const string PropertyPrefix = "OE_RECORDED_";

    /// <summary>
    /// The registry value that lists the options the installed version knew: an unchecked option is recorded as an empty
    /// text, which Windows Installer reads as no value, like an option that did not exist yet.
    /// </summary>
    public const string KnownOptionsValue = "RecordedOptions";

    // The value names the setup reads too.
    private const string FolderValue = "InstallFolder";
    private const string LanguageValue = "Language";

    private const int SetProperty = 51;
    private const int RawValue64Bit = 2 | 16;
    private const int SearchSequence = 50;
    private const int ActionSequence = 100;
    private const string FolderSuffix = "F";
    private const string KnownSuffix = "O";

    private const string ForAllUsers = "(ALLUSERS = 1 OR (ALLUSERS = 2 AND NOT (MSIINSTALLPERUSER = 1)))";

    // RegLocator roots: 1 is HKCU, 2 is HKLM (it has no "hive of the installation", unlike the Registry table).
    private static readonly Hive[] Hives = [new("M", 2, "OeReadMachine", ForAllUsers), new("U", 1, "OeReadUser", $"NOT {ForAllUsers}")];

    private readonly string _upgradeDetected;
    private readonly RegistryComponentDefinition? _component;
    private readonly bool _folder;
    private readonly List<Setting> _settings = [];

    /// <param name="definition">The product, whose registry component of the setup's settings records the values.</param>
    /// <param name="upgradeDetected">The property that holds the older version found on the machine.</param>
    public RecordedSettings(ProductDefinition definition, string upgradeDetected)
    {
        _upgradeDetected = upgradeDetected;
        SetupDefinition? setup = definition.Setup;
        _component = setup is null ? null : definition.RegistryComponents.FirstOrDefault(component => component.Root == RegistryRoot.Installation
            && string.Equals(component.Key.Trim('\\'), setup.SettingsKey.Trim('\\'), StringComparison.OrdinalIgnoreCase));
        if (setup is null || _component is null)
        {
            return;
        }

        _folder = Records(FolderValue, DirectoryLayout.InstallFolder);
        if (setup.LanguageProperty is string language && Records(LanguageValue, language))
        {
            _settings.Add(new Setting(language, LanguageValue, definition.Properties[language], IsOption: false));
        }

        _settings.AddRange(setup.Options.Where(option => Records(option.SettingName, option.Property)).DistinctBy(option => option.Property)
            .Select(option => new Setting(option.Property, option.SettingName, definition.Properties[option.Property], IsOption: true)));
    }

    /// <summary>The properties AppSearch sets: they pass from the client process to the elevated one.</summary>
    public IEnumerable<string> SearchProperties => Hives.SelectMany(hive => Values().Select(value => hive.Property(value.Suffix)));

    /// <summary>The initial value of a property of the definition: <see cref="NotGiven"/> when its recorded value is read back.</summary>
    public string InitialValue(string property, string value) => _settings.Any(setting => setting.Property == property) ? NotGiven : value;

    /// <summary>The value that lists the options, for the registry component that records them; null for any other component.</summary>
    public string? KnownOptions(RegistryComponentDefinition component)
    {
        string[] options = [.. _settings.Where(setting => setting.IsOption).Select(setting => setting.Property)];
        return ReferenceEquals(component, _component) && options.Length > 0 ? $";{string.Join(';', options)};" : null;
    }

    /// <summary>Writes the searches and the actions; returns their rows for both install sequences, in order.</summary>
    public IReadOnlyList<(string Action, string? Condition, int Sequence)> Write(IMsiDatabaseWriter database)
    {
        if (_component is null || !Values().Any())
        {
            return [];
        }

        WriteSearches(database, _component.Key.Trim('\\'));
        var rows = new List<(string Action, string? Condition, int Sequence)> { ("AppSearch", null, SearchSequence) };
        using IMsiInsert insert = database.Prepare(MsiSchema.InsertStatement("CustomAction", "Action", "Type", "Source", "Target"));
        foreach ((string property, string target, string condition) in Actions())
        {
            string action = $"OeRecorded{rows.Count}";
            insert.Execute(action, SetProperty, property, target);
            rows.Add((action, condition, ActionSequence + rows.Count));
        }

        return rows;
    }

    private void WriteSearches(IMsiDatabaseWriter database, string key)
    {
        using IMsiInsert searches = database.Prepare(MsiSchema.InsertStatement("AppSearch", "Property", "Signature_"));
        using IMsiInsert locators = database.Prepare(MsiSchema.InsertStatement("RegLocator", "Signature_", "Root", "Key", "Name", "Type"));
        foreach (Hive hive in Hives)
        {
            foreach ((string suffix, string valueName) in Values())
            {
                string property = hive.Property(suffix);
                searches.Execute(property, property);
                locators.Execute(property, hive.Root, key, valueName, RawValue64Bit);
            }
        }
    }

    // Which hive counts, then the recorded values, then the defaults of what is still not given.
    private IEnumerable<(string Property, string Target, string Condition)> Actions()
    {
        foreach (Hive hive in Hives)
        {
            yield return (hive.Active, "1", $"({_upgradeDetected} OR Installed) AND {hive.Condition}");
        }

        foreach (Hive hive in Hives)
        {
            if (_folder)
            {
                // Before the folders are resolved. An installed product is repaired where it is, without this.
                string folder = hive.Property(FolderSuffix);
                yield return (DirectoryLayout.InstallFolder, $"[{folder}]",
                    $"NOT {DirectoryLayout.InstallFolder} AND {_upgradeDetected} AND {hive.Active} AND {folder}");
            }

            for (int index = 0; index < _settings.Count; index++)
            {
                Setting setting = _settings[index];
                string value = hive.Property($"{index}");
                yield return (setting.Property, $"[{value}]", $"{IsNotGiven(setting)} AND {hive.Active} AND ({WasRecorded(hive, setting, value)})");
            }
        }

        foreach (Setting setting in _settings)
        {
            yield return (setting.Property, Literal(setting.Default), IsNotGiven(setting));
        }
    }

    private static string IsNotGiven(Setting setting) => $"{setting.Property} = \"{NotGiven}\"";

    // An empty value is an unchecked option when the list names it, or when the installed version is older than the list:
    // it recorded every option it had.
    private string WasRecorded(Hive hive, Setting setting, string value)
    {
        if (!setting.IsOption)
        {
            return value;
        }

        string known = hive.Property(KnownSuffix);
        string older = _folder ? $" OR ({hive.Property(FolderSuffix)} AND NOT {known})" : string.Empty;
        return $"{value} OR {known} >< \";{setting.Property};\"{older}";
    }

    private IEnumerable<(string Suffix, string ValueName)> Values()
    {
        if (_folder)
        {
            yield return (FolderSuffix, FolderValue);
        }

        if (_settings.Exists(setting => setting.IsOption))
        {
            yield return (KnownSuffix, KnownOptionsValue);
        }

        for (int index = 0; index < _settings.Count; index++)
        {
            yield return ($"{index}", _settings[index].ValueName);
        }
    }

    private bool Records(string valueName, string property) => _component!.Values.Any(value =>
        string.Equals(value.Name, valueName, StringComparison.OrdinalIgnoreCase) && value.Type == RegistryValueType.String && value.Value == $"[{property}]");

    // The target of the action is formatted text: a bracket or a brace of the default stands for itself, "{}" for no value.
    private static string Literal(string value) => value.Length == 0
        ? "{}"
        : string.Concat(value.Select(character => character is '[' or ']' or '{' or '}' ? $"[\\{character}]" : $"{character}"));

    private sealed record Setting(string Property, string ValueName, string Default, bool IsOption);

    private sealed record Hive(string Letter, int Root, string Active, string Condition)
    {
        public string Property(string suffix) => PropertyPrefix + Letter + suffix;
    }
}
