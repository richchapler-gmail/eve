using System;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using maas.Azure;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace maas;

// The header's upper right: who is signed in, with their photo, as other apps show it.
public sealed partial class MainWindow
{
    private static readonly HttpClient SignedInPersonHttp = new();

    // The user lists' people by the names Entra holds; a list that cannot reach Graph keeps its object ids rather than failing.
    private async Task<System.Collections.Generic.IReadOnlyList<maas.Purge.PurgeUser>> NamePeopleAsync(System.Collections.Generic.IReadOnlyList<maas.Purge.PurgeUser> users)
    {
        if (_authService.Credential is not { } credential)
            return users;
        try
        {
            var names = await ReadSignedInPerson.NamesAsync(credential, SignedInPersonHttp,
                System.Linq.Enumerable.Select(System.Linq.Enumerable.Where(users, user => !maas.Purge.TrialUserNames.IsTrialUser(user.UserId)), user => user.UserId));
            return maas.Purge.PurgeUser.Named(users, names);
        }
        catch (Exception exception) when (exception is HttpRequestException or global::Azure.Identity.AuthenticationFailedException or global::Azure.Identity.CredentialUnavailableException or InvalidOperationException or System.Text.Json.JsonException)
        {
            _log.Warn("The user lists could not read names from Entra: " + exception.Message);
            return users;
        }
    }

    // Signed out, the name is a Sign In button rather than a label, since nothing reaches the Event Hub until someone signs in.
    private void ShowSignInState()
    {
        ShowWhatTheSignedInPersonMaySee();
        bool signedIn = _authService.Credential is not null;
        ActingUserButton.Flyout = signedIn ? ActingUserMenu : null;
        if (signedIn)
            return;

        SignedInNameTextBlock.Text = "Sign In";
        HeaderActingAsTextBlock.Text = "nothing is captured until you sign in";
        ToolTipService.SetToolTip(ActingUserButton, "Sign in to Azure");
        SignedInPersonPicture.Visibility = Visibility.Collapsed;
    }

    // Signing out forgets the saved sign-in and opens eve again, so she starts asking for a sign-in with nothing of the last person running.
    private void SignOut_Click(object sender, RoutedEventArgs e)
    {
        string who = _authService.FoundrySignedInUser ?? "the signed-in person";
        _authService.ForgetSignIn();
        _log.Info($"Signed out {who}; MaaS opens again and asks for a sign-in.");

        var failure = Microsoft.Windows.AppLifecycle.AppInstance.Restart(string.Empty);
        _log.Warn($"Signed out, but MaaS could not open again ({failure}); close and open it to sign in.");
        ShowSignInState();
    }

    private void ActingUserButton_Click(object sender, RoutedEventArgs e)
    {
        if (_authService.Credential is null)
            StartAzureAuthentication();
    }

    private async Task ShowSignedInPersonAsync()
    {
        ShowSignInState();
        string? fallback = _authService.FoundrySignedInUser;
        if (_authService.Credential is null)
            return;

        SignedInNameTextBlock.Text = fallback ?? "Sign In";
        SignedInPersonPicture.DisplayName = fallback ?? string.Empty;
        SignedInPersonPicture.ProfilePicture = null;
        SignedInPersonPicture.Visibility = Visibility.Collapsed;
        if (_authService.Credential is not { } credential)
            return;

        try
        {
            var person = await ReadSignedInPerson.RunAsync(credential, SignedInPersonHttp, fallback);
            if (person is null)
                return;
            SignedInNameTextBlock.Text = person.Label;
            SignedInPersonPicture.DisplayName = person.DisplayName;
            if (person.Photo is { } photo)
            {
                SignedInPersonPicture.ProfilePicture = await ImageOf(photo);
                SignedInPersonPicture.Visibility = Visibility.Visible;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or global::Azure.Identity.AuthenticationFailedException or global::Azure.Identity.CredentialUnavailableException or InvalidOperationException)
        {
            // The name from the sign-in stays and no picture shows; the header never blocks on Graph.
            _log.Info($"The signed-in person's name and photo were not read from Microsoft Graph: {exception.Message}");
        }
    }

    private static async Task<BitmapImage> ImageOf(byte[] photo)
    {
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(photo.AsBuffer());
        stream.Seek(0);
        var image = new BitmapImage();
        await image.SetSourceAsync(stream);
        return image;
    }
}
