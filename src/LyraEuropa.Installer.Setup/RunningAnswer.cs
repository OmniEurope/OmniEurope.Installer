namespace LyraEuropa.Installer.Setup;

/// <summary>What the user wants once the application was asked to close and is still open.</summary>
internal enum RunningAnswer
{
    /// <summary>Wait again: the user closes the application, or answers the question it asks.</summary>
    CheckAgain,

    /// <summary>End the application at once: its unsaved work is lost.</summary>
    ForceClose,

    /// <summary>Stop the setup before anything is changed.</summary>
    Cancel,
}
