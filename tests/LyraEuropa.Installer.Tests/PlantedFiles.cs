using System.Reflection;

namespace LyraEuropa.Installer.Tests;

/// <summary>
/// The files a stranger could leave next to a downloaded setup: a configuration file naming an assembly the .NET
/// Framework loads before Main, and that assembly, which only writes a witness file (LyraEuropa.Installer.PlantedManager).
/// </summary>
internal static class PlantedFiles
{
    private const string AssemblyName = "LyraEuropa.Installer.PlantedManager";

    public static void Beside(string setup)
    {
        string assembly = typeof(PlantedFiles).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "PlantedManager").Value!;
        File.Copy(assembly, Path.Combine(Path.GetDirectoryName(setup)!, AssemblyName + ".dll"));
        File.WriteAllText(setup + ".config", $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <runtime>
                <appDomainManagerAssembly value="{AssemblyName}, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null" />
                <appDomainManagerType value="{AssemblyName}.PlantedManager" />
              </runtime>
            </configuration>
            """);
    }

    /// <summary>The file written when a program loaded the planted assembly.</summary>
    public static string Witness(string setup) => Path.Combine(Path.GetDirectoryName(setup)!, AssemblyName + ".dll.loaded");
}
