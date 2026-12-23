using System.Text.RegularExpressions;
using Shouldly;

namespace LyraEuropa.Installer.Tests.Guards;

/// <summary>
/// No test installs on the machine that runs the default suite (user decision 2026-12-18). A test that does reaches the
/// Windows Installer service (<c>msiexec</c>, <c>MsiInstallProduct</c>) or runs a built setup without <c>/render-pages</c>;
/// it must carry <c>IsolatedMachineFact</c> (unit project) or <c>IntegrationFact</c> (integration project), which skip
/// it, with a reason, unless the machine is isolated (<see cref="IsolatedMachine"/>).
/// </summary>
/// <remarks>
/// The path of a built setup is computed by the test. So every program started in a test through
/// <c>ProcessRunner.Run</c>, <c>Process.Start</c> or <c>ProcessStartInfo</c> counts as a setup, unless a string literal
/// names it or a variable of the same file holds a tool of the Windows system folder.
/// </remarks>
public sealed class HostInstallGuardTests
{
    private static readonly Regex TestAttribute = new(@"^\s*\[(?<name>\w*(Fact|Theory))\b", RegexOptions.Compiled);
    private static readonly Regex InstallCall = new(@"RunMsiexec\(|""msiexec(\.exe)?""|MsiInstallProduct", RegexOptions.Compiled);
    private static readonly Regex Launch = new(@"\b(ProcessRunner\.Run|Process\.Start|new ProcessStartInfo)\(\s*(TimeSpan\.\w+\([^()]*\)\s*,\s*)?", RegexOptions.Compiled);
    private static readonly Regex VariableName = new(@"^\w+(?=\s*(,|$))", RegexOptions.Compiled);
    private static readonly Regex StringLiteral = new(@"\G""(\\.|[^""\\])*""", RegexOptions.Compiled);

    [Fact]
    public void Every_test_that_reaches_the_installer_service_is_an_isolated_machine_test()
    {
        string folder = Path.Combine(RepositoryScan.Root, "tests", "LyraEuropa.Installer.Tests");
        var offenders = new List<string>();
        foreach (string file in RepositoryScan.Enumerate(folder, "*.cs").Where(IsTestSource))
        {
            offenders.AddRange(Offenders(File.ReadAllText(file)).Select(offender => $"{Path.GetRelativePath(RepositoryScan.Root, file)}:{offender}"));
        }

        offenders.ShouldBeEmpty("these calls reach the Windows Installer service, or run a setup, outside an IsolatedMachineFact test");
    }

    [Theory]
    [InlineData("[WindowsFact]", "ProcessRunner.Run(\"msiexec.exe\", \"/i\", msi);")]
    [InlineData("[WindowsFact]", "ProcessRunner.Run(output, \"/quiet\");")]
    [InlineData("[WindowsFact]", "ProcessRunner.Run(output);")]
    [InlineData("[WindowsFact]", "ProcessRunner.Run(\n    TimeSpan.FromSeconds(9),\n    output,\n    \"/quiet\");")]
    [InlineData("[Fact]", "Process.Start(new ProcessStartInfo(output, \"/quiet\"));")]
    [InlineData("[Fact]", "Process.Start(output);")]
    [InlineData("[Fact]", "ProcessRunner.Run(_temp.Combine(\"a)b.exe\"), \"/quiet\"); // not \"/render-pages\"")]
    public void A_test_that_installs_or_runs_a_setup_is_found(string attribute, string call)
    {
        Offenders(Source(attribute, call)).ShouldHaveSingleItem();
        Offenders(Source("[IsolatedMachineFact]", call)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("ProcessRunner.Run(output, \"/quiet\", \"/render-pages\", _temp.Combine(\"pages\"));")]
    [InlineData("ProcessRunner.Run(\"dotnet\", [Tool, .. arguments]);")]
    [InlineData("string cmd = Path.Combine(Environment.SystemDirectory, \"cmd.exe\");\n    ProcessRunner.Run(TimeSpan.FromSeconds(1), cmd, \"/c\", \"exit 3\");")]
    [InlineData("// ProcessRunner.Run(output, \"/quiet\");")]
    public void A_test_that_only_renders_the_wizard_or_runs_a_named_tool_is_not_reported(string call)
    {
        Offenders(Source("[WindowsFact]", call)).ShouldBeEmpty();
    }

    private static string Source(string attribute, string call) => $"{attribute}\npublic void Sample()\n{{\n    {call}\n}}\n";

    private static List<string> Offenders(string source)
    {
        var offenders = new List<string>();
        string text = source.ReplaceLineEndings("\n");
        string[] lines = text.Split('\n');
        HashSet<int> setupLines = [.. Launch.Matches(text).Where(launch => MayRunASetup(text, launch.Index + launch.Length))
            .Select(launch => text.AsSpan(0, launch.Index).Count('\n'))];
        string attribute = string.Empty;
        for (int index = 0; index < lines.Length; index++)
        {
            Match match = TestAttribute.Match(lines[index]);
            if (match.Success)
            {
                attribute = match.Groups["name"].Value;
            }

            if ((InstallCall.IsMatch(lines[index]) || setupLines.Contains(index)) && !lines[index].TrimStart().StartsWith("//", StringComparison.Ordinal)
                && attribute != "IsolatedMachineFact")
            {
                offenders.Add($"{index + 1} ({attribute.Length switch { 0 => "no test attribute", _ => attribute }})");
            }
        }

        return offenders;
    }

    /// <summary>Whether the call whose arguments (program first) start at <paramref name="start"/> may run a setup that installs.</summary>
    private static bool MayRunASetup(string text, int start)
    {
        string arguments = Arguments(text, start);
        // Process.Start(new ProcessStartInfo(...)) is judged on the inner call.
        if (arguments.StartsWith('"') || arguments.StartsWith("new ProcessStartInfo(", StringComparison.Ordinal)
            || arguments.Contains("\"/render-pages\"", StringComparison.Ordinal))
        {
            return false;
        }

        Match variable = VariableName.Match(arguments);
        return !variable.Success || !text.Contains($"string {variable.Value} = Path.Combine(Environment.SystemDirectory, \"", StringComparison.Ordinal);
    }

    /// <summary>The text up to the parenthesis that closes the call; those inside string literals do not count.</summary>
    private static string Arguments(string text, int start)
    {
        int depth = 1;
        int position = start;
        while (position < text.Length)
        {
            Match literal = StringLiteral.Match(text, position);
            if (literal.Success)
            {
                position += literal.Length;
                continue;
            }

            depth += text[position] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth == 0)
            {
                break;
            }

            position++;
        }

        return text[start..position];
    }

    [Fact]
    public void Every_test_of_the_integration_project_is_an_integration_fact()
    {
        string folder = Path.Combine(RepositoryScan.Root, "tests", "LyraEuropa.Installer.IntegrationTests");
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

    // The guard names the patterns it looks for, and the helpers that define the calls are not tests.
    private static bool IsTestSource(string file) =>
        !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        && !file.EndsWith("HostInstallGuardTests.cs", StringComparison.Ordinal)
        && !file.EndsWith("AdministrativeInstall.cs", StringComparison.Ordinal)
        && !file.EndsWith($"{Path.DirectorySeparatorChar}ProcessRunner.cs", StringComparison.Ordinal)
        && !file.EndsWith("IsolatedMachine.cs", StringComparison.Ordinal)
        && !file.EndsWith("IntegrationFactAttribute.cs", StringComparison.Ordinal);
}
