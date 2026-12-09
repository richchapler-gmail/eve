using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas;

// The instructions in force, on Enrich's Instructions page: a card each, packed into every prompt; a save or a Delete is a new version, a Delete
// stored as Retired.
// eve-documentation/DECISIONS.md#decision-instructions-are-packed-into-every-prompt
public sealed partial class MainWindow
{
    private readonly ObservableCollection<InstructionCardView> _instructions = new();
    private bool _instructionsControlsReady;
    private bool _instructionsBusy;

    // Enrich's Instructions page.
    private async void InstructionsTabButton_Click(object sender, RoutedEventArgs e)
    {
        PrepareInstructionsControls();
        await TabOpenWork.ShowThenRunAsync(
            () => ShowTab(AppTab.Instructions),
            () => RunFooterActivityAsync("Enrich", "Reading the instructions in force", () => RefreshInstructionsAsync()));
    }

    private void PrepareInstructionsControls()
    {
        if (_instructionsControlsReady)
            return;

        InstructionsItemsControl.ItemsSource = _instructions;
        _instructionsControlsReady = true;
    }

    // The line under the editor, shown only when it has something to say.
    private void ShowInstructionsStatus(string text)
    {
        InstructionsStatusTextBlock.Text = text;
        InstructionsStatusTextBlock.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task RefreshInstructionsAsync()
    {
        string? waitLine = PageWaitLine("Instructions", _graphStore is not null, () => RefreshInstructionsAsync(),
            "Instructions are not configured: no Data Explorer query URI is recorded or found live. Deploy Azure Data Explorer from the Deploy page.", out string statusLine);
        if (waitLine is not null || _graphStore is null)
        {
            ShowInstructionsStatus(statusLine);
            return;
        }

        try
        {
            var instructions = InstructionTable.Read(KustoTable.Read(await _graphStore.QueryAsync(InstructionTable.ActiveQuery, CancellationToken.None).ConfigureAwait(true)));
            _instructions.Clear();
            foreach (var instruction in instructions)
                _instructions.Add(new InstructionCardView(instruction));

            // The cards say what is in force, so the line speaks only when there are none.
            ShowInstructionsStatus(instructions.Count == 0 ? "No instruction is in force." : string.Empty);
        }
        catch (Exception ex)
        {
            string? reason = ReadFailureLine("Instructions", ex, () => RefreshInstructionsAsync());
            ShowInstructionsStatus(reason is null ? string.Empty : "Unable to read the instructions from Data Explorer. " + reason);
            if (reason is not null)
                ReportFooterActivityFailure("Unable to read the instructions from Data Explorer. " + reason);
        }
    }

    private async void AddInstructionButton_Click(object sender, RoutedEventArgs e)
    {
        string text = NewInstructionTextBox.Text.Trim();
        if (text.Length == 0)
        {
            ShowInstructionsStatus("Write the instruction first; an empty one is not saved.");
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (await SaveInstructionAsync(InstructionTable.NewId(text, now), text, retired: false, "Adding an instruction."))
            NewInstructionTextBox.Text = string.Empty;
    }

    private void EditInstructionButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: InstructionCardView card })
            card.BeginEdit();
    }

    private void CancelInstructionButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: InstructionCardView card })
            card.EndEdit();
    }

    private async void SaveInstructionButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InstructionCardView card })
            return;

        string text = card.EditText.Trim();
        if (text.Length == 0)
        {
            ShowInstructionsStatus("An instruction cannot be saved empty; Delete takes it out of force.");
            return;
        }

        if (text == card.Text)
        {
            card.EndEdit();
            return;
        }

        await SaveInstructionAsync(card.Id, text, retired: false, "Saving a new version of an instruction.");
    }

    private async void DeleteInstructionButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: InstructionCardView card })
            await SaveInstructionAsync(card.Id, card.Text, retired: true, "Deleting an instruction.");
    }

    // Every change is a new version one above the highest saved, read just before the write, so two windows never write the same version.
    private async Task<bool> SaveInstructionAsync(string id, string text, bool retired, string activity)
    {
        if (_graphStore is null || _instructionsBusy)
            return false;

        _instructionsBusy = true;
        bool saved = false;
        try
        {
            await RunFooterActivityAsync("Instructions", activity, async () =>
            {
                string highest = await _graphStore.QueryAsync(InstructionTable.HighestVersionQuery(id), CancellationToken.None).ConfigureAwait(true);
                int version = InstructionTable.ReadHighestVersion(KustoTable.Read(highest)) + 1;
                await _graphStore.ExecuteCommandAsync(
                    InstructionTable.AppendCommand(new Instruction(id, version, DateTimeOffset.UtcNow, SignedInAuthor(), text, retired)),
                    CancellationToken.None).ConfigureAwait(true);
                saved = true;
                await RefreshInstructionsAsync();
            });
        }
        catch (Exception ex)
        {
            ShowInstructionsStatus("The instruction was not saved: " + ex.Message);
        }
        finally
        {
            _instructionsBusy = false;
        }

        return saved;
    }
}

// One instruction's card: its words, and when editing, a box holding the words being changed.
public sealed class InstructionCardView(Instruction instruction) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id { get; } = instruction.Id;

    public string Text { get; } = instruction.Text;

    // Who saved it and when; the version is the store's, not shown.
    public string Footer { get; } = $"Saved {DisplayClock.Format(instruction.SavedAt, "yyyy-MM-dd HH:mm")} by {(instruction.SavedBy.Length > 0 ? instruction.SavedBy : "unknown")}";

    public string EditText { get; set; } = instruction.Text;

    public bool IsEditing { get; private set; }

    public Visibility ReadVisibility => IsEditing ? Visibility.Collapsed : Visibility.Visible;

    public Visibility EditVisibility => IsEditing ? Visibility.Visible : Visibility.Collapsed;

    public void BeginEdit()
    {
        EditText = Text;
        IsEditing = true;
        Raise();
    }

    public void EndEdit()
    {
        IsEditing = false;
        Raise();
    }

    private void Raise()
    {
        foreach (string name in new[] { nameof(IsEditing), nameof(ReadVisibility), nameof(EditVisibility), nameof(EditText) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
