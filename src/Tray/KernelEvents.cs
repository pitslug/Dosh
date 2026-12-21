using System.Security.AccessControl;
using System.Security.Principal;
using Budgeting.Tray.Rules;

namespace Budgeting.Tray;

/// <summary>
/// The tray's named events (docs/SPEC.md 4.34). A named kernel object is trusted only if this process created it or this
/// Windows account owns it (<see cref="KernelObjectTrust"/>): another account can make any name in <c>Global\</c> first,
/// with an access list of its own, but cannot make this account its owner. Every event the tray makes is owned by the
/// account and grants only it.
/// </summary>
internal static class KernelEvents
{
    private const EventWaitHandleRights OpenRights =
        EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize | EventWaitHandleRights.ReadPermissions;

    /// <summary>
    /// Makes an auto-reset event that only <paramref name="account"/> may use and that it owns, or takes one already there
    /// that the account owns. Null when the name is held by anyone else (another Windows account).
    /// </summary>
    public static EventWaitHandle? CreateOwned(string name, SecurityIdentifier account)
    {
        var security = new EventWaitHandleSecurity();
        security.SetOwner(account);
        security.AddAccessRule(new EventWaitHandleAccessRule(account, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        EventWaitHandle handle;
        bool createdNew;
        try
        {
            handle = EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, name, out createdNew, security);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            return null;
        }
        if (KernelObjectTrust.Trusts(createdNew, createdNew ? null : OwnerOf(handle), account.Value)) return handle;
        handle.Dispose();
        return null;
    }

    /// <summary>An existing event this account owns, opened to set it; null when there is none, or it is anyone else's.</summary>
    public static EventWaitHandle? OpenOwned(string name, SecurityIdentifier account)
    {
        EventWaitHandle? handle;
        try
        {
            if (!EventWaitHandleAcl.TryOpenExisting(name, OpenRights, out handle)) return null;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            return null;
        }
        if (KernelObjectTrust.Trusts(createdNew: false, OwnerOf(handle), account.Value)) return handle;
        handle.Dispose();
        return null;
    }

    /// <summary>Whether a mutex of this name exists and this account owns it; a name anyone else holds counts as none.</summary>
    public static bool MutexOwnedExists(string name, SecurityIdentifier account)
    {
        Mutex? mutex;
        try
        {
            if (!MutexAcl.TryOpenExisting(name, MutexRights.Synchronize | MutexRights.ReadPermissions, out mutex)) return false;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            return false;
        }
        using (mutex)
        {
            string? owner;
            try { owner = (mutex.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier)?.Value; }
            catch (Exception e) when (e is UnauthorizedAccessException or InvalidOperationException or IdentityNotMappedException) { owner = null; }
            return KernelObjectTrust.Trusts(createdNew: false, owner, account.Value);
        }
    }

    private static string? OwnerOf(EventWaitHandle handle)
    {
        try
        {
            return (handle.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier)?.Value;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or InvalidOperationException or IdentityNotMappedException)
        {
            return null;
        }
    }
}
