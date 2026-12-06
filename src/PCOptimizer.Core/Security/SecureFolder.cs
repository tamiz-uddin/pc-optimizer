using System.Security.AccessControl;
using System.Security.Principal;

namespace PCOptimizer.Core.Security;

/// <summary>
/// Checks (or atomically creates) a folder that only administrators and SYSTEM can write to.
/// The broker keeps its change journal here; if a standard user could write to it they could
/// plant "undo" data and have the broker act on it.
///
/// An existing folder is never repaired, only verified: fixing ACLs on a path a user may have
/// prepared (for example a junction) is exactly the kind of operation an attacker wants to trigger.
/// The installer creates the folder with the right ACL.
/// </summary>
public static class SecureFolder
{
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);
    private static readonly SecurityIdentifier CreatorOwner = new(WellKnownSidType.CreatorOwnerSid, null);
    private static readonly SecurityIdentifier TrustedInstaller =
        new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

    private const FileSystemRights WriteRights =
        FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteExtendedAttributes |
        FileSystemRights.WriteAttributes | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
        FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

    /// <summary>The ACL the installer and the broker create: admins and SYSTEM full control, users read.</summary>
    public const string Sddl = "O:BAG:BAD:PAI(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)(A;OICI;0x1200a9;;;BU)";

    /// <summary>Creates the folder if missing (with the admin-only ACL), otherwise verifies it.</summary>
    public static bool TryEnsure(string path, out string error)
    {
        var info = new DirectoryInfo(path);
        if (!info.Exists && !File.Exists(path))
        {
            try
            {
                Directory.CreateDirectory(info.Parent!.FullName);
                var security = new DirectorySecurity();
                security.SetSecurityDescriptorSddlForm(Sddl);
                info.Create(security); // ACL applied at creation, no window where it is open
                error = "";
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // Someone created it between the check and now: fall through to verification.
                info.Refresh();
            }
        }
        return IsAdminOnly(info, out error);
    }

    public static bool IsAdminOnly(DirectoryInfo info, out string error)
    {
        error = "";
        if (!info.Exists) { error = "Folder does not exist."; return false; }
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) { error = "Folder is a link."; return false; }

        var acl = info.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        if (!IsTrustedOwner(acl.GetOwner(typeof(SecurityIdentifier)))) { error = "Folder is not owned by administrators."; return false; }
        if (!OnlyTrustedCanWrite(acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))) { error = "Non-administrators can write to the folder."; return false; }
        return true;
    }

    public static bool IsAdminOnlyFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return true;
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        var acl = info.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        return IsTrustedOwner(acl.GetOwner(typeof(SecurityIdentifier)))
            && OnlyTrustedCanWrite(acl.GetAccessRules(true, true, typeof(SecurityIdentifier)));
    }

    private static bool IsTrustedOwner(IdentityReference? owner) =>
        owner is SecurityIdentifier sid && (sid == Admins || sid == System || sid == TrustedInstaller);

    private static bool OnlyTrustedCanWrite(AuthorizationRuleCollection rules)
    {
        foreach (FileSystemAccessRule rule in rules)
        {
            if (rule.AccessControlType != AccessControlType.Allow) continue;
            if ((rule.FileSystemRights & WriteRights) == 0) continue;
            var sid = rule.IdentityReference as SecurityIdentifier;
            if (sid == Admins || sid == System || sid == TrustedInstaller || sid == CreatorOwner) continue;
            return false;
        }
        return true;
    }

    internal static bool IsUsersSid(SecurityIdentifier sid) => sid == Users;
}
