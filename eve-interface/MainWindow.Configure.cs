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

// The Configure tab's group bar: which settings group is shown and the buttons that switch between them.
public sealed partial class MainWindow
{
    // Each of Configure's groups is a page in the side bar, opened by the group id its button carries in Tag; reopening one does not reset its choices.
    private async void ConfigureGroupTab_Click(object sender, RoutedEventArgs e)
    {
        string id = sender is FrameworkElement { Tag: string tag } ? tag : ConfigureGroups.Models;
        AppTab tab = id switch { ConfigureGroups.Channels => AppTab.ConfigureChannels, ConfigureGroups.Data => AppTab.PurgeData, _ => AppTab.ConfigureModels };
        await TabOpenWork.ShowThenRunAsync(
            () =>
            {
                ShowTab(tab);
                ShowConfigureGroup(id);
                DescribePurgeScope();
                AppThinkingCheckBox.IsChecked = ConfigureSettings.AppThinking == ModelThinking.On;
            },
            () => RunFooterActivityAsync("Configure", "Reading the users the purge can choose", async () =>
            {
                await LoadPurgeUsersAsync().ConfigureAwait(true);
            }));
    }

    private void AppThinkingCheckBox_Click(object sender, RoutedEventArgs e)
    {
        bool on = AppThinkingCheckBox.IsChecked == true;
        ConfigureSettings.SaveAppThinking(on);
        _log.Info($"Configure: the app's thinking turned {(on ? "on" : "off")}; it travels with the next desktop turn.");
    }

    // The pencil's box opens holding the name in force; Save or Enter keeps it and the header follows at once, a refused name leaving the saved one.
    private void AssistantNameFlyout_Opening(object sender, object e) => AssistantNameTextBox.Text = ConfigureSettings.AssistantName;

    private void AssistantNameSave_Click(object sender, RoutedEventArgs e) => SaveAssistantName();

    private void AssistantNameTextBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
            SaveAssistantName();
    }

    // Kept on this computer so the header shows it at once, and with the person in Data Explorer so every chat they use answers to it.
    private async void SaveAssistantName()
    {
        var result = ConfigureSettings.SaveAssistantName(AssistantNameTextBox.Text);
        AssistantNameFlyout.Hide();
        if (!result.Accepted)
        {
            _log.Warn($"Assistant Name: {result.Reason}");
            return;
        }
        ShowAssistantName();
        var user = CurrentActingUser();
        if (_graphStore is not { } store)
        {
            _log.Warn($"Assistant Name: not kept for {user.DisplayName}, Data Explorer is not ready");
            return;
        }
        try
        {
            await store.ExecuteCommandAsync(
                AssistantNames.AppendCommand(user.RecordedUserId, ConfigureSettings.AssistantName, SignedInAuthor(), DateTimeOffset.UtcNow),
                System.Threading.CancellationToken.None).ConfigureAwait(true);
            _log.Info($"Assistant Name: {user.DisplayName}'s assistant is {ConfigureSettings.AssistantName}");
        }
        catch (Exception exception)
        {
            _log.Warn($"Assistant Name: not kept for {user.DisplayName}, {exception.Message}");
        }
    }

    private void ShowAssistantName() => HeaderTitleTextBlock.Text = ConfigureSettings.AssistantName;

    // The acting person's name read back from Data Explorer, so the header shows what their chats answer to; a failed read keeps this computer's.
    private async System.Threading.Tasks.Task ReadAssistantNameAsync()
    {
        if (_graphStore is not { } store)
            return;
        try
        {
            var rows = KustoTable.Read(await store.QueryAsync(AssistantNames.LatestQuery(CurrentActingUser().RecordedUserId), System.Threading.CancellationToken.None).ConfigureAwait(true));
            ConfigureSettings.SaveAssistantName(AssistantNames.Chosen(rows.Select(row => row.Text("Name") ?? string.Empty)));
            ShowAssistantName();
        }
        catch (Exception)
        {
        }
    }

    // One group is shown and the others are collapsed, rather than one pane being rebuilt, so a half-typed price is still there when a person
    // looks at Models and comes back.
    private void ShowConfigureGroup(string id)
    {
        string opening = ConfigureGroups.Opening(id);

        foreach (var group in ConfigureGroups.All)
        {
            bool chosen = string.Equals(group.Id, opening, StringComparison.Ordinal);

            // Overview has no pane of its own, and FindName refuses an empty name rather than returning nothing.
            string paneName = ConfigurePaneName(group.Id);
            if (paneName.Length > 0 && FindElement<FrameworkElement>(paneName) is { } pane)
                pane.Visibility = chosen ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // The control names follow the group ids rather than the other way round, so adding a group is one
    // entry in ConfigureGroups and one pane, with nothing to wire.
    private static string ConfigurePaneName(string id) => id switch
    {
        ConfigureGroups.Models => "ConfigureModelsPane",
        ConfigureGroups.Channels => "ConfigureChannelsPane",
        ConfigureGroups.Data => "ConfigureDataPane",
        _ => string.Empty,
    };
}
