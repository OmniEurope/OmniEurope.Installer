using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using LyraEuropa.Installer.Setup;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

/// <summary>The copy of the setup that runs with administrator rights (PrivateCopy, PrivateFolder.Seal).</summary>
public sealed class PrivateCopyTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [WindowsFact]
    public void The_elevated_copy_leaves_every_neighbour_of_the_setup_behind()
    {
        string setup = Download();
        string root = _temp.Combine("temp");
        string folder;
        using (PrivateCopy copy = PrivateCopy.Create(setup, root))
        {
            folder = Path.GetDirectoryName(copy.FilePath)!;
            Path.GetFileName(copy.FilePath).ShouldBe("App-Setup.exe");
            Directory.EnumerateFileSystemEntries(folder).ShouldBe([copy.FilePath]);
            File.ReadAllBytes(copy.FilePath).ShouldBe(File.ReadAllBytes(setup));
            // The permissions let the user delete it later: until then the lock holds it.
            Should.Throw<IOException>(() => File.Delete(copy.FilePath));
        }

        Directory.Exists(folder).ShouldBeFalse();
    }

    [WindowsFact]
    public void The_folder_of_the_copy_is_closed_to_the_user_who_created_it()
    {
        using PrivateCopy copy = PrivateCopy.Create(Download(), _temp.Combine("temp"));
        string folder = Path.GetDirectoryName(copy.FilePath)!;
        using WindowsIdentity current = WindowsIdentity.GetCurrent();
        var ownerRights = new SecurityIdentifier("S-1-3-4");
        const FileSystemRights Change = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.DeleteSubdirectoriesAndFiles
            | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

        foreach (FileSystemSecurity security in new FileSystemSecurity[] { new DirectoryInfo(folder).GetAccessControl(), new FileInfo(copy.FilePath).GetAccessControl() })
        {
            var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
            rules.ShouldContain(rule => rule.IdentityReference == ownerRights);
            rules.Where(rule => rule.IdentityReference == ownerRights || rule.IdentityReference == current.User)
                .ShouldAllBe(rule => (rule.FileSystemRights & Change) == 0);
            rules.Select(rule => rule.IdentityReference).Except([.. PrivateFolder.AllowedAccounts(), ownerRights]).ShouldBeEmpty();
        }

        string planted = copy.FilePath + ".config";
        if (new WindowsPrincipal(current).IsInRole(WindowsBuiltInRole.Administrator))
        {
            // An elevated run (the CI) keeps full control through the Administrators group.
            File.WriteAllText(planted, "administrator");
            File.Exists(planted).ShouldBeTrue();
        }
        else
        {
            Should.Throw<UnauthorizedAccessException>(() => File.WriteAllText(planted, "planted"));
            Should.Throw<UnauthorizedAccessException>(() => Directory.CreateDirectory(Path.Combine(folder, "fr")));
            Should.Throw<UnauthorizedAccessException>(() => new DirectoryInfo(folder).SetAccessControl(PrivateFolder.Security()));
        }
    }

    [WindowsFact]
    public void The_copy_starts_with_administrator_rights_away_from_the_download_folder()
    {
        using PrivateCopy copy = PrivateCopy.Create(Download(), _temp.Combine("temp"));

        ProcessStartInfo start = copy.StartInfo("/permachine");

        start.FileName.ShouldBe(copy.FilePath);
        start.Arguments.ShouldBe("/permachine");
        start.Verb.ShouldBe("runas");
        start.UseShellExecute.ShouldBeTrue();
        start.WorkingDirectory.ShouldBe(Environment.SystemDirectory);
    }

    [WindowsFact]
    public void A_copy_that_cannot_be_made_leaves_no_folder()
    {
        string root = _temp.Combine("temp");

        Should.Throw<FileNotFoundException>(() => PrivateCopy.Create(_temp.Combine("missing.exe"), root));

        Directory.EnumerateFileSystemEntries(Path.Combine(root, PrivateFolder.GroupName)).ShouldBeEmpty();
    }

    [WindowsFact]
    public void A_file_added_next_to_the_copy_before_the_folder_is_sealed_stops_the_setup()
    {
        string root = _temp.Combine("temp");

        IOException failure = Should.Throw<IOException>(() => PrivateCopy.Create(Download(), root, folder =>
        {
            File.WriteAllText(Path.Combine(folder, "App-Setup.exe.config"), "<configuration />");
            PrivateFolder.Seal(folder);
        }));

        failure.Message.ShouldContain("Something was added to the setup folder");
        Directory.EnumerateFileSystemEntries(Path.Combine(root, PrivateFolder.GroupName)).ShouldBeEmpty();
    }

    // A read-only setup among other downloads: a configuration, a library Windows loads early, a resource folder.
    private string Download()
    {
        Directory.CreateDirectory(_temp.Combine("temp"));
        string setup = _temp.WriteFile(Path.Combine("downloads", "App-Setup.exe"), [0x4D, 0x5A, 1, 2, 3]);
        _temp.WriteFile(Path.Combine("downloads", "App-Setup.exe.config"), "<configuration />"u8.ToArray());
        _temp.WriteFile(Path.Combine("downloads", "version.dll"), [1]);
        _temp.WriteFile(Path.Combine("downloads", "fr", "System.Windows.Forms.resources.dll"), [1]);
        return setup;
    }
}
