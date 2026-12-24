using Assistant.App.Engine;

namespace Assistant.App.Tests;

/// <summary>Part B, step 2: the profile's file and password. The passwords here are made up for these tests.</summary>
public sealed class ProfileTests : IDisposable
{
    private const int Few = 1000;

    private readonly string _folder = Directory.CreateTempSubdirectory("assistant-app-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Text => File.ReadAllText(Path.Combine(_folder, OwnProfile.FileName));

    [Fact]
    public async Task The_password_is_checked_and_is_never_in_the_file()
    {
        var profile = new OwnProfile(_folder, Few);
        Assert.Equal((false, false), (profile.Exists, profile.IsSignedIn));
        Assert.Equal(SignIn.NotOnThisPc, await profile.SignInAsync("asha", "blue-kettle-7", true));
        Assert.Null(await profile.CreateAsync(" Asha ", "asha", "blue-kettle-7", stay: false));
        Assert.Equal(("Asha", "asha", true), (profile.Name, profile.Id, profile.IsSignedIn));
        await profile.Written;
        Assert.DoesNotContain("blue-kettle-7", Text);
        Assert.DoesNotContain("kettle", Text);
        Assert.Contains("\"version\": 1", Text);

        // The next start asks, because it was not to stay signed in.
        profile = new OwnProfile(_folder, Few);
        Assert.Equal((true, false), (profile.Exists, profile.IsSignedIn));
        Assert.Equal(SignIn.WrongPassword, await profile.SignInAsync("asha", "blue-kettle-8", true));
        Assert.Equal(SignIn.WrongPassword, await profile.SignInAsync("asha", "", true));
        Assert.Equal(SignIn.NotOnThisPc, await profile.SignInAsync("somebody", "blue-kettle-7", true));
        Assert.False(profile.IsSignedIn);
        Assert.Equal(SignIn.Done, await profile.SignInAsync(" ASHA ", "blue-kettle-7", stay: true));
        Assert.True(profile.IsSignedIn);
        await profile.Written;
        Assert.True(new OwnProfile(_folder, Few).IsSignedIn);
    }

    [Fact]
    public async Task Two_profiles_with_the_same_password_have_another_salt_hash_and_number()
    {
        var files = new List<string>();
        for (var i = 0; i < 2; i++)
        {
            var profile = new OwnProfile(_folder, Few);
            Assert.Null(await profile.CreateAsync("Asha", "asha", "blue-kettle-7", true));
            await profile.Written;
            files.Add(Text);
            profile.Delete();
            await profile.Written;
            Assert.False(File.Exists(Path.Combine(_folder, OwnProfile.FileName)));
            Assert.Equal((false, false, ""), (profile.Exists, profile.IsSignedIn, profile.Name));
        }
        foreach (var name in (string[])["salt", "hash", "number"]) Assert.NotEqual(Value(files[0], name), Value(files[1], name));

        static string Value(string file, string name) => System.Text.Json.Nodes.JsonNode.Parse(file)![name]!.GetValue<string>();
    }

    /// <summary>It is slow on purpose: a hundred thousand guesses take a day and not a second.</summary>
    [Fact]
    public async Task The_real_one_takes_600_000_rounds()
    {
        Assert.True(OwnProfile.Rounds >= 600_000);
        var profile = new OwnProfile(_folder);
        Assert.Null(await profile.CreateAsync("Asha", "asha", "blue-kettle-7", true));
        await profile.Written;
        Assert.Contains($"\"rounds\": {OwnProfile.Rounds}", Text);
        Assert.Equal(SignIn.Done, await profile.SignInAsync("asha", "blue-kettle-7", true));
    }

    [Theory]
    [InlineData("", "asha", "blue-kettle-7", "Type your name.")]
    [InlineData("Asha", " ", "blue-kettle-7", "Type a profile ID. It can be any word.")]
    [InlineData("Asha", "asha", "abc", "Choose a password with 4 letters or more.")]
    [InlineData("Asha", "asha", "", "Choose a password with 4 letters or more.")]
    public async Task What_is_missing_is_said(string name, string id, string password, string why)
    {
        var profile = new OwnProfile(_folder, Few);
        Assert.Equal(why, await profile.CreateAsync(name, id, password, true));
        Assert.False(profile.Exists);
        await profile.Written;
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task Name_id_and_password_can_be_changed_and_signing_out_counts_for_the_next_start()
    {
        var profile = new OwnProfile(_folder, Few);
        Assert.NotNull(profile.Rename("", "x"));
        await profile.CreateAsync("Asha", "asha", "blue-kettle-7", true);
        Assert.NotNull(await profile.CreateAsync("Other", "other", "blue-kettle-7", true)); // one profile on this PC
        var changes = 0;
        profile.Changed += () => changes++;
        Assert.Null(profile.Rename("Asha R", "asha2"));
        Assert.NotNull(await profile.SetPasswordAsync("abc"));
        Assert.Null(await profile.SetPasswordAsync("green lamp"));
        Assert.Equal(2, changes);
        profile.SignOut();
        Assert.Equal((true, false, "Asha R"), (profile.Exists, profile.IsSignedIn, profile.Name));
        await profile.Written;
        profile = new OwnProfile(_folder, Few);
        Assert.False(profile.IsSignedIn);
        Assert.Equal(SignIn.WrongPassword, await profile.SignInAsync("asha2", "blue-kettle-7", true));
        Assert.Equal(SignIn.Done, await profile.SignInAsync("asha2", "green lamp", true));
        await profile.Written; // before the folder goes
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ not json")]
    [InlineData("{\"name\":\"Asha\",\"id\":\"asha\",\"salt\":\"!\",\"hash\":\"!\",\"rounds\":1}")]
    [InlineData("{\"name\":\"Asha\",\"id\":\"asha\",\"salt\":\"\",\"hash\":\"\",\"rounds\":1}")]
    [InlineData("null")]
    public async Task A_broken_file_is_no_profile_and_is_kept(string broken)
    {
        File.WriteAllText(Path.Combine(_folder, OwnProfile.FileName), broken);
        var profile = new OwnProfile(_folder, Few);
        Assert.Equal((false, false), (profile.Exists, profile.IsSignedIn));
        Assert.Null(await profile.CreateAsync("Asha", "asha", "blue-kettle-7", true));
        await profile.Written;
        Assert.Equal(broken, File.ReadAllText(Path.Combine(_folder, OwnProfile.FileName + ".bad")));
        Assert.True(new OwnProfile(_folder, Few).IsSignedIn);
    }

    /// <summary>Signing out is for now. "Stay signed in" is what the user has chosen, and stays that.</summary>
    [Fact]
    public async Task Signed_out_the_next_start_asks_and_the_choice_stays()
    {
        var profile = new OwnProfile(_folder, Few);
        Assert.Null(await profile.CreateAsync("Asha", "asha", "blue-kettle-7", stay: true));
        profile.SignOut();
        await profile.Written;
        profile = new OwnProfile(_folder, Few);
        Assert.Equal((false, true), (profile.IsSignedIn, profile.StaysSignedIn));
        Assert.Equal(SignIn.Done, await profile.SignInAsync("asha", "blue-kettle-7", profile.StaysSignedIn));
        await profile.Written;
        Assert.True(new OwnProfile(_folder, Few).IsSignedIn);
    }

    [Fact]
    public async Task Set_up_remembers_its_page_and_what_was_wanted()
    {
        var progress = new SetUpProgress(_folder);
        Assert.Equal((null, false), (progress.Page, progress.IsFinished));
        progress.At("set-up/05-pc-check-done");
        progress.Want(["longerRequests"]);
        await progress.Written;
        progress = new SetUpProgress(_folder);
        Assert.Equal(("set-up/05-pc-check-done", false, "longerRequests"), (progress.Page, progress.IsFinished, Assert.Single(progress.Wants)));
        progress.Finish();
        progress.At("set-up/18-practise-a-command-waiting"); // "Practise again" later
        await progress.Written;
        Assert.True(new SetUpProgress(_folder).IsFinished);
        Assert.Contains("\"version\": 1", File.ReadAllText(Path.Combine(_folder, SetUpProgress.FileName)));

        foreach (var broken in (string[])["[]", "{", "{\"page\":5,\"wants\":{}}"])
        {
            File.WriteAllText(Path.Combine(_folder, SetUpProgress.FileName), broken);
            Assert.Equal((null, false, 0), (new SetUpProgress(_folder).Page, new SetUpProgress(_folder).IsFinished, new SetUpProgress(_folder).Wants.Count));
        }
    }
}
