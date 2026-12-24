using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Extensions.Abstractions;
using maas.Data;

namespace maas.Functions;

// MCP tool: get_functions, every function eve has: the function app's read from its own code and Data Explorer's from the cluster.
public sealed class GetFunctions
{
    private readonly Func<string, CancellationToken, Task<string>> _command;

    public GetFunctions(Func<string, CancellationToken, Task<string>> command) => _command = command;

    public async Task<JsonNode?> GetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var app = InAssembly(typeof(GetFunctions).Assembly);
        try
        {
            return FunctionList.Answer(app, KustoTable.Read(await _command(FunctionList.DataExplorerCommand, cancellationToken).ConfigureAwait(false)));
        }
        catch (InvalidOperationException exception)
        {
            return FunctionList.Answer(app, [], exception.Message);
        }
    }

    // A function is any method the host would run. An MCP tool's words are its tool's and are not written twice, so only one offered on no tool
    // carries a Description.
    public static IReadOnlyList<AppFunction> InAssembly(Assembly assembly)
        => assembly.GetTypes().SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
            .Select(method => (Method: method, Function: method.GetCustomAttribute<FunctionAttribute>()))
            .Where(each => each.Function is not null)
            .Select(each => new AppFunction(each.Function!.Name, CalledBy(each.Method), each.Method.GetCustomAttribute<DescriptionAttribute>()?.Description ?? string.Empty))
            .ToArray();

    private static string CalledBy(MethodInfo method)
        => method.GetParameters().SelectMany(parameter => parameter.GetCustomAttributes<TriggerBindingAttribute>()).FirstOrDefault() switch
        {
            HttpTriggerAttribute => "HTTP",
            EventHubTriggerAttribute => "Event Hub",
            { } trigger => trigger.GetType().Name.Replace("TriggerAttribute", string.Empty, StringComparison.Ordinal),
            null => string.Empty
        };
}
