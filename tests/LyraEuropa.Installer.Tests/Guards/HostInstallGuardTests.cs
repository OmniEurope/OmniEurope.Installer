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
/// <c>ProcessRunner.Run</c>, <c>Process.Start</c> or <c>ProcessStartInfo</c> (constructor arguments, object initializer or
/// target-typed <c>new</c>) counts as a setup, unless a string literal names it or a variable in scope, never assigned
/// again, holds a tool of the Windows system folder. An instance <c>process.Start()</c> does not show its program: it
/// always counts, so a test that runs a tool calls <c>ProcessRunner.Run</c>.
/// </remarks>
public sealed class HostInstallGuardTests
{
    private static readonly Regex TestAttribute = new(@"^\s*\[(?<name>\w*(Fact|Theory))\b", RegexOptions.Compiled);
    private static readonly Regex InstallCall = new(@"RunMsiexec\(|""msiexec(\.exe)?""|MsiInstallProduct", RegexOptions.Compiled);
    private static readonly Regex Launch = new(
        @"\b(ProcessRunner\.Run\s*(?<open>\()|Process\.Start\s*(?<open>\()|new\s+([\w.]+\.)?ProcessStartInfo\s*(?<open>[({])"
        + @"|(ProcessStartInfo\??\s+\w+|StartInfo)\s*=>?\s*new\s*(?<open>\())\s*(TimeSpan\.\w+\([^()]*\)\s*,\s*)?", RegexOptions.Compiled);
    private static readonly Regex InstanceStart = new(@"(?<!\bProcess)\.Start\(\s*\)", RegexOptions.Compiled);
    private static readonly Regex NestedStartInfo = new(@"^new\s+([\w.]+\.)?ProcessStartInfo\b", RegexOptions.Compiled);
    private static readonly Regex InitializedFileName = new(@"\bFileName\s*=\s*", RegexOptions.Compiled);
    private static readonly Regex InitializerStart = new(@"\G\s*\{", RegexOptions.Compiled);
    private static readonly Regex LiteralProgram = new(@"^""(\\.|[^""\\])*""\s*(,|$)", RegexOptions.Compiled);
    private static readonly Regex VariableProgram = new(@"^\w+(?=\s*(,|$))", RegexOptions.Compiled);
    // Raw, verbatim, character and plain literals: a bracket or a quote inside one does not count.
    private static readonly Regex Literal = new(
        @"\G(""{3}[\s\S]*?""{3}|\$?@""([^""]|"""")*""|'(\\.|[^'\\])'|""(\\.|[^""\\])*"")", RegexOptions.Compiled);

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
    [InlineData("[Fact]", "var start = new ProcessStartInfo { FileName = output, Arguments = \"/quiet\" };")]
    [InlineData("[Fact]", "var start = new ProcessStartInfo\n    {\n        FileName = output,\n    };")]
    [InlineData("[Fact]", "var start = new ProcessStartInfo(\"cmd.exe\") { FileName = output };")]
    [InlineData("[Fact]", "var start = new System.Diagnostics.ProcessStartInfo() { FileName = output };")]
    [InlineData("[Fact]", "ProcessStartInfo start = new(output, \"/quiet\");")]
    [InlineData("[Fact]", "ProcessStartInfo start = new() { FileName = output };")]
    [InlineData("[Fact]", "Process.Start(new(output) { UseShellExecute = false });")]
    [InlineData("[Fact]", "process.StartInfo = new(output);")]
    [InlineData("[Fact]", "process.Start();")]
    [InlineData("[Fact]", "new Process { StartInfo = info }.Start();")]
    [InlineData("[Fact]", "ProcessRunner.Run(\"C:/setups/\" + name, \"/quiet\");")]
    [InlineData("[Fact]", "{ string cmd = Path.Combine(Environment.SystemDirectory, \"cmd.exe\"); }\n    ProcessRunner.Run(cmd, \"/quiet\");")]
    [InlineData("[Fact]", "string cmd = Path.Combine(Environment.SystemDirectory, \"cmd.exe\");\n    cmd = output;\n    ProcessRunner.Run(cmd, \"/quiet\");")]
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
    [InlineData("var start = new ProcessStartInfo { FileName = \"dotnet\", Arguments = \"--info\" };")]
    [InlineData("string cmd = Path.Combine(Environment.SystemDirectory, \"cmd.exe\");\n    ProcessStartInfo start = new() { FileName = cmd };")]
    [InlineData("var start = new ProcessStartInfo(output) { ArgumentList = { \"/render-pages\", pages } };")]
    public void A_test_that_only_renders_the_wizard_or_runs_a_named_tool_is_not_reported(string call)
    {
        Offenders(Source("[WindowsFact]", call)).ShouldBeEmpty();
    }

    [Fact]
    public void A_tool_named_in_one_method_does_not_excuse_the_same_name_in_another()
    {
        string tool = Source("[Fact]", "string setup = Path.Combine(Environment.SystemDirectory, \"cmd.exe\");\n    ProcessRunner.Run(setup, \"/c\");");
        string install = Source("[Fact]", "string setup = Build();\n    ProcessRunner.Run(setup, \"/quiet\");");

        Offenders(tool).ShouldBeEmpty();
        Offenders(tool + install).ShouldHaveSingleItem();
        Offenders(install + tool).ShouldHaveSingleItem();
    }

    private static string Source(string attribute, string call) => $"{attribute}\npublic void Sample()\n{{\n    {call}\n}}\n";

    private static List<string> Offenders(string source)
    {
        var offenders = new List<string>();
        string text = source.ReplaceLineEndings("\n");
        string[] lines = text.Split('\n');
        HashSet<int> setupLines = [.. Launch.Matches(text).Where(launch => MayRunASetup(text, launch))
            .Concat(InstanceStart.Matches(text))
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

    /// <summary>Whether the program of <paramref name="launch"/> (first argument, or FileName of the initializer) may be a setup that installs.</summary>
    private static bool MayRunASetup(string text, Match launch)
    {
        int start = launch.Index + launch.Length;
        string arguments = Enclosed(text, start);
        string initializer = arguments;
        if (launch.Groups["open"].Value == "(")
        {
            Match opening = InitializerStart.Match(text, Math.Min(start + arguments.Length + 1, text.Length));
            initializer = opening.Success ? Enclosed(text, opening.Index + opening.Length) : string.Empty;
        }

        // Process.Start(new ProcessStartInfo ...) is judged on the inner expression.
        if (NestedStartInfo.IsMatch(arguments) || arguments.Contains("\"/render-pages\"", StringComparison.Ordinal)
            || initializer.Contains("\"/render-pages\"", StringComparison.Ordinal))
        {
            return false;
        }

        Match fileName = InitializedFileName.Match(initializer);
        string program = fileName.Success ? initializer[(fileName.Index + fileName.Length)..] : arguments;
        Match variable = VariableProgram.Match(program);
        return !LiteralProgram.IsMatch(program) && !(variable.Success && HoldsASystemTool(text, launch.Index, variable.Value));
    }

    /// <summary>Whether the nearest declaration of <paramref name="variable"/> in scope at <paramref name="launch"/> is a tool of the system folder, still unchanged.</summary>
    private static bool HoldsASystemTool(string text, int launch, string variable)
    {
        string before = text[..launch];
        Match? declaration = Regex.Matches(before, $@"\b(string|var)\??\s+{variable}\b(?<tool>\s*=\s*Path\.Combine\(Environment\.SystemDirectory,\s*"")?")
            .LastOrDefault(match => IsStillInScope(before, match.Index));
        return declaration is not null && declaration.Groups["tool"].Success
            && !Regex.IsMatch(before[(declaration.Index + declaration.Length)..], $@"\b((out|ref)\s+{variable}\b|{variable}\s*=(?!=))");
    }

    /// <summary>Whether the block that holds <paramref name="position"/> is still open at the end of <paramref name="text"/>.</summary>
    private static bool IsStillInScope(string text, int position)
    {
        int depth = 0;
        while (position < text.Length && depth >= 0)
        {
            Match literal = Literal.Match(text, position);
            depth += literal.Success ? 0 : text[position] switch { '{' => 1, '}' => -1, _ => 0 };
            position += literal.Success ? literal.Length : 1;
        }

        return depth >= 0;
    }

    /// <summary>The text from <paramref name="start"/> up to the bracket that closes the one before it.</summary>
    private static string Enclosed(string text, int start)
    {
        int depth = 1;
        int position = start;
        while (position < text.Length)
        {
            Match literal = Literal.Match(text, position);
            if (literal.Success)
            {
                position += literal.Length;
                continue;
            }

            depth += text[position] switch { '(' or '{' or '[' => 1, ')' or '}' or ']' => -1, _ => 0 };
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
