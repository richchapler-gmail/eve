using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// Where a remembered turn came from: the channel, who said it, and, for a test's turn, the trial, case and step that planted it.
// Nodes and Edges carry the turn as TranscriptId, so a node or an edge reaches this by that join: decision-memory-records-which-test-and-user-made-it
public sealed record MemoryOrigin(
    string TurnId,
    string Channel,
    string UserDisplayName,
    string TrialId,
    string EvaluationId,
    int EvaluationVersion,
    int EvaluationStepNumber,
    int Attempt)
{
    public bool IsTest => TrialId.Length > 0;

    // "from evaluation tc-dog-name-session-break v1 trial tr-1a2b step 1, said by eve", or "from windows, said by the
    // owner".
    public string Line()
    {
        string speaker = string.IsNullOrWhiteSpace(UserDisplayName) ? "an unnamed speaker" : UserDisplayName.Trim();

        if (!IsTest)
            return $"from {(string.IsNullOrWhiteSpace(Channel) ? "an unrecorded channel" : Channel.Trim())}, said by {speaker}";

        string attempt = Attempt > 1 ? $" attempt {Attempt.ToString(CultureInfo.InvariantCulture)}" : string.Empty;
        return $"from evaluation {EvaluationId} v{EvaluationVersion.ToString(CultureInfo.InvariantCulture)} trial {TrialId} step {EvaluationStepNumber.ToString(CultureInfo.InvariantCulture)}{attempt}, said by {speaker}";
    }
}

public static class MemoryOriginReader
{
    private const string OriginProjection =
        "| project TurnId = TranscriptId, Channel = tostring(Payload.Channel), UserDisplayName = tostring(Payload.UserDisplayName), " +
        "TrialId = tostring(Payload.Test.TrialId), EvaluationId = tostring(Payload.Test.EvaluationId), EvaluationVersion = toint(Payload.Test.EvaluationVersion), " +
        "EvaluationStepNumber = toint(Payload.Test.StepNumber), Attempt = toint(Payload.Test.Attempt)";

    // The origin of every turn that put this noun in Nodes.
    public static string ForNodeQuery(string nodeId, IReadOnlyDictionary<string, string>? joined = null, string nodesTable = EveTables.Nodes, string transcriptsTable = EveTables.Transcripts)
        => $@"let turnIds = {nodesTable}
| where NodeId in ({GraphUserScope.Words(nodeId, joined)})
| distinct TurnId = TranscriptId;
{transcriptsTable}
| where Role == ""Exchange"" and TranscriptId in (turnIds)
{OriginProjection}
| order by TurnId asc";

    // The origin of every turn that walked this edge in Edges.
    public static string ForEdgeQuery(string sourceId, string targetId, IReadOnlyDictionary<string, string>? joined = null, string edgesTable = EveTables.Edges, string transcriptsTable = EveTables.Transcripts)
        => $@"let turnIds = {edgesTable}
| where SourceId in ({GraphUserScope.Words(sourceId, joined)}) and TargetId in ({GraphUserScope.Words(targetId, joined)})
| distinct TurnId = TranscriptId;
{transcriptsTable}
| where Role == ""Exchange"" and TranscriptId in (turnIds)
{OriginProjection}
| order by TurnId asc";

    public static IReadOnlyList<MemoryOrigin> Read(IReadOnlyList<KustoRow> rows)
        => rows.Select(row => new MemoryOrigin(
            row.Text("TurnId") ?? string.Empty,
            row.Text("Channel") ?? string.Empty,
            row.Text("UserDisplayName") ?? string.Empty,
            row.Text("TrialId") ?? string.Empty,
            row.Text("EvaluationId") ?? string.Empty,
            row.Int("EvaluationVersion"),
            row.Int("EvaluationStepNumber"),
            row.Int("Attempt"))).ToArray();

    // The Graph tab's detail with an Origin row under each TurnId row whose origin was read.
    public static GraphNodeDetail WithOrigins(GraphNodeDetail detail, IReadOnlyList<MemoryOrigin> origins)
    {
        ArgumentNullException.ThrowIfNull(detail);
        var byTurn = (origins ?? []).GroupBy(origin => origin.TurnId, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var rows = new List<GraphNodeDetailRow>();

        foreach (var row in detail.Rows)
        {
            rows.Add(row);
            if (row.Label == "TranscriptId" && byTurn.TryGetValue(row.Text, out var origin))
                rows.Add(new GraphNodeDetailRow("Origin", origin.Line()));
        }

        return detail with { Rows = rows };
    }
}
