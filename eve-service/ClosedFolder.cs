using System.Security.AccessControl;
using System.Security.Principal;

namespace maas.Service;

// The one folder everything kept on Hearth is under, closed to every account but the service's own, SYSTEM and the machine's administrators, since any
// account on Windows may otherwise change what stands at a drive's root. decision-hearth-s-files-live-in-one-folder-and-not-a-partition
public static class ClosedFolder
{
    // The owner's own group, let in beside them by deploy-hearth.ps1's row Storage: Windows drops the built-in administrators' rights over a network.
    public static string Administrators => $"{Environment.MachineName}\\Hearth Administrators";

    public static string RootOn(string drive) => Path.Combine(drive, "Hearth");

    // The folder made beneath the root, whose rights it takes. The rights are read again after the making, so one another account made first is refused too.
    public static void Make(string root, string folder)
    {
        Refuse(root, folder);
        if (!Directory.Exists(root))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(root))!);
            if (OperatingSystem.IsWindows())
                new DirectoryInfo(root).Create(Rights());
            else
                Directory.CreateDirectory(root);
        }
        Refuse(root, root);
        Directory.CreateDirectory(folder);
        Refuse(root, folder);
    }

    public static void Refuse(string root, string folder)
    {
        if (WhyOpen(root, folder) is { } why)
            throw new FolderIsOpenException(why);
    }

    // Why nothing may be put in the folder or read from it, or null when every folder from the root down to it is closed or not there yet.
    public static string? WhyOpen(string root, string folder, string? administrators = null)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        string first = Path.GetFullPath(root), last = Path.GetFullPath(folder);
        var steps = new List<DirectoryInfo>();
        for (var step = new DirectoryInfo(last); step is not null && step.FullName.Length >= first.Length; step = step.Parent)
            steps.Insert(0, step);
        foreach (var here in steps)
        {
            if (!here.Exists)
                return null;
            if (here.LinkTarget is not null)
                return $"The folder {here.Name} on Hearth leads to another place, so nothing is kept in it until that is put right.";
            var others = Others(here, administrators ?? Administrators);
            if (others.Count > 0)
                return $"The folder {here.Name} on Hearth is open to {string.Join(", ", others)}, so nothing is kept in it until it is closed.";
        }
        return null;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static SecurityIdentifier[] Allowed()
    {
        using var own = WindowsIdentity.GetCurrent();
        return [own.User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)];
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static DirectorySecurity Rights()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var who in Allowed())
            security.AddAccessRule(new FileSystemAccessRule(who, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        return security;
    }

    // The group's own number on this machine, or nothing where the row Storage never made it.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static SecurityIdentifier? Group(string name)
    {
        try { return (SecurityIdentifier)new NTAccount(name).Translate(typeof(SecurityIdentifier)); }
        catch (IdentityNotMappedException) { return null; }
    }

    // Every other account given any right here, and its owner, who may give himself all of them.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static List<string> Others(DirectoryInfo folder, string administrators)
    {
        var allowed = Allowed().Append(Group(administrators)).OfType<SecurityIdentifier>().ToList();
        var security = folder.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        return security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Where(rule => rule.AccessControlType == AccessControlType.Allow).Select(rule => rule.IdentityReference)
            .Append(security.GetOwner(typeof(SecurityIdentifier))!)
            .OfType<SecurityIdentifier>().Where(who => !allowed.Contains(who)).Distinct().Select(Named).ToList();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string Named(SecurityIdentifier who)
    {
        try { return who.Translate(typeof(NTAccount)).Value; }
        catch (IdentityNotMappedException) { return who.Value; }
    }
}

// In words the asker can act on, with no path in them.
public sealed class FolderIsOpenException(string why) : InvalidOperationException(why);
