namespace OmniEurope.Installer.Building;

/// <summary>What makes one build unique: the product code, the package code (summary revision number) and the build time (UTC).</summary>
internal sealed record BuildIdentity(Guid ProductCode, Guid PackageCode, DateTime Timestamp)
{
    public static BuildIdentity New() => new(Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow);
}
