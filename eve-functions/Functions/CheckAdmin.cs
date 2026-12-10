namespace maas.Functions;

// Who may load a lexicon: an admin asking through the gateway, which says so in Eve-Admin after reading its own list, or eve herself,
// a managed identity that names no one. A person signed in to the desktop is refused, since loading is eve's work and not the console's.
// eve-documentation/DECISIONS.md#decision-only-an-admin-or-eve-loads-a-lexicon
public static class CheckAdmin
{
    public static CallerCheckResult Run(CallerCheckResult caller, string? forwardedUser, string? forwardedChannel, string? forwardedAdmin)
    {
        System.ArgumentNullException.ThrowIfNull(caller);
        if (!caller.Allowed)
            return caller;

        if (caller.PersonId is not null)
            return CallerCheckResult.Refused(
                "A person signed in to the desktop cannot load a lexicon; an admin asks eve through her MCP tools, or eve runs it herself.");

        bool throughGateway = !string.IsNullOrWhiteSpace(forwardedUser) || !string.IsNullOrWhiteSpace(forwardedChannel);
        if (!throughGateway)
            return caller with { Reason = $"{caller.Caller} is eve's own identity, asking for no one." };

        return string.Equals(forwardedAdmin?.Trim(), "true", System.StringComparison.OrdinalIgnoreCase)
            ? caller with { Reason = $"{forwardedUser} is one of eve's admins." }
            : CallerCheckResult.Refused($"{(string.IsNullOrWhiteSpace(forwardedUser) ? "This caller" : forwardedUser)} is not one of eve's admins, so it may not load a lexicon. The owner lists admins in the gateway's admins named value.");
    }
}
