using System.Windows.Controls;
using Assistant.App.Dialogs;
using Assistant.App.Engine;
using Assistant.App.Screens;
using Assistant.App.SetUp;
using Assistant.App.ViewModels;
using Assistant.Theme;
using static Assistant.App.Tests.Hands;

namespace Assistant.App.Tests;

/// <summary>Part B, step 2: the page "Your profile" and its two windows. The passwords are made up for these tests.</summary>
public sealed class ProfilePageTests() : PageTest("settings/11-your-profile")
{
    private sealed class Nobody : IWindowsUser
    {
        public Task<string?> ConfirmAsync(nint window, string why) => throw new NotSupportedException();
    }

    private static FakeVoice With(IProfile profile) => new(VoiceState.Ready) { SetUp = new SetUpParts(new SetUpProgress(null), profile, new Nobody(), () => throw new NotSupportedException()) };

    [Fact]
    public async Task It_shows_and_changes_the_profile()
    {
        var profile = new OwnProfile(null, 1000);
        Assert.Null(await profile.CreateAsync("Asha", "asha", "blue-kettle-7", stay: true));
        var voice = With(profile);
        Page((page, _) =>
        {
            Assert.Contains(Look.All<TextBlock>(page), t => t.Text == "Asha" && t.IsVisible);
            Assert.Equal("asha", Row(page, "Profile ID").Help);
            Assert.Equal("Coming later", Row(page, "Sync with other devices").Help);
            Assert.Equal("Coming later", Row(page, "Use Windows PIN, face or fingerprint").Help);
            Assert.DoesNotContain(Look.All<Button>(page), b => b.IsVisible && b.Content is "Create a profile" or "Add another person" && b.IsVisible);
            Toggle(Box(page, "Stay signed in"));
            Assert.False(profile.StaysSignedIn);
            Assert.Null(profile.Rename("Asha K", "ashak"));
            Wait(() => Row(page, "Profile ID").Help == "ashak");
            Assert.Contains(Look.All<TextBlock>(page), t => t.Text == "Asha K");
            var windows = new List<string>();
            using (new Catch(windows, []))
            {
                foreach (var row in (string[])["Profile ID", "Password", "Delete your profile"]) Click(Look.All<Button>(Row(page, row)).Single());
            }
            Assert.Equal(["profile", "password", "ask"], windows);
            Assert.True(profile.Exists); // the question was not answered with yes
            profile.Delete();
            Wait(() => Look.All<Button>(page).Any(b => b.IsVisible && Equals(b.Content, "Create a profile")));
            Assert.DoesNotContain(Look.All<SettingsRow>(page), r => r.IsVisible);
        }, voice);
    }

    [Fact]
    public async Task Another_password_needs_the_one_there_is()
    {
        var profile = new OwnProfile(null, 1000);
        Assert.Null(await profile.CreateAsync("Asha", "asha", "blue-kettle-7", stay: true));
        Wpf.Run(() =>
        {
            var view = new PasswordView(profile);
            var window = new DialogWindow("password", view, PasswordView.Size);
            InWindow(window, () =>
            {
                var boxes = Look.All<PasswordBox>(view).ToList();
                string Why() => Look.All<Note>(view).SingleOrDefault()?.Text ?? "";
                Assert.Equal("", Why());
                (boxes[0].Password, boxes[1].Password) = ("wrong", "green-lamp-9");
                Click(Called(view, "Save"));
                LiveAppTests.Until(() => Why().Contains("isn’t right", StringComparison.Ordinal));
                (boxes[0].Password, boxes[1].Password) = ("blue-kettle-7", "abc");
                Click(Called(view, "Save"));
                LiveAppTests.Until(() => Why().Contains("4 letters", StringComparison.Ordinal));
                boxes[1].Password = "green-lamp-9";
                Click(Called(view, "Save"));
                LiveAppTests.Until(() => !window.IsVisible);
            });
        });
        Assert.Equal(SignIn.Done, await profile.SignInAsync("asha", "green-lamp-9", true));
    }

    [Fact]
    public async Task Another_name_is_checked()
    {
        var profile = new OwnProfile(null, 1000);
        Assert.Null(await profile.CreateAsync("Asha", "asha", "blue-kettle-7", stay: true));
        var rename = new RenameViewModel(profile) { Name = " " };
        Assert.False(rename.Save());
        Assert.Equal("Type your name.", rename.WhyNot);
        rename.Name = "Asha K";
        Assert.Equal("", rename.WhyNot);
        Assert.True(rename.Save());
        Assert.Equal(("Asha K", "asha"), (profile.Name, profile.Id));
    }
}
