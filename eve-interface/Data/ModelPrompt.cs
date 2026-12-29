using System;
using System.Collections.Generic;

namespace maas.Data;

// One prompt eve sends to a model, whole in one place: its name, the one line that says what it does, the job whose size it runs on, and its words.
// It stands wherever its words are wanted, so what is shown is what is sent. decision-a-prompt-says-what-it-does-in-one-line
public sealed record ModelPrompt(string Name, string Does, ModelJob Job, string Words)
{
    // What else it is asked for in the same call, a line each; a prompt with one here does more than one job.
    public IReadOnlyList<string> Also { get; init; } = [];

    // The names the code reads its reply by; words that no longer ask for one would have every reply thrown away.
    public IReadOnlyList<string> Needs { get; init; } = [];

    // Where the person's name goes; the words are kept and shown with this in its place.
    public const string Person = "[the person's name]";

    // The prompt as it is sent for one person.
    public ModelPrompt For(string person) => this with { Words = Words.Replace(Person, person, StringComparison.Ordinal) };

    // One whose words open with the line that says what it does.
    public static ModelPrompt Opening(string name, string does, ModelJob job, string rest) => new(name, does, job, does + "\n" + rest);

    public static implicit operator string(ModelPrompt prompt) => prompt.Words;

    public override string ToString() => Words;
}
