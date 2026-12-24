using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace LyraEuropa.Installer.Setup;

/// <summary>
/// Command line of the setup program:
/// <c>[/quiet] [/uninstall] [/peruser | /permachine] [/lang fr|en] [/log path] [/render-pages folder [/render-dpi n]] [PROPERTY=value ...]</c>.
/// /quiet installs (or uninstalls) without any window; /peruser and /permachine choose who a first installation is
/// for; /lang preselects the wizard language; PROPERTY=value overrides a wizard choice.
/// /render-pages writes every wizard page to a PNG in the folder and exits (layout check), as a display of /render-dpi
/// dots per inch would show it (96 is 100 %).
/// </summary>
internal sealed class SetupCommandLine
{
    private const string PerUserSwitch = "/peruser";
    private const string PerMachineSwitch = "/permachine";
    private const string LanguageSwitch = "/lang";
    private const string LogSwitch = "/log";
    private const string ShortLogSwitch = "/l";
    private const string QuietSwitch = "/quiet";
    private const string ShortQuietSwitch = "/q";
    private const string UninstallSwitch = "/uninstall";
    private const string ShortUninstallSwitch = "/x";
    private const string RenderPagesSwitch = "/render-pages";
    private const string RenderDpiSwitch = "/render-dpi";

    private static readonly HashSet<string> Switches = new(StringComparer.Ordinal)
    {
        PerUserSwitch, PerMachineSwitch, LanguageSwitch, LogSwitch, ShortLogSwitch, QuietSwitch, ShortQuietSwitch,
        UninstallSwitch, ShortUninstallSwitch, RenderPagesSwitch, RenderDpiSwitch,
    };

    private SetupCommandLine()
    {
    }

    public bool Quiet { get; private set; }

    public bool Uninstall { get; private set; }

    /// <summary>The context asked on the command line; null when the wizard asks (or /quiet installs per machine).</summary>
    public InstallScope? Scope { get; private set; }

    /// <summary>"fr" or "en" when given; the wizard then starts past its language page.</summary>
    public string? Language { get; private set; }

    public string? LogPath { get; private set; }

    public string? RenderPagesFolder { get; private set; }

    /// <summary>The display density to render the pages for; null for the one of this computer.</summary>
    public int? RenderDpi { get; private set; }

    public IDictionary<string, string> Properties { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <exception cref="ArgumentException">An argument is unknown or misses its value.</exception>
    public static SetupCommandLine Parse(IReadOnlyList<string> arguments)
    {
        var result = new SetupCommandLine();
        for (int index = 0; index < arguments.Count; index++)
        {
            string argument = arguments[index];
            switch (argument.ToLowerInvariant())
            {
                case QuietSwitch:
                case ShortQuietSwitch:
                    result.Quiet = true;
                    break;
                case UninstallSwitch:
                case ShortUninstallSwitch:
                    result.Uninstall = true;
                    break;
                case PerUserSwitch:
                    result.Scope = InstallScope.PerUser;
                    break;
                case PerMachineSwitch:
                    result.Scope = InstallScope.PerMachine;
                    break;
                case LanguageSwitch:
                    result.Language = LanguageAfter(arguments, ref index, argument);
                    break;
                case LogSwitch:
                case ShortLogSwitch:
                    result.LogPath = ValueAfter(arguments, ref index, argument);
                    break;
                case RenderPagesSwitch:
                    result.RenderPagesFolder = ValueAfter(arguments, ref index, argument);
                    break;
                case RenderDpiSwitch:
                    result.RenderDpi = DensityAfter(arguments, ref index, argument);
                    break;
                default:
                    AddProperty(result, argument);
                    break;
            }
        }

        return result;
    }

    /// <summary>
    /// The arguments of the same run started again with administrator rights: the context becomes per machine and,
    /// when the wizard already asked it, the language is carried over so that the wizard does not ask again.
    /// <paramref name="fullLogPath"/> replaces the log path given on the command line, if any: the elevated run starts
    /// from another folder, where a relative path would name another file.
    /// </summary>
    public static List<string> ForElevation(IReadOnlyList<string> arguments, string? language, string fullLogPath)
    {
        var result = new List<string>();
        for (int index = 0; index < arguments.Count; index++)
        {
            string argument = arguments[index].ToLowerInvariant();
            if (argument == LanguageSwitch)
            {
                index++;
            }
            else if (argument is LogSwitch or ShortLogSwitch)
            {
                result.Add(arguments[index]);
                result.Add(fullLogPath);
                index++;
            }
            else if (argument is not (PerUserSwitch or PerMachineSwitch))
            {
                result.Add(arguments[index]);
            }
        }

        result.Add(PerMachineSwitch);
        if (language is not null)
        {
            result.Add(LanguageSwitch);
            result.Add(language);
        }

        return result;
    }

    /// <summary>Joins arguments into one command line that splits back into the same arguments (CommandLineToArgvW rules).</summary>
    public static string Format(IEnumerable<string> arguments) => string.Join(" ", arguments.Select(Quote));

    private static string Quote(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '\t', '"' }) < 0)
        {
            return argument;
        }

        var quoted = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char character in argument)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }

            // Backslashes are literal unless they precede a quote: then each one is doubled, and the quote escaped.
            quoted.Append('\\', character == '"' ? (backslashes * 2) + 1 : backslashes).Append(character);
            backslashes = 0;
        }

        // Before the closing quote, the trailing backslashes are doubled too.
        return quoted.Append('\\', backslashes * 2).Append('"').ToString();
    }

    private static string LanguageAfter(IReadOnlyList<string> arguments, ref int index, string option)
    {
        string language = ValueAfter(arguments, ref index, option).ToLowerInvariant();
        return language is "fr" or "en" ? language : throw new ArgumentException($"{option} expects fr or en.");
    }

    private static int DensityAfter(IReadOnlyList<string> arguments, ref int index, string option) =>
        int.TryParse(ValueAfter(arguments, ref index, option), out int dpi) && dpi is >= 96 and <= 480
            ? dpi
            : throw new ArgumentException($"{option} expects a number from 96 to 480.");

    private static string ValueAfter(IReadOnlyList<string> arguments, ref int index, string option)
    {
        if (index + 1 >= arguments.Count)
        {
            throw new ArgumentException($"{option} needs a value.");
        }

        // Windows PowerShell 5.1 drops an empty argument (/log ""): the next option would become the value, and a run meant
        // to uninstall would install.
        string value = arguments[index + 1];
        if (Switches.Contains(value.ToLowerInvariant()) || PropertyNameLength(value) > 0)
        {
            throw new ArgumentException($"{option} needs a value, and {value} is another argument. For a file or folder of that name, write .\\{value}.");
        }

        index++;
        return value;
    }

    private static void AddProperty(SetupCommandLine result, string argument)
    {
        int equals = PropertyNameLength(argument);
        if (equals == 0)
        {
            throw new ArgumentException($"Unknown argument '{argument}'. Expected /quiet, /uninstall, /peruser, /permachine, /lang fr|en, /log <path> or PROPERTY=value.");
        }

        result.Properties[argument.Substring(0, equals)] = argument.Substring(equals + 1);
    }

    // The length of the name in PROPERTY=value; 0 when the argument is not one.
    private static int PropertyNameLength(string argument)
    {
        int equals = argument.IndexOf('=');
        return equals > 0 && IsPublicProperty(argument.Substring(0, equals)) ? equals : 0;
    }

    private static bool IsPublicProperty(string name)
    {
        foreach (char character in name)
        {
            bool valid = (character >= 'A' && character <= 'Z') || (character >= '0' && character <= '9') || character == '_' || character == '.';
            if (!valid)
            {
                return false;
            }
        }

        return name.Length > 0 && !(name[0] >= '0' && name[0] <= '9');
    }
}
