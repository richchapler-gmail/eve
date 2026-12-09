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
using maas.Deploy;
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

// Signing in to Azure as the person at the desk, the sign-in status line and the Deploy page's setting fields.
public sealed partial class MainWindow
{
    private bool _isAuthenticating;

    private async void AuthenticateWithAzureServicePrincipalAsync(bool allowInteractive)
    {
        if (_isAuthenticating)
            return;

        _isAuthenticating = true;
        int activity = BeginFooterActivity("Signing in to Azure");
        _log.Info("Azure sign-in started");
        HeaderLoginToolTip.Content = "eve";

        try
        {
            await _authService.AuthenticateAsync(status =>
            {
                _ = DispatcherQueue.TryEnqueue(() =>
                {
                    UpdateFooterActivity(activity, status);
                    _log.Info(status);
                });
            }, allowInteractive: allowInteractive);

            _log.Info("Azure sign-in completed");

            // When it expires and nothing of the token itself, since a log line is no place for any part of one.
            if (_authService.LastToken is { } token)
                _log.Info($"ARM token acquired; it expires {DisplayClock.Format(token.ExpiresOn, "yyyy-MM-dd HH:mm:ss")}");

            if (_authService.LastFoundryToken is { } foundryToken)
            {
                _log.Info($"Foundry user token acquired for {_authService.FoundrySignedInUser ?? "unknown user"} in tenant {_authService.FoundryTenantId}");
                _log.Info($"Foundry token expires: {DisplayClock.Format(foundryToken.ExpiresOn, "yyyy-MM-dd HH:mm:ss")}");
            }

            ShowActingUser();
            _ = ShowSignedInPersonAsync();
            LoadDeployAuthFields();

            SeedDeployHeaderFromLastResult();

            InitializeSendEvent();
            InitializeLogStore();
            InitializeTranscriptStore();
            InitializeKustoStore();

            InitializeDeploySteps();
            InitializeFoundryDeployments();
            InitializeEnrichClient();
            InitializeProcessClient();
            InitializeTranscribeClient();
            StartPrepareConversation();
            await RefreshSelectedDataExplorerTabAfterStartupAsync();

            StartLiveDeploymentRead(reconnectWhenDone: true);

            StartWorkThatWaitsForSignIn();
            CompleteFooterActivity(activity);
        }
        catch (Exception ex)
        {
            FailFooterActivity(activity, "Sign-in failed: " + ex.Message);
            _log.Error(ex.ToString());
            ShowSignInState();

            // Authentication failing must still leave the Deploy page usable, because the steps that fix it live there.
            try
            {
                InitializeDeploySteps();
            }
            catch (Exception stepsEx)
            {
                _log.Error("Failed to initialize deploy steps after an authentication failure: " + stepsEx.Message);
            }

            // Said as what to do next, with the way to do it on the same popup; why it failed is on the footer and in Logs.
            if (this.Content is FrameworkElement { XamlRoot: not null } root)
                _ = AskToSignInAgainAsync(root.XamlRoot);
            else
                ReportFooterResult("MaaS needs you to sign in to continue. Press Sign In at the upper right.");
        }
        finally
        {
            _isAuthenticating = false;
            _signInSettled = true;
            _ = RefreshViewsWaitingOnDataExplorerAsync();
        }
    }

    private async Task AskToSignInAgainAsync(XamlRoot root)
    {
        var dialog = new ContentDialog
        {
            Title = "Sign in to continue",
            Content = "MaaS could not sign you in, and nothing is recorded until it can. Try again now, or later with Sign In at the upper right.",
            PrimaryButtonText = "Sign In",
            CloseButtonText = "Not now",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root
        };
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                AuthenticateWithAzureServicePrincipalAsync(allowInteractive: true);
        }
        catch (Exception ex)
        {
            _log.Warn("Sign-in: the popup asking to sign in again could not open: " + ex.Message);
        }
    }

    // Nothing runs until someone has signed in, so no work happens that no log can capture.
    // Once per run, since a later sign-in after a failure lands here too.
    private bool _startedWorkThatWaitsForSignIn;

    private void StartWorkThatWaitsForSignIn()
    {
        // Updating and testing are an administrator's; anyone else gets no page and nothing running behind it.
        if (CurrentAccess() != EveAccessLevel.Administrator || _startedWorkThatWaitsForSignIn)
            return;

        _startedWorkThatWaitsForSignIn = true;
        // Read now, so Acting As lists everyone with a memory the first time it opens.
        _ = FillOutputsUsersAsync();

        // A newer build is offered on the bar and installs only when pressed (MainWindow.Update.cs); a build with none newer tests and deploys what
        // changed, so a deploy never starts in a copy about to be replaced, and what is still left is offered: eve-documentation/DECISIONS.md#decision-test-runs-the-suite-test-ps1-runs
        _ = DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                StartLookingForUpdates();
                if (await ShowPendingWorkAsync(look: true, updateOnly: true) != PendingKind.Update)
                {
                    await TestThenDeployIfChangedAsync();
                    await ShowPendingWorkAsync(look: false);
                }
            }
            catch (Exception ex) { _log.Error("Test: the tests or the deploy after them could not start on their own: " + ex.Message, LogTypes.Test); }
        });
    }

    private void StartAzureAuthentication()
    {
        _ = DispatcherQueue.TryEnqueue(() => AuthenticateWithAzureServicePrincipalAsync(allowInteractive: true));
    }

    // The readers are built during sign-in, so the tab that was open before them is read once they exist.
    private async Task RefreshSelectedDataExplorerTabAfterStartupAsync()
    {
        switch (_selectedTab)
        {
            case AppTab.Logs:
                await RunFooterActivityAsync("Logs", "Reading Logs", () => RefreshLogOverlayAsync());
                break;
            case AppTab.Transcripts:
                await RunFooterActivityAsync("Transcript", "Reading recent transcript turns", () => RefreshTranscriptsAsync());
                break;
            case AppTab.Graph:
                await RunFooterActivityAsync("Graph", "Reading graph memory", OpenGraphAsync);
                break;
            case AppTab.Cost:
                await RunFooterActivityAsync("Budget", "Reading Budget", RefreshCostOverlayAsync);
                break;
            case AppTab.Cache:
                await RunFooterActivityAsync("Cache", "Reading the embedding cache", () => RefreshCacheAsync());
                break;
            case AppTab.Chunks:
                await RunFooterActivityAsync("Chunks", "Reading the chunks", () => RefreshChunksAsync());
                break;
            case AppTab.Questions:
                await RunFooterActivityAsync("Questions", "Reading the questions", () => RefreshQuestionsAsync());
                break;
            case AppTab.QuestionSets:
                await RunFooterActivityAsync("Question Sets", "Reading the question sets", () => RefreshQuestionSetsAsync());
                break;
            case AppTab.Words:
                await RunFooterActivityAsync("Words", "Reading the lexicons' words", () => RefreshWordsAsync());
                break;
            case AppTab.Exclusions:
                await RunFooterActivityAsync("Exclusions", "Reading the exclusion list", () => RefreshExclusionsAsync());
                break;
            case AppTab.EnrichSettings:
                await RunFooterActivityAsync("Enrich", "Reading the packing settings", () => LoadRecallSimilarityAsync());
                break;
            case AppTab.Locations:
                await RunFooterActivityAsync("Locations", "Reading the places turns name", () => RefreshLocationsAsync());
                break;
            case AppTab.Instructions:
                await RunFooterActivityAsync("Enrich", "Reading the instructions in force", () => RefreshInstructionsAsync());
                break;
        }
    }

    private void LoadDeployAuthFields()
    {
        bool hasUserSignIn = _authService.TryGetSilentUserCredential(DeployTenantTextBox.Text) is not null;
        UpdateDeployAuthStatus(hasUserSignIn
            ? "You are signed in; Confirm, Deploy and every call MaaS makes from this desktop run as you."
            : "Nobody is signed in. Confirm or run a Deploy row to sign in.");
    }

    // Settings commit when the user leaves the field, in an explicit handler because WinUI has no LostFocus update trigger. The setting travels in Tag so sibling bindings keep resolving against the pair.
    private void DeploySettingText_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { Tag: DeploySetting setting } textBox)
            setting.Value = textBox.Text;
    }

    private void DeploySettingSecret_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not PasswordBox { Tag: DeploySetting setting } passwordBox)
            return;

        // A blank secret means "leave the stored one alone", so it is never committed as empty.
        if (string.IsNullOrWhiteSpace(passwordBox.Password))
            return;

        setting.Value = passwordBox.Password;
        passwordBox.Password = string.Empty;
    }

    private void UpdateDeployAuthStatus(string message)
    {
        if (FindElement<TextBlock>("DeployAuthStatusTextBlock") is { } statusTextBlock)
            statusTextBlock.Text = message;
    }
}
