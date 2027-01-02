using System;
using System.Collections.Generic;

namespace maas.Data;

// One prompt eve sends to a model, whole in one place: its name, the one line that says what it does, the job whose size it runs on, and its words.
// It stands wherever its words are wanted, so what is shown is what is sent. decision-a-prompt-says-what-it-does-in-one-line
public sealed record ModelPrompt(string Name, string Does, ModelJob Job, string Words)
{
    // The name it was first given, which its rows, its effects and its cost are kept by; a new Name is a new thing shown and changes no key.
    public string Key { get; init; } = Name;

    // What else it is asked for in the same call, a line each; a prompt with one here does more than one job.
    public IReadOnlyList<string> Also { get; init; } = [];

    // The names the code reads its reply by; words that no longer ask for one would have every reply thrown away.
    public IReadOnlyList<string> Needs { get; init; } = [];

    // The words its reply is read by, each whole, such as the kinds a line may open with.
    public IReadOnlyList<string> NeedsWords { get; init; } = [];

    // What a change to its words also does, said on the page before one is saved; empty when it does nothing more.
    public string BeforeSaving { get; init; } = string.Empty;

    // One nothing runs while its job is paused, so the page leaves it out.
    public bool Paused { get; init; }

    // What does its work while it is switched off, in a word or two; empty when nothing does.
    public string Meanwhile { get; init; } = string.Empty;

    // The Caller its calls are recorded under in Costs; empty when the model it runs on is not eve's to choose.
    public string Caller { get; init; } = string.Empty;

    // The version these words are, null for the words in the code.
    public int? Version { get; init; }

    // Where it stands among its tier's prompts, lowest first, as the Prompts table has it; 0 for one that has no place there.
    public int Place { get; init; }

    // Which of the memories so far it is handed, such as every one or those refused alone; its tier says which there are.
    public string Reads { get; init; } = PromptTable.EveryMemory;

    // What the code adds beneath the words as they are sent: what the prompt is handed and the one shape its reply is read by, so nobody has to keep it right in the words.
    public string Adds { get; init; } = string.Empty;

    // The tier whose types of node it is told, empty for a prompt that names none.
    public string TypesFor { get; init; } = string.Empty;

    // The words as a model is sent them.
    public string Sent => Adds.Length == 0 ? Words : Words + "\n\n" + Adds;

    // Where the person's name goes; the words are kept and shown with this in its place.
    public const string Person = "[the person's name]";

    // The prompt as it is sent for one person.
    public ModelPrompt For(string person) => this with { Words = Words.Replace(Person, person, StringComparison.Ordinal), Adds = Adds.Replace(Person, person, StringComparison.Ordinal) };

    // One whose words open with the line that says what it does, and the name it was first given where it has been called something else since.
    public static ModelPrompt Opening(string name, string does, ModelJob job, string rest, string? key = null) => new(name, does, job, does + "\n" + rest) { Key = key ?? name };

    public static implicit operator string(ModelPrompt prompt) => prompt.Sent;

    public override string ToString() => Sent;
}
