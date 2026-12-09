namespace maas.Data;

// The five stage names a person reads, taken from the eve-prompted page of eve-documentation/eveDiagram.drawio so displays cannot drift from the drawing.
// A turn passes through five. Display words, not corpus values: LogVocabulary maps old spellings on read.
public static class StageNames
{
    public const string Receive = "Receive";

    // Its own stage rather than a step of Enrich: it runs before Enrich, calls no model and costs
    // nothing, so a turn that stops here has still read the sentence.
    public const string Analyze = "Analyze";

    public const string Enrich = "Enrich";
    public const string Submit = "Submit";

    // Deliver also transcribes: the answer goes to the channel, then the record goes to the records Event Hub through the Transcribe function.
    public const string Deliver = "Deliver";
}
