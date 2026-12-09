using System;
using System.Threading.Tasks;
using maas.Data;
using maas.Diagnostics;

namespace maas.Providers;

// An adapter onto fnGenerate, the one model door: it holds no prompt and chooses no model. fnGenerate is stateless, so
// the IAiProvider members return stateless answers rather than throw.
public sealed class GenerateTextCompleter : IAiProvider, ITextCompleter
{
    private readonly GenerateClient _processor;
    private readonly string _caller;
    private readonly AppLog? _log;

    public GenerateTextCompleter(GenerateClient processor, string modelId, string caller, AppLog? log = null)
    {
        _processor = processor ?? throw new ArgumentNullException(nameof(processor));

        if (string.IsNullOrWhiteSpace(modelId))
            throw new ArgumentException("A model is required; fnGenerate has no default.", nameof(modelId));

        if (string.IsNullOrWhiteSpace(caller))
            throw new ArgumentException("A caller is required; it is the Costs row's name for this call.", nameof(caller));

        ModelId = modelId;
        _caller = caller;
        _log = log;
    }

    public string ModelId { get; }

    public string TargetUri => _processor.InvokeUri;

    // The whole input travels as the prompt, because splitting it would be this adapter deciding something about
    // a prompt it did not write.
    public async Task<string> CompleteAsync(string input, string callLabel, TokenLedger? ledger = null)
    {
        var result = await _processor.GenerateAsync(
            prompt: input ?? string.Empty,
            interpretation: string.Empty,
            context: string.Empty,
            model: ModelId,
            caller: _caller,
            ledger: ledger).ConfigureAwait(false);

        if (result.Ok)
            return result.Response ?? string.Empty;

        // The callers of this seam both run after the person has their answer and both degrade to finding
        // nothing. They can only do that if the failure arrives as an exception with the reason in it.
        string reason = result.Failure?.ToString() ?? "process returned no response and no failure";
        _log?.Error($"{callLabel} failed at fnGenerate: {reason}");

        throw new GenerateException($"{callLabel} failed at fnGenerate: {reason}");
    }

    // Stateless, so there is no conversation to measure, to continue or to reset.

    public string? LastResponseId => null;

    public string? LastPreviousResponseId => null;

    public void ResetConversation()
    {
    }

    public ConversationThread CreateThread() => new();

    public Task<string> SendPromptAsync(string prompt, TokenLedger? ledger = null)
        => CompleteAsync(prompt, _caller, ledger);

    // A thread is accepted and recorded so a caller that holds one is not silently given a different
    // shape of answer, but nothing is carried between calls: fnGenerate is one call with no memory of the last.
    public async Task<string> SendPromptAsync(ConversationThread thread, string prompt, TokenLedger? ledger = null)
    {
        string response = await CompleteAsync(prompt, _caller, ledger).ConfigureAwait(false);
        thread?.Record(prompt, response, null);
        return response;
    }
}
