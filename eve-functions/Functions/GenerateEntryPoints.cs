using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// The four fnGenerate entry points around GenerateModelCall: the key from Key Vault, the Costs row, and the knock and diagnosis.
// Free of the Functions host, so the rotated-key retry and the ledger write are tested with fake transports.
public sealed class GenerateEntryPoints
{

    // The ledger hops are tens of milliseconds; this covers the slowest with room to spare.
    public static readonly TimeSpan LedgerTimeout = TimeSpan.FromSeconds(60);

    public const string NoChargeToRecord = "no measured usage came back, so there is no charge to record";

    private readonly AnthropicKeyCache _keys;
    private readonly HttpClient _anthropicHttp;
    private readonly NonRetryingKustoClient _kusto;
    private readonly Func<IReadOnlyList<byte[]>, CancellationToken, Task> _sendRecords;
    private readonly FunctionSettings _settings;
    private readonly string _anthropicBaseUri;
    private readonly Func<DateTime> _utcNow;
    private readonly Func<string> _newCallId;

    public GenerateEntryPoints(
        AnthropicKeyCache keys,
        HttpClient anthropicHttp,
        NonRetryingKustoClient kusto,
        FunctionSettings settings,
        Func<IReadOnlyList<byte[]>, CancellationToken, Task> sendRecords,
        string anthropicBaseUri = GenerateModelCall.AnthropicBaseUri,
        Func<DateTime>? utcNow = null,
        Func<string>? newCallId = null)
    {
        _keys = keys ?? throw new ArgumentNullException(nameof(keys));
        _anthropicHttp = anthropicHttp ?? throw new ArgumentNullException(nameof(anthropicHttp));
        _kusto = kusto ?? throw new ArgumentNullException(nameof(kusto));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _sendRecords = sendRecords ?? throw new ArgumentNullException(nameof(sendRecords));
        _anthropicBaseUri = anthropicBaseUri;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _newCallId = newCallId ?? (() => Guid.NewGuid().ToString("N"));
    }

    // caller, channel and turnId label the Costs row and change nothing the model is sent.
    public async Task<JsonObject> GenerateAsync(GenerateArguments arguments, CancellationToken cancellationToken)
    {
        var key = await _keys.GetAsync(forceReread: false, cancellationToken).ConfigureAwait(false);
        var result = await GenerateModelCall.GenerateResultAsync(arguments, key.Key, _anthropicHttp, cancellationToken, _anthropicBaseUri)
            .ConfigureAwait(false);

        // A cached key that is refused may have been rotated, so the vault is read once more and the call made once more.
        if (IsAuthenticationFailure(result) && key.SecretCached)
        {
            key = await _keys.GetAsync(forceReread: true, cancellationToken).ConfigureAwait(false);
            result = await GenerateModelCall.GenerateResultAsync(arguments, key.Key, _anthropicHttp, cancellationToken, _anthropicBaseUri)
                .ConfigureAwait(false);
        }

        return await RecordAsync(arguments, key, result, cancellationToken).ConfigureAwait(false);
    }

    // The Costs row and the _meta every fnGenerate answer carries, whole or streamed.
    private async Task<JsonObject> RecordAsync(GenerateArguments arguments, AnthropicKeyRead key, JsonObject result, CancellationToken cancellationToken)
    {
        var usage = GenerateModelCall.UsageToRecord(result);
        result["cost"] = usage is null
            ? new JsonObject { ["written"] = false, ["error"] = NoChargeToRecord }
            : await WriteCostAsync(
                arguments.Caller, arguments.Channel,
                JsonKinds.StringOrNull(result["model"]) is { Length: > 0 } reported ? reported : arguments.Model,
                usage, arguments.TurnId, arguments.TurnIds, cancellationToken).ConfigureAwait(false);

        if (result["_meta"] is not JsonObject meta)
        {
            meta = new JsonObject();
            result["_meta"] = meta;
        }

        meta["secretCached"] = key.SecretCached;
        meta["secretReread"] = key.SecretReread;
        meta["vaultMs"] = key.VaultMs;
        meta["caller"] = arguments.Caller;
        meta["channel"] = arguments.Channel;
        meta["turnId"] = arguments.TurnId;
        return result;
    }

    // GenerateAsync with the text handed to onText as the model writes it; the key, the rotated-key retry and the Costs row are GenerateAsync's.
    // A refused key fails before any text, so the one retry can never repeat words a listener has already heard.
    public async Task<JsonObject> GenerateStreamAsync(GenerateArguments arguments, Func<string, CancellationToken, Task> onText, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onText);
        bool textSent = false;

        async Task Pass(string piece, CancellationToken token)
        {
            textSent = true;
            await onText(piece, token).ConfigureAwait(false);
        }

        var key = await _keys.GetAsync(forceReread: false, cancellationToken).ConfigureAwait(false);
        var result = await GenerateModelCall.StreamResultAsync(arguments, key.Key, _anthropicHttp, Pass, cancellationToken, _anthropicBaseUri)
            .ConfigureAwait(false);

        if (IsAuthenticationFailure(result) && key.SecretCached && !textSent)
        {
            key = await _keys.GetAsync(forceReread: true, cancellationToken).ConfigureAwait(false);
            result = await GenerateModelCall.StreamResultAsync(arguments, key.Key, _anthropicHttp, Pass, cancellationToken, _anthropicBaseUri)
                .ConfigureAwait(false);
        }

        return await RecordAsync(arguments, key, result, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsAuthenticationFailure(JsonObject result)
        => !JsonKinds.IsTruthy(result["ok"])
           && JsonKinds.StringOrNull((result["failure"] as JsonObject)?["kind"]) == GenerateModelCall.Authentication;

    // Best effort, because the money is already spent: a refused row is reported in the result and never fails the call.
    public async Task<JsonObject> WriteCostAsync(
        string? caller, string? channel, string? model, JsonObject usage, string? turnId, IReadOnlyList<string>? turnIds, CancellationToken cancellationToken)
    {
        try
        {
            var row = GenerateModelCall.BuildCostRecord(
                GenerateModelCall.UtcMoment(_utcNow()),
                _newCallId(),
                caller ?? string.Empty,
                channel ?? string.Empty,
                model ?? string.Empty,
                usage,
                turnId,
                turnIds);

            await _sendRecords([SendEvent.Encode(row, SendEvent.CostKind)], cancellationToken).ConfigureAwait(false);
            return new JsonObject { ["written"] = true };
        }
        catch (Exception exception)
        {
            return new JsonObject { ["written"] = false, ["error"] = ExceptionText.Of(exception) };
        }
    }

    // Each hop without spending a model call; the key's length and last four characters, never the key.
    public async Task<JsonObject> DiagnoseKeyAsync(CancellationToken cancellationToken)
    {
        var report = new JsonObject
        {
            ["vaultUrl"] = _settings.KeyVaultUri,
            ["secretName"] = _settings.AnthropicSecretName,
            ["kustoQueryUri"] = _kusto.QueryUri,
            ["kustoDatabase"] = _kusto.Database,
        };

        try
        {
            string secret = await _keys.ReadFromVaultAsync(cancellationToken).ConfigureAwait(false) ?? string.Empty;
            report["secretRead"] = true;
            report["secretLength"] = secret.Length;
            report["secretSuffix"] = secret.Length <= 4 ? secret : secret[^4..];
        }
        catch (Exception exception)
        {
            report["secretRead"] = false;
            report["secretError"] = ExceptionText.Of(exception);
        }

        try
        {
            await _kusto.GetTokenAsync(cancellationToken).ConfigureAwait(false);
            report["kustoToken"] = true;
        }
        catch (Exception exception)
        {
            report["kustoToken"] = ExceptionText.Of(exception);
        }

        return report;
    }

    public static JsonObject Fingerprint() => GenerateModelCall.Fingerprint();
}
