namespace OmniEurope.Installer.Product;

/// <summary>
/// What the validator reads of a product definition. <see cref="ProductDefinition"/> loads itself and validates what it
/// loaded, so the validator depends on this view of it and not on the record: neither type refers back to the other.
/// </summary>
internal interface IProductDescription
{
    string Name { get; }

    string Manufacturer { get; }

    Guid UpgradeCode { get; }

    string MainExecutable { get; }

    IReadOnlyList<string> InstallDirectory { get; }

    string DowngradeErrorMessage { get; }

    IReadOnlyDictionary<string, string> Properties { get; }

    IReadOnlyList<string> Exclude { get; }

    IReadOnlyList<ShortcutDefinition> Shortcuts { get; }

    IReadOnlyList<RegistryComponentDefinition> RegistryComponents { get; }

    SetupDefinition? Setup { get; }
}
