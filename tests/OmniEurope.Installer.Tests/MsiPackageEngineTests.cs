using OmniEurope.Installer.Building;
using OmniEurope.Installer.Database;
using OmniEurope.Installer.Msi;
using Shouldly;

namespace OmniEurope.Installer.Tests;

/// <summary>
/// The whole package through either database writer: on Windows the same product built by msi.dll and by the managed
/// writer reads the same through msi.dll and through the independent decoder; on every platform the managed build
/// holds the tables, '\' paths and cabinet of the published folder.
/// </summary>
public sealed class MsiPackageEngineTests : IDisposable
{
    private static readonly BuildIdentity Identity = new(
        Guid.Parse("0B5E8D0C-5D7A-4B57-8A57-2C1D33A4C9E1"),
        Guid.Parse("7E7C3B0A-1F55-4C7E-9E5B-9D3B6E2A4F10"),
        new DateTime(2026, 12, 17, 10, 30, 0, DateTimeKind.Utc));

    private static readonly string[] Published = ["Sample.exe", "readme.txt", @"wwwroot\css\app.css", @"fr\Sample.resources.dll"];

    private readonly TempFolder _temp = new();
    private readonly string _source;

    public MsiPackageEngineTests()
    {
        _source = _temp.Combine("publish");
        Directory.CreateDirectory(_source);
        // A real PE file with a version resource on every platform: this test assembly.
        File.Copy(typeof(MsiPackageEngineTests).Assembly.Location, Path.Combine(_source, "Sample.exe"));
        _temp.WriteFile(Path.Combine("publish", "readme.txt"), "read me"u8.ToArray());
        _temp.WriteFile(Path.Combine("publish", "wwwroot", "css", "app.css"), "body { color: red; }"u8.ToArray());
        _temp.WriteFile(Path.Combine("publish", "fr", "Sample.resources.dll"), CompoundFileWriterTests.Bytes(100_000, 3));
        _temp.WriteFile(Path.Combine("publish", "old.msi"), "excluded"u8.ToArray());
    }

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData(MsiDatabaseEngine.Automatic, true, MsiDatabaseEngine.WindowsInstaller)]
    [InlineData(MsiDatabaseEngine.Automatic, false, MsiDatabaseEngine.Managed)]
    [InlineData(MsiDatabaseEngine.WindowsInstaller, true, MsiDatabaseEngine.WindowsInstaller)]
    [InlineData(MsiDatabaseEngine.Managed, true, MsiDatabaseEngine.Managed)]
    [InlineData(MsiDatabaseEngine.Managed, false, MsiDatabaseEngine.Managed)]
    public void The_default_engine_is_msi_dll_on_windows_and_the_managed_writer_elsewhere(MsiDatabaseEngine requested, bool isWindows, MsiDatabaseEngine expected)
    {
        MsiPackageBuilder.ResolveEngine(requested, isWindows).ShouldBe(expected);
    }

    [Fact]
    public void Msi_dll_asked_for_outside_windows_is_refused_with_the_way_out()
    {
        Should.Throw<PlatformNotSupportedException>(() => MsiPackageBuilder.ResolveEngine(MsiDatabaseEngine.WindowsInstaller, isWindows: false))
            .Message.ShouldContain("Managed");
        Should.Throw<ArgumentOutOfRangeException>(() => MsiPackageBuilder.ResolveEngine((MsiDatabaseEngine)7, isWindows: true));
    }

    [Fact]
    public void Relative_paths_use_backslashes_whatever_the_build_machine_uses()
    {
        string relative = Path.Combine("wwwroot", "css", "app.css");

        SourceTree.ToMsiPath(relative).ShouldBe(@"wwwroot\css\app.css");
        var file = new SourceFile(@"wwwroot\css\app.css", "unused", 1);
        file.RelativeDirectory.ShouldBe(@"wwwroot\css");
        file.Name.ShouldBe("app.css");
        new SourceFile("readme.txt", "unused", 1).RelativeDirectory.ShouldBe(string.Empty);
        SourceTree.Collect(_source, ["*.msi"]).Select(source => source.RelativePath).ShouldBe(Published, ignoreOrder: true);
    }

    [Fact]
    public void The_managed_writer_builds_the_package_on_every_platform_with_its_files_folders_and_cabinet()
    {
        MsiBuildResult result = Build(MsiDatabaseEngine.Managed, "managed.msi");

        result.FileCount.ShouldBe(4);
        MsiStorageDecoder decoded = Decode(result.OutputPath);
        decoded.Codepage.ShouldBe(1252);
        Values(decoded, "Property", "Value", row => row[0] as string == "ProductCode").ShouldBe([MsiNames.Format(Identity.ProductCode)]);
        Values(decoded, "File", "Version", row => row[0] as string == MsiNames.Identifier('f', "Sample.exe")).ShouldHaveSingleItem().ShouldNotBeNull();

        // Identifiers and component GUIDs come from the '\' paths, so a Linux build keeps the Windows build's components.
        string[] componentIds = [.. Values(decoded, "Component", "ComponentId", _ => true).Cast<string>()];
        foreach (string relative in Published)
        {
            componentIds.ShouldContain(MsiNames.StableGuid(MsiPackageBuilderTests.UpgradeCode, "file:" + relative), relative);
        }

        string css = (string)Values(decoded, "Component", "Directory_", row => row[0] as string == MsiNames.Identifier('c', @"wwwroot\css\app.css")).Single()!;
        DirectoryChain(decoded, css).ShouldBe(["css", "wwwroot", "App", "OmniEurope", ".", "SourceDir"]);

        IReadOnlyDictionary<string, byte[]> cabinet = CabinetReader.Extract(decoded.BinaryStreams["product.cab"]);
        cabinet.Count.ShouldBe(4);
        foreach (string relative in Published)
        {
            cabinet[MsiNames.Identifier('f', relative)].ShouldBe(File.ReadAllBytes(Path.Combine(_source, SourceFile(relative))), relative);
        }

        decoded.BinaryStreams["Icon.ProductIcon.exe"].ShouldBe(File.ReadAllBytes(Path.Combine(_source, "Sample.exe")));
    }

    [WindowsFact]
    public void Msi_dll_reads_the_same_tables_binary_values_and_summary_from_both_builds_of_a_product()
    {
        (string byMsiDll, string byManagedWriter) = BuildBoth();

        using MsiDatabase expected = MsiDatabase.OpenReadOnly(byMsiDll);
        using MsiDatabase actual = MsiDatabase.OpenReadOnly(byManagedWriter);
        expected.Query("SELECT `File` FROM `File`").Count.ShouldBe(4);
        foreach (MsiTableDefinition table in MsiSchema.CreateStatements.Select(MsiTableDefinition.Parse))
        {
            string columns = string.Join(", ", table.Columns.Where(column => column.Kind != MsiColumnKind.Object).Select(column => $"`{column.Name}`"));
            string sql = $"SELECT {columns} FROM `{table.Name}`";
            ManagedMsiDatabaseWindowsTests.Sorted(actual.Query(sql)).ShouldBe(ManagedMsiDatabaseWindowsTests.Sorted(expected.Query(sql)), table.Name);
        }

        foreach (string sql in new[] { "SELECT `Name` FROM `_Tables`", "SELECT `Table`, `Number`, `Name`, `Type` FROM `_Columns`", "SELECT `Name` FROM `_Streams`" })
        {
            ManagedMsiDatabaseWindowsTests.Sorted(actual.Query(sql)).ShouldBe(ManagedMsiDatabaseWindowsTests.Sorted(expected.Query(sql)), sql);
        }

        actual.ReadStream("SELECT `Data` FROM `Icon` WHERE `Name` = ?", "ProductIcon.exe").ShouldBe(expected.ReadStream("SELECT `Data` FROM `Icon` WHERE `Name` = ?", "ProductIcon.exe"));
        actual.ReadStream("SELECT `Data` FROM `_Streams` WHERE `Name` = ?", "product.cab").ShouldBe(expected.ReadStream("SELECT `Data` FROM `_Streams` WHERE `Name` = ?", "product.cab"));
        for (uint property = 1; property <= 19; property++)
        {
            actual.GetSummaryProperty(property).ShouldBe(expected.GetSummaryProperty(property), $"summary property {property}");
        }
    }

    [WindowsFact]
    public void Both_builds_of_a_product_hold_the_same_streams_rows_string_counts_and_summary_bytes()
    {
        (string byMsiDll, string byManagedWriter) = BuildBoth();

        MsiStorageDecoder expected = new(WindowsStorage.Read(byMsiDll).Streams);
        MsiStorageDecoder actual = Decode(byManagedWriter);

        expected.Tables.Single(table => table.Name == "File").Rows.Count.ShouldBe(4);
        actual.Tables.Select(table => table.Name).Order(StringComparer.Ordinal).ShouldBe(expected.Tables.Select(table => table.Name).Order(StringComparer.Ordinal));
        foreach (DecodedTable table in expected.Tables)
        {
            DecodedTable other = actual.Tables.Single(candidate => candidate.Name == table.Name);
            other.Columns.ShouldBe(table.Columns, table.Name);
            ManagedMsiDatabaseWindowsTests.Rows(other).ShouldBe(ManagedMsiDatabaseWindowsTests.Rows(table), table.Name);
        }

        actual.BinaryStreams.Keys.Order(StringComparer.Ordinal).ShouldBe(expected.BinaryStreams.Keys.Order(StringComparer.Ordinal));
        foreach ((string name, byte[] data) in expected.BinaryStreams)
        {
            actual.BinaryStreams[name].ShouldBe(data, name);
        }

        actual.Summary.ShouldBe(expected.Summary);
        actual.References.ShouldBe(expected.References, ignoreOrder: true);
    }

    private static string SourceFile(string relative) => relative.Replace('\\', Path.DirectorySeparatorChar);

    private static MsiStorageDecoder Decode(string path) => new(new CompoundFileReader(File.ReadAllBytes(path)).Streams());

    private static List<object?> Values(MsiStorageDecoder decoded, string table, string column, Func<object?[], bool> where)
    {
        DecodedTable found = decoded.Tables.Single(candidate => candidate.Name == table);
        int index = found.Columns.Select(candidate => candidate.Name).ToList().IndexOf(column);
        return [.. found.Rows.Where(where).Select(row => row[index])];
    }

    /// <summary>The long names (DefaultDir after '|') from <paramref name="directory"/> up to the root.</summary>
    private static List<string> DirectoryChain(MsiStorageDecoder decoded, string directory)
    {
        var rows = decoded.Tables.Single(table => table.Name == "Directory").Rows.ToDictionary(row => (string)row[0]!);
        var chain = new List<string>();
        for (string? current = directory; current is not null; current = (string?)rows[current][1])
        {
            chain.Add(((string)rows[current][2]!).Split('|')[^1]);
        }

        return chain;
    }

    private (string ByMsiDll, string ByManagedWriter) BuildBoth() =>
        (Build(MsiDatabaseEngine.WindowsInstaller, "msi-dll.msi").OutputPath, Build(MsiDatabaseEngine.Managed, "managed.msi").OutputPath);

    private MsiBuildResult Build(MsiDatabaseEngine engine, string fileName) =>
        MsiPackageBuilder.Build(
            MsiPackageBuilderTests.Definition(),
            new MsiBuildRequest(_source, "1.2.3", _temp.Combine("out", fileName)) { DatabaseEngine = engine },
            Identity);
}
