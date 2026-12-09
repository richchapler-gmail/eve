using System.Collections.Generic;
using System.Linq;
using maas.Data;


namespace maas.Deploy;

// The Transcripts vector columns stored at 16-bit precision, a quarter of the default, which vector recall scans on every prompt.
// eve-documentation/DECISIONS.md#decision-transcripts-vectors-are-stored-as-vector16
public static class TranscriptsVectorEncoding
{
    public const string EncodingType = "Vector16";

    public static readonly IReadOnlyList<string> VectorColumns = ["PromptEmbedding", "ResponseEmbedding"];

    public static IReadOnlyList<string> Commands()
        => VectorColumns
            .Select(column => $".alter column {EveTables.Transcripts}.{column} policy encoding type='{EncodingType}'")
            .ToArray();
}
