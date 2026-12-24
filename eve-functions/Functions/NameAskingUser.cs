using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Functions;

// Whose memory a call reads and writes, decided from the caller's own token rather than from what a model or a client wrote in the body.
// decision-the-function-app-names-whose-memory-from-the-callers-token
public static class NameAskingUser
{
    public const string UserIdField = "userId";
    public const string EveryoneField = "everyone";

    // The fields that name someone other than the caller, or everyone; a caller who may name only itself has them taken away.
    public static readonly string[] OtherUsersFields = ["exceptUserId", "userIdStartsWith", EveryoneField];

    public static AskingUser Run(CallerCheckResult caller, string? forwardedUser, string? forwardedChannel = null)
    {
        System.ArgumentNullException.ThrowIfNull(caller);
        string? forwarded = string.IsNullOrWhiteSpace(forwardedUser) ? null : forwardedUser.Trim();

        // A person holding Functions.Invoke is the owner's group until an admin role exists, so a person may name anyone; Eve-User from a person is
        // ignored.
        if (caller.PersonId is { } person)
            return new AskingUser(person, MayNameAnyone: true);

        // The gateway forwards its channel and the person it signed in, so the call is that person's alone; a channel with no one is no one's.
        if (forwarded is not null || !string.IsNullOrWhiteSpace(forwardedChannel))
            return new AskingUser(forwarded, MayNameAnyone: false);

        // A managed identity with no one forwarded is the trial pipeline, which names its trial users.
        return new AskingUser(null, MayNameAnyone: true);
    }

    public static JsonObject ScopeBody(JsonObject body, AskingUser asking)
    {
        System.ArgumentNullException.ThrowIfNull(body);
        System.ArgumentNullException.ThrowIfNull(asking);
        var scoped = (JsonObject)body.DeepClone();
        scoped.Remove(AgentAccess.AgentField);

        if (!asking.MayNameAnyone)
        {
            foreach (string field in OtherUsersFields)
                scoped.Remove(field);
            scoped[UserIdField] = asking.UserId;
            return scoped;
        }

        bool namesSomeone = new[] { UserIdField }.Concat(OtherUsersFields).Any(field => Named(scoped[field]));
        if (!namesSomeone && asking.UserId is { } own)
            scoped[UserIdField] = own;
        return scoped;
    }

    // Whose name a saved row carries: the developer, tester or manager asking, else the person, else eve.
    public static string SavedBy(JsonObject body)
        => AgentAccess.Asking(body) ?? (body[UserIdField] is JsonValue user && user.TryGetValue(out string? who) && !string.IsNullOrWhiteSpace(who) ? who.Trim() : "eve");

    // Why a call held to its own person names someone else, or null when it does not. For a function that erases: ScopeBody alone would go on
    // with the caller's own rows in place of the ones named. A field is known in any case, so a misspelled one is not passed over.
    public static string? NamesAnother(JsonObject body, AskingUser asking)
    {
        System.ArgumentNullException.ThrowIfNull(body);
        System.ArgumentNullException.ThrowIfNull(asking);
        if (asking.MayNameAnyone)
            return null;

        var named = body.Where(field =>
                string.Equals(field.Key, UserIdField, System.StringComparison.OrdinalIgnoreCase)
                    ? !IsBlank(field.Value) && !(field.Value is JsonValue id && id.TryGetValue<string>(out var user) && user.Trim() == asking.UserId)
                    : OtherUsersFields.Contains(field.Key, System.StringComparer.OrdinalIgnoreCase) && !IsBlank(field.Value))
            .Select(field => field.Key).ToArray();
        return named.Length == 0
            ? null
            : $"Nothing was erased. This may erase only the asking person's own rows, and the call named someone else's by {string.Join(", ", named)}.";
    }

    // Null, false and empty text are how a client writes a field it leaves out; anything else names someone.
    private static bool IsBlank(JsonNode? value)
        => value is null
           || (value is JsonValue scalar
               && ((scalar.TryGetValue<string>(out var text) && string.IsNullOrWhiteSpace(text))
                   || (scalar.TryGetValue<bool>(out var flag) && !flag)));

    private static bool Named(JsonNode? value)
        => value is JsonValue scalar
           && ((scalar.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
               || (scalar.TryGetValue<bool>(out var flag) && flag));
}

// UserId is whose memory the call is about, null when the caller names it; MayNameAnyone says whether the body may name someone else.
public sealed record AskingUser(string? UserId, bool MayNameAnyone)
{
    // A gateway call that named no person has no memory it may touch.
    public bool IsNoOne => !MayNameAnyone && UserId is null;

    public const string NoOneReason = "The gateway forwarded no signed-in person, so this call has no memory it may read or write. Sign in to the connector again.";
}
