using System.Reflection;
using LyraEuropa.Installer.Setup;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

public sealed class ToolCliTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private string? _icon;
    private static string Tool => Metadata("InstallerTool");
    private static string Host => Metadata("SetupHost");
    private static string Definition => Path.Combine(AppContext.BaseDirectory, "Samples", "product.json");

    // A synthetic executable with an icon, the same on every platform.
    private string Icon => _icon ??= Pe.IconResourcesTests.IconExecutable(_temp, "icon-source.exe");

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void A_misspelled_license_option_is_refused_before_writing_a_setup()
    {
        string msi = BuildMsi();
        string output = _temp.Combine("rejected.exe");

        (int code, string text) = Run("setup", "--definition", Definition, "--msi", msi, "--host", Host,
            "--icon", Icon, "--licence", _temp.Combine("missing.rtf"), "--output", output);

        code.ShouldBe(2, text);
        text.ShouldContain("Unknown option: --licence");
        File.Exists(output).ShouldBeFalse();
    }

    [Fact]
    public void Valid_msi_and_setup_commands_carry_the_requested_license()
    {
        string msi = BuildMsi();
        string license = _temp.WriteFile("license.rtf", "{\\rtf1 License}"u8.ToArray());
        string output = _temp.Combine("valid.exe");

        (int code, string text) = Run("setup", "--definition", Definition, "--msi", msi, "--host", Host,
            "--icon", Icon, "--license", license, "--output", output);

        code.ShouldBe(0, text);
        using var input = File.OpenRead(output);
        SetupPayload payload = SetupPayload.Read(input);
        payload.Config.ProductName.ShouldBe("Sample App");
        payload.LicenseLength.ShouldBe(new FileInfo(license).Length);
        string extracted = _temp.Combine("extracted.rtf");
        SetupPayload.Extract(input, payload.LicenseOffset, payload.LicenseLength, extracted);
        File.ReadAllBytes(extracted).ShouldBe(File.ReadAllBytes(license));
    }

    [Fact]
    public void Setup_without_host_uses_the_host_bundled_next_to_the_tool()
    {
        File.Exists(Path.Combine(Path.GetDirectoryName(Tool)!, SetupHostLocator.BundledFileName)).ShouldBeTrue();
        string msi = BuildMsi();
        string output = _temp.Combine("bundled.exe");

        (int code, string text) = Run("setup", "--definition", Definition, "--msi", msi,
            "--icon", Icon, "--output", output);

        code.ShouldBe(0, text);
        using var input = File.OpenRead(output);
        SetupPayload.Read(input).Config.ProductName.ShouldBe("Sample App");
    }

    [Fact]
    public void An_unknown_msi_option_is_refused_before_reading_inputs()
    {
        string output = _temp.Combine("invalid.msi");
        (int code, string text) = Run("msi", "--definition", "missing.json", "--source", "missing", "--version", "1.0.0",
            "--output", output, "--license", "unexpected.rtf");

        code.ShouldBe(2, text);
        text.ShouldContain("Unknown option: --license");
        File.Exists(output).ShouldBeFalse();
    }

    [WindowsFact]
    public void The_real_host_returns_1603_for_overflowing_payload_lengths_without_installing()
    {
        string damaged = _temp.Combine("damaged.exe");
        File.Copy(Host, damaged);
        using (var file = new FileStream(damaged, FileMode.Append))
        using (var writer = new BinaryWriter(file))
        {
            writer.Write(long.MaxValue);
            writer.Write(long.MaxValue);
            writer.Write(0L);
            writer.Write(new byte[32]);
            writer.Write("OESETUP2"u8.ToArray());
        }

        // The invalid trailer is rejected before MSI extraction, product lookup or elevation. /render-pages never
        // installs: even if the check failed, the run would only draw the wizard.
        string log = _temp.Combine("damaged.log");
        (int exitCode, string output) = ProcessRunner.Run(damaged, "/quiet", "/log", log, "/render-pages", _temp.Combine("pages"));

        exitCode.ShouldBe(1603, output);
        // The cause is in the log, although no product (hence no session) could be read.
        File.ReadAllText(log, System.Text.Encoding.Unicode).ShouldContain("Setup failed: InvalidDataException: The setup program carries no product.");
        output.ShouldContain($"Log: {log}");
    }

    [WindowsFact]
    public void The_real_host_refuses_an_msi_that_differs_from_its_carried_hash()
    {
        string msi = BuildMsi();
        string output = _temp.Combine("tampered.exe");
        (int code, string text) = Run("setup", "--definition", Definition, "--msi", msi, "--host", Host,
            "--icon", Icon, "--output", output);
        code.ShouldBe(0, text);
        using (var file = new FileStream(output, FileMode.Open, FileAccess.ReadWrite))
        {
            SetupPayload payload = SetupPayload.Read(file);
            file.Position = payload.MsiOffset + payload.MsiLength / 2;
            int original = file.ReadByte();
            file.Position--;
            file.WriteByte((byte)(original ^ 0xFF));
        }

        // /render-pages never installs: even if the check failed, the run would only draw the wizard.
        (int exitCode, string log) = ProcessRunner.Run(output, "/quiet", "/log", _temp.Combine("tampered.log"), "/render-pages", _temp.Combine("pages"));

        exitCode.ShouldBe(1603, log);
        log.ShouldContain("does not match");
        File.ReadAllText(_temp.Combine("tampered.log"), System.Text.Encoding.Unicode).ShouldContain("does not match");
    }

    [WindowsFact]
    public void The_real_host_returns_1603_with_a_message_for_a_malformed_path_without_installing()
    {
        string msi = BuildMsi();
        string output = _temp.Combine("malformed-path.exe");
        (int code, string text) = Run("setup", "--definition", Definition, "--msi", msi, "--host", Host,
            "--icon", Icon, "--output", output);
        code.ShouldBe(0, text);

        // .NET Framework refuses '|' in a path (ArgumentException) after the payload is read, before any MSI operation:
        // the widened failure filter turns it into a Windows Installer failure code, not a crash.
        (int exitCode, string log) = ProcessRunner.Run(output, "/quiet", "/log", _temp.Combine("malformed.log"), "/render-pages", _temp.Combine("pa|ges"));

        exitCode.ShouldBe(1603, log);
        log.ShouldContain("Setup failed: ");
    }

    [WindowsFact]
    public void A_configuration_planted_beside_the_setup_is_read_by_the_original_but_never_by_the_private_copy()
    {
        string msi = BuildMsi();
        string output = _temp.Combine("downloads", "App-Setup.exe");
        (int code, string text) = Run("setup", "--definition", Definition, "--msi", msi, "--host", Host,
            "--icon", Icon, "--output", output);
        code.ShouldBe(0, text);
        PlantedFiles.Beside(output);

        // The weakness itself: the .NET Framework loads the planted code before Main (/render-pages never installs).
        ProcessRunner.Run(output, "/quiet", "/render-pages", _temp.Combine("original")).ExitCode.ShouldBe(0);
        File.Exists(PlantedFiles.Witness(output)).ShouldBeTrue();
        File.Delete(PlantedFiles.Witness(output));

        // The same program, from the copy the elevated instance runs from.
        using PrivateCopy copy = PrivateCopy.Create(output, _temp.Path);
        ProcessRunner.Run(copy.FilePath, "/quiet", "/render-pages", _temp.Combine("copy")).ExitCode.ShouldBe(0);
        Directory.EnumerateFiles(_temp.Combine("copy")).Count().ShouldBe(Directory.EnumerateFiles(_temp.Combine("original")).Count());
        File.Exists(PlantedFiles.Witness(output)).ShouldBeFalse();
        File.Exists(PlantedFiles.Witness(copy.FilePath)).ShouldBeFalse();
    }

    private string BuildMsi()
    {
        string source = _temp.Combine("publish");
        Directory.CreateDirectory(source);
        // The main executable: a real PE file with a version resource, on every platform.
        File.Copy(Host, Path.Combine(source, "SampleApp.exe"));
        string output = _temp.Combine("sample.msi");
        (int code, string text) = Run("msi", "--definition", Definition, "--source", source, "--version", "1.0.0", "--output", output);
        code.ShouldBe(0, text);
        File.Exists(output).ShouldBeTrue();
        return output;
    }

    private static (int ExitCode, string Output) Run(params string[] arguments) => ProcessRunner.Run("dotnet", [Tool, .. arguments]);

    private static string Metadata(string key) => typeof(ToolCliTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == key).Value!;
}
