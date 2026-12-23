using System;
using System.IO;

namespace LyraEuropa.Installer.Setup;

/// <summary>
/// Where the initial choices of a run come from. The current user's settings can be written without administrator rights:
/// they never choose the folder of an installation for all users, whose programs every account then runs.
/// </summary>
internal static class RecordedChoices
{
    /// <summary>The defaults of <paramref name="scope"/>, overridden by what the installation in that context recorded.</summary>
    /// <param name="config">The product.</param>
    /// <param name="scope">The context of the operation.</param>
    /// <param name="installed">The context of the installed product; null for a first installation.</param>
    /// <param name="programsFolder">The folder that holds the programs of <paramref name="scope"/>.</param>
    /// <param name="installedFolder">The installed product's folder, as Windows Installer knows it; null when unknown.</param>
    /// <param name="machine">Reads a setting of the machine; null when the product recorded none there.</param>
    /// <param name="user">Reads a setting of the current user; null when the product recorded none there.</param>
    public static InstallChoices Read(SetupConfig config, InstallScope scope, InstallScope? installed, string programsFolder,
        string? installedFolder, Func<string, string?>? machine, Func<string, string?>? user)
    {
        InstallChoices choices = InstallChoices.Defaults(config, programsFolder);
        if (scope == InstallScope.PerUser)
        {
            Apply(user);
        }
        else if (machine is not null)
        {
            Apply(machine);
        }
        else if (installed == InstallScope.PerMachine)
        {
            // An older per-machine installation recorded its choices for the account that ran the setup: they carry over,
            // except the folder, which comes from Windows Installer's own record.
            Apply(user is null ? null : name => name == InstallChoices.InstallFolderSetting ? null : user(name));
            if (InstallChoices.IsUsableInstallFolder(installedFolder))
            {
                choices.InstallFolder = installedFolder!.TrimEnd('\\');
            }
        }

        return choices;

        void Apply(Func<string, string?>? read)
        {
            if (read is not null)
            {
                choices.ApplySettings(read, config);
            }
        }
    }

    /// <summary>
    /// The install folder, from the installed path of the main executable: <paramref name="mainExecutable"/> is relative
    /// to it and may name a sub-folder.
    /// </summary>
    public static string? InstallFolder(string? executablePath, string mainExecutable)
    {
        if (executablePath is null)
        {
            return null;
        }

        string relative = "\\" + mainExecutable;
        return executablePath.EndsWith(relative, StringComparison.OrdinalIgnoreCase)
            ? executablePath.Substring(0, executablePath.Length - relative.Length)
            : Path.GetDirectoryName(executablePath);
    }
}
