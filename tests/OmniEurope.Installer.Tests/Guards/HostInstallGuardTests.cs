using System.Text.RegularExpressions;
using Shouldly;

namespace OmniEurope.Installer.Tests.Guards;

/// <summary>
/// No test installs on the machine that runs the default suite (user decision 2026-12-18). A test that does reaches the
/// Windows Installer service (<c>msiexec</c>, <c>MsiInstallProduct</c>) or runs a built setup without <c>/render-pages</c>;
/// it must carry <c>IsolatedMachineFact</c> (unit project) or <c>IntegrationFact</c> (integration project), which skip
/// it, with a reason, unless the machine is isolated (<see cref="IsolatedMachine"/>).
/// </summary>
public sealed class HostInstallGuardTests
{
    private static readonly Regex TestAttribute = new(@"^\s*\[(?<name>\w*(Fact|Theory))\b", RegexOptions.Compiled);
    private static readonly Regex InstallCall = new(@"RunMsiexec\(|""msiexec(\.exe)?""|MsiInstallProduct", RegexOptions.Compiled);

    [Fact]
    public void Every_test_that_reaches_the_installer_service_is_an_isolated_machine_test()
    {
        string folder = Path.Combine(RepositoryScan.Root, "tests", "OmniEurope.Installer.Tests");
        var offenders = new List<string>();
        foreach (string file in RepositoryScan.Enumerate(folder, "*.cs").Where(IsTestSource))
        {
            string[] lines = File.ReadAllLines(file);
            string attribute = string.Empty;
            for (int index = 0; index < lines.Length; index++)
            {
                Match match = TestAttribute.Match(lines[index]);
                if (match.Success)
                {
                    attribute = match.Groups["name"].Value;
                }

                if (InstallCall.IsMatch(lines[index]) && !lines[index].TrimStart().StartsWith("//", StringComparison.Ordinal)
                    && attribute != "IsolatedMachineFact")
                {
                    offenders.Add($"{Path.GetRelativePath(RepositoryScan.Root, file)}:{index + 1} ({attribute.Length switch { 0 => "no test attribute", _ => attribute }})");
                }
            }
        }

        offenders.ShouldBeEmpty("these calls reach the Windows Installer service outside an IsolatedMachineFact test");
    }

    [Fact]
    public void Every_test_of_the_integration_project_is_an_integration_fact()
    {
        string folder = Path.Combine(RepositoryScan.Root, "tests", "OmniEurope.Installer.IntegrationTests");
        var offenders = new List<string>();
        int tests = 0;
        foreach (string file in RepositoryScan.Enumerate(folder, "*.cs").Where(IsTestSource))
        {
            foreach ((string line, int index) in File.ReadAllLines(file).Select((line, index) => (line, index)))
            {
                Match match = TestAttribute.Match(line);
                if (!match.Success)
                {
                    continue;
                }

                tests++;
                if (match.Groups["name"].Value != "IntegrationFact")
                {
                    offenders.Add($"{Path.GetRelativePath(RepositoryScan.Root, file)}:{index + 1} ({match.Groups["name"].Value})");
                }
            }
        }

        tests.ShouldBeGreaterThan(0, "the guard found no integration test: it would pass vacuously");
        offenders.ShouldBeEmpty("a test of the integration project runs on any machine instead of an isolated one");
    }

    // The guard names the patterns it looks for, and the helper that defines the calls is not a test.
    private static bool IsTestSource(string file) =>
        !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        && !file.EndsWith("HostInstallGuardTests.cs", StringComparison.Ordinal)
        && !file.EndsWith("AdministrativeInstall.cs", StringComparison.Ordinal)
        && !file.EndsWith("IsolatedMachine.cs", StringComparison.Ordinal)
        && !file.EndsWith("IntegrationFactAttribute.cs", StringComparison.Ordinal);
}
