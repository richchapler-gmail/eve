using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// The common Type every benchmark's question is given beside its own category, so a question set can draw by Type across benchmarks. The five are
// LongMemEval's five memory abilities, the field's most cited list.
// eve-documentation/DECISIONS.md#decision-every-benchmark-shares-one-questions-table-and-one-conversations-table
public static class BenchmarkTypes
{
    public const string InformationExtraction = "information extraction";
    public const string MultiSessionReasoning = "multi-session reasoning";
    public const string TemporalReasoning = "temporal reasoning";
    public const string KnowledgeUpdate = "knowledge update";
    public const string Abstention = "abstention";

    public static IReadOnlyList<string> All { get; } = [InformationExtraction, MultiSessionReasoning, TemporalReasoning, KnowledgeUpdate, Abstention];

    // LongMemEval's six question types onto its five abilities, as its paper groups them; an abstention question is abstention whatever its type.
    public static IReadOnlyDictionary<string, string> LongMemEval { get; } = new Dictionary<string, string>
    {
        ["single-session-user"] = InformationExtraction,
        ["single-session-assistant"] = InformationExtraction,
        ["single-session-preference"] = InformationExtraction,
        ["multi-session"] = MultiSessionReasoning,
        ["temporal-reasoning"] = TemporalReasoning,
        ["knowledge-update"] = KnowledgeUpdate
    };

    // LoCoMo's four answered categories; open-domain, which asks for common sense or world knowledge, fits none of the five and keeps its name.
    public static IReadOnlyDictionary<string, string> LoCoMo { get; } = new Dictionary<string, string>
    {
        ["single-hop"] = InformationExtraction,
        ["multi-hop"] = MultiSessionReasoning,
        ["temporal"] = TemporalReasoning
    };

    // MemoryAgentBench's four competencies; test-time learning and long-range understanding fit none of the five and keep their names.
    public static IReadOnlyDictionary<string, string> MemoryAgentBench { get; } = new Dictionary<string, string>
    {
        ["accurate-retrieval"] = InformationExtraction,
        ["conflict-resolution"] = KnowledgeUpdate
    };

    // PerLTQA's four memories; each question asks one fact of one memory, so all four are information extraction.
    public static IReadOnlyDictionary<string, string> PerLTQA { get; } = new Dictionary<string, string>
    {
        ["profile"] = InformationExtraction,
        ["social-relationship"] = InformationExtraction,
        ["event"] = InformationExtraction,
        ["dialogue"] = InformationExtraction
    };

    // BEAM's ten abilities; five are LongMemEval's own, and contradiction resolution, event ordering, instruction and preference following and
    // summarization keep their names.
    public static IReadOnlyDictionary<string, string> BEAM { get; } = new Dictionary<string, string>
    {
        ["information-extraction"] = InformationExtraction,
        ["multi-session-reasoning"] = MultiSessionReasoning,
        ["knowledge-update"] = KnowledgeUpdate,
        ["temporal-reasoning"] = TemporalReasoning,
        ["abstention"] = Abstention
    };

    public static IReadOnlyDictionary<string, string> For(string benchmark) => benchmark switch
    {
        "BEAM" => BEAM,
        "LoCoMo" => LoCoMo,
        "MemoryAgentBench" => MemoryAgentBench,
        "PerLTQA" => PerLTQA,
        _ => LongMemEval
    };

    public static string Of(IReadOnlyDictionary<string, string> map, string category, bool isAbstention)
        => isAbstention ? Abstention : map.TryGetValue(category, out string? type) ? type : category;

    // The same mapping as a KQL expression over the named columns, for an import that builds the Type in Data Explorer.
    public static string KqlCase(IReadOnlyDictionary<string, string> map, string categoryColumn, string abstentionColumn)
        => $"case({abstentionColumn}, {KustoText.Quote(Abstention)}, "
           + string.Join(", ", map.Select(pair => $"{categoryColumn} == {KustoText.Quote(pair.Key)}, {KustoText.Quote(pair.Value)}"))
           + $", {categoryColumn})";
}
