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

    // Null while no such prompt is in use.
    public async Task<Named?> RunAsync(string prompt, string turnId, CancellationToken cancellationToken)
    {
        try
        {
            if ((await prompts(cancellationToken).ConfigureAwait(false)).FirstOrDefault() is not { } kept)
                return null;
            // A late one is left to finish, so what it cost is still written.
            var (text, error) = await ask(kept, turnId, TinNaming.Given(prompt, [], []), cancellationToken).WaitAsync(limit ?? Limit, cancellationToken).ConfigureAwait(false);
            return error.Length > 0 ? new([], error) : new(TinNaming.Read(text, []).Select(each => each.Name).ToList(), string.Empty);
        }
        catch (TimeoutException)
        {
            return new([], $"it took longer than {(limit ?? Limit).TotalSeconds:0.##} s");
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new([], ExceptionText.Of(exception));
        }
    }
}
