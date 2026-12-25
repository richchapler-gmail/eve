using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Data;

namespace maas.Functions;

// get_dictionary_words' and set_dictionary_words' HTTP entry points, on the routes Eve MCP's tools call; anyone's for their own dictionary.
public sealed class DictionaryWordsFunctions
{
    private readonly DictionaryWords _words;
    private readonly FunctionSettings _settings;
    private readonly ILogger<DictionaryWordsFunctions> _log;

    public DictionaryWordsFunctions(DictionaryWords words, FunctionSettings settings, ILogger<DictionaryWordsFunctions> log)
    {
        _words = words;
        _settings = settings;
        _log = log;
    }

    [Function(DictionaryWordsTable.GetFunctionName)]
    public Task<IActionResult> GetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + DictionaryWordsTable.GetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, DictionaryWordsTable.GetFunctionName, _words.GetAsync, context.CancellationToken, adminOnly: false);

    [Function(DictionaryWordsTable.SetFunctionName)]
    public Task<IActionResult> SetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + DictionaryWordsTable.SetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, DictionaryWordsTable.SetFunctionName, _words.SetAsync, context.CancellationToken, adminOnly: false);
}
