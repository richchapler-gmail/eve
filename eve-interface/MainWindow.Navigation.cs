using maas.Providers;
using maas.Data;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using Windows.ApplicationModel.DataTransfer;
using Azure.Core;
using maas.Azure;
using maas.Diagnostics;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Streams;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace maas;

// The left navigation: which tab is shown and the collapsible groups its tab buttons sit in.
public sealed partial class MainWindow
{
    private AppTab _selectedTab = AppTab.Logs;
    // False until a page is pressed: the opening canvas is blank, so no page's line is on the status bar and no hidden page refreshes itself.
    private bool _pageShown;
    // Each side bar entry whose pages are tabs reopens the tab last shown under it.
    private AppTab _lastConfigureTab = AppTab.ConfigureModels;
    private AppTab _lastOperationalTab = AppTab.Transcripts;
    private AppTab _lastMetadataTab = AppTab.Words;

    // One selected tab, one pass over one table; adding a tab is a row here and a member on AppTab.
    private void ShowTab(AppTab tab)
    {
        _selectedTab = tab;
        _pageShown = true;

        var visuals = TabVisuals();
        var shownPanel = visuals.First(visual => visual.Tab == tab).Panel;
        foreach (var visual in visuals)
        {
            bool isSelected = visual.Tab == tab;

            visual.Panel.Visibility = ReferenceEquals(visual.Panel, shownPanel) ? Visibility.Visible : Visibility.Collapsed;
            // A child sits on its parent's white box, so its resting text is dark; a top-level entry sits on the dark bar.
            bool isChild = AppTabDisplay.NavGroupOf(visual.Tab) is not null;
            bool drawnSelected = isSelected;
            visual.Text.Foreground = drawnSelected ? new SolidColorBrush(Colors.White)
                : StyleBrushes.Named(isChild ? "NavChildTextBrush" : "NavTextBrush");
            visual.Highlight.Background = new SolidColorBrush(drawnSelected ? Color.FromArgb(0xFF, 0x1F, 0x44, 0x66) : Colors.Transparent);
        }

        // The canvas's top bar heads Evaluation and the pages beneath it and no other, not the benchmarks Test also holds: the evaluation at its left,
        // and at its right Evaluation's buttons, or Run's run, or Conversation's question.
        bool evaluationsPage = tab is AppTab.Evaluations or AppTab.History or AppTab.Run or AppTab.Conversation;
        // A level's pages share one side bar entry, drawn selected on any of them, and the tab bar across the canvas that chooses between them.
        string? level = AppTabDisplay.NavSubgroupOf(tab);
        if (level == AppTabDisplay.ConfigureSubgroup)
            _lastConfigureTab = tab;
        else if (level == AppTabDisplay.OperationalSubgroup)
            _lastOperationalTab = tab;
        else if (level == AppTabDisplay.MetadataSubgroup)
            _lastMetadataTab = tab;
        foreach (var (name, bar, text, highlight) in LevelVisuals())
        {
            bool shown = level == name;
            bar.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            text.Foreground = shown ? new SolidColorBrush(Colors.White) : StyleBrushes.Named("NavChildTextBrush");
            highlight.Background = new SolidColorBrush(shown ? Color.FromArgb(0xFF, 0x1F, 0x44, 0x66) : Colors.Transparent);
        }
        EvaluationBreadcrumbBar.Visibility = evaluationsPage ? Visibility.Visible : Visibility.Collapsed;
        bool evaluationPage = tab is AppTab.Evaluations or AppTab.History;
        EvaluationActionsPanel.Visibility = evaluationPage ? Visibility.Visible : Visibility.Collapsed;
        BreadcrumbChoicesPanel.Visibility = evaluationPage ? Visibility.Collapsed : Visibility.Visible;
        // Conversation chooses its question here; Run is a run's, so it has the run box alone.
        var questionBox = tab is AppTab.Run ? Visibility.Collapsed : Visibility.Visible;
        BreadcrumbQuestionChevron.Visibility = questionBox;
        BreadcrumbQuestionComboBox.Visibility = questionBox;
        // Every run of an evaluation asks the same questions, so Conversation needs no run chosen.
        BreadcrumbRunComboBox.Visibility = tab == AppTab.Conversation ? Visibility.Collapsed : Visibility.Visible;

        // A child that is shown is never hidden inside a collapsed parent, and its group is the one expanded.
        if (NavGroupFor(AppTabDisplay.NavGroupOf(tab)) is { } group)
            ExpandOnlyNavGroup(group);

        // The header's Acting As menu lists every user with a memory, so they are read once for it.
        if (tab is AppTab.Graph or AppTab.Transcripts && _outputsUsers.Count == 0)
            _ = FillOutputsUsersAsync();
        ShowFooterLine();

        // Owned here so every way of leaving the tab stops the timer, since ShowTab is the one thing they all go through.
        // Open rows are kept across a tab round-trip and clear at the session boundary.
        if (tab == AppTab.Transcripts)
            StartTranscriptsAutoRefresh();
        else
            StopTranscriptsAutoRefresh();

        // Logs follows the same rule as Transcripts: auto-refresh runs only while its tab is on screen.
        if (tab == AppTab.Logs)
            StartLogsAutoRefresh();
        else
            StopLogsAutoRefresh();

        // The Evaluations tab's poll follows the same rule: its cards and Compare are read only while the tab is on screen.
        if (tab is AppTab.Evaluations or AppTab.Conversation or AppTab.History or AppTab.Run)
            StartTrialsAutoRefresh();
        else
            StopTrialsAutoRefresh();

        }

    private (Button Header, FrameworkElement Children, TextBlock Glyph)? NavGroupFor(string? name) => name switch
    {
        AppTabDisplay.SystemGroup => (SystemNavGroupButton, SystemNavChildren, SystemNavGroupGlyph),
        AppTabDisplay.EvaluationsGroup => (EvaluationsNavGroupButton, EvaluationsNavChildren, EvaluationsNavGroupGlyph),
        AppTabDisplay.DataGroup => (DataNavGroupButton, DataNavChildren, DataNavGroupGlyph),
        _ => null
    };

    private void NavGroupButton_Click(object sender, RoutedEventArgs e)
    {
        var button = sender as Button;
        var group = ReferenceEquals(button, SystemNavGroupButton) ? NavGroupFor(AppTabDisplay.SystemGroup)
            : ReferenceEquals(button, EvaluationsNavGroupButton) ? NavGroupFor(AppTabDisplay.EvaluationsGroup)
            : NavGroupFor(AppTabDisplay.DataGroup);
        if (group is { } found)
        {
            bool opening = found.Children.Visibility != Visibility.Visible;
            if (opening)
                ExpandOnlyNavGroup(found);
            else
                ShowNavGroup(found, false);
            // Opening Evaluate lands on History, the evaluation's previous runs, which reads the evaluations if nothing has yet.
            if (opening && ReferenceEquals(button, EvaluationsNavGroupButton))
                HistoryTabButton_Click(this, new RoutedEventArgs());
        }
    }

    // One side bar group expanded at a time, so the side bar never stacks two lists.
    private void ExpandOnlyNavGroup((Button Header, FrameworkElement Children, TextBlock Glyph) expanded)
    {
        foreach (string name in new[] { AppTabDisplay.SystemGroup, AppTabDisplay.DataGroup, AppTabDisplay.EvaluationsGroup })
            if (NavGroupFor(name) is { } group)
                ShowNavGroup(group, ReferenceEquals(group.Children, expanded.Children));
    }

    // Each level beneath a group: its tab bar over the canvas and its one side bar entry.
    private (string Name, FrameworkElement Bar, TextBlock Text, Border Highlight)[] LevelVisuals() =>
    [
        (AppTabDisplay.ConfigureSubgroup, ConfigureTabsBar, ConfigureTabTextBlock, ConfigureTabHighlight),
        (AppTabDisplay.OperationalSubgroup, OperationalTabsBar, OperationalTabTextBlock, OperationalTabHighlight),
        (AppTabDisplay.MetadataSubgroup, MetadataTabsBar, MetadataTabTextBlock, MetadataTabHighlight)
    ];

    private void OperationalTab_Click(object sender, RoutedEventArgs e)
    {
        switch (_lastOperationalTab)
        {
            case AppTab.Graph: GraphTabButton_Click(GraphTabButton, e); break;
            case AppTab.Chunks: ChunksTabButton_Click(ChunksTabButton, e); break;
            case AppTab.Cache: CacheTabButton_Click(CacheTabButton, e); break;
            default: TranscriptsTabButton_Click(TranscriptsTabButton, e); break;
        }
    }

    private void MetadataTab_Click(object sender, RoutedEventArgs e)
    {
        switch (_lastMetadataTab)
        {
            case AppTab.Locations: LocationsTabButton_Click(LocationsTabButton, e); break;
            case AppTab.Exclusions: ExclusionsTabButton_Click(ExclusionsTabButton, e); break;
            default: WordsTabButton_Click(WordsTabButton, e); break;
        }
    }

    private void ConfigureTab_Click(object sender, RoutedEventArgs e)
    {
        switch (_lastConfigureTab)
        {
            case AppTab.ConfigureChannels: ConfigureGroupTab_Click(ConfigureChannelsTabButton, e); break;
            case AppTab.EnrichSettings: EnrichSettingsTabButton_Click(EnrichSettingsTabButton, e); break;
            case AppTab.Instructions: InstructionsTabButton_Click(InstructionsTabButton, e); break;
            case AppTab.Deploy: DeployTab_Click(DeployTabButton, e); break;
            default: ConfigureGroupTab_Click(ConfigureModelsTabButton, e); break;
        }
    }


    private static void ShowNavGroup((Button Header, FrameworkElement Children, TextBlock Glyph) group, bool show)
    {
        group.Children.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        group.Glyph.Text = show ? "\uE70E" : "\uE70D";
    }

    private (AppTab Tab, FrameworkElement Panel, TextBlock Text, Border Highlight)[] TabVisuals() =>
    [
        (AppTab.Transcripts, TranscriptsPanel, TranscriptsTabTextBlock, TranscriptsTabHighlight),
        (AppTab.Graph, GraphPanel, GraphTabTextBlock, GraphTabHighlight),
        (AppTab.History, HistoryPanel, HistoryTabTextBlock, HistoryTabHighlight),
        (AppTab.Run, RunPanel, RunTabTextBlock, RunTabHighlight),
        (AppTab.Evaluations, EvaluationsPagePanel, EvaluationsTabTextBlock, EvaluationsTabHighlight),
        (AppTab.Conversation, ConversationPanel, ConversationTabTextBlock, ConversationTabHighlight),
        (AppTab.LongMemEval, LongMemEvalPanel, LongMemEvalTabTextBlock, LongMemEvalTabHighlight),
        (AppTab.Words, WordsPanel, WordsTabTextBlock, WordsTabHighlight),
        (AppTab.Exclusions, ExclusionsPanel, ExclusionsTabTextBlock, ExclusionsTabHighlight),
        (AppTab.Locations, LocationsPanel, LocationsTabTextBlock, LocationsTabHighlight),
        (AppTab.Questions, QuestionsPanel, QuestionsTabTextBlock, QuestionsTabHighlight),
        (AppTab.QuestionSets, QuestionSetsPanel, QuestionSetsTabTextBlock, QuestionSetsTabHighlight),
        (AppTab.EnrichSettings, EnrichSettingsPanel, EnrichSettingsTabTextBlock, EnrichSettingsTabHighlight),
        (AppTab.Instructions, InstructionsPanel, InstructionsTabTextBlock, InstructionsTabHighlight),
        (AppTab.Deploy, DeployPanel, DeployTabTextBlock, DeployTabHighlight),
        (AppTab.Cost, CostPanel, CostTabTextBlock, CostTabHighlight),
        (AppTab.Logs, LogsPanel, LogsTabTextBlock, LogsTabHighlight),
        (AppTab.Cache, CachePanel, CacheTabTextBlock, CacheTabHighlight),
        (AppTab.Chunks, ChunksPanel, ChunksTabTextBlock, ChunksTabHighlight),
        (AppTab.Dashboard, DashboardPanel, DashboardTabTextBlock, DashboardTabHighlight),
        // Configure's three groups share its page, each shown by ShowConfigureGroup.
        (AppTab.ConfigureModels, ConfigurePanel, ConfigureModelsTabTextBlock, ConfigureModelsTabHighlight),
        (AppTab.ConfigureChannels, ConfigurePanel, ConfigureChannelsTabTextBlock, ConfigureChannelsTabHighlight),
        (AppTab.PurgeData, ConfigurePanel, PurgeDataTabTextBlock, PurgeDataTabHighlight)
    ];
}
