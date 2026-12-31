using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// Whether Anthropic has a newer model of a kind eve's jobs use than deploy-manifest.json lists, put on eve's queue so it is tried on a test copy and taken up.
// decision-eve-stays-on-the-latest-model-of-each-kind-she-uses
public static class NewModels
{
    public const string FunctionName = "find_new_models";
    // The most one page gives, so the whole list is one call. It names no model to run and costs nothing.
    public const string ListPath = "v1/models?limit=1000";
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public sealed record NewModel(string Family, string Id, string Name, string Released, string InPlaceOf);

    public static async Task<JsonNode?> ListAsync(HttpClient http, string apiKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{GenerateModelCall.AnthropicBaseUri}/{ListPath}");
        request.Headers.TryAddWithoutValidation(GenerateModelCall.ApiKeyHeader, apiKey);
        request.Headers.TryAddWithoutValidation(GenerateModelCall.VersionHeader, GenerateModelCall.AnthropicVersion);
        using var response = await http.SendAsync(request, limit.Token).ConfigureAwait(false);
        string text = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
        return response.IsSuccessStatusCode ? JsonNode.Parse(text) : throw new InvalidOperationException($"Anthropic's list of models answered {(int)response.StatusCode}.");
    }

    // The newest active model of each kind behind a size, where the catalog lacks it. Anthropic lists the newest first and names each one's line.
    // A list with none of a kind is an answer that can't be judged, said aloud rather than read as nothing new.
    public static IReadOnlyList<NewModel> Find(JsonNode? list, ModelCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var listed = (list?["data"] as JsonArray ?? []).OfType<JsonObject>().ToArray();
        var found = new List<NewModel>();
        foreach (string family in catalog.FamilyOfSize.Values.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var newest = listed.FirstOrDefault(each => string.Equals(Text(each, "line"), family, StringComparison.OrdinalIgnoreCase) && Text(each, "lifecycle") is "active")
                ?? throw new InvalidOperationException($"Anthropic's list of models holds no active {family}, so whether a newer one is out is not known.");
            string id = Text(newest, "id");
            if (id.Length == 0)
                throw new InvalidOperationException($"Anthropic's list of models gives its newest {family} no id.");
            // A dated id, claude-haiku-4-5-20251001, is the same model as the plain one the catalog holds.
            if (!catalog.Models.Any(model => id == model.Model || id.StartsWith(model.Model + "-20", StringComparison.Ordinal)))
                found.Add(new NewModel(family, id, Text(newest, "display_name") is { Length: > 0 } name ? name : id, Text(newest, "created_at"), catalog.Newest(family).Model));
        }
        return found;
    }

    // The item eve's next run takes: due today, so it comes ahead of what has no day.
    public static JsonObject Item(NewModel model, DateTimeOffset localNow)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new JsonObject
        {
            ["title"] = $"Memory: {model.Name.Replace("Claude ", string.Empty, StringComparison.Ordinal)} Is Out",
            ["description"] = $"{model.Name} is out, and my jobs that run on {model.Family} move to it once it is tried. You do nothing.\n\nFor the workers:\n"
                + $"- {FunctionName} found {model.Id}, released {model.Released}, on Anthropic's own list. deploy-manifest.json's newest {model.Family} is {model.InPlaceOf}.\n"
                + "- Add it to models there, last of its family, with the four list prices read on Anthropic's pricing page that day and priceRead saying so. A price that can't be read is said here and never guessed. "
                + "The one before it leaves unless judgeModels holds a judge to it. If it costs more than the one it replaces, ask first, since that is what reopens the decision.\n"
                + "- The judge stays where judgeModels holds it.\n"
                + "- The try on a test copy meets the new model. Say in the changelog, in plain words for What's New, which jobs moved to it.\n"
                + "- The rule: decision-eve-stays-on-the-latest-model-of-each-kind-she-uses.",
            ["owner"] = QueueTable.Eve, ["subject"] = "models", ["due"] = localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
    }

    private static string Text(JsonObject from, string name) => JsonKinds.StringOrNull(from[name]) ?? string.Empty;
}
