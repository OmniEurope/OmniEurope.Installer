using LyraEuropa.Installer.Building;
using LyraEuropa.Installer.Msi;
using LyraEuropa.Installer.Product;
using LyraEuropa.Installer.Setup;

const string Usage = """
    Usage:
      lyra-installer msi   --definition <product.json> --source <published folder> --version <x.y.z> --output <file.msi>
      lyra-installer setup --definition <product.json> --msi <file.msi> --icon <product executable>
                         [--host <LyraEuropa.Installer.Setup.exe>] [--license <license.rtf>] --output <Setup.exe>

    --host defaults to the LyraEuropa.Installer.Setup.exe bundled next to this tool.
    """;

string[] commands = ["msi", "setup"];
if (args.Length == 0 || !commands.Contains(args[0]))
{
    Console.Error.WriteLine(Usage);
    return 2;
}

string[] required = args[0] == "msi" ? ["definition", "source", "version", "output"] : ["definition", "msi", "icon", "output"];
var options = new Dictionary<string, string>(StringComparer.Ordinal);
for (int index = 1; index < args.Length; index += 2)
{
    if (index + 1 >= args.Length || !args[index].StartsWith("--", StringComparison.Ordinal))
    {
        Console.Error.WriteLine(Usage);
        return 2;
    }

    string name = args[index][2..];
    if (!required.Contains(name) && !(args[0] == "setup" && name is "license" or "host"))
    {
        Console.Error.WriteLine($"Unknown option: {args[index]}");
        Console.Error.WriteLine(Usage);
        return 2;
    }

    options[name] = args[index + 1];
}

string[] missing = required.Where(name => !options.ContainsKey(name)).ToArray();
if (missing.Length > 0)
{
    Console.Error.WriteLine($"Missing option(s): {string.Join(", ", missing.Select(name => "--" + name))}");
    Console.Error.WriteLine(Usage);
    return 2;
}

try
{
    ProductDefinition definition = ProductDefinition.Load(options["definition"]);
    if (args[0] == "msi")
    {
        MsiBuildResult result = MsiPackageBuilder.Build(definition, new MsiBuildRequest(options["source"], options["version"], options["output"]));
        Console.WriteLine($"MSI written: {result.OutputPath} ({result.FileCount} files, ProductCode {result.ProductCode:B})");
    }
    else
    {
        var request = new SetupBuildRequest(SetupHostLocator.Resolve(options.GetValueOrDefault("host"), AppContext.BaseDirectory), options["msi"], options.GetValueOrDefault("license"), options["icon"], options["output"]);
        SetupPackageBuilder.Build(definition, request);
        Console.WriteLine($"Setup written: {Path.GetFullPath(request.OutputPath)}");
    }

    return 0;
}
catch (Exception exception) when (exception is InvalidDataException or ArgumentException or IOException or UnauthorizedAccessException or MsiException or InvalidOperationException)
{
    Console.Error.WriteLine($"ERROR: {exception.Message}");
    return 1;
}
