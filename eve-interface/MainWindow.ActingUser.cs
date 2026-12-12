using System.Threading;
using System.Collections.Generic;
﻿using System;
using System.Linq;
using System.Threading.Tasks;
using maas.Purge;
using maas.Data;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace maas;

// Whose memory the next turn reads and writes, named under the signed-in person in the header when it is someone else, and changed from the name's menu.
public sealed partial class MainWindow
{
    // Null is the signed-in person. A person chosen is kept between starts, so eve opens acting as them until Me is chosen.
    private const string ActingUserSetting = "MAAS_ACTING_USER";
    private ActingUser? _actingUser = ActingUser.FromSaved(LocalSetting.Read(ActingUserSetting));

    private ActingUser CurrentActingUser()
        => _actingUser ?? ActingUser.SignedIn(_authService.SignedInObjectId, _authService.FoundrySignedInUser);

    // Whose memory the next turn reads is always named in the header, the person's own included, so the header keeps one height and a turn
    // captured under another user is never a surprise.
    private void ShowActingUser()
    {
        var user = CurrentActingUser();
        ActingUserMeItem.Text = ActingUser.SignedIn(_authService.SignedInObjectId, _authService.FoundrySignedInUser).DisplayName;
        ToolTipService.SetToolTip(ActingUserButton, $"Memory read and written as {user.RecordedUserId}");
        HeaderActingAsTextBlock.Text = $"acting as {user.DisplayName}";
        _ = ReadAssistantNameAsync();
    }

    // The pages that read a memory read the chosen user's.
    private void ActAs(ActingUser? user)
    {
        _actingUser = user;
        if (user?.Saved is { } saved)
            LocalSetting.Write(ActingUserSetting, saved);
        else if (user is null)
            LocalSetting.Remove(ActingUserSetting);
        ShowActingUser();
        if (_selectedTab is AppTab.Transcripts)
            _ = RefreshOutputsPageAsync();
        _log.Info($"Acting as {CurrentActingUser().DisplayName} ({CurrentActingUser().RecordedUserId}).");
    }

    private void ActAsMe_Click(object sender, RoutedEventArgs e) => ActAs(null);

    private void ActAsTestUser_Click(object sender, RoutedEventArgs e) => ActAs(ActingUser.TestUser(Guid.NewGuid()));

    // Drawn at once from the users last read, since an open menu does not show items added after an await, then read again and drawn again while
    // open, so someone whose first turn landed since, from any chat, is listed.
    private void ActingUserMenu_Opening(object sender, object e)
    {
        ListActingUsers();
        _ = RereadActingUsersAsync();
    }

    private async Task RereadActingUsersAsync()
    {
        await FillOutputsUsersAsync();
        if (ActingUserMenu.IsOpen)
            ListActingUsers();
    }

    // After Me and a new Test User, every user with a memory: the people, then each run's trial users in run order, the list Transcript and Graph pick from.
    private void ListActingUsers()
    {
        // Sign Out, its separator, Me and a new Test User; everything after them is listed again on each opening.
        const int fixedItems = 4;
        while (ActingUserMenu.Items.Count > fixedItems)
            ActingUserMenu.Items.RemoveAt(fixedItems);
        // Everyone with a memory is listed, the signed-in person too and marked as you, so a memory recorded under another of your accounts is never hidden.
        string me = ActingUser.SignedIn(_authService.SignedInObjectId, _authService.FoundrySignedInUser).UserId;
        var people = _outputsUsers.Where(user => !TrialUserNames.IsTrialUser(user.UserId)).ToList();
        // One level only: a sub-menu stayed open over the list after it was left, so each trial user is its own line, named for its test.
        var trialUsers = TrialUserNames.RunGroups(_outputsUsers.Where(user => TrialUserNames.IsTrialUser(user.UserId)), _outputsOrigins)
            .SelectMany(run => run.UserIds)
            .Select(id => _outputsUsers.First(each => each.UserId == id))
            .ToList();
        if (people.Count + trialUsers.Count > 0)
            ActingUserMenu.Items.Add(new MenuFlyoutSeparator());
        foreach (var person in people)
            ActingUserMenu.Items.Add(ActAsItem(person, isYou: person.UserId == me));
        foreach (var user in trialUsers)
        {
            var item = ActAsItem(user, TrialUserNames.Name(user.UserId, _outputsOrigins));
            item.Text = TrialUserNames.Label(user, _outputsOrigins);
            ActingUserMenu.Items.Add(item);
        }
    }

    // A trial user is named by its trial, since its recorded name is the benchmark speaker's, not whose memory it is.
    private MenuFlyoutItem ActAsItem(PurgeUser user, string? name = null, bool isYou = false)
    {
        var item = new MenuFlyoutItem { Text = isYou ? user.Label + " · you" : user.Label };
        item.Click += (_, _) => ActAs(ActingUser.Chosen(user.UserId, name ?? user.Name));
        return item;
    }

    // Each person sees their own memory: Transcript reads whose memory the next turn reads, the Acting As choice in the header.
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
    }
}
