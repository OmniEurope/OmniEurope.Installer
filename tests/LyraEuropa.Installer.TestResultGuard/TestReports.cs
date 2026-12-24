using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace LyraEuropa.Installer.TestResultGuard;

/// <summary>
/// Proves from its TRX reports that a test run took place and succeeded: a missing, empty or failed run is a failure, never
/// a silent pass.
/// </summary>
internal static class TestReports
{
    private const int Succeeded = 0;
    private const int Failed = 1;

    /// <summary>Checks every report of that name under a folder; returns the exit code of the program.</summary>
    /// <param name="arguments">The results folder, then the file name of the reports.</param>
    /// <param name="output">Receives one line per successful report.</param>
    /// <param name="error">Receives the reason of a failure.</param>
    public static int Verify(IReadOnlyList<string> arguments, TextWriter output, TextWriter error)
    {
        if (arguments.Count != 2)
        {
            error.WriteLine("Expected two arguments: the results folder and the report name.");
            return Failed;
        }

        string folder = arguments[0];
        string[] reports = Directory.Exists(folder) ? Directory.GetFiles(folder, arguments[1], SearchOption.AllDirectories) : [];
        if (reports.Length == 0)
        {
            error.WriteLine($"No {arguments[1]} under {folder}.");
            return Failed;
        }

        foreach (string report in reports)
        {
            if (Problem(report, out long executed) is string problem)
            {
                error.WriteLine($"{problem} in {report}.");
                return Failed;
            }

            output.WriteLine($"{Path.GetFileName(report)}: {executed} executed, {executed} passed, 0 failed.");
        }

        return Succeeded;
    }

    // What is wrong with a report, or null.
    private static string? Problem(string report, out long executed)
    {
        executed = 0;
        XElement? summary;
        try
        {
            summary = XDocument.Load(report).Descendants().FirstOrDefault(element => element.Name.LocalName == "ResultSummary");
        }
        catch (XmlException exception)
        {
            return $"Invalid XML ({exception.Message})";
        }

        if (summary is null)
        {
            return "No test summary";
        }

        if (summary.Elements().FirstOrDefault(element => element.Name.LocalName == "Counters") is not XElement counters)
        {
            return "No test counters";
        }

        if (!Read(counters, "total", out long total) || !Read(counters, "executed", out executed)
            || !Read(counters, "passed", out long passed) || !Read(counters, "failed", out long failed))
        {
            return "Invalid test counters";
        }

        bool succeeded = executed > 0 && total >= executed && passed == executed && failed == 0
            && (string?)summary.Attribute("outcome") == "Completed";
        return succeeded ? null : "Tests did not complete successfully";
    }

    private static bool Read(XElement counters, string name, out long value) =>
        long.TryParse((string?)counters.Attribute(name), NumberStyles.None, CultureInfo.InvariantCulture, out value);
}
