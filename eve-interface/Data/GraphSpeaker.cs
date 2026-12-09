using System;

namespace maas.Data;

// The speaker key used by Ant Trails readers, dependency-free so the test project can link it.
// See eve-documentation/DECISIONS.md#decision-graph-traversal-reaches-the-speaker-but-never-expands-through-it.
public static class GraphSpeaker
{
    public const string CanonicalKey = "user";
}
