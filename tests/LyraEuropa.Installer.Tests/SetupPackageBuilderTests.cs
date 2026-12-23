using LyraEuropa.Installer.Building;
using LyraEuropa.Installer.Product;
using LyraEuropa.Installer.Setup;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

public sealed class SetupPackageBuilderTests : IDisposable
{
    private static readonly string SetupHost = typeof(SetupPackageBuilderTests).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .Cast<System.Reflection.AssemblyMetadataAttribute>().Single(attribute => attribute.Key == "SetupHost").Value!;

    private readonly TempFolder _temp = new();
    private readonly string _icon;

    public SetupPackageBuilderTests()
    {
        // A synthetic executable with an icon group of two images: the same on every platform.
        _icon = Pe.IconResourcesTests.IconExecutable(_temp, "icon-source.exe");
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void The_setup_carries_the_msi_license_and_configuration_after_the_host()
    {
        (ProductDefinition definition, string msi) = BuildMsi();
        string license = _temp.WriteFile("license.rtf", @"{\rtf1 License}"u8.ToArray());
        string output = _temp.Combine("out", "App-Setup.exe");

        SetupPackageBuilder.Build(definition, new SetupBuildRequest(SetupHost, msi, license, _icon, output));

        using var input = File.OpenRead(output);
        SetupPayload payload = SetupPayload.Read(input);
        payload.Config.ProductName.ShouldBe("App");
        payload.Config.ProductVersion.ShouldBe("2.1.0");
        payload.Config.UpgradeCode.ShouldBe("{6D1C2B6E-4F0A-4C47-9C4E-0E0F3C2D1A55}");
        payload.Config.MainComponentId.ShouldBe(MsiNames.StableGuid(definition.UpgradeCode, "file:Sample.exe"));
        payload.Config.Options.Select(option => option.DefaultChecked).ShouldBe([true, false]);
        payload.Config.LegacyBundleUpgradeCodes.ShouldBe(["{C4D19E62-7B3A-4E85-A0F7-2B6D8C1E5A93}"]);
        string extracted = _temp.Combine("extracted.msi");
        SetupPayload.Extract(input, payload.MsiOffset, payload.MsiLength, extracted);
        File.ReadAllBytes(extracted).ShouldBe(File.ReadAllBytes(msi));
        payload.MsiSha256.ShouldBe(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(msi)));
        string extractedLicense = _temp.Combine("extracted.rtf");
        SetupPayload.Extract(input, payload.LicenseOffset, payload.LicenseLength, extractedLicense);
        File.ReadAllText(extractedLicense).ShouldBe(@"{\rtf1 License}");
    }

    [Fact]
    public void The_setup_shows_the_icon_of_the_product()
    {
        (ProductDefinition definition, string msi) = BuildMsi();
        string output = _temp.Combine("App-Setup.exe");

        SetupPackageBuilder.Build(definition, new SetupBuildRequest(SetupHost, msi, null, _icon, output));

        var (expectedGroup, expectedImages) = IconResources.ReadFirstGroup(_icon);
        var (group, images) = IconResources.ReadFirstGroup(output);
        group.ShouldBe(expectedGroup);
        images.Select(image => image.Data).ShouldBe(expectedImages.Select(image => image.Data));
        using var input = File.OpenRead(output);
        SetupPayload.Read(input).LicenseLength.ShouldBe(0);
    }

    [Fact]
    public void The_public_setup_builder_rejects_the_same_invalid_definition_as_json_without_writing_output()
    {
        (ProductDefinition valid, string msi) = BuildMsi();
        ProductDefinition definition = valid with { InstallDirectory = [] };
        string json = _temp.Combine("invalid.json");
        File.WriteAllText(json, System.Text.Json.JsonSerializer.Serialize(definition,
            new System.Text.Json.JsonSerializerOptions
            {
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
            }));
        string output = _temp.Combine("out", "App-Setup.exe");

        Should.Throw<InvalidDataException>(() => ProductDefinition.Load(json)).Message.ShouldContain("installDirectory");
        Should.Throw<InvalidDataException>(() => SetupPackageBuilder.Build(definition, new SetupBuildRequest(SetupHost, msi, null, _icon, output)))
            .Message.ShouldContain("installDirectory");
        File.Exists(output).ShouldBeFalse();
        Directory.Exists(Path.GetDirectoryName(output)).ShouldBeFalse();
    }

    [Fact]
    public void An_msi_of_another_product_is_refused()
    {
        (ProductDefinition definition, string msi) = BuildMsi();
        ProductDefinition other = definition with { UpgradeCode = Guid.NewGuid() };

        Should.Throw<InvalidDataException>(() => SetupPackageBuilder.Build(other, new SetupBuildRequest(SetupHost, msi, null, _icon, _temp.Combine("x.exe"))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\\rt")]
    [InlineData("European Union Public Licence, as plain text")]
    [InlineData(" {\\rtf1 a leading space, which the wizard's text box refuses}")]
    public void A_license_that_is_empty_or_not_rtf_is_refused_without_writing_output(string content)
    {
        (ProductDefinition definition, string msi) = BuildMsi();
        string license = _temp.WriteFile("license.rtf", System.Text.Encoding.ASCII.GetBytes(content));
        string output = _temp.Combine("out", "App-Setup.exe");

        Should.Throw<InvalidDataException>(() => SetupPackageBuilder.Build(definition, new SetupBuildRequest(SetupHost, msi, license, _icon, output)))
            .Message.ShouldContain("license.rtf");
        File.Exists(output).ShouldBeFalse();
        File.Exists(output + ".tmp").ShouldBeFalse();
    }

    [Fact]
    public void A_main_executable_that_the_msi_does_not_install_is_refused_without_writing_output()
    {
        (ProductDefinition definition, string msi) = BuildMsi();
        string output = _temp.Combine("out", "App-Setup.exe");

        Should.Throw<InvalidDataException>(() => SetupPackageBuilder.Build(definition with { MainExecutable = "Other.exe" }, new SetupBuildRequest(SetupHost, msi, null, _icon, output)))
            .Message.ShouldContain("Other.exe");
        File.Exists(output).ShouldBeFalse();
    }

    [Fact]
    public void A_main_executable_written_in_another_letter_case_is_the_installed_one()
    {
        (ProductDefinition definition, string msi) = BuildMsi();
        string output = _temp.Combine("App-Setup.exe");

        SetupPackageBuilder.Build(definition with { MainExecutable = "SAMPLE.exe" }, new SetupBuildRequest(SetupHost, msi, null, _icon, output));

        using var input = File.OpenRead(output);
        SetupPayload.Read(input).Config.MainComponentId.ShouldBe(MsiNames.StableGuid(definition.UpgradeCode, "file:Sample.exe"));
    }

    [Fact]
    public void A_file_without_payload_is_refused()
    {
        using var input = File.OpenRead(SetupHost);

        Should.Throw<InvalidDataException>(() => SetupPayload.Read(input));
    }

    [Fact]
    public void A_damaged_configuration_reads_as_a_damaged_setup()
    {
        // A valid trailer around a truncated configuration: the host must see the InvalidDataException it maps to 1603.
        byte[] config = System.Text.Encoding.UTF8.GetBytes("{\"ProductName\":\"App\",\"Opti");
        using var input = new MemoryStream();
        input.Write(config);
        input.WriteByte(0x4D);
        var writer = new BinaryWriter(input);
        WriteTrailer(writer, config.Length, 1L, 0L);

        Should.Throw<InvalidDataException>(() => SetupPayload.Read(input)).Message.ShouldContain("damaged");
    }

    [Fact]
    public void A_definition_without_a_setup_section_is_refused()
    {
        (ProductDefinition definition, string msi) = BuildMsi();

        Should.Throw<InvalidDataException>(() => SetupPackageBuilder.Build(definition with { Setup = null }, new SetupBuildRequest(SetupHost, msi, null, _icon, _temp.Combine("x.exe"))))
            .Message.ShouldContain("no 'setup' section");
    }

    [Fact]
    public void A_host_that_does_not_read_the_current_payload_format_is_refused_without_writing_output()
    {
        (ProductDefinition definition, string msi) = BuildMsi();
        // An older host: the real one whose format magic reads OESETUP1 (UTF-16LE, as the compiler stores the literal).
        byte[] current = System.Text.Encoding.Unicode.GetBytes("OESETUP2");
        byte[] host = File.ReadAllBytes(SetupHost);
        int found = 0;
        for (int index = host.AsSpan().IndexOf(current); index >= 0; index = host.AsSpan().IndexOf(current))
        {
            System.Text.Encoding.Unicode.GetBytes("OESETUP1").CopyTo(host, index);
            found++;
        }

        found.ShouldBeGreaterThan(0);
        string olderHost = _temp.WriteFile("older-host.exe", host);
        // A real PE file that is not a setup host: the icon source of this test.
        string notAHost = _icon;

        foreach (string candidate in new[] { olderHost, notAHost })
        {
            string output = _temp.Combine("out", Path.GetFileName(candidate));
            Should.Throw<InvalidDataException>(() => SetupPackageBuilder.Build(definition, new SetupBuildRequest(candidate, msi, null, _icon, output)))
                .Message.ShouldContain("OESETUP2");
            File.Exists(output).ShouldBeFalse();
            File.Exists(output + ".tmp").ShouldBeFalse();
        }
    }

    [Fact]
    public void A_file_shorter_than_the_trailer_or_an_empty_configuration_is_refused()
    {
        using var tiny = new MemoryStream(new byte[10]);
        Should.Throw<InvalidDataException>(() => SetupPayload.Read(tiny));

        byte[] config = "null"u8.ToArray();
        using var input = new MemoryStream();
        input.Write(config);
        input.WriteByte(0x4D);
        var writer = new BinaryWriter(input);
        WriteTrailer(writer, config.Length, 1L, 0L);
        Should.Throw<InvalidDataException>(() => SetupPayload.Read(input)).Message.ShouldContain("empty");
    }

    [Fact]
    public void Payload_lengths_that_overflow_are_rejected_as_a_damaged_setup()
    {
        using var input = new MemoryStream(new byte[96]);
        input.Position = 32;
        using var writer = new BinaryWriter(input, System.Text.Encoding.UTF8, leaveOpen: true);
        WriteTrailer(writer, long.MaxValue, long.MaxValue, 0L);

        Should.Throw<InvalidDataException>(() => SetupPayload.Read(input));
    }

    [Theory]
    [InlineData(0L, 1L, 0L)]
    [InlineData(1L, 0L, 0L)]
    [InlineData(1L, 1L, -1L)]
    [InlineData(2147483648L, 1L, 0L)]
    [InlineData(1L, long.MaxValue, 0L)]
    [InlineData(1L, 1L, long.MaxValue)]
    public void Impossible_payload_part_lengths_are_refused(long configLength, long msiLength, long licenseLength)
    {
        using var input = new MemoryStream(new byte[96]);
        input.Position = 32;
        using var writer = new BinaryWriter(input, System.Text.Encoding.UTF8, leaveOpen: true);
        WriteTrailer(writer, configLength, msiLength, licenseLength);

        Should.Throw<InvalidDataException>(() => SetupPayload.Read(input));
    }

    [Fact]
    public void A_payload_of_the_former_format_without_the_msi_hash_is_refused()
    {
        // OESETUP1 carried no hash: the host never installs such an MSI unchecked.
        byte[] config = System.Text.Encoding.UTF8.GetBytes("{\"ProductName\":\"App\"}");
        using var input = new MemoryStream();
        input.Write(new byte[64]);
        input.Write(config);
        input.WriteByte(0x4D);
        var writer = new BinaryWriter(input);
        writer.Write((long)config.Length);
        writer.Write(1L);
        writer.Write(0L);
        writer.Write("OESETUP1"u8.ToArray());
        writer.Flush();

        Should.Throw<InvalidDataException>(() => SetupPayload.Read(input)).Message.ShouldContain("carries no product");
    }

    [Fact]
    public void A_truncated_part_is_not_extracted_half_way_silently()
    {
        using var input = new MemoryStream(new byte[5]);

        Should.Throw<EndOfStreamException>(() => SetupPayload.Extract(input, 0, 10, _temp.Combine("part.bin")));
    }

    private static void WriteTrailer(BinaryWriter writer, long configLength, long msiLength, long licenseLength)
    {
        writer.Write(configLength);
        writer.Write(msiLength);
        writer.Write(licenseLength);
        writer.Write(new byte[32]);
        writer.Write("OESETUP2"u8.ToArray());
        writer.Flush();
    }

    private (ProductDefinition Definition, string Msi) BuildMsi()
    {
        string source = _temp.Combine("publish");
        Directory.CreateDirectory(source);
        File.Copy(SetupHost, Path.Combine(source, "Sample.exe"), overwrite: true);
        var definition = new ProductDefinition
        {
            Name = "App",
            Manufacturer = "LyraEuropa",
            UpgradeCode = Guid.Parse("6D1C2B6E-4F0A-4C47-9C4E-0E0F3C2D1A55"),
            MainExecutable = "Sample.exe",
            InstallDirectory = ["LyraEuropa", "App"],
            DowngradeErrorMessage = "Newer.",
            Properties = new Dictionary<string, string> { ["INSTALL_STARTUP"] = "1", ["INSTALL_DESKTOP_SHORTCUT"] = string.Empty },
            Setup = new SetupDefinition
            {
                SettingsKey = @"Software\LyraEuropa\App\Installer",
                Options =
                [
                    new SetupOptionDefinition { Property = "INSTALL_STARTUP", SettingName = "Startup", LabelFr = "Démarrer", LabelEn = "Start" },
                    new SetupOptionDefinition { Property = "INSTALL_DESKTOP_SHORTCUT", SettingName = "DesktopShortcut", LabelFr = "Bureau", LabelEn = "Desktop" },
                ],
                LegacyBundleUpgradeCodes = [Guid.Parse("C4D19E62-7B3A-4E85-A0F7-2B6D8C1E5A93")],
            },
        };
        MsiBuildResult result = MsiPackageBuilder.Build(definition, new MsiBuildRequest(source, "2.1.0", _temp.Combine("app.msi")));
        return (definition, result.OutputPath);
    }
}
