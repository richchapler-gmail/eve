using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Diagnostics;
using maas.Purge;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.Storage;
using Windows.UI;

namespace maas;

// The host half of the Graph view: it owns the read, the state and every human-facing string; the page owns drawing.
// Labels cross into the page as data, never markup: eve-documentation/DECISIONS.md#decision-the-graph-view-receives-data-never-markup.
public sealed partial class MainWindow
{
    private const string GraphVirtualHost = "eve-graph";

    private WebView2? _graphWebView;
    private bool _isGraphWebViewReady;
    private bool _isGraphPageReady;
    private bool _isGraphReading;
    private GraphSnapshot? _graphSnapshot;
    private GraphNodesSnapshot? _graphNodesSnapshot;
    private readonly GraphRenderState _graphRenderState = new();
    private string? _graphLastSnapshotJson;
    private readonly HashSet<string> _graphNodeTypeFilter = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _graphEdgeTypeFilter = new(StringComparer.OrdinalIgnoreCase);

    private async Task OpenGraphAsync()
    {
        if (_outputsUsers.Count == 0)
            _ = FillOutputsUsersAsync();
        // Only on first open, or when the last read found no store, since sign-in may have built one since; re-reading on every
        // tab click would make the graph flicker back to "reading" whenever the user glanced at it.
        if (_graphSnapshot is null or { State: GraphSnapshotState.NotConfigured } && !_isGraphReading)
            await RefreshGraphAsync();
    }

    private async void RefreshGraphButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshGraphAsync();
    }

    // The WebView2 boot and the Kusto query are started together and awaited together, so the tab takes the max rather than the sum and each failure is reported.
    private async Task RefreshGraphAsync()
    {
        if (_isGraphReading)
            return;

        // A cluster that is starting, or a store startup has not built yet, is waited on; only a missing setting reads as not configured.
        if (DataExplorerWaitLine("Graph", _graphStore is not null, RefreshGraphAsync, GraphNotConfiguredLine, out var readiness) is { } waitLine)
        {
            // A wait is the footer's to say; only what will not come without a sign-in or a deploy is said over the graph.
            if (DataExplorerReadiness.IsWaiting(readiness))
                HideGraphOverlay();
            else
                ShowGraphOverlay("No graph store", waitLine);
            GraphStatusTextBlock.Text = readiness switch
            {
                DataExplorerViewState.NotConfigured => "Not configured.",
                DataExplorerViewState.SignInNeeded => "Not signed in.",
                _ => string.Empty
            };
            return;
        }

        _isGraphReading = true;
        RefreshGraphButton.IsEnabled = false;
        int reading = BeginFooterActivity("Reading the current nodes and edges");
        HideGraphOverlay();
        GraphStatusTextBlock.Text = string.Empty;

        try
        {
            var renderTask = EnsureGraphWebViewAsync();
            var nodesTask = ReadGraphSnapshotAsync();
            var trailsTask = ReadGraphEdgesSnapshotAsync();

            await Task.WhenAll(renderTask, nodesTask, trailsTask);

            var nodes = await nodesTask;
            var trails = await trailsTask;

            // A failed read is described once here, so a stopped cluster is handed to Prepare and the whole exception reaches only the log.
            if (nodes.Failure is { } nodesFailure)
                nodes = GraphNodesSnapshot.Failed(DescribeReadFailure("Graph", nodesFailure, RefreshGraphAsync));
            else if (trails.Failure is { } trailsFailure)
                trails = GraphEdgesSnapshot.Failed(DescribeReadFailure("Graph", trailsFailure, RefreshGraphAsync));

            var snapshot = nodes.State is GraphSnapshotState.NotConfigured or GraphSnapshotState.Failed
                ? nodes.ToGraphSnapshot()
                : trails.State == GraphSnapshotState.Failed
                    ? GraphSnapshot.Failed(trails.Reason ?? "The edges query did not complete.")
                    : nodes.ToGraphSnapshot(trails);
            bool canRender = await renderTask;
            _graphNodesSnapshot = nodes;
            _graphSnapshot = snapshot;

            RenderGraph(snapshot, canRender);
        }
        catch (Exception ex)
        {
            string reason = DescribeReadFailure("Graph", ex, RefreshGraphAsync);
            ReportFooterActivityFailure("Graph refresh failed: " + reason);
            ShowGraphOverlay("Could not show the graph", reason);
            GraphStatusTextBlock.Text = "Failed.";
        }
        finally
        {
            CompleteFooterActivity(reading);
            _isGraphReading = false;
            RefreshGraphButton.IsEnabled = true;
        }
    }

    private const string GraphNotConfiguredLine =
        "No Data Explorer store is configured. Deploy Azure Data Explorer and the nodes table from the Deploy page, then reconnect.";

    // Task.Run keeps token acquisition and KQL response parsing away from the UI thread.
    private Task<GraphNodesSnapshot> ReadGraphSnapshotAsync()
    {
        var store = _graphStore;

        if (store is null)
        {
            return Task.FromResult(GraphNodesSnapshot.NotConfigured(GraphNotConfiguredLine));
        }

        var reader = CreateGraphNodesReader(store);
        return Task.Run(() => reader.ReadSnapshotAsync());
    }

    private GraphNodesReader CreateGraphNodesReader(KustoStore store) =>
        new(store.QueryAsync, EveTables.NodeFirstAndLastSeen, EveTables.Nodes, GetTranscriptsTableName(), OutputsUserIds());

    private Task<GraphEdgesSnapshot> ReadGraphEdgesSnapshotAsync()
    {
        var store = _graphStore;
        if (store is null)
            return Task.FromResult(GraphEdgesSnapshot.Failed("No Data Explorer store is configured."));

        var reader = CreateGraphTrailsReader(store);
        return Task.Run(() => reader.ReadSnapshotAsync());
    }

    private GraphTrailsReader CreateGraphTrailsReader(KustoStore store) =>
        new(store.QueryAsync, EveTables.Edges, GetTranscriptsTableName(), OutputsUserIds());

    // Each person sees their own memory: Transcript and Graph read whose memory the next turn reads, the Acting As choice in the header.
    private IReadOnlyList<string>? OutputsUserIds()
    {
        string acting = CurrentActingUser().UserId;
        return acting.Length > 0 ? [acting] : null;
    }

    private IReadOnlyList<PurgeUser> _outputsUsers = [];
    private IReadOnlyDictionary<string, TrialUserOrigin> _outputsOrigins = new Dictionary<string, TrialUserOrigin>();
    private bool _outputsUsersFilling;

    // Every user with a memory and each run's trial users, read once for the header's Acting As menu.
    private async Task FillOutputsUsersAsync()
    {
        if (_graphStore is null || _outputsUsersFilling)
            return;
        _outputsUsersFilling = true;
        try
        {
            _outputsUsers = await NamePeopleAsync(PurgeUser.Read(KustoTable.Read(await _graphStore.QueryAsync(PurgeRecordedData.UsersQuery, CancellationToken.None).ConfigureAwait(true))));
            _outputsOrigins = TrialUserNames.ReadOrigins(KustoTable.Read(await _graphStore.QueryAsync(TrialUserNames.OriginsQuery, CancellationToken.None).ConfigureAwait(true)));
        }
        catch (Exception ex)
        {
            _log.Warn("The users with a memory could not be read: " + ex.Message);
        }
        finally
        {
            _outputsUsersFilling = false;
        }
    }

    private async Task RefreshOutputsPageAsync()
    {
        if (_selectedTab == AppTab.Transcripts)
        {
            _transcriptsSkip = 0;
            await RefreshTranscriptsAsync();
        }
        else
            await RefreshGraphAsync();
    }

    private static string FormatGraphStatus(GraphSnapshot snapshot) =>
        GraphTrailStatus.Format(snapshot.Nodes.Count, snapshot.Relationships, snapshot.SelfWalks, snapshot.ReadAt);

    private void RenderGraph(GraphSnapshot snapshot, bool canRender)
    {
        BuildGraphFilters(snapshot);
        ClearGraphDetail(string.Empty);

        if (snapshot.State == GraphSnapshotState.NotConfigured)
        {
            ShowGraphOverlay("No graph store", snapshot.Reason ?? "The graph store is not configured.");
            GraphStatusTextBlock.Text = "Not configured.";
            return;
        }

        if (snapshot.State == GraphSnapshotState.Failed)
        {
            string reason = snapshot.Reason ?? "The nodes query did not complete.";
            _log.Error("Graph refresh failed: " + reason);
            ReportFooterActivityFailure("Graph refresh failed: " + reason);
            ShowGraphOverlay("The read failed", reason);
            GraphStatusTextBlock.Text = "Read failed.";
            return;
        }

        if (snapshot.State == GraphSnapshotState.Empty)
        {
            // Said as an answer, not as a fault. A fresh deployment legitimately has nothing in it,
            // and telling the user it broke would be a lie about a working system.
            ShowGraphOverlay(
                "Nothing remembered yet",
                "The nodes view was read and it holds no names. Have a conversation in a chat with MaaS's tools; the KQL extractor writes its nouns.");
            GraphStatusTextBlock.Text = FormatGraphStatus(snapshot);
            return;
        }

        // Ready, but the browser could not start. The graph is fine and the renderer is not, so the
        // message names the missing component rather than blaming the data.
        if (!canRender)
        {
            GraphStatusTextBlock.Text = FormatGraphStatus(snapshot);
            return;
        }

        _graphLastSnapshotJson = GraphSnapshotJson.Serialize(snapshot);
        _graphRenderState.BeginSnapshot(_isGraphPageReady);
        if (_graphRenderState.Error is { } error)
            ShowGraphRenderFailure(error);
        else
            ShowGraphOverlay("Drawing", "Drawing the nodes and edges.");
        PostGraphSnapshot(snapshot);
        _ = WatchGraphRenderingAsync(snapshot);

        GraphStatusTextBlock.Text = FormatGraphStatus(snapshot);
    }

    private async Task WatchGraphRenderingAsync(GraphSnapshot snapshot)
    {
        await Task.Delay(TimeSpan.FromSeconds(15));
        if (ReferenceEquals(_graphSnapshot, snapshot) && _graphRenderState.IsOverlayVisible && _graphRenderState.Error is null)
            ShowGraphRenderFailure("The Graph page did not acknowledge rendering within 15 seconds.");
    }

    private void PostGraphSnapshot(GraphSnapshot snapshot)
    {
        if (_graphWebView?.CoreWebView2 is null || !_isGraphPageReady)
            return;

        _graphLastSnapshotJson = GraphSnapshotJson.Serialize(snapshot);
        _graphWebView.CoreWebView2.PostWebMessageAsJson(_graphLastSnapshotJson);
        PostGraphFilter();
    }


    // Returns whether the view can draw. It does not throw for a missing runtime, because "no
    // browser installed" is a state this tab has to be able to describe, not a crash.
    private async Task<bool> EnsureGraphWebViewAsync()
    {
        if (_isGraphWebViewReady)
            return true;

        try
        {
            // Constructed here rather than in XAML so a missing-runtime failure happens inside a try we can catch.
            var webView = new WebView2();
            GraphWebViewHost.Children.Add(webView);

            // The install directory is read only, so the profile goes to LocalFolder; set by environment variable because the WinUI CoreWebView2Environment lacks the three-argument CreateAsync.
            // It must be set before EnsureCoreWebView2Async.
            string userDataFolder = Path.Combine(ApplicationData.Current.LocalFolder.Path, "WebView2", "Graph");
            Directory.CreateDirectory(userDataFolder);
            Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", userDataFolder);

            await webView.EnsureCoreWebView2Async();

            var core = webView.CoreWebView2;

            // Served from a virtual host because file:// blocks the fetch and module behaviour the page needs.
            // DenyCors, since the page reaches nothing but itself.
            core.SetVirtualHostNameToFolderMapping(
                GraphVirtualHost,
                GraphAssetPath(),
                CoreWebView2HostResourceAccessKind.DenyCors);

            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsZoomControlEnabled = false;

            core.WebMessageReceived += GraphWebMessageReceived;
            core.GetDevToolsProtocolEventReceiver("Runtime.exceptionThrown").DevToolsProtocolEventReceived += (_, args) =>
            {
                using var diagnostic = JsonDocument.Parse(args.ParameterObjectAsJson);
                var detail = diagnostic.RootElement.GetProperty("exceptionDetails");
                string error = detail.TryGetProperty("exception", out var exception)
                    && exception.TryGetProperty("description", out var description)
                    ? description.GetString() ?? args.ParameterObjectAsJson
                    : args.ParameterObjectAsJson;
                ShowGraphRenderFailure(error);
            };
            core.NavigationCompleted += (_, args) =>
            {
                if (!args.IsSuccess)
                    ShowGraphRenderFailure("Graph page navigation failed: " + args.WebErrorStatus);
            };
            await core.CallDevToolsProtocolMethodAsync("Runtime.enable", "{}");
            core.Navigate($"https://{GraphVirtualHost}/index.html");

            _graphWebView = webView;
            _isGraphWebViewReady = true;
            return true;
        }
        catch (Exception ex)
        {
            _log.Error($"The Graph renderer could not start: {ex}");
            ShowGraphRenderFailure(FailureChain.Describe(ex));
            return false;
        }
    }

    // AppContext.BaseDirectory rather than a packaged-only API, so this resolves the same way in an
    // unpackaged debug run as it does from an installed package.
    private static string GraphAssetPath() =>
        Path.Combine(AppContext.BaseDirectory, "Assets", "Graph");

    private void GraphWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            using var document = JsonDocument.Parse(args.WebMessageAsJson);

            if (!document.RootElement.TryGetProperty("kind", out var kind))
                return;

            switch (kind.GetString())
            {
                case "ready":
                    _isGraphPageReady = true;

                    // The page can finish loading after the read, so the snapshot is re-posted on ready to make the race harmless in both orders.
                    if (_graphSnapshot is { State: GraphSnapshotState.Ready } snapshot)
                        PostGraphSnapshot(snapshot);
                    break;

                case "nodeSelected":
                    string? id = document.RootElement.TryGetProperty("id", out var idValue) && idValue.ValueKind == JsonValueKind.String
                        ? idValue.GetString()
                        : null;
                    _ = ShowGraphDetailAsync(id);
                    break;

                case "edgeSelected":
                    string? trailId = document.RootElement.TryGetProperty("id", out var trailIdValue) && trailIdValue.ValueKind == JsonValueKind.String
                        ? trailIdValue.GetString()
                        : null;
                    _ = ShowGraphTrailDetailAsync(trailId);
                    break;

                // Reported rather than left as a blank canvas, since WebGL can be missing where the runtime is present.
                case "renderFailed":
                    string? message = document.RootElement.TryGetProperty("message", out var messageValue)
                        ? messageValue.GetString()
                        : null;

                    ShowGraphRenderFailure(message ?? "Graph rendering failed without an error message.");
                    break;

                case "rendered":
                    _graphRenderState.Complete();
                    if (!_graphRenderState.IsOverlayVisible)
                        HideGraphOverlay();
                    break;
            }
        }
        catch (JsonException ex)
        {
            _log.Error("Graph web message could not be read: " + ex.Message);
        }
    }


    private void ShowGraphRenderFailure(string error)
    {
        _graphRenderState.Fail(error);
        _log.Error("Graph renderer failed: " + error);
        if (_graphLastSnapshotJson is { } json)
            _log.Error("Graph renderer snapshot: " + json);
        ReportFooterActivityFailure(error);
        ShowGraphOverlay(GraphRenderState.FailureTitle, error);
    }

    private void BuildGraphFilters(GraphSnapshot snapshot)
    {
        _graphNodeTypeFilter.Clear();
        _graphEdgeTypeFilter.Clear();

        foreach (string type in snapshot.NodeTypes)
            _graphNodeTypeFilter.Add(type);

        foreach (string type in snapshot.EdgeTypes)
            _graphEdgeTypeFilter.Add(type);

        FillTypeFilterDropDown(GraphNodeTypeFilters, "Node types", snapshot.NodeTypes, _graphNodeTypeFilter);
        FillTypeFilterDropDown(GraphEdgeTypeFilters, "Edge types", snapshot.EdgeTypes, _graphEdgeTypeFilter);
    }

    // One control height in the rail whatever the type count: the flyout scrolls inside its own MaxHeight; the choice is argued in MainWindow.xaml.
    private void FillTypeFilterDropDown(DropDownButton button, string label, IReadOnlyList<string> types, HashSet<string> selection)
        => Controls.CheckList.Fill(button, label, types.Select(type => (type, type)).ToArray(), selection, PostGraphFilter);


    // Empty means no keyword filter, which is not a keyword that matched nothing; see GraphKeywordFilter.ReachableFrom.
    private string _graphKeyword = string.Empty;

    // How far the keyword reaches. Defaulted from the filter rather than repeated as a literal, so
    // the number in the box and the number the traversal uses cannot drift apart.
    private int _graphHops = GraphKeywordFilter.DefaultMaxHops;

    private void GraphHopsBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        // NaN is an empty or half-typed NumberBox; the last good radius is kept so the graph does not blank mid-keystroke.
        if (double.IsNaN(args.NewValue))
            return;

        _graphHops = Math.Max(1, (int)args.NewValue);
        PostGraphFilter();
    }

    private void GraphKeywordBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox box)
            return;

        _graphKeyword = box.Text ?? string.Empty;

        // Applied on every keystroke, not debounced: the traversal runs over the in-memory snapshot and posts one small message.
        PostGraphFilter();
    }

    // The nodes the keyword reaches, the nodes it named, and the rail line saying what happened.
    // That line exists because an empty box, a match on everything and a match on nothing would otherwise look alike.
    private GraphKeywordFilter.GraphKeywordReach? ResolveGraphKeywordIds()
    {
        var reach = GraphKeywordFilter.Reach(_graphSnapshot, _graphKeyword, _graphHops);

        if (reach is null)
        {
            GraphKeywordSummary.Visibility = Visibility.Collapsed;
            GraphKeywordSummary.Text = string.Empty;
            return null;
        }

        GraphKeywordSummary.Visibility = Visibility.Visible;

        // The radius and the speaker rule are named in the sentence, because the count cannot be reproduced by eye without them; the speaker rule is said only when the walk met the speaker.
        string reachedSpeaker =
            reach.Reached.Any(id => string.Equals(id, GraphSpeaker.CanonicalKey, StringComparison.OrdinalIgnoreCase)) &&
            !reach.Matched.Any(id => string.Equals(id, GraphSpeaker.CanonicalKey, StringComparison.OrdinalIgnoreCase))
                ? " The walk stops at \u201cuser\u201d rather than crossing it."
                : string.Empty;

        GraphKeywordSummary.Text = reach.Reached.Count == 0
            ? $"Nothing in this graph is named \u201c{_graphKeyword.Trim()}\u201d."
            : $"{reach.Matched.Count:N0} match{(reach.Matched.Count == 1 ? string.Empty : "es")}, " +
              $"{reach.Reached.Count:N0} nodes within {_graphHops} hop{(_graphHops == 1 ? string.Empty : "s")} " +
              $"of \u201c{_graphKeyword.Trim()}\u201d.{reachedSpeaker}";

        return reach;
    }

    private void PostGraphFilter()
    {
        if (_graphWebView?.CoreWebView2 is null || !_isGraphPageReady)
            return;

        // Resolved here and sent as ids, so the renderer holds no traversal logic and that reasoning stays in a file eve-tests compiles.
        var reach = ResolveGraphKeywordIds();

        string payload = JsonSerializer.Serialize(new
        {
            kind = "filter",
            nodeTypes = _graphNodeTypeFilter.ToArray(),
            edgeTypes = _graphEdgeTypeFilter.ToArray(),

            // null when the box is empty, an array otherwise even if empty, so a typo empties the canvas instead of showing the whole corpus.
            nodeIds = reach?.Reached.ToArray(),

            // The subset the keyword actually named, sent separately so the matching rule is spelled in one language.
            matchedIds = reach?.Matched.ToArray(),

            // Nobody's words hidden and every word drawn at its own strength, since the readers bring only what the person said.
            hiddenAuthors = Array.Empty<string>(),
            authorStrength = new Dictionary<string, double>()
        });

        _graphWebView.CoreWebView2.PostWebMessageAsJson(payload);
    }


    private async Task ShowGraphDetailAsync(string? nodeName)
    {
        if (string.IsNullOrWhiteSpace(nodeName))
        {
            ClearGraphDetail(string.Empty);
            return;
        }

        var node = _graphNodesSnapshot?.Nodes.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, nodeName, StringComparison.Ordinal));
        if (node is null && _graphSnapshot?.Nodes.FirstOrDefault(candidate => candidate.Id == nodeName) is { } endpoint)
            node = new GraphNodeSummary(endpoint.Id, endpoint.Turns, endpoint.Occurrences,
                endpoint.FirstSeen, endpoint.LastSeen, endpoint.Provenance.Author);

        if (node is null)
        {
            ClearGraphDetail("That node is no longer in the last snapshot. Refresh to read again.");
            return;
        }

        GraphDetailPanel.Children.Clear();
        GraphSelectionHeading.Visibility = Visibility.Visible;
        AddDetailHeading(node.Name);
        AddDetailRow("Status", "Reading transcript turns...");

        try
        {
            var store = _graphStore ?? throw new InvalidOperationException("The Data Explorer store is no longer configured.");
            var turns = await CreateGraphNodesReader(store).ReadNodeTurnsAsync(node.Name);
            var detail = GraphNodeDetails.ForNode(
                node,
                turns,
                value => DisplayTimeZoneSettings.Format(value, DisplayTimeZoneSettings.DefaultZone, "yyyy-MM-dd HH:mm:ss"),
                _graphSnapshot?.Edges);
            RenderGraphDetail(await WithMemoryOriginsAsync(store, detail, MemoryOriginReader.ForNodeQuery(node.Name)));
        }
        catch (Exception exception)
        {
            ShowGraphDetailFailure(exception);
        }
    }

    private async Task ShowGraphTrailDetailAsync(string? trailId)
    {
        var edge = _graphSnapshot?.Edges.FirstOrDefault(candidate => string.Equals(candidate.Id, trailId, StringComparison.Ordinal));
        if (edge is null)
        {
            ClearGraphDetail("That edge is no longer in the last snapshot. Refresh to read again.");
            return;
        }

        GraphDetailPanel.Children.Clear();
        GraphSelectionHeading.Visibility = Visibility.Visible;
        AddDetailHeading($"{edge.SourceNodeId} -> {edge.TargetNodeId}");
        AddDetailRow("Status", "Reading edge turns...");

        try
        {
            var store = _graphStore ?? throw new InvalidOperationException("The Data Explorer store is no longer configured.");
            var occurrences = await CreateGraphTrailsReader(store).ReadTrailOccurrencesAsync(edge.SourceNodeId, edge.TargetNodeId);
            var authors = string.Equals(edge.Provenance.Author, GraphNodeAuthors.Both, StringComparison.Ordinal)
                ? new[] { GraphNodeAuthors.User, GraphNodeAuthors.Eve }
                : new[] { GraphNodeAuthors.Normalize(edge.Provenance.Author) };
            var trail = new GraphTrailSummary(
                edge.SourceNodeId,
                edge.TargetNodeId,
                edge.EdgeType,
                edge.Weight,
                authors,
                [],
                edge.LastSeen);
            RenderGraphDetail(await WithMemoryOriginsAsync(
                store, GraphTrailDetails.ForTrail(trail, occurrences), MemoryOriginReader.ForEdgeQuery(edge.SourceNodeId, edge.TargetNodeId)));
        }
        catch (Exception exception)
        {
            ShowGraphDetailFailure(exception);
        }
    }

    // Each turn's origin under its TurnId, so a memory a test planted names the run that planted it; an unread origin leaves the detail as it was.
    private async Task<GraphNodeDetail> WithMemoryOriginsAsync(KustoStore store, GraphNodeDetail detail, string query)
    {
        try
        {
            string body = await store.QueryAsync(query, CancellationToken.None);
            return MemoryOriginReader.WithOrigins(detail, MemoryOriginReader.Read(KustoTable.Read(body)));
        }
        catch (Exception exception)
        {
            _log.Error("The Graph detail's turn origins could not be read: " + exception.Message);
            return detail;
        }
    }

    private void RenderGraphDetail(GraphNodeDetail detail)
    {
        GraphDetailPanel.Children.Clear();
        GraphSelectionHeading.Visibility = Visibility.Visible;
        AddDetailHeading(detail.Title);

        foreach (var row in detail.Rows)
        {
            if (row.Label is null)
                AddDetailHeading(row.Text);
            else
                AddDetailRow(row.Label, row.Text);
        }
    }

    private void ShowGraphDetailFailure(Exception exception)
    {
        string reason = DescribeReadFailure("Graph detail", exception);
        GraphDetailPanel.Children.Clear();
        GraphSelectionHeading.Visibility = Visibility.Visible;
        AddDetailHeading("Could not read graph details");
        AddDetailRow("Reason", reason);
    }

    private void AddDetailHeading(string text)
    {
        GraphDetailPanel.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = StyleSizes.Body,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Colors.White),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 2)
        });
    }

    private void AddDetailRow(string label, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        var row = new StackPanel { Spacing = 0 };

        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = StyleSizes.Hint,
            Foreground = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF))
        });

        row.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = StyleSizes.Body,
            Foreground = new SolidColorBrush(Colors.White),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        });

        GraphDetailPanel.Children.Add(row);
    }

    // An empty message leaves Selection out altogether, since nothing chosen needs no words.
    private void ClearGraphDetail(string message)
    {
        GraphDetailPanel.Children.Clear();
        GraphSelectionHeading.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (message.Length == 0)
            return;

        GraphDetailPanel.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = StyleSizes.Body,
            Foreground = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)),
            TextWrapping = TextWrapping.Wrap
        });
    }

    // ----------------------------------------------------------------------------------------------

    private void ShowGraphOverlay(string title, string detail)
    {
        GraphOverlayTitle.Text = title;
        GraphOverlayDetail.Text = detail;
        GraphOverlay.Visibility = Visibility.Visible;
    }

    private void HideGraphOverlay()
    {
        GraphOverlay.Visibility = Visibility.Collapsed;
    }

    private async void GraphTabButton_Click(object sender, RoutedEventArgs e)
    {
        await TabOpenWork.ShowThenRunAsync(
            () => ShowTab(AppTab.Graph),
            () => RunFooterActivityAsync("Graph", "Reading graph memory", OpenGraphAsync));
    }

    // The search collapses right to a narrow strip holding only its button, so the graph takes the width; kept between starts.
    private const string GraphSidePanelCollapsedSetting = "MAAS_GRAPH_SEARCH_COLLAPSED";

    private void GraphSidePanelButton_Click(object sender, RoutedEventArgs e)
    {
        bool collapse = GraphSidePanelContent.Visibility == Visibility.Visible;
        if (collapse)
            LocalSetting.Write(GraphSidePanelCollapsedSetting, "true");
        else
            LocalSetting.Remove(GraphSidePanelCollapsedSetting);
        ShowGraphSidePanel(!collapse);
    }

    private void GraphSidePanelName_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
        => GraphSidePanelButton_Click(sender, e);

    private void ShowGraphSidePanel(bool expanded)
    {
        GraphSidePanelContent.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        GraphSidePanelName.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        GraphSidePanelColumn.Width = expanded ? new GridLength(320) : GridLength.Auto;
        GraphSidePanel.Padding = expanded ? new Thickness(14) : new Thickness(4);
        GraphSidePanelGlyph.Glyph = expanded ? "\uE76C" : "\uE76B";
        string tip = expanded ? "Collapse the search" : "Expand the search";
        ToolTipService.SetToolTip(GraphSidePanelButton, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(GraphSidePanelButton, tip);
    }
}
