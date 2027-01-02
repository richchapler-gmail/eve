using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// Private, run by enrich_prompt: the things somebody just named, by the Tin Node prompt while it is in use, asked as they wait. What it gives takes the place of the
// dictionaries' words for finding nodes, and theirs stand when it is late or fails. decision-tin-node-names-a-prompts-things-alone
public sealed class NameThings(Func<CancellationToken, Task<IReadOnlyList<ModelPrompt>>> prompts, Func<ModelPrompt, string, string, CancellationToken, Task<(string Text, string Error)>> ask, TimeSpan? limit = null)
{
    public delegate Task<Named?> Asker(string prompt, string turnId, CancellationToken cancellationToken);

    // The names, or why there are none; a prompt that names nothing has neither.
    public sealed record Named(IReadOnlyList<string> Names, string Why);

    // Where a turn says why the dictionaries' words stood, which the chat is not told, since its memories were found all the same.
    public const string WhyKey = "thingsWhy";

    // Past this the answer is held up for longer than better names are worth.
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(1.5);

    // Null while no such prompt is in use. One limit holds from the start to the names, and whatever is late is left to finish, so what it cost is still written.
    public async Task<Named?> RunAsync(string prompt, string turnId, CancellationToken cancellationToken)
    {
        string late = "reading the prompt";
        bool over = false;
        async Task<Named?> NameAsync()
        {
            if ((await prompts(cancellationToken).ConfigureAwait(false)).FirstOrDefault() is not { } kept)
                return null;
            // The turn went on without an answer, so none is paid for.
            if (Volatile.Read(ref over))
                return null;
            if (prompt.Length > PromptTrial.MostCharacters)
                return new([], $"{prompt.Length:N0} characters were said, and it is asked about {PromptTrial.MostCharacters:N0} at most");
            late = "it";
            var (text, error) = await ask(kept, turnId, TinNaming.Given(prompt, [], []), cancellationToken).ConfigureAwait(false);
            return error.Length > 0 ? new([], error) : new(TinNaming.Read(text, []).Select(each => each.Name).ToList(), string.Empty);
        }
        try
        {
            return await NameAsync().WaitAsync(limit ?? Limit, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Volatile.Write(ref over, true);
            return new([], $"{late} took longer than {(limit ?? Limit).TotalSeconds:0.##} s");
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new([], ExceptionText.Of(exception));
        }
    }
}
