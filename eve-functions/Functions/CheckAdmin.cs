namespace maas.Functions;

// Who may call an admin-only function: an admin asking through the gateway, which says so in Eve-Admin after reading its own list, or eve herself,
// a managed identity that names no one. A person signed in to the desktop is refused, since these are eve's tools and not the console's.
// decision-only-an-admin-or-eve-loads-a-lexicon
public static class CheckAdmin
{
    public static CallerCheckResult Run(CallerCheckResult caller, string? forwardedUser, string? forwardedChannel, string? forwardedAdmin)
    {
        System.ArgumentNullException.ThrowIfNull(caller);
        if (!caller.Allowed)
            return caller;

        if (caller.PersonId is not null)
            return CallerCheckResult.Refused(
                "A person signed in to the desktop cannot call this function; an admin asks eve through her MCP tools, or eve runs it herself.");

        bool throughGateway = !string.IsNullOrWhiteSpace(forwardedUser) || !string.IsNullOrWhiteSpace(forwardedChannel);
        if (!throughGateway)
            return caller with { Reason = $"{caller.Caller} is eve's own identity, asking for no one." };

        return string.Equals(forwardedAdmin?.Trim(), "true", System.StringComparison.OrdinalIgnoreCase)
            ? caller with { Reason = $"{forwardedUser} is one of eve's admins." }
            : CallerCheckResult.Refused($"{(string.IsNullOrWhiteSpace(forwardedUser) ? "This caller" : forwardedUser)} is not one of eve's admins, and only an admin may call this. The owner lists admins in the gateway's admins named value.");
    }

    // Whether the call came through the gateway from anywhere but eve's own web page: a chat, a developer, or a token from before the claim. Eve's own
    // identity, which names no one, never does. decision-four-actions-start-only-from-a-press-on-the-web-page
    public static bool ComesFromAChat(string? forwardedUser, string? forwardedChannel, string? signedInFrom)
        => (!string.IsNullOrWhiteSpace(forwardedUser) || !string.IsNullOrWhiteSpace(forwardedChannel))
            && !string.Equals(signedInFrom?.Trim(), maas.Data.OwnerPress.FromPage, System.StringComparison.Ordinal);
}
