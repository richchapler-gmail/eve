namespace maas.Data;

// How many numbers every stored vector holds. text-embedding-3-large puts its meaning first, so the first 1,024 of its 3,072 match nearly as
// well at a third of the weight; every embed asks for this many, and a cached vector of another length is never read.
// eve-documentation/DECISIONS.md#decision-vectors-hold-1024-numbers
public static class EmbeddingSize
{
    public const int Dimensions = 1024;
}
