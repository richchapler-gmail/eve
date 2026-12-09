using System;

namespace maas.Data;

// Whose memory a desktop turn reads and writes: the signed-in person, or a Test User who is new each time and starts with no memory.
// eve-documentation/DECISIONS.md#decision-memory-is-recalled-by-user
public sealed record ActingUser(string UserId, string DisplayName, bool IsSignedInPerson)
{
    public const string TestUserPrefix = "test-user-";
    public const string TestUserName = "Test User";

    // The Entra object id and user name; signed out, the id is empty, so Enrich recalls nothing rather than a shared "not signed in" memory.
    public static ActingUser SignedIn(string? objectId, string? userName)
        => new(objectId?.Trim() ?? string.Empty,
               string.IsNullOrWhiteSpace(userName) ? TurnRecord.NotSignedIn : userName.Trim(),
               true);

    // A user nobody has been before, so every test starts from an empty memory; the short id tells one test's turns from another's.
    public static ActingUser TestUser(Guid id)
    {
        string user = TestUserPrefix + id.ToString("N");
        return new(user, $"{TestUserName} {id.ToString("N")[..6]}", false);
    }

    // Anyone with a memory, a person or a trial's user, chosen from the header's Acting As.
    public static ActingUser Chosen(string userId, string name)
        => new(userId, string.IsNullOrWhiteSpace(name) ? userId : name.Trim(), false);

    // A person chosen in Acting As, kept between starts as their id and name on two lines; a test user is new each time, so it is never kept.
    public string? Saved => IsSignedInPerson || UserId.StartsWith(TestUserPrefix, StringComparison.Ordinal) ? null : $"{UserId}\n{DisplayName}";

    public static ActingUser? FromSaved(string? saved)
    {
        var lines = (saved ?? string.Empty).Split('\n', 2);
        return lines.Length == 2 && lines[0].Trim().Length > 0 ? Chosen(lines[0].Trim(), lines[1]) : null;
    }

    // What a transcript row records as the user; a signed-out person keeps TurnRecord's spelling so the row still says who.
    public string RecordedUserId => UserId.Length > 0 ? UserId : TurnRecord.NotSignedIn;
}
