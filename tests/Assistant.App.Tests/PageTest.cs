using System.Windows.Controls;
using Assistant.App.Engine;
using Assistant.App.Pages;
using Assistant.App.Pretend;
using Assistant.App.Saved;
using Assistant.App.Screens;
using Assistant.Theme;

namespace Assistant.App.Tests;

/// <summary>For tests of one page of the real app: its settings are in a folder of the test's own, and stay there from one opening to the next.</summary>
public abstract class PageTest(string screen) : IDisposable
{
    protected string Folder { get; } = Directory.CreateTempSubdirectory("assistant-app-tests-").FullName;

    public void Dispose()
    {
        Directory.Delete(Folder, recursive: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Opens the page, as often as a test wants.</summary>
    private protected void Page(Action<SettingsPage, FakeVoice> check, FakeVoice? voice = null, string? other = null, Action<MainView, LiveSettings>? opened = null) => Wpf.Run(() =>
    {
        voice ??= new FakeVoice(VoiceState.Ready);
        var file = SettingsFile.Open(Path.Combine(Folder, "settings.json"));
        using var errors = new WpfErrors();
        var live = new LiveSettings(file, voice);
        using var stage = new Stage(new MainView(other ?? screen, new PretendApp(), voice, live), 1280, 800);
        opened?.Invoke(stage.View as MainView ?? Look.All<MainView>(stage.View).Single(), live);
        check(Look.All<SettingsPage>(stage.View).Single(), voice);
        errors.AssertNone();
        file.Saved.Wait(); // before the folder goes
    });

    private protected static SettingsRow Row(SettingsPage page, string title) => Look.All<SettingsRow>(page).Single(r => r.Title == title);

    private protected static CheckBox Box(SettingsPage page, string row) => Look.All<CheckBox>(Row(page, row)).Single();

    /// <summary>As a click or the space bar does it.</summary>
    private protected static void Toggle(CheckBox box)
    {
        ((System.Windows.Automation.Provider.IToggleProvider)System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(box).GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle)).Toggle();
        Stage.Wait();
    }

    private protected static void Wait(Func<bool> until) => LiveAppTests.Until(until);
}
