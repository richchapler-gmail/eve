namespace maas.Data;

// Who speaks each side of a benchmark's turns, sent with a trial's turn so the packed prompt heads each side with its speaker's name.
public sealed record SpeakerNames(string User, string Assistant)
{
    // A LoCoMo question's two speakers, or none for a benchmark that names nobody.
    public static SpeakerNames? Of(string? questionId)
        => LoCoMoConversion.SpeakersOf(questionId) is { } named ? new SpeakerNames(named.User, named.Assistant) : null;
}
