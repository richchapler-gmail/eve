using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;

namespace maas.Azure;

// Who is signed in, as the header's upper right shows it: the name and photo Microsoft Graph holds for the person.
public sealed record SignedInPerson(string DisplayName, string? Email, byte[]? Photo)
{
    // The name, then the address in brackets, so two people with one name are told apart.
    public string Label => Email is { Length: > 0 } email && !string.Equals(email, DisplayName, StringComparison.OrdinalIgnoreCase)
        ? $"{DisplayName} ({email})"
        : DisplayName;
}

public static class ReadSignedInPerson
{
    private const string GraphScope = "https://graph.microsoft.com/.default";
    private const string MeUri = "https://graph.microsoft.com/v1.0/me?$select=displayName,mail,userPrincipalName";
    private const string PhotoUri = "https://graph.microsoft.com/v1.0/me/photos/48x48/$value";

    // A person with no photo, or a tenant that holds none, still gets their name; the header draws initials in its place.
    public static async Task<SignedInPerson?> RunAsync(TokenCredential credential, HttpMessageInvoker http, string? fallbackName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(http);

        var token = await credential.GetTokenAsync(new TokenRequestContext([GraphScope]), cancellationToken).ConfigureAwait(false);

        string? name = fallbackName;
        string? email = fallbackName;
        using (var me = await SendAsync(http, MeUri, token.Token, cancellationToken).ConfigureAwait(false))
        {
            if (me.IsSuccessStatusCode)
            {
                using var json = JsonDocument.Parse(await me.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                if (Text(json.RootElement, "displayName") is { } displayName)
                    name = displayName;
                // A guest or a tenant without mailboxes has no mail, and the sign-in name is the address it signs in with.
                if ((Text(json.RootElement, "mail") ?? Text(json.RootElement, "userPrincipalName")) is { } address)
                    email = address;
            }
        }

        byte[]? photo = null;
        using (var picture = await SendAsync(http, PhotoUri, token.Token, cancellationToken).ConfigureAwait(false))
        {
            if (picture.IsSuccessStatusCode)
                photo = await picture.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            else if (picture.StatusCode != HttpStatusCode.NotFound)
                picture.EnsureSuccessStatusCode();
        }

        return string.IsNullOrWhiteSpace(name) ? null : new SignedInPerson(name, email, photo is { Length: > 0 } ? photo : null);
    }

    // Each person's name as Graph holds it, keyed by object id, for the user lists; an id Graph does not answer for, such as a trial user's, is left out.
    public static async Task<System.Collections.Generic.IReadOnlyDictionary<string, string>> NamesAsync(TokenCredential credential, HttpMessageInvoker http,
        System.Collections.Generic.IEnumerable<string> objectIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(http);
        var names = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ids = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Where(objectIds, id => Guid.TryParse(id, out _)));
        if (ids.Length == 0)
            return names;

        var token = await credential.GetTokenAsync(new TokenRequestContext([GraphScope]), cancellationToken).ConfigureAwait(false);
        foreach (string id in ids)
        {
            using var response = await SendAsync(http, $"https://graph.microsoft.com/v1.0/users/{id}?$select=displayName,mail,userPrincipalName", token.Token, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                continue;
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            if (Text(json.RootElement, "displayName") is { } displayName)
                names[id] = new SignedInPerson(displayName, Text(json.RootElement, "mail") ?? Text(json.RootElement, "userPrincipalName"), null).Label;
        }
        return names;
    }

    private static string? Text(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;

    private static Task<HttpResponseMessage> SendAsync(HttpMessageInvoker http, string uri, string token, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http.SendAsync(request, cancellationToken);
    }
}
