using System;
using System.IO;

namespace LyraEuropa.Installer.PlantedManager;

/// <summary>Leaves a file next to its own assembly when a program loads it before Main: the witness that the planted configuration was read.</summary>
public sealed class PlantedManager : AppDomainManager
{
    public override void InitializeNewDomain(AppDomainSetup appDomainInfo) =>
        File.WriteAllText(typeof(PlantedManager).Assembly.Location + ".loaded", "loaded");
}
