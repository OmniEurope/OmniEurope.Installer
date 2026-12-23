using LyraEuropa.Installer.Database;
using LyraEuropa.Installer.Msi;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

/// <summary>
/// The managed MSI database writer is platform independent: these tests run on Linux as well. Their expectations
/// (type words, stream names, summary information bytes) were captured from msi.dll on Windows;
/// <see cref="ManagedMsiDatabaseWindowsTests"/> compares the two writers live.
/// </summary>
public sealed class ManagedMsiDatabaseTests : IDisposable
{
    /// <summary>Table.Column=type word as stored in <c>_Columns</c>, for every table of <see cref="MsiSchema"/>, as written by msi.dll.</summary>
    private static readonly string[] MsiDllColumnTypes =
    [
        "Property.Property=AD48",
        "Property.Value=8F00",
        "Directory.Directory=AD48",
        "Directory.Directory_Parent=9D48",
        "Directory.DefaultDir=8FFF",
        "Component.Component=AD48",
        "Component.ComponentId=9D26",
        "Component.Directory_=8D48",
        "Component.Attributes=8502",
        "Component.Condition=9DFF",
        "Component.KeyPath=9D48",
        "Feature.Feature=AD26",
        "Feature.Feature_Parent=9D26",
        "Feature.Title=9F40",
        "Feature.Description=9FFF",
        "Feature.Display=9502",
        "Feature.Level=8502",
        "Feature.Directory_=9D48",
        "Feature.Attributes=8502",
        "FeatureComponents.Feature_=AD26",
        "FeatureComponents.Component_=AD48",
        "File.File=AD48",
        "File.Component_=8D48",
        "File.FileName=8FFF",
        "File.FileSize=8104",
        "File.Version=9D48",
        "File.Language=9D14",
        "File.Attributes=9502",
        "File.Sequence=8104",
        "Media.DiskId=A502",
        "Media.LastSequence=8104",
        "Media.DiskPrompt=9F40",
        "Media.Cabinet=9DFF",
        "Media.VolumeLabel=9D20",
        "Media.Source=9D48",
        "Registry.Registry=AD48",
        "Registry.Root=8502",
        "Registry.Key=8FFF",
        "Registry.Name=9FFF",
        "Registry.Value=9F00",
        "Registry.Component_=8D48",
        "Shortcut.Shortcut=AD48",
        "Shortcut.Directory_=8D48",
        "Shortcut.Name=8F80",
        "Shortcut.Component_=8D48",
        "Shortcut.Target=8D48",
        "Shortcut.Arguments=9DFF",
        "Shortcut.Description=9FFF",
        "Shortcut.Hotkey=9502",
        "Shortcut.Icon_=9D48",
        "Shortcut.IconIndex=9502",
        "Shortcut.ShowCmd=9502",
        "Shortcut.WkDir=9D48",
        "Shortcut.DisplayResourceDLL=9DFF",
        "Shortcut.DisplayResourceId=9502",
        "Shortcut.DescriptionResourceDLL=9DFF",
        "Shortcut.DescriptionResourceId=9502",
        "RemoveFile.FileKey=AD48",
        "RemoveFile.Component_=8D48",
        "RemoveFile.FileName=9FFF",
        "RemoveFile.DirProperty=8D48",
        "RemoveFile.InstallMode=8502",
        "Icon.Name=AD48",
        "Icon.Data=8900",
        "Upgrade.UpgradeCode=AD26",
        "Upgrade.VersionMin=BD14",
        "Upgrade.VersionMax=BD14",
        "Upgrade.Language=BDFF",
        "Upgrade.Attributes=A104",
        "Upgrade.Remove=9DFF",
        "Upgrade.ActionProperty=8D48",
        "LaunchCondition.Condition=ADFF",
        "LaunchCondition.Description=8FFF",
        "AppSearch.Property=AD48",
        "AppSearch.Signature_=AD48",
        "Signature.Signature=AD48",
        "Signature.FileName=8DFF",
        "Signature.MinVersion=9D14",
        "Signature.MaxVersion=9D14",
        "Signature.MinSize=9104",
        "Signature.MaxSize=9104",
        "Signature.MinDate=9104",
        "Signature.MaxDate=9104",
        "Signature.Languages=9DFF",
        "RegLocator.Signature_=AD48",
        "RegLocator.Root=8502",
        "RegLocator.Key=8DFF",
        "RegLocator.Name=9DFF",
        "RegLocator.Type=9502",
        "CustomAction.Action=AD48",
        "CustomAction.Type=8502",
        "CustomAction.Source=9D48",
        "CustomAction.Target=9DFF",
        "InstallExecuteSequence.Action=AD48",
        "InstallExecuteSequence.Condition=9DFF",
        "InstallExecuteSequence.Sequence=9502",
        "InstallUISequence.Action=AD48",
        "InstallUISequence.Condition=9DFF",
        "InstallUISequence.Sequence=9502",
        "AdminExecuteSequence.Action=AD48",
        "AdminExecuteSequence.Condition=9DFF",
        "AdminExecuteSequence.Sequence=9502",
        "AdminUISequence.Action=AD48",
        "AdminUISequence.Condition=9DFF",
        "AdminUISequence.Sequence=9502",
        "AdvtExecuteSequence.Action=AD48",
        "AdvtExecuteSequence.Condition=9DFF",
        "AdvtExecuteSequence.Sequence=9502",
    ];

    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Column_type_words_are_the_ones_msi_dll_writes_for_every_table_of_the_schema()
    {
        string[] actual =
        [
            .. MsiSchema.CreateStatements.Select(MsiTableDefinition.Parse)
                .SelectMany(table => table.Columns.Select(column => $"{table.Name}.{column.Name}={0x8000 ^ column.TypeWord:X4}")),
        ];

        actual.ShouldBe(MsiDllColumnTypes);
    }

    [Theory]
    [InlineData("a.cab", "47A4 4126 4825")]
    [InlineData("Icon.ProductIcon.exe", "4192 4472 3E7E 44B5 4627 45E6 4192 4472 423E 423B")]
    public void Binary_stream_names_pack_two_characters_to_a_unit_as_msi_dll_does(string name, string expected)
    {
        Hex(MsiStreamNames.ForBinary(name)).ShouldBe(expected);
    }

    [Fact]
    public void The_summary_information_stream_keeps_its_plain_name_as_msi_dll_writes_it()
    {
        Hex(MsiStreamNames.SummaryInformation).ShouldBe("0005 0053 0075 006D 006D 0061 0072 0079 0049 006E 0066 006F 0072 006D 0061 0074 0069 006F 006E");
    }

    [Theory]
    [InlineData("Media", "4840 4216 4327 4824")]
    [InlineData("_Columns", "4840 3B3F 43F2 4438 45B1")]
    [InlineData("_Tables", "4840 3F7F 4164 422F 4836")]
    [InlineData("_StringData", "4840 3F3F 4577 446C 3B6A 45E4 4824")]
    [InlineData("_StringPool", "4840 3F3F 4577 446C 3E6A 44B2 482F")]
    public void Table_stream_names_start_with_the_table_prefix_as_msi_dll_writes_them(string table, string expected)
    {
        Hex(MsiStreamNames.ForTable(table)).ShouldBe(expected);
        MsiStorageDecoder.Unpack(MsiStreamNames.ForTable(table)[1..]).ShouldBe(table);
    }

    [Fact]
    public void Characters_outside_the_packing_alphabet_stay_as_they_are_and_never_break_a_pair()
    {
        // a (36) then b (37) pair up; the space stays; c (38) is single because the dash is outside the alphabet; d (39) is single.
        Hex(MsiStreamNames.Pack("ab c-d")).ShouldBe("4164 0020 4826 002D 4827");
        Hex(MsiStreamNames.Pack("a b")).ShouldBe("4824 0020 4825");
    }

    [Fact]
    public void Summary_information_is_byte_identical_to_the_stream_msi_dll_writes()
    {
        var database = new ManagedMsiDatabase(1252);
        database.SetSummaryInformation(SummaryProperties());

        var streams = new CompoundFileReader(WriteBytes(database)).Streams();

        Convert.ToHexString(streams.Single(stream => stream.Name == "\u0005SummaryInformation").Data).ShouldBe(MsiDllSummary);
    }

    private static string Hex(string text) => string.Join(' ', text.Select(unit => ((int)unit).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)));

    internal static IReadOnlyDictionary<uint, object> SummaryProperties() => new Dictionary<uint, object>
    {
        [1] = (short)1252,
        [2] = "Title",
        [12] = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
        [14] = 500,
        [19] = 2,
    };

    private const string MsiDllSummary =
        "FEFF0000060202000000000000000000000000000000000001000000E0859FF2F94F6810AB9108002B27B3D9300000006400000005000000010000003000000002000000380000000C000000480000000E00000054000000130000005C00000002000000E40400001E000000060000005469746C650000004000000080004074947BDC0103000000F40100000300000002000000";

    internal static byte[] WriteBytes(ManagedMsiDatabase database)
    {
        using var output = new MemoryStream();
        database.Write(output);
        return output.ToArray();
    }
}
