using LyraEuropa.Installer.Database;
using LyraEuropa.Installer.Msi;

namespace LyraEuropa.Installer.Tests;

/// <summary>
/// One set of statements run unchanged against msi.dll and against the managed writer: every table of the schema,
/// every column kind (strings with accents and the euro sign, shared strings, NULL and empty values, negative and
/// large numbers, key columns that are NULL), rows given out of key order, two binary values, a <c>_Streams</c> entry.
/// </summary>
internal static class MsiSampleData
{
    /// <summary>A managed database whose Property table holds the rows P0, P1 and so on, with the values <paramref name="value"/> gives.</summary>
    public static ManagedMsiDatabase Properties(int count, Func<int, string> value)
    {
        var database = new ManagedMsiDatabase(1252);
        database.Execute(MsiSchema.CreateStatements[0]);
        for (int index = 0; index < count; index++)
        {
            database.Execute(MsiSchema.InsertStatement("Property", "Property", "Value"), "P" + index, value(index));
        }

        return database;
    }

    public static void Populate(Action<string, object?[]> run, string iconPath, string cabinetPath)
    {
        foreach (string statement in MsiSchema.CreateStatements)
        {
            run(statement, []);
        }

        void Insert(string table, string[] columns, params object?[] values) => run(MsiSchema.InsertStatement(table, columns), values);

        string[] property = ["Property", "Value"];
        Insert("Property", property, "Zeta", "caf\u00e9 \u20ac 100 %");
        Insert("Property", property, "Alpha", "one");
        Insert("Property", property, "Beta", "one");
        Insert("Property", property, "ProductName", "Sample \u00c4pp");
        Insert("Property", property, "alpha", "case matters");

        string[] directory = ["Directory", "Directory_Parent", "DefaultDir"];
        Insert("Directory", directory, "TARGETDIR", null, "SourceDir");
        Insert("Directory", directory, "INSTALLFOLDER", "TARGETDIR", ".:Sample");
        Insert("Directory", directory, "Fr", "INSTALLFOLDER", "fr");

        string[] component = ["Component", "ComponentId", "Directory_", "Attributes", "Condition", "KeyPath"];
        Insert("Component", component, "cz", "{11111111-1111-1111-1111-111111111111}", "INSTALLFOLDER", 256, null, "fz");
        Insert("Component", component, "ca", "{22222222-2222-2222-2222-222222222222}", "Fr", 0, "WANT_A", "fa");
        Insert("Component", component, "cm", null, "Fr", -1, "", null);

        Insert("Feature", ["Feature", "Title", "Display", "Level", "Directory_", "Attributes"], "Main", "Sample", 1, 1, "INSTALLFOLDER", 0);
        string[] featureComponents = ["Feature_", "Component_"];
        Insert("FeatureComponents", featureComponents, "Main", "cz");
        Insert("FeatureComponents", featureComponents, "Main", "ca");

        string[] file = ["File", "Component_", "FileName", "FileSize", "Version", "Language", "Attributes", "Sequence"];
        Insert("File", file, "fz", "cz", "SAMPLE~1.EXE|Sample.exe", 2_000_000_000, "1.2.3.4", "1033", 512, 1);
        Insert("File", file, "fa", "ca", "a.dll", 0, null, null, null, 2);
        Insert("File", file, "fm", "cm", "m.dll", 70_000, null, null, 512, 3);

        string[] media = ["DiskId", "LastSequence", "Cabinet"];
        Insert("Media", media, 2, 3, "#second.cab");
        Insert("Media", media, 1, 3, "#product.cab");
        Insert("Media", media, -3, 70_000, "#product.cab");

        string[] registry = ["Registry", "Root", "Key", "Name", "Value", "Component_"];
        Insert("Registry", registry, "r_user", 1, "Software\\Sample", "Path", "[INSTALLFOLDER]", "cz");
        Insert("Registry", registry, "r_hkcu", -1, "Software\\Sample", null, "#7", "cz");
        Insert("Registry", registry, "r_machine", 2, "Software\\Sample", "N\u00e4me", "##literal", "ca");

        Insert("Shortcut", ["Shortcut", "Directory_", "Name", "Component_", "Target", "Description", "Icon_", "IconIndex", "WkDir"],
            "Menu_Shortcut", "Fr", "Sample", "cz", "[INSTALLFOLDER]Sample.exe", "Starts Sample", "ProductIcon.exe", 0, "INSTALLFOLDER");
        Insert("RemoveFile", ["FileKey", "Component_", "FileName", "DirProperty", "InstallMode"], "Menu_Folder", "cz", null, "Fr", 2);
        Insert("Icon", ["Name", "Data"], "ProductIcon.exe", new MsiStream(iconPath));
        Insert("Icon", ["Name", "Data"], "Another.ico", new MsiStream(cabinetPath));

        string[] upgrade = ["UpgradeCode", "VersionMin", "VersionMax", "Language", "Attributes", "Remove", "ActionProperty"];
        Insert("Upgrade", upgrade, "{33333333-3333-3333-3333-333333333333}", null, "1.2.3", null, 258, null, "OE_UPGRADE_DETECTED");
        Insert("Upgrade", upgrade, "{33333333-3333-3333-3333-333333333333}", "1.2.3", null, null, 2, null, "OE_DOWNGRADE_DETECTED");
        Insert("LaunchCondition", ["Condition", "Description"], "VersionNT >= 601", "Needs Windows 7 or later");

        foreach (string table in new[] { "InstallExecuteSequence", "InstallUISequence", "AdminExecuteSequence", "AdminUISequence", "AdvtExecuteSequence" })
        {
            Insert(table, ["Action", "Condition", "Sequence"], "CostFinalize", null, 1000);
            Insert(table, ["Action", "Condition", "Sequence"], "CostInitialize", null, 800);
        }

        Insert("AppSearch", ["Property", "Signature_"], "OE_RECORDED_M0", "OE_RECORDED_M0");
        Insert("Signature", ["Signature", "FileName", "MinSize"], "Found", "Sample.exe", 70_000);
        Insert("RegLocator", ["Signature_", "Root", "Key", "Name", "Type"], "OE_RECORDED_M0", 2, "Software\\Sample", "Path", 18);
        Insert("CustomAction", ["Action", "Type", "Source", "Target"], "OeRecorded1", 51, "INSTALLFOLDER", "[OE_RECORDED_M0]");

        run(MsiSchema.InsertStatement("_Streams", "Name", "Data"), ["product.cab", new MsiStream(cabinetPath)]);
    }
}
