namespace LyraEuropa.Installer.Building;

/// <summary>
/// A registry hive the installed version may have recorded its settings in: where it is, when it counts, and the names of
/// the properties that receive its values.
/// </summary>
/// <param name="Letter">What tells the properties of this hive from those of the other one.</param>
/// <param name="Root">The root in the RegLocator table, which has no "hive of the installation", unlike the Registry table.</param>
/// <param name="Active">The property set when the values of this hive are the ones to keep.</param>
/// <param name="Condition">The installations this hive serves.</param>
internal sealed record RecordedHive(string Letter, int Root, string Active, string Condition)
{
    // The start of the names of the properties that receive the registry values.
    private const string PropertyPrefix = "OE_RECORDED_";

    private const int RootCurrentUser = 1;
    private const int RootLocalMachine = 2;
    private const string ForAllUsers = "(ALLUSERS = 1 OR (ALLUSERS = 2 AND NOT (MSIINSTALLPERUSER = 1)))";

    /// <summary>The hive of the machine, for an installation for all users, then the one of the user, for a per-user one.</summary>
    public static IReadOnlyList<RecordedHive> All { get; } =
        [new("M", RootLocalMachine, "OeReadMachine", ForAllUsers), new("U", RootCurrentUser, "OeReadUser", $"NOT {ForAllUsers}")];

    /// <summary>The property that receives the value <paramref name="suffix"/> stands for.</summary>
    public string Property(string suffix) => PropertyPrefix + Letter + suffix;
}
