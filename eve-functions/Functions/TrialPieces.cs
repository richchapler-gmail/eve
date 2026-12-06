using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using eve.Data;

namespace eve.Functions;

// The pieces a trial's steps call, one delegate each, so each is its own class, testable alone and callable from another host;
// inputs and results are records, so a piece can be moved behind a serialized boundary without changing its shape.
// eve-documentation/DECISIONS.md#decision-run-evaluation-orchestrates-pieces-that-know-no-trial-tables
public sealed record TrialPieces(
    Func<CancellationToken, Task<TrialFingerprint>> ReadFingerprint,
    Func<string, CancellationToken, Task<PurgeOutcome>> PurgeMemory,
    Func<LoadHistoryRequest, CancellationToken, Task<HistoryLoaded>> LoadHistory,
    Func<BenchmarkQuestionRequest, CancellationToken, Task<BenchmarkQuestionRead>> ReadBenchmarkQuestion,
    Func<string, CancellationToken, Task<bool>> CheckRecorded,
    Func<CancellationToken, Task<string?>> ReadLastTrialTurn,
    Func<TurnArguments, CancellationToken, Task<JsonObject>> RunTurn,
    Func<JudgeResponseRequest, CancellationToken, Task<JudgeReply>>? JudgeResponse,
    Func<RunNoteRequest, CancellationToken, Task<JudgeReply>>? WriteRunNote = null,
    Func<CopyQuestionsRequest, CancellationToken, Task<HistoryLoaded>>? CopyBenchmarkQuestions = null)
{
    public static TrialPieces Local(
        ReadFingerprint readFingerprint,
        PurgeMemory purgeMemory,
        LoadHistory loadHistory,
        ReadBenchmarkQuestion readBenchmarkQuestion,
        CheckRecorded checkRecorded,
        Func<TurnArguments, CancellationToken, Task<JsonObject>> runTurn,
        Func<JudgeRequest, string, string, CancellationToken, Task<JudgeReply>>? judge,
        Func<string, string, string, CancellationToken, Task<JudgeReply>>? note = null,
        CopyBenchmarkQuestions? copyBenchmarkQuestions = null)
    {
        ArgumentNullException.ThrowIfNull(readFingerprint);
        ArgumentNullException.ThrowIfNull(purgeMemory);
        ArgumentNullException.ThrowIfNull(loadHistory);
        ArgumentNullException.ThrowIfNull(readBenchmarkQuestion);
        ArgumentNullException.ThrowIfNull(checkRecorded);
        ArgumentNullException.ThrowIfNull(runTurn);

        return new TrialPieces(
            readFingerprint.ReadAsync,
            (trialId, token) => purgeMemory.PurgeAsync(eve.Purge.PurgeWhose.UsersStartingWith(trialId), token),
            (request, token) => loadHistory.LoadAsync(request.Trial, request.Read, request.StepNumber, request.Attempt, request.AlreadyLoaded, request.LastTurnId, token),
            (request, token) => readBenchmarkQuestion.ReadAsync(request.Benchmark, request.QuestionId, token),
            checkRecorded.CheckAsync,
            checkRecorded.LastTrialTurnAsync,
            runTurn,
            judge is null ? null : (request, token) => judge(request.Request, request.Model, request.TurnId, token),
            note is null ? null : (request, token) => note(request.Prompt, request.Model, request.RunId, token),
            copyBenchmarkQuestions is null ? null : (request, token) => copyBenchmarkQuestions.CopyAsync(request.Trial, request.Flavor, request.QuestionId, request.StepNumber, request.Attempt, request.AlreadySent, token));
    }
}

public sealed record CopyQuestionsRequest(TrialRow Trial, string Flavor, string QuestionId, int StepNumber, int Attempt, int AlreadySent);

public sealed record LoadHistoryRequest(TrialRow Trial, BenchmarkQuestion Read, int StepNumber, int Attempt, int AlreadyLoaded, string LastTurnId);

public sealed record BenchmarkQuestionRequest(EvaluationBenchmark? Benchmark, string QuestionId);

// The question read, or null with why it could not be.
public sealed record BenchmarkQuestionRead(BenchmarkQuestion? Question, string Failure);

public sealed record JudgeResponseRequest(JudgeRequest Request, string Model, string TurnId);

public sealed record RunNoteRequest(string Prompt, string Model, string RunId);
