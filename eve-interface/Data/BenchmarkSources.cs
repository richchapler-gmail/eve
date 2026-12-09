namespace maas.Data;

// Each benchmark's paper and where its files come from, in the few words a box's heading has room for; the full references are its contests'.
public static class BenchmarkSources
{
    public static string ShortReference(string benchmark) => benchmark switch
    {
        LongMemEvalEvaluation.BenchmarkName => "Wu et al., 2025, ICLR · files from Hugging Face",
        LoCoMoConversion.Benchmark => "Maharana et al., 2024, ACL · files from GitHub",
        MemoryAgentBenchConversion.Benchmark => "Hu, Wang & McAuley, 2025, arXiv · files from Hugging Face",
        PerLTQAConversion.Benchmark => "Du et al., 2024, SIGHAN-10 · files from GitHub",
        BEAMConversion.Benchmark => "Tavakoli et al., 2026, ICLR · files from GitHub",
        _ => string.Empty
    };
}
