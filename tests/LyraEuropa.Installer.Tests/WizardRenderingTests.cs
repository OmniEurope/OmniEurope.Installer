using System.Reflection;
using LyraEuropa.Installer.Building;
using LyraEuropa.Installer.Product;
using LyraEuropa.Installer.Setup;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

/// <summary>The real setup host on a sample product, always with <c>/render-pages</c>: it draws the wizard and never installs.</summary>
public sealed class WizardRenderingTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly string _setup;

    public WizardRenderingTests()
    {
        string host = typeof(WizardRenderingTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == "SetupHost").Value!;
        _temp.WriteFile(Path.Combine("publish", "SampleApp.exe"), File.ReadAllBytes(host));
        ProductDefinition definition = ProductDefinition.Load(Path.Combine(AppContext.BaseDirectory, "Samples", "product.json"));
        string msi = MsiPackageBuilder.Build(definition, new MsiBuildRequest(_temp.Combine("publish"), "1.0.0", _temp.Combine("sample.msi"))).OutputPath;
        string license = _temp.WriteFile("license.rtf", @"{\rtf1 License}"u8.ToArray());
        _setup = _temp.Combine("Sample-Setup.exe");
        SetupPackageBuilder.Build(definition, new SetupBuildRequest(host, msi, license, Pe.IconResourcesTests.IconExecutable(_temp, "icon.exe"), _setup));
    }

    public void Dispose() => _temp.Dispose();

    [WindowsTheory]
    [InlineData(96)]
    [InlineData(144)]
    [InlineData(192)]
    public void Every_page_shows_its_whole_text_without_overlap_at_each_display_density(int dpi)
    {
        string pages = _temp.Combine("pages");

        (int exitCode, string output) = ProcessRunner.Run(_setup, "/quiet", "/render-pages", pages, "/render-dpi", $"{dpi}");

        exitCode.ShouldBe(0, output);
        Directory.GetFiles(pages, "*.png").Length.ShouldBe(16, "eight pages in French and in English");
        File.ReadAllLines(Path.Combine(pages, "layout.txt")).ShouldBeEmpty();
    }

    [WindowsFact]
    public void A_malformed_log_path_given_to_the_real_setup_ends_with_1622()
    {
        // .NET Framework refuses '|' in a path, .NET does not: only the host itself shows it.
        (int exitCode, string output) = ProcessRunner.Run(_setup, "/quiet", "/log", _temp.Combine("a|b.log"), "/render-pages", _temp.Combine("pages"));

        exitCode.ShouldBe(1622, output);
        output.ShouldContain("a|b.log");
        Directory.Exists(_temp.Combine("pages")).ShouldBeFalse();
    }
}
