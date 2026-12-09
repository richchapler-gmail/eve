namespace maas.Data;

// Whose a Transcripts row is: the UserId column captured as the row is written, and Payload.UserId only for a row written before that column
// existed, so a reader filters on the column and parses Payload for the old rows alone. eve-documentation/DECISIONS.md#decision-a-turn-records-the-turn-before-it
public static class TranscriptUser
{
    // The row's user as one value, for a predicate an equality cannot express, such as a prefix.
    public const string Id = "iff(isempty(UserId), tostring(Payload.UserId), UserId)";

    // The row is this user's; literal is a quoted KQL string.
    public static string Is(string literal)
        => $"(UserId == {literal} or (isempty(UserId) and tostring(Payload.UserId) == {literal}))";

    // The row is one of these users'; literals is a comma-separated list of quoted KQL strings.
    public static string IsAnyOf(string literals)
        => $"(UserId in ({literals}) or (isempty(UserId) and tostring(Payload.UserId) in ({literals})))";
}
