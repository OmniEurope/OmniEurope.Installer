using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;

namespace LyraEuropa.Installer.Setup;

/// <summary>
/// The setup's work folder: readable and writable only by the current user, SYSTEM (the Windows Installer
/// service) and Administrators, with no rule inherited from the folder above. Nobody else can put a file in it,
/// replace the extracted MSI or plant a link in its place.
/// </summary>
internal static class PrivateFolder
{
    /// <summary>The fixed folder, under the temporary root, that groups the setup's work folders.</summary>
    public const string GroupName = "LyraEuropa.Installer";

    // OWNER RIGHTS: a rule for it replaces the implicit right of an owner to change the permissions.
    private static readonly SecurityIdentifier OwnerRights = new("S-1-3-4");

    /// <summary>
    /// Creates a new private folder under <paramref name="tempRoot"/>\<see cref="GroupName"/>. When that group folder
    /// is not trusted (owned by another account, or a link), the new folder goes directly under
    /// <paramref name="tempRoot"/> instead.
    /// </summary>
    /// <exception cref="IOException">The new folder already existed or does not belong to the current user.</exception>
    public static string Create(string tempRoot)
    {
        string group = Path.Combine(tempRoot, GroupName);
        if (!Directory.Exists(group))
        {
            // A concurrent creation returns the existing folder: it is checked below like any other.
            new DirectoryInfo(group).Create(Security());
        }

        string folder = IsTrusted(group)
            ? Path.Combine(group, Guid.NewGuid().ToString("N"))
            : Path.Combine(tempRoot, $"{GroupName}-{Guid.NewGuid():N}");
        new DirectoryInfo(folder).Create(Security());
        if (!IsTrusted(folder) || Directory.EnumerateFileSystemEntries(folder).Any())
        {
            throw new IOException($"The setup work folder {folder} was prepared by someone else.");
        }

        return folder;
    }

    /// <summary>Full control for the current user, SYSTEM and Administrators only; nothing inherited.</summary>
    public static DirectorySecurity Security()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (SecurityIdentifier account in AllowedAccounts())
        {
            security.AddAccessRule(new FileSystemAccessRule(account, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }

        return security;
    }

    /// <summary>
    /// Closes <paramref name="folder"/> and the files in it: the current user, although the owner, can from now on only
    /// read, run and delete them, not add a file, change one or give the right back; SYSTEM and Administrators keep full
    /// control. A program of the same user that opens the folder from then on cannot add a file next to the program about
    /// to run with administrator rights. A handle opened before the seal keeps the rights it was granted: this does not
    /// stop a program already running as that user that watched for the folder.
    /// </summary>
    public static void Seal(string folder)
    {
        using WindowsIdentity current = WindowsIdentity.GetCurrent();
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (SecurityIdentifier account in AllowedAccounts().Append(OwnerRights))
        {
            FileSystemRights rights = account == current.User || account == OwnerRights
                ? FileSystemRights.ReadAndExecute | FileSystemRights.Delete
                : FileSystemRights.FullControl;
            security.AddAccessRule(new FileSystemAccessRule(account, rights,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }

        new DirectoryInfo(folder).SetAccessControl(security);
    }

    /// <summary>
    /// Deletes a work folder. One still in use (Windows Installer or an antivirus can hold a file for a moment) is left to
    /// the cleanup of the temporary folder: traced, because the setup's result is already decided.
    /// </summary>
    public static void Remove(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"The setup work folder {folder} is left for the temporary folder cleanup: {exception.Message}");
        }
    }

    /// <summary>The accounts a work folder grants access to, and may be owned by.</summary>
    public static SecurityIdentifier[] AllowedAccounts()
    {
        using WindowsIdentity current = WindowsIdentity.GetCurrent();
        return
        [
            current.User!,
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
        ];
    }

    /// <summary>
    /// Whether <paramref name="folder"/> is a real folder owned by an allowed account. An elevated process owns what it
    /// creates through the Administrators group, hence that group counts as an owner.
    /// </summary>
    public static bool IsTrusted(string folder)
    {
        var info = new DirectoryInfo(folder);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            return false;
        }

        IdentityReference? owner = info.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier));
        return owner is SecurityIdentifier sid && IsAllowedOwner(sid);
    }

    /// <summary>Whether <paramref name="owner"/> is one of the <see cref="AllowedAccounts"/>.</summary>
    public static bool IsAllowedOwner(SecurityIdentifier owner) => AllowedAccounts().Contains(owner);
}
