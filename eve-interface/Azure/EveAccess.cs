using System;
using System.Collections.Generic;
using System.Linq;

using eve.Deploy;

namespace eve.Azure;

public enum EveAccessLevel
{
    None,
    SignedIn,
    Administrator
}

// Who sees what, until roles are thought through: an administrator sees every page, anyone else signed in sees no page, since a conversation reaches Eve through MCP,
// and nobody signed out sees anything. Administrators are people, so they are listed in the local settings file, never in a tracked one;
// with no list, the person signed in on this clone is its administrator, so eve never opens to nothing.
public static class EveAccess
{
    public static IReadOnlyList<string> Administrators()
        => DeclaredSettings.List(DeclaredSettings.Load().Root, "administrators")
            .Select(item => item is System.Text.Json.Nodes.JsonValue value && value.TryGetValue(out string? text) ? text?.Trim() : null)
            .OfType<string>()
            .Where(text => text.Length > 0)
            .ToArray();

    public static EveAccessLevel For(bool signedIn, string? userName) => For(signedIn, userName, Administrators());

    // Matched on the sign-in name without regard to case, since Entra keeps a name's case as it was typed.
    public static EveAccessLevel For(bool signedIn, string? userName, IReadOnlyList<string> administrators)
        => !signedIn
            ? EveAccessLevel.None
            : administrators.Count == 0 || userName is not null && administrators.Contains(userName.Trim(), StringComparer.OrdinalIgnoreCase)
                ? EveAccessLevel.Administrator
                : EveAccessLevel.SignedIn;
}
