using System.ComponentModel;
using System.Reflection;
using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>Each handler's decisions (Phase 4), with the fake platform: Outlook in front, snapshot 900 current.</summary>
public class HandlerTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private static readonly IntentTarget Bold = new("c9", "Bold", "CheckBox", "Outlook");
    private static readonly IntentTarget AttachFile = new("c2", "Attach File", "Button", "Outlook");
    private static readonly IntentTarget SentItems = new("c3", "Sent Items", "TreeItem", "Outlook");

    private static async Task<(ActOutcome Outcome, ActContext Context)> Run(FakePlatform fake, IActionHandler handler, Intent intent)
    {
        var context = fake.Context(intent);
        var outcome = await handler.ExecuteAsync(context, CancellationToken.None).WaitAsync(Wait);
        return (outcome, context);
    }

    private static Task<(ActOutcome Outcome, ActContext Context)> Run(FakePlatform fake, IActionHandler handler, IntentAction action, IntentTarget? target = null, JsonObject? args = null) =>
        Run(fake, handler, Intents.Command(action, target: target, args: args));

    private static string Text(SayMessage? say, string arg) => say!.Args[arg]!.GetValue<string>();

    private static int Number(SayMessage? say, string arg) => say!.Args[arg]!.GetValue<int>();

    private static JsonObject App(string app) => new() { ["app"] = app };

    // ---- toggle ----------------------------------------------------------------------------

    [Fact]
    public async Task Toggle_already_on_does_nothing()
    {
        var fake = new FakePlatform();
        var bold = fake.AddControl("Bold", "CheckBox");
        bold.ToggleState = ToggleValue.On;

        var (outcome, _) = await Run(fake, new ToggleHandler(fake.Platform), IntentAction.Toggle, Bold, new JsonObject { ["state"] = "on" });

        Assert.Equal(ActionStatus.Already, outcome.Status);
        Assert.Equal(SayKeys.ToggleAlreadyOn, outcome.Say!.Key);
        Assert.Equal("Bold", Text(outcome.Say, "name"));
        Assert.Equal("on", outcome.StateBefore);
        Assert.Empty(bold.Calls);
    }

    [Fact]
    public async Task Toggle_without_a_state_flips_and_verifies()
    {
        var fake = new FakePlatform();
        var bold = fake.AddControl("Bold", "CheckBox");
        bold.ToggleState = ToggleValue.Off;

        var (outcome, _) = await Run(fake, new ToggleHandler(fake.Platform), IntentAction.Toggle, Bold);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(ExecMethod.UiAutomation, outcome.Method);
        Assert.True(outcome.Verified);
        Assert.Equal(("off", "on"), (outcome.StateBefore, outcome.StateAfter));
        Assert.Equal(SayKeys.ToggleOn, outcome.Say!.Key);
        Assert.Equal(IntentAction.Toggle, outcome.Undo!.Action);
        Assert.Equal("off", outcome.Undo.Args["state"]!.GetValue<string>());
        Assert.Equal(["Toggle"], bold.Calls);
    }

    [Fact]
    public async Task Toggle_off_from_on_says_off()
    {
        var fake = new FakePlatform();
        var bold = fake.AddControl("Bold", "CheckBox");
        bold.ToggleState = ToggleValue.On;

        var (outcome, _) = await Run(fake, new ToggleHandler(fake.Platform), IntentAction.Toggle, Bold, new JsonObject { ["state"] = "off" });

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(SayKeys.ToggleOff, outcome.Say!.Key);
        Assert.Equal(ToggleValue.Off, bold.ToggleState);
    }

    [Fact]
    public async Task Toggle_presses_again_past_indeterminate()
    {
        var fake = new FakePlatform();
        var bold = fake.AddControl("Bold", "CheckBox");
        bold.ToggleState = ToggleValue.Off;
        bold.OnToggle = () => bold.ToggleState = bold.ToggleState == ToggleValue.Off ? ToggleValue.Indeterminate : ToggleValue.On;

        var (outcome, _) = await Run(fake, new ToggleHandler(fake.Platform), IntentAction.Toggle, Bold, new JsonObject { ["state"] = "on" });

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(["Toggle", "Toggle"], bold.Calls);
    }

    [Fact]
    public async Task Toggle_that_does_not_change_is_not_changed()
    {
        var fake = new FakePlatform();
        var bold = fake.AddControl("Bold", "CheckBox");
        bold.ToggleState = ToggleValue.Off;
        bold.OnToggle = () => { };

        var (outcome, _) = await Run(fake, new ToggleHandler(fake.Platform), IntentAction.Toggle, Bold);

        Assert.Equal(ActionStatus.Failed, outcome.Status);
        Assert.Equal(ActionErrors.NotChanged, outcome.Error);
        Assert.False(outcome.Verified);
        Assert.Equal(("off", "off"), (outcome.StateBefore, outcome.StateAfter));
    }

    [Fact]
    public async Task Toggle_without_the_pattern_is_pattern_missing()
    {
        var fake = new FakePlatform();
        fake.AddControl("Bold", "CheckBox");

        var (outcome, _) = await Run(fake, new ToggleHandler(fake.Platform), IntentAction.Toggle, Bold);

        Assert.Equal(ActionErrors.PatternMissing, outcome.Error);
        Assert.Equal(SayKeys.FailedPatternMissing, outcome.Say!.Key);
        Assert.Equal("toggle", Text(outcome.Say, "action"));
    }

    // 19 Dec 2026 (desktop bench all-on6): a button named for what pressing it does ("Turn on now").

    private static JsonObject Label(string state) => new() { ["state"] = state, [FlipLabel.Arg] = "night light" };

    [Fact]
    public async Task A_label_that_offers_the_opposite_is_there_already_and_not_pressed()
    {
        var fake = new FakePlatform();
        var button = fake.AddControl("Turn off now");
        button.CanInvoke = true;

        var (outcome, _) = await Run(fake, new ToggleHandler(fake.Platform), IntentAction.Toggle, new("c9", "Turn off now", "Button", "Settings"), Label("on"));

        Assert.Equal(ActionStatus.Already, outcome.Status);
        Assert.Equal(SayKeys.ToggleAlreadyOn, outcome.Say!.Key);
        Assert.Equal("night light", Text(outcome.Say, "name"));
        Assert.Empty(button.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_label_that_offers_the_state_is_pressed_once_and_read_again(bool flips)
    {
        var fake = new FakePlatform();
        var button = fake.AddControl("Turn on now");
        button.CanInvoke = true;
        button.OnInvoke = () => { if (flips) fake.AddControl("Turn off now"); }; // Windows puts a new button there

        var (outcome, _) = await Run(fake, new ToggleHandler(fake.Platform), IntentAction.Toggle, new("c9", "Turn on now", "Button", "Settings"), Label("on"));

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(flips, outcome.Verified);
        Assert.Equal(flips ? "on" : null, outcome.StateAfter);
        Assert.Equal(["Invoke"], button.Calls);
    }

    [Fact]
    public async Task A_label_without_the_planners_arg_is_pattern_missing_as_before()
    {
        var fake = new FakePlatform();
        var button = fake.AddControl("Turn on now");
        button.CanInvoke = true;

        var (outcome, _) = await Run(fake, new ToggleHandler(fake.Platform), IntentAction.Toggle, new("c9", "Turn on now", "Button", "Settings"), new JsonObject { ["state"] = "on" });

        Assert.Equal(ActionErrors.PatternMissing, outcome.Error);
        Assert.Empty(button.Calls);
    }

    [Fact]
    public async Task Toggle_target_gone()
    {
        var fake = new FakePlatform();

        var (outcome, _) = await Run(fake, new ToggleHandler(fake.Platform), IntentAction.Toggle, Bold);

        Assert.Equal(ActionStatus.Failed, outcome.Status);
        Assert.Equal(ActionErrors.TargetGone, outcome.Error);
        Assert.Equal(SayKeys.FailedTargetGone, outcome.Say!.Key);
        Assert.Equal("Bold", Text(outcome.Say, "name"));
    }

    [Fact]
    public async Task Toggle_on_a_disabled_control_is_not_enabled()
    {
        var fake = new FakePlatform();
        var bold = fake.AddControl("Bold", "CheckBox");
        bold.ToggleState = ToggleValue.Off;
        bold.IsEnabled = false;

        var (outcome, _) = await Run(fake, new ToggleHandler(fake.Platform), IntentAction.Toggle, Bold);

        Assert.Equal(ActionErrors.NotEnabled, outcome.Error);
        Assert.Empty(bold.Calls);
    }

    // ---- invoke ----------------------------------------------------------------------------

    [Fact]
    public async Task Invoke_that_opens_a_window_is_verified()
    {
        var fake = new FakePlatform();
        var send = fake.AddControl("Send", "Button", "SendButton");
        send.CanInvoke = true;
        send.OnInvoke = () => fake.Windows.Add(9, 100, "OUTLOOK", "Check Names", "#32770");

        var (outcome, _) = await Run(fake, new InvokeHandler(fake.Platform), IntentAction.Invoke, Intents.Send);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(ExecMethod.UiAutomation, outcome.Method);
        Assert.True(outcome.Verified);
        Assert.Equal(SayKeys.InvokeDone, outcome.Say!.Key);
        Assert.Equal("Send", Text(outcome.Say, "name"));
    }

    [Fact]
    public async Task Invoke_on_a_toggle_button_flips_it_and_checks_the_new_state()
    {
        // Review issue 6: "click Bold" used to press Invoke and could not tell whether Bold changed.
        var fake = new FakePlatform();
        var bold = fake.AddControl("Bold", "CheckBox");
        bold.ToggleState = ToggleValue.Off;
        bold.CanInvoke = true;

        var (outcome, _) = await Run(fake, new InvokeHandler(fake.Platform), IntentAction.Invoke, Bold);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.True(outcome.Verified);
        Assert.Equal(("off", "on"), (outcome.StateBefore, outcome.StateAfter));
        Assert.Equal(SayKeys.ToggleOn, outcome.Say!.Key);
        Assert.Equal(["Toggle"], bold.Calls); // Toggle, not Invoke
        Assert.Equal(ToggleValue.On, bold.ToggleState);
    }

    [Fact]
    public async Task Invoke_on_a_toggle_button_that_does_not_change_is_not_changed()
    {
        var fake = new FakePlatform();
        var bold = fake.AddControl("Bold", "CheckBox");
        bold.ToggleState = ToggleValue.Off;
        bold.OnToggle = () => { }; // the app ignores it

        var (outcome, _) = await Run(fake, new InvokeHandler(fake.Platform), IntentAction.Invoke, Bold);

        Assert.NotEqual(ActionStatus.Done, outcome.Status);
        Assert.Equal("off", outcome.StateBefore);
    }

    [Fact]
    public async Task Invoke_on_a_plain_button_still_invokes()
    {
        var fake = new FakePlatform();
        var send = fake.AddControl("Send", "Button", "SendButton");
        send.CanInvoke = true;

        await Run(fake, new InvokeHandler(fake.Platform), IntentAction.Invoke, Intents.Send);

        Assert.Equal(["Invoke"], send.Calls);
    }

    [Fact]
    public async Task Invoke_with_no_visible_change_is_done_but_not_verified()
    {
        var fake = new FakePlatform();
        var send = fake.AddControl("Send", "Button", "SendButton");
        send.CanInvoke = true;

        var (outcome, _) = await Run(fake, new InvokeHandler(fake.Platform), IntentAction.Invoke, Intents.Send);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.False(outcome.Verified);
    }

    [Fact]
    public async Task Invoke_still_running_counts_as_invoked()
    {
        var fake = new FakePlatform();
        var send = fake.AddControl("Send", "Button", "SendButton");
        send.CanInvoke = true;
        send.InvokeResult = InvokeOutcome.StillRunning;

        var (outcome, context) = await Run(fake, new InvokeHandler(fake.Platform), IntentAction.Invoke, Intents.Send);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Contains(context.Notes, n => n.Contains("still running", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Invoke_falls_back_to_select_then_click()
    {
        var fake = new FakePlatform();
        var folder = fake.AddControl("Sent Items", "TreeItem", "Folder_SentItems");
        folder.CanSelect = true;

        var (selected, _) = await Run(fake, new InvokeHandler(fake.Platform), IntentAction.Invoke, SentItems);
        Assert.Equal(ExecMethod.UiAutomation, selected.Method);
        Assert.Equal(["Select"], folder.Calls);

        folder.CanSelect = false;
        folder.Clickable = true;
        folder.Calls.Clear();
        var (clicked, _) = await Run(fake, new InvokeHandler(fake.Platform), IntentAction.Invoke, SentItems);
        Assert.Equal(ActionStatus.Done, clicked.Status);
        Assert.Equal(ExecMethod.Mouse, clicked.Method);
        Assert.Equal(["Click"], folder.Calls);
    }

    [Fact]
    public async Task Invoke_with_no_way_to_act_is_pattern_missing()
    {
        var fake = new FakePlatform();
        fake.AddControl("Send", "Button", "SendButton");

        var (outcome, _) = await Run(fake, new InvokeHandler(fake.Platform), IntentAction.Invoke, Intents.Send);

        Assert.Equal(ActionErrors.PatternMissing, outcome.Error);
    }

    // ---- expand / collapse -----------------------------------------------------------------

    [Fact]
    public async Task Expand_uses_the_pattern_and_undoes_with_collapse()
    {
        var fake = new FakePlatform();
        var attach = fake.AddControl("Attach File", "Button", "AttachFile");
        attach.ExpandState = ExpandValue.Collapsed;

        var (outcome, _) = await Run(fake, new ExpandCollapseHandler(fake.Platform, expand: true), IntentAction.Expand, AttachFile);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.True(outcome.Verified);
        Assert.Equal(("collapsed", "expanded"), (outcome.StateBefore, outcome.StateAfter));
        Assert.Equal(SayKeys.ExpandDone, outcome.Say!.Key);
        Assert.Equal(IntentAction.Collapse, outcome.Undo!.Action);
    }

    [Fact]
    public async Task Collapse_when_already_collapsed_is_already()
    {
        var fake = new FakePlatform();
        var attach = fake.AddControl("Attach File", "Button", "AttachFile");
        attach.ExpandState = ExpandValue.Collapsed;

        var (outcome, _) = await Run(fake, new ExpandCollapseHandler(fake.Platform, expand: false), IntentAction.Collapse, AttachFile);

        Assert.Equal(ActionStatus.Already, outcome.Status);
        Assert.Equal(SayKeys.CollapseAlready, outcome.Say!.Key);
        Assert.Empty(attach.Calls);
    }

    [Fact]
    public async Task Expand_without_the_pattern_falls_back_to_invoke()
    {
        var fake = new FakePlatform();
        var attach = fake.AddControl("Attach File", "Button", "AttachFile");
        attach.CanInvoke = true;

        var (outcome, context) = await Run(fake, new ExpandCollapseHandler(fake.Platform, expand: true), IntentAction.Expand, AttachFile);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Null(outcome.Verified);
        Assert.Equal(["Invoke"], attach.Calls);
        Assert.Contains(context.Notes, n => n.Contains("no ExpandCollapse", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Expand_that_does_not_open_is_not_changed()
    {
        var fake = new FakePlatform();
        var attach = fake.AddControl("Attach File", "Button", "AttachFile");
        attach.ExpandState = ExpandValue.Collapsed;
        attach.ExpandCollapseWorks = false;

        var (outcome, _) = await Run(fake, new ExpandCollapseHandler(fake.Platform, expand: true), IntentAction.Expand, AttachFile);

        Assert.Equal(ActionErrors.NotChanged, outcome.Error);
    }

    // ---- focus -----------------------------------------------------------------------------

    [Fact]
    public async Task Focus_next_presses_tab_and_reports_where_focus_went()
    {
        var fake = new FakePlatform();
        var to = new FakeUiElement { Name = "To", ControlType = "Edit", Parent = fake.Window };
        fake.Input.OnPress = _ => fake.Tree.Focused = to;

        var (outcome, _) = await Run(fake, new FocusHandler(fake.Platform), IntentAction.Focus, args: new JsonObject { ["direction"] = "next" });

        Assert.Equal(["Tab"], fake.Input.Pressed);
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(ExecMethod.Keyboard, outcome.Method);
        Assert.Equal("To", Text(outcome.Say, "name"));
        Assert.Equal(("Message body", "To"), (outcome.StateBefore, outcome.StateAfter));
        Assert.Equal("previous", outcome.Undo!.Args["direction"]!.GetValue<string>());
    }

    [Fact]
    public async Task Focus_previous_presses_shift_tab()
    {
        var fake = new FakePlatform();
        var to = new FakeUiElement { Name = "To", ControlType = "Edit" };
        fake.Input.OnPress = _ => fake.Tree.Focused = to;

        await Run(fake, new FocusHandler(fake.Platform), IntentAction.Focus, args: new JsonObject { ["direction"] = "previous" });

        Assert.Equal(["Shift+Tab"], fake.Input.Pressed);
    }

    [Fact]
    public async Task Focus_on_a_control_sets_focus_and_checks_it()
    {
        var fake = new FakePlatform();
        var folder = fake.AddControl("Sent Items", "TreeItem", "Folder_SentItems");
        folder.OnFocus = () => fake.Tree.Focused = folder;

        var (outcome, _) = await Run(fake, new FocusHandler(fake.Platform), IntentAction.Focus, SentItems);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.True(outcome.Verified);
        Assert.Equal(SayKeys.FocusDone, outcome.Say!.Key);
    }

    [Fact]
    public async Task Focus_that_does_not_move_is_not_changed()
    {
        var fake = new FakePlatform();
        fake.AddControl("Sent Items", "TreeItem", "Folder_SentItems");

        var (outcome, _) = await Run(fake, new FocusHandler(fake.Platform), IntentAction.Focus, SentItems);

        Assert.Equal(ActionErrors.NotChanged, outcome.Error);
        Assert.Equal("Message body", outcome.StateAfter);
    }

    /// <summary>29 Dec 2026: some boxes on web pages take the cursor only from the mouse, a few throw when they are given it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_box_that_does_not_take_the_cursor_is_clicked(bool throws)
    {
        var fake = new FakePlatform();
        var box = fake.AddControl("Search", "Edit");
        if (throws) box.OnFocus = () => throw ActException.TargetGone("no");
        box.Clickable = true;
        box.OnClick = () => fake.Tree.Focused = box;

        var (outcome, _) = await Run(fake, new FocusHandler(fake.Platform), IntentAction.Focus, new IntentTarget(null, "Search", "Edit", "Outlook"));

        Assert.Equal((ActionStatus.Done, ExecMethod.Mouse), (outcome.Status, outcome.Method));
        Assert.Equal(["SetFocus", "Click"], box.Calls);
    }

    [Fact]
    public async Task Only_a_box_is_clicked_to_get_the_cursor_there()
    {
        var fake = new FakePlatform();
        var folder = fake.AddControl("Sent Items", "TreeItem", "Folder_SentItems");
        folder.Clickable = true;

        var (outcome, _) = await Run(fake, new FocusHandler(fake.Platform), IntentAction.Focus, SentItems);

        Assert.Equal(ActionErrors.NotChanged, outcome.Error);
        Assert.Equal(["SetFocus"], folder.Calls);
    }

    // ---- scroll ----------------------------------------------------------------------------

    [Fact]
    public async Task Scroll_uses_the_focused_elements_scrollable_ancestor()
    {
        var fake = new FakePlatform();
        fake.Body.VerticalScrollPercent = 0;

        var (outcome, _) = await Run(fake, new ScrollHandler(fake.Platform), IntentAction.Scroll,
            args: new JsonObject { ["direction"] = "down", ["amount"] = 3 });

        Assert.Equal(["ScrollDown", "ScrollDown", "ScrollDown"], fake.Body.Calls);
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(("0", "30"), (outcome.StateBefore, outcome.StateAfter));
        Assert.Equal(SayKeys.ScrollDone, outcome.Say!.Key);
        Assert.Equal(3, Number(outcome.Say, "amount"));
        Assert.Equal("up", outcome.Undo!.Args["direction"]!.GetValue<string>());
    }

    [Fact]
    public async Task Scroll_at_the_bottom_is_already()
    {
        var fake = new FakePlatform();
        fake.Body.VerticalScrollPercent = 100;

        var (outcome, _) = await Run(fake, new ScrollHandler(fake.Platform), IntentAction.Scroll);

        Assert.Equal(ActionStatus.Already, outcome.Status);
        Assert.Equal(SayKeys.ScrollAlready, outcome.Say!.Key);
        Assert.Empty(fake.Body.Calls);
    }

    [Fact]
    public async Task Scroll_falls_back_to_the_first_scrollable_in_the_window()
    {
        var fake = new FakePlatform();
        var list = fake.AddControl("Message list", "List");
        list.VerticalScrollPercent = 50;

        var (outcome, _) = await Run(fake, new ScrollHandler(fake.Platform), IntentAction.Scroll, args: new JsonObject { ["direction"] = "up", ["amount"] = 1 });

        Assert.Equal(["ScrollUp"], list.Calls);
        Assert.Equal(ActionStatus.Done, outcome.Status);
    }

    [Fact]
    public async Task Scroll_with_nothing_scrollable_is_pattern_missing()
    {
        var fake = new FakePlatform();

        var (outcome, _) = await Run(fake, new ScrollHandler(fake.Platform), IntentAction.Scroll);

        Assert.Equal(ActionErrors.PatternMissing, outcome.Error);
    }

    /// <summary>28 Dec 2026: "scroll down" in the Microsoft Store, where nothing says that it scrolls.</summary>
    [Theory]
    [InlineData("down", 1, -1)]
    [InlineData("up", 5, 3)]
    public async Task Scroll_with_nothing_scrollable_turns_the_wheel_over_the_window(string direction, int amount, int notches)
    {
        var fake = new FakePlatform();
        var wheel = new OnlyAWheel(fake.Windows.Foreground());
        var (outcome, _) = await Run(fake, new ScrollHandler(fake.Platform with { Pointer = wheel }), IntentAction.Scroll, args: new JsonObject { ["direction"] = direction, ["amount"] = amount });
        Assert.Equal([(500, 400, notches)], wheel.Turned);
        // Nobody knows whether anything moved.
        Assert.Equal((ActionStatus.Done, ExecMethod.Mouse, (bool?)false), (outcome.Status, outcome.Method, outcome.Verified));
        Assert.Equal(direction, outcome.Say!.Args["direction"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_wheel_is_not_turned_over_another_window()
    {
        var fake = new FakePlatform();
        var wheel = new OnlyAWheel(777);
        fake.Windows.Add(777, 7770, "chrome", "On top", "Chrome_WidgetWin_1");
        var (outcome, _) = await Run(fake, new ScrollHandler(fake.Platform with { Pointer = wheel }), IntentAction.Scroll);
        Assert.Equal(ActionErrors.PatternMissing, outcome.Error);
        Assert.Empty(wheel.Turned);
    }

    private sealed class OnlyAWheel(nint under) : IPointer
    {
        public List<(int X, int Y, int Notches)> Turned { get; } = [];
        public nint WindowAt(int x, int y) => under;
        public bool Click(int x, int y) => throw new InvalidOperationException("no click");
        public IReadOnlyList<int>? WindowRect(nint window) => [100, 100, 800, 600];

        public bool Wheel(int x, int y, int notches)
        {
            Turned.Add((x, y, notches));
            return true;
        }
    }

    // ---- open_app / switch_app -------------------------------------------------------------

    /// <summary>28 Dec 2026: "open recycle bin" three times, "no app is called that".</summary>
    [Theory]
    [InlineData("recycle bin")]
    [InlineData("Recycle Bin")]
    [InlineData("trash")]
    public async Task The_recycle_bin_opens_though_a_folder_is_open(string said)
    {
        var fake = new FakePlatform();
        fake.Windows.Add(6, 600, "explorer", "Downloads - File Explorer", "CabinetWClass");
        fake.Launcher.OnStart = _ => fake.Windows.Add(7, 600, "explorer", "Recycle Bin - File Explorer", "CabinetWClass");
        var (outcome, _) = await Run(fake, new OpenAppHandler(fake.Platform), IntentAction.OpenApp, args: App(said));
        Assert.Equal(["explorer.exe shell:RecycleBinFolder"], fake.Launcher.Started);
        Assert.Equal((ActionStatus.Done, "Recycle Bin"), (outcome.Status, Text(outcome.Say!, "app")));
        Assert.Equal("File Explorer", AppTable.ForProcess("explorer")!.Name);
    }

    /// <summary>28 Dec 2026, 20:28 to 20:29: "open downloads folder" three times, each time heard right.</summary>
    [Theory]
    [InlineData("downloads", "Downloads", "shell:Downloads")]
    [InlineData("downloads folder", "Downloads", "shell:Downloads")]
    [InlineData("to downloads", "Downloads", "shell:Downloads")] // the plan of "open file explorer and go to downloads"
    [InlineData("the Downloads folder.", "Downloads", "shell:Downloads")]
    [InlineData("my documents", "Documents", "shell:Personal")]
    [InlineData("pictures", "Pictures", "shell:My Pictures")]
    [InlineData("music folder", "Music", "shell:My Music")]
    [InlineData("videos folder", "Videos", "shell:My Video")]
    [InlineData("desktop folder", "Desktop", "shell:Desktop")]
    public async Task The_users_folders_open_by_name(string said, string name, string place)
    {
        var fake = new FakePlatform();
        fake.Windows.Add(6, 600, "explorer", $"{name} 2024 - File Explorer", "CabinetWClass"); // another folder
        fake.Launcher.OnStart = _ => fake.Windows.Add(7, 600, "explorer", $"{name} - File Explorer", "CabinetWClass");
        var (outcome, _) = await Run(fake, new OpenAppHandler(fake.Platform), IntentAction.OpenApp, args: App(said));
        Assert.Equal([$"explorer.exe {place}"], fake.Launcher.Started);
        Assert.Equal((ActionStatus.Done, name), (outcome.Status, Text(outcome.Say!, "app")));
    }

    [Fact]
    public async Task A_folder_that_is_open_is_brought_to_the_front_also_with_more_tabs()
    {
        var fake = new FakePlatform();
        fake.Windows.Add(7, 600, "explorer", "Downloads and 2 more tabs - File Explorer", "CabinetWClass");
        var (outcome, _) = await Run(fake, new OpenAppHandler(fake.Platform), IntentAction.OpenApp, args: App("downloads"));
        Assert.Empty(fake.Launcher.Started);
        Assert.Equal((SayKeys.AppSwitched, (nint)7), (outcome.Say!.Key, fake.Windows.ForegroundHandle));
    }

    /// <summary>Windows 11 can show it as another tab of a window that was open: its title changes, and there is no new window.</summary>
    [Fact]
    public async Task A_folder_that_comes_as_a_tab_of_an_open_window_has_opened()
    {
        var fake = new FakePlatform();
        fake.Windows.Add(6, 600, "explorer", "Home - File Explorer", "CabinetWClass");
        fake.Launcher.OnStart = _ =>
        {
            fake.Windows.Remove(6);
            fake.Windows.Add(6, 600, "explorer", "Downloads and 1 more tab - File Explorer", "CabinetWClass");
        };
        var (outcome, _) = await Run(fake, new OpenAppHandler(fake.Platform), IntentAction.OpenApp, args: App("downloads folder"));
        Assert.Equal((ActionStatus.Done, "Downloads"), (outcome.Status, Text(outcome.Say!, "app")));
    }

    [Theory]
    [InlineData("music")]   // an app can be called that
    [InlineData("desktop")]
    [InlineData("my word")]
    [InlineData("downloads 2024")]
    public void What_can_mean_something_else_is_no_folder(string said) => Assert.Null(AppTable.Find(said));

    /// <summary>28 Dec 2026, 20:36: "no app is called claude."</summary>
    [Theory]
    [InlineData("claude.", "claude")]
    [InlineData("“Claude”?", "claude")]
    [InlineData("Paint.NET", "paint.net")]
    [InlineData("Notepad++", "notepad++")]
    public void A_name_is_looked_for_without_the_end_of_its_sentence(string said, string expected) => Assert.Equal(expected, AppTable.Simplify(said));

    [Fact]
    public async Task Open_an_unknown_app_is_app_not_found()
    {
        var fake = new FakePlatform();

        var (outcome, _) = await Run(fake, new OpenAppHandler(fake.Platform), IntentAction.OpenApp, args: App("minesweeper"));

        Assert.Equal(ActionStatus.Failed, outcome.Status);
        Assert.Equal(ActionErrors.AppNotFound, outcome.Error);
        Assert.Equal(SayKeys.FailedAppNotFound, outcome.Say!.Key);
        Assert.Equal("minesweeper", Text(outcome.Say, "app"));
        Assert.Empty(fake.Launcher.Started);
    }

    [Fact]
    public async Task Open_starts_the_app_and_waits_for_its_window()
    {
        var fake = new FakePlatform();
        fake.Launcher.OnStart = _ => fake.Windows.Add(5, 500, "Notepad", "Untitled - Notepad", "Notepad");

        var (outcome, _) = await Run(fake, new OpenAppHandler(fake.Platform), IntentAction.OpenApp, args: App("notepad"));

        Assert.Equal(["notepad.exe"], fake.Launcher.Started);
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(ExecMethod.Shell, outcome.Method);
        Assert.True(outcome.Verified);
        Assert.Equal(SayKeys.AppOpened, outcome.Say!.Key);
        Assert.Equal("Notepad", Text(outcome.Say, "app"));
    }

    [Fact]
    public async Task Open_word_starts_it_with_a_blank_document()
    {
        var fake = new FakePlatform();
        fake.Launcher.OnStart = _ => fake.Windows.Add(4, 400, "WINWORD", "Document1 - Word", "OpusApp");

        var (outcome, _) = await Run(fake, new OpenAppHandler(fake.Platform), IntentAction.OpenApp, args: App("word"));

        Assert.Equal(["winword.exe /w"], fake.Launcher.Started);
        Assert.Equal(SayKeys.AppOpened, outcome.Say!.Key);
        Assert.Equal("Word", Text(outcome.Say, "app"));
    }

    [Fact]
    public async Task Open_that_never_shows_a_window_is_app_didnt_open()
    {
        var fake = new FakePlatform();

        var (outcome, _) = await Run(fake, new OpenAppHandler(fake.Platform), IntentAction.OpenApp, args: App("notepad"));

        Assert.Equal(ActionErrors.AppDidntOpen, outcome.Error);
        Assert.False(outcome.Verified);
        Assert.Equal(SayKeys.FailedAppDidntOpen, outcome.Say!.Key);
    }

    // ---- 28 Dec 2026: "open Wispr Flow" held up everything that was said for 8 s ----

    private static ActPlatform SlowToOpen(FakePlatform fake, bool waits) => fake.Platform with
    {
        Timings = FakePlatform.Fast with { OpenWait = TimeSpan.FromSeconds(3), OpenWaitWhenAsked = TimeSpan.FromMilliseconds(60) },
        Opening = new SlowOpening { SomethingWaits = () => waits },
    };

    [Fact]
    public async Task Open_goes_on_in_the_background_when_something_else_was_said()
    {
        var fake = new FakePlatform();
        var platform = SlowToOpen(fake, waits: true);

        var (outcome, _) = await Run(fake, new OpenAppHandler(platform), IntentAction.OpenApp, args: App("notepad"));

        Assert.Equal((ActionStatus.Done, null, "opening"), (outcome.Status, outcome.Verified, outcome.StateAfter));
        Assert.Equal(SayKeys.AppOpening, outcome.Say!.Key);
        Assert.Equal("Notepad", Text(outcome.Say, "app"));
        Assert.False(platform.Opening.Coming.IsCompleted); // what is for the window in front waits for this
        fake.Windows.Add(5, 500, "Notepad", "Untitled - Notepad", "Notepad");
        Assert.True(await platform.Opening.Coming.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task Open_waits_for_the_window_as_long_as_nothing_else_was_said()
    {
        var fake = new FakePlatform();
        var platform = SlowToOpen(fake, waits: false);
        fake.Launcher.OnStart = _ => Task.Delay(300).ContinueWith(_ => fake.Windows.Add(5, 500, "Notepad", "Untitled - Notepad", "Notepad"));

        var (outcome, _) = await Run(fake, new OpenAppHandler(platform), IntentAction.OpenApp, args: App("notepad"));

        Assert.Equal(SayKeys.AppOpened, outcome.Say!.Key);
        Assert.True(platform.Opening.Coming.IsCompleted);
    }

    [Fact]
    public async Task An_app_that_never_comes_is_known_in_the_background_too()
    {
        var fake = new FakePlatform();
        var platform = SlowToOpen(fake, waits: true) with { Timings = FakePlatform.Fast with { OpenWaitWhenAsked = TimeSpan.FromMilliseconds(20) } };
        await Run(fake, new OpenAppHandler(platform), IntentAction.OpenApp, args: App("notepad"));
        Assert.False(await platform.Opening.Coming.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task An_opening_inside_another_action_always_waits_for_the_window()
    {
        // A web search opens the browser and types into it: ending early would type into the window before.
        var fake = new FakePlatform();
        var (outcome, _) = await Run(fake, new OpenAppHandler(SlowToOpen(fake, waits: true) with { Timings = FakePlatform.Fast with { OpenWaitWhenAsked = TimeSpan.Zero } }), IntentAction.Open, args: App("notepad"));
        Assert.Equal(ActionErrors.AppDidntOpen, outcome.Error);
    }

    [Fact]
    public async Task Open_an_app_that_is_already_open_switches_to_it()
    {
        var fake = new FakePlatform();
        fake.Windows.Add(2, 200, "WINWORD", "Report.docx - Word", "OpusApp");

        var (outcome, context) = await Run(fake, new OpenAppHandler(fake.Platform), IntentAction.OpenApp, args: App("Microsoft  Word"));

        Assert.Empty(fake.Launcher.Started);
        Assert.Equal(2, fake.Windows.ForegroundHandle);
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(SayKeys.AppSwitched, outcome.Say!.Key);
        Assert.Equal("Word", Text(outcome.Say, "app"));
        Assert.Contains(context.Notes, n => n.Contains("already has a window", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Open_file_explorer_ignores_the_taskbar_and_settings_is_found_in_its_frame()
    {
        var fake = new FakePlatform();
        fake.Windows.Add(8, 800, "explorer", "", "Shell_TrayWnd");
        fake.Windows.Add(7, 700, "ApplicationFrameHost", "Settings", "ApplicationFrameWindow");
        fake.Launcher.OnStart = _ => fake.Windows.Add(6, 800, "explorer", "Home - File Explorer", "CabinetWClass");

        var (explorer, _) = await Run(fake, new OpenAppHandler(fake.Platform), IntentAction.OpenApp, args: App("file explorer"));
        var (settings, _) = await Run(fake, new OpenAppHandler(fake.Platform), IntentAction.OpenApp, args: App("settings"));

        Assert.Equal(["explorer.exe"], fake.Launcher.Started);
        Assert.Equal(SayKeys.AppOpened, explorer.Say!.Key);
        Assert.Equal(SayKeys.AppSwitched, settings.Say!.Key);
        Assert.Equal(7, fake.Windows.ForegroundHandle);
    }

    [Fact]
    public async Task Open_when_the_shell_cannot_start_it_is_app_not_found()
    {
        var fake = new FakePlatform();
        fake.Launcher.OnStart = _ => throw new Win32Exception(2, "The system cannot find the file specified");

        var (outcome, _) = await Run(fake, new OpenAppHandler(fake.Platform), IntentAction.OpenApp, args: App("word"));

        Assert.Equal(ActionErrors.AppNotFound, outcome.Error);
        Assert.Equal(ExecMethod.Shell, outcome.Method);
    }

    [Fact]
    public async Task Open_skips_the_pre_flight_checks()
    {
        var fake = new FakePlatform();
        fake.FocusOtherApp();
        fake.Windows.Elevated.Add(200);
        fake.Launcher.OnStart = _ => fake.Windows.Add(5, 500, "Notepad", "Untitled - Notepad", "Notepad");

        var (outcome, _) = await Run(fake, new OpenAppHandler(fake.Platform), IntentAction.OpenApp, args: App("notepad"));

        Assert.Equal(ActionStatus.Done, outcome.Status);
    }

    [Fact]
    public async Task Switch_to_the_app_in_front_is_already()
    {
        var fake = new FakePlatform();

        var (outcome, _) = await Run(fake, new SwitchAppHandler(fake.Platform), IntentAction.SwitchApp, args: App("outlook"));

        Assert.Equal(ActionStatus.Already, outcome.Status);
        Assert.Equal(SayKeys.AppSwitched, outcome.Say!.Key);
        Assert.Empty(fake.Windows.Calls);
    }

    [Fact]
    public async Task Switch_restores_a_minimized_window_and_brings_it_to_the_front()
    {
        var fake = new FakePlatform();
        fake.Windows.Add(2, 200, "WINWORD", "Report.docx - Word", "OpusApp");
        fake.Windows.Minimized.Add(2);

        var (outcome, _) = await Run(fake, new SwitchAppHandler(fake.Platform), IntentAction.SwitchApp, args: App("word"));

        Assert.Equal(["Restore:2", "BringToFront:2"], fake.Windows.Calls);
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(ExecMethod.Win32, outcome.Method);
        Assert.True(outcome.Verified);
        Assert.Equal(("minimized", "foreground"), (outcome.StateBefore, outcome.StateAfter));
    }

    [Fact]
    public async Task Switch_finds_an_unknown_app_by_window_title()
    {
        var fake = new FakePlatform();
        fake.Windows.Add(3, 300, "ApplicationFrameHost", "WhatsApp", "ApplicationFrameWindow");

        var (outcome, _) = await Run(fake, new SwitchAppHandler(fake.Platform), IntentAction.SwitchApp, args: App("whatsapp"));

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(3, fake.Windows.ForegroundHandle);
    }

    [Fact]
    public async Task Switch_that_windows_refuses_is_not_changed()
    {
        var fake = new FakePlatform();
        fake.Windows.Add(2, 200, "WINWORD", "Report.docx - Word", "OpusApp");
        fake.Windows.BringToFrontWorks = false;

        var (outcome, _) = await Run(fake, new SwitchAppHandler(fake.Platform), IntentAction.SwitchApp, args: App("word"));

        Assert.Equal(ActionErrors.NotChanged, outcome.Error);
        Assert.False(outcome.Verified);
    }

    /// <summary>28 Dec 2026: "switch to Chrome" failed because it was closed, and the user said "open Chrome".</summary>
    [Fact]
    public async Task Switch_to_an_app_that_is_not_open_opens_it()
    {
        var fake = new FakePlatform();
        fake.Launcher.OnStart = _ => fake.Windows.Add(5, 500, "Notepad", "Untitled - Notepad", "Notepad");

        var (outcome, context) = await Run(fake, new SwitchAppHandler(fake.Platform), IntentAction.SwitchApp, args: App("notepad."));

        Assert.Equal(["notepad.exe"], fake.Launcher.Started);
        Assert.Equal((ActionStatus.Done, SayKeys.AppOpened), (outcome.Status, outcome.Say!.Key));
        Assert.Contains(context.Notes, n => n.Contains("opening it", StringComparison.Ordinal));
        Assert.Equal(new ExecutorOptions().OpenAppTimeout, new ExecutorOptions().TimeoutFor(IntentAction.SwitchApp));
    }

    [Theory]
    [InlineData("word", SwitchAppHandler.OnlyIfOpenArg, "true")] // "switch to word and close it"
    [InlineData("word", "source", "slm")]                         // a plan has its own way on
    [InlineData("minesweeper", null, null)]                       // not on this PC
    public async Task Switch_does_not_open_what_is_only_to_be_closed_or_is_not_there(string app, string? arg, string? value)
    {
        var fake = new FakePlatform();
        var args = App(app);
        if (arg is not null) args[arg] = value;

        var (outcome, _) = await Run(fake, new SwitchAppHandler(fake.Platform), IntentAction.SwitchApp, args: args);

        Assert.Equal(ActionErrors.AppNotFound, outcome.Error);
        Assert.Empty(fake.Launcher.Started);
    }

    // ---- minimize / close ------------------------------------------------------------------

    [Fact]
    public async Task Minimize_uses_the_window_pattern_and_undoes_by_switching_back()
    {
        var fake = new FakePlatform();
        fake.Window.OnSetWindowState = state =>
        {
            fake.Window.WindowState = state;
            if (state == WindowVisual.Minimized) fake.Windows.Minimized.Add(1);
        };

        var (outcome, _) = await Run(fake, new MinimizeHandler(fake.Platform), IntentAction.MinimizeWindow);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(ExecMethod.UiAutomation, outcome.Method);
        Assert.Equal(("normal", "minimized"), (outcome.StateBefore, outcome.StateAfter));
        Assert.Equal(SayKeys.WindowMinimized, outcome.Say!.Key);
        Assert.Equal(IntentAction.SwitchApp, outcome.Undo!.Action);
        Assert.Equal("Outlook", outcome.Undo.Args["app"]!.GetValue<string>());
    }

    [Fact]
    public async Task Minimize_falls_back_to_show_window()
    {
        var fake = new FakePlatform();
        fake.Window.OnSetWindowState = _ => { };

        var (outcome, context) = await Run(fake, new MinimizeHandler(fake.Platform), IntentAction.MinimizeWindow);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(ExecMethod.Win32, outcome.Method);
        Assert.Contains("Minimize:1", fake.Windows.Calls);
        Assert.Contains(context.Notes, n => n.Contains("ShowWindow", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Close_that_closes_is_verified()
    {
        var fake = new FakePlatform();
        fake.Window.OnClose = () => fake.Windows.Remove(1);

        var (outcome, _) = await Run(fake, new CloseWindowHandler(fake.Platform), IntentAction.CloseWindow);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(ExecMethod.UiAutomation, outcome.Method);
        Assert.True(outcome.Verified);
        Assert.Equal(("open", "closed"), (outcome.StateBefore, outcome.StateAfter));
        Assert.Equal(SayKeys.WindowClosed, outcome.Say!.Key);
        Assert.Equal("Outlook", Text(outcome.Say, "app"));
    }

    [Fact]
    public async Task Close_that_shows_a_save_dialog_is_done_but_not_verified()
    {
        var fake = new FakePlatform();
        fake.Window.OnClose = () => fake.Windows.Add(9, 100, "OUTLOOK", "Microsoft Outlook", "#32770");

        var (outcome, _) = await Run(fake, new CloseWindowHandler(fake.Platform), IntentAction.CloseWindow);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.False(outcome.Verified);
        Assert.Equal("dialog", outcome.StateAfter);
        Assert.Equal(SayKeys.CloseDialogShown, outcome.Say!.Key);
    }

    [Fact]
    public async Task Close_that_shows_a_dialog_inside_the_window_is_also_dialog_shown()
    {
        var fake = new FakePlatform();
        fake.Window.OnClose = () => fake.Window.ChildWindows = 1;

        var (outcome, _) = await Run(fake, new CloseWindowHandler(fake.Platform), IntentAction.CloseWindow);

        Assert.Equal(SayKeys.CloseDialogShown, outcome.Say!.Key);
        Assert.False(outcome.Verified);
    }

    [Fact]
    public async Task Close_without_the_window_pattern_posts_wm_close()
    {
        var fake = new FakePlatform();
        fake.Window.WindowState = null;
        fake.Windows.OnPostClose = handle => fake.Windows.Remove(handle);

        var (outcome, _) = await Run(fake, new CloseWindowHandler(fake.Platform), IntentAction.CloseWindow);

        Assert.Equal(["PostClose:1"], fake.Windows.Calls);
        Assert.Equal(ExecMethod.Win32, outcome.Method);
        Assert.True(outcome.Verified);
        Assert.DoesNotContain("CloseWindow", fake.Window.Calls);
    }

    [Fact]
    public async Task Close_that_throws_falls_back_to_wm_close()
    {
        var fake = new FakePlatform();
        fake.Window.OnClose = () => throw new InvalidOperationException("window pattern not available");
        fake.Windows.OnPostClose = handle => fake.Windows.Remove(handle);

        var (outcome, context) = await Run(fake, new CloseWindowHandler(fake.Platform), IntentAction.CloseWindow);

        Assert.Equal(ExecMethod.Win32, outcome.Method);
        Assert.Equal(SayKeys.WindowClosed, outcome.Say!.Key);
        Assert.Contains(context.Notes, n => n.Contains("WM_CLOSE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Close_on_the_desktop_closes_nothing()
    {
        var fake = new FakePlatform();
        fake.Windows.Add(5, 500, "explorer", "Program Manager", "Progman");
        fake.Windows.ForegroundHandle = 5;
        var desktop = new FakeUiElement { Name = "Program Manager", ControlType = "Pane", WindowHandle = 5, ProcessId = 500 };
        fake.Tree.Windows[5] = desktop;
        fake.Screen = fake.Screen with { FocusedApp = new FocusedApp("explorer.exe", "File Explorer", "Program Manager") };

        var (outcome, _) = await Run(fake, new CloseWindowHandler(fake.Platform), IntentAction.CloseWindow);

        Assert.Equal(ActionErrors.TargetGone, outcome.Error);
        Assert.Empty(fake.Windows.Calls); // no WM_CLOSE: Windows would ask whether to shut down
        Assert.Empty(desktop.Calls);
    }

    [Fact]
    public async Task Close_that_leaves_the_window_open_says_still_open()
    {
        var fake = new FakePlatform();

        var (outcome, _) = await Run(fake, new CloseWindowHandler(fake.Platform), IntentAction.CloseWindow);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.False(outcome.Verified);
        Assert.Equal(SayKeys.CloseStillOpen, outcome.Say!.Key);
    }

    [Fact]
    public async Task Close_an_elevated_window_is_blocked_before_any_call()
    {
        var fake = new FakePlatform();
        fake.Windows.Elevated.Add(100);

        var (outcome, _) = await Run(fake, new CloseWindowHandler(fake.Platform), IntentAction.CloseWindow);

        Assert.Equal(ActionStatus.Blocked, outcome.Status);
        Assert.Equal(ActionErrors.ElevatedWindow, outcome.Error);
        Assert.Empty(fake.Window.Calls);
        Assert.Empty(fake.Windows.Calls);
    }

    /// <summary>A dialog of the same app (window 9, process 100) in front: the save prompt, or any other.</summary>
    private static FakeUiElement DialogInFront(FakePlatform fake)
    {
        var prompt = new FakeUiElement
        {
            Name = "Microsoft Outlook", ControlType = "Window", WindowHandle = 9, ProcessId = 100, WindowState = WindowVisual.Normal,
        };
        fake.Tree.Windows[9] = prompt;
        fake.Windows.ForegroundHandle = 9;
        return prompt;
    }

    [Fact]
    public async Task Close_again_on_the_save_prompt_the_close_opened_leaves_it_to_be_answered()
    {
        // Word: "close word" opened "Save changes?"; "close window" on it pressed its Cancel, the
        // next "close window" asked again, round and round. Now the prompt stays for the user.
        var fake = new FakePlatform();
        fake.Window.OnClose = () => fake.Windows.Add(9, 100, "OUTLOOK", "Microsoft Outlook", "#32770");
        var handler = new CloseWindowHandler(fake.Platform);

        var (first, _) = await Run(fake, handler, IntentAction.CloseWindow);
        var prompt = DialogInFront(fake);
        var (second, context) = await Run(fake, handler, IntentAction.CloseWindow);

        Assert.Equal(SayKeys.CloseDialogShown, first.Say!.Key);
        Assert.Equal(ActionStatus.Blocked, second.Status);
        Assert.Equal(ActionErrors.DialogWaiting, second.Error);
        Assert.Equal(SayKeys.CloseAnswerDialog, second.Say!.Key);
        Assert.Equal("Outlook", Text(second.Say, "app"));
        Assert.Empty(prompt.Calls);                  // not closed: that is its Cancel
        Assert.True(fake.Windows.Exists(9));
        Assert.Contains(context.Notes, n => n.Contains("not closed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Close_again_on_a_window_still_holding_the_dialog_its_close_opened_is_left_too()
    {
        var fake = new FakePlatform();
        fake.Window.OnClose = () => fake.Window.ChildWindows = 1;
        var handler = new CloseWindowHandler(fake.Platform);

        await Run(fake, handler, IntentAction.CloseWindow);
        fake.Window.Calls.Clear();
        var (again, _) = await Run(fake, handler, IntentAction.CloseWindow);

        Assert.Equal(ActionStatus.Blocked, again.Status);
        Assert.Equal(SayKeys.CloseAnswerDialog, again.Say!.Key);
        Assert.Empty(fake.Window.Calls);
    }

    [Fact]
    public async Task Once_the_save_prompt_is_answered_close_works_again()
    {
        var fake = new FakePlatform();
        fake.Window.OnClose = () => fake.Windows.Add(9, 100, "OUTLOOK", "Microsoft Outlook", "#32770");
        var handler = new CloseWindowHandler(fake.Platform);
        await Run(fake, handler, IntentAction.CloseWindow);

        fake.Windows.Remove(9);                      // answered Cancel with the mouse: the app is in front again
        fake.Window.OnClose = () => fake.Windows.Remove(1);
        var (again, _) = await Run(fake, handler, IntentAction.CloseWindow);

        Assert.Equal(ActionStatus.Done, again.Status);
        Assert.Equal(SayKeys.WindowClosed, again.Say!.Key);
        Assert.Equal(["CloseWindow", "CloseWindow"], fake.Window.Calls);
    }

    [Fact]
    public async Task A_dialog_the_close_did_not_open_still_closes()
    {
        // An Options dialog the user opened: "close window" closes it, as before.
        var fake = new FakePlatform();
        fake.Windows.Add(9, 100, "OUTLOOK", "Options", "#32770");
        var options = DialogInFront(fake);
        options.OnClose = () => fake.Windows.Remove(9);

        var (outcome, _) = await Run(fake, new CloseWindowHandler(fake.Platform), IntentAction.CloseWindow);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(SayKeys.WindowClosed, outcome.Say!.Key);
        Assert.Equal(["CloseWindow"], options.Calls);
    }

    // ---- keys ------------------------------------------------------------------------------

    [Fact]
    public async Task Copy_is_verified_by_the_clipboard_sequence()
    {
        var fake = new FakePlatform();
        fake.Input.OnPress = _ => fake.Windows.Clipboard++;

        var (outcome, _) = await Run(fake, new KeysHandler(fake.Platform), IntentAction.Copy);

        Assert.Equal(["Ctrl+C"], fake.Input.Pressed);
        Assert.Equal(ExecMethod.Keyboard, outcome.Method);
        Assert.True(outcome.Verified);
        Assert.Equal(SayKeys.CopyDone, outcome.Say!.Key);
    }

    /// <summary>29 Dec 2026: Ctrl+C in a console with nothing selected ends the program that runs in it.</summary>
    [Theory]
    [InlineData("WindowsTerminal", "Ctrl+Shift+C")]
    [InlineData("powershell", "Ctrl+Insert")]
    [InlineData("notepad", "Ctrl+C")]
    public async Task Copying_in_a_console_ends_no_program(string process, string keys)
    {
        var fake = new FakePlatform();
        fake.FocusOtherApp(process);
        fake.Screen = fake.Screen with { FocusedApp = new FocusedApp(process + ".exe", process, process) };

        await Run(fake, new KeysHandler(fake.Platform), IntentAction.Copy);

        Assert.Equal([keys], fake.Input.Pressed);
    }

    [Fact]
    public async Task Copy_with_nothing_selected_is_not_verified()
    {
        var fake = new FakePlatform();

        var (outcome, _) = await Run(fake, new KeysHandler(fake.Platform), IntentAction.Copy);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.False(outcome.Verified);
    }

    [Theory]
    [InlineData(IntentAction.Paste, "Ctrl+V", SayKeys.PasteDone, true)]
    [InlineData(IntentAction.GoBack, "Alt+Left", SayKeys.GoBackDone, false)]
    [InlineData(IntentAction.NewParagraph, "Enter", SayKeys.NewParagraphDone, true)]
    public async Task Shortcut_keys(IntentAction action, string keys, string sayKey, bool undoable)
    {
        var fake = new FakePlatform();

        var (outcome, _) = await Run(fake, new KeysHandler(fake.Platform), action);

        Assert.Equal([keys], fake.Input.Pressed);
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Null(outcome.Verified);
        Assert.Equal(sayKey, outcome.Say!.Key);
        Assert.Equal(undoable, outcome.Undo is { Action: IntentAction.Undo });
    }

    [Fact]
    public async Task Select_all_presses_ctrl_a_and_other_selects_are_not_supported()
    {
        var fake = new FakePlatform();

        var (all, _) = await Run(fake, new KeysHandler(fake.Platform), IntentAction.Select, args: new JsonObject { ["scope"] = "all" });
        var (word, _) = await Run(fake, new KeysHandler(fake.Platform), IntentAction.Select, args: new JsonObject { ["scope"] = "word" });
        var (bare, _) = await Run(fake, new KeysHandler(fake.Platform), IntentAction.Select);

        Assert.Equal(["Ctrl+A"], fake.Input.Pressed);
        Assert.Equal(SayKeys.SelectAll, all.Say!.Key);
        Assert.All([word, bare], o =>
        {
            Assert.Equal(ActionStatus.NotSupported, o.Status);
            Assert.Equal(ActionErrors.UnknownAction, o.Error);
            Assert.Equal("select", Text(o.Say, "action"));
        });
    }

    [Fact]
    public async Task New_line_is_shift_enter_in_rich_text_and_enter_elsewhere()
    {
        var fake = new FakePlatform();
        await Run(fake, new KeysHandler(fake.Platform), IntentAction.NewLine);

        fake.Screen = Screens.Outlook(field: new FocusedField("Notes", "Edit", FieldKind.PlainText, IsPassword: false));
        await Run(fake, new KeysHandler(fake.Platform), IntentAction.NewLine);

        Assert.Equal(["Shift+Enter", "Enter"], fake.Input.Pressed);
    }

    [Theory]
    [InlineData(IntentAction.NewLine)]
    [InlineData(IntentAction.NewParagraph)]
    public async Task Enter_in_a_terminal_is_blocked(IntentAction action)
    {
        var fake = new FakePlatform();
        fake.Screen = Screens.Outlook(field: new FocusedField("Terminal", "Document", FieldKind.Terminal, IsPassword: false));

        var (outcome, _) = await Run(fake, new KeysHandler(fake.Platform), action);

        Assert.Equal(ActionStatus.Blocked, outcome.Status);
        Assert.Equal(ActionErrors.TerminalEnter, outcome.Error);
        Assert.Empty(fake.Input.Pressed);
    }

    [Fact]
    public async Task Keys_wait_for_held_modifiers_then_block()
    {
        var fake = new FakePlatform();
        fake.Input.Held = () => ["Ctrl"];

        var (outcome, _) = await Run(fake, new KeysHandler(fake.Platform), IntentAction.Paste);

        Assert.Equal(ActionErrors.KeysHeld, outcome.Error);
        Assert.Equal("Ctrl", outcome.Say!.Args["keys"]![0]!.GetValue<string>());
        Assert.Empty(fake.Input.Pressed);
    }

    [Fact]
    public async Task Keys_are_not_sent_to_another_app()
    {
        var fake = new FakePlatform();
        fake.FocusOtherApp();

        var (outcome, _) = await Run(fake, new KeysHandler(fake.Platform), IntentAction.Paste);

        Assert.Equal(ActionErrors.FocusChanged, outcome.Error);
        Assert.Empty(fake.Input.Pressed);
    }

    // ---- type_text -------------------------------------------------------------------------

    [Fact]
    public async Task Type_text_types_and_says_what_was_typed()
    {
        var fake = new FakePlatform();

        var (outcome, _) = await Run(fake, new TypeTextHandler(fake.Platform), Intents.Dictation("hello world"));

        Assert.Equal(["hello world"], fake.Input.Typed);
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(ExecMethod.Keyboard, outcome.Method);
        Assert.True(outcome.Verified); // it stands right before the cursor
        Assert.False(outcome.Sensitive);
        Assert.Equal(SayKeys.Typed, outcome.Say!.Key);
        Assert.Equal(11, Number(outcome.Say, "chars"));
        Assert.Equal("hello world", Text(outcome.Say, "text"));
        Assert.Equal(IntentAction.Undo, outcome.Undo!.Action);
        Assert.Equal(11, outcome.TextLength);
    }

    [Fact]
    public async Task Type_text_into_a_password_field_from_the_snapshot_is_sensitive()
    {
        var fake = new FakePlatform();
        fake.Screen = Screens.Outlook(field: new FocusedField("Password", "Edit", FieldKind.PlainText, IsPassword: true));

        var (outcome, _) = await Run(fake, new TypeTextHandler(fake.Platform), Intents.Dictation("hunter2"));

        Assert.True(outcome.Sensitive);
        Assert.Equal(SayKeys.TypedPassword, outcome.Say!.Key);
        Assert.Equal(7, Number(outcome.Say, "chars"));
        Assert.Null(outcome.Say.Args["text"]);
    }

    [Fact]
    public async Task Type_text_into_a_live_password_field_is_sensitive()
    {
        var fake = new FakePlatform();
        fake.Body.IsPassword = true;

        var (outcome, _) = await Run(fake, new TypeTextHandler(fake.Platform), Intents.Dictation("hunter2"));

        Assert.True(outcome.Sensitive);
        Assert.Equal(SayKeys.TypedPassword, outcome.Say!.Key);
    }

    [Fact]
    public async Task Stop_ends_typing_part_way()
    {
        var fake = new FakePlatform();
        var typing = new TaskCompletionSource();
        fake.Input.OnType = cancel =>
        {
            typing.TrySetResult();
            cancel.WaitHandle.WaitOne(Wait);
            cancel.ThrowIfCancellationRequested();
        };
        using var t = new TestExecutor(HandlerSet.Create(fake.Platform), screen: new StaticScreen(fake.Screen));

        var running = t.Executor.Run(Intents.Dictation("a long dictated paragraph"));
        await typing.Task.WaitAsync(Wait);
        var stop = await t.Executor.Run(Intents.Command(IntentAction.Stop)).WaitAsync(Wait);

        Assert.Equal(SayKeys.Stopped, stop.Say!.Key);
        Assert.Equal(ActionStatus.Cancelled, (await running.WaitAsync(Wait)).Status);
    }

    // ---- the whole set, through the executor -----------------------------------------------

    private static readonly IntentAction[] Unsupported =
    [
        IntentAction.Delete, IntentAction.Restore,
    ];

    [Fact]
    public void The_handler_set_covers_every_action_but_the_unsupported_ones_and_stop()
    {
        var set = HandlerSet.Create(new FakePlatform().Platform);

        var missing = Enum.GetValues<IntentAction>().Where(a => !set.ContainsKey(a)).Order().ToList();

        // delete has a handler for the last dictation ("make that a command"); any other delete is still not_supported.
        Assert.Equal([.. Unsupported.Where(a => a != IntentAction.Delete).Append(IntentAction.Stop).Order()], missing);
    }

    public static TheoryData<IntentAction> UnsupportedActions => new(Unsupported);

    [Theory]
    [MemberData(nameof(UnsupportedActions))]
    public async Task Unsupported_actions_are_not_supported_end_to_end(IntentAction action)
    {
        var fake = new FakePlatform();
        using var t = new TestExecutor(HandlerSet.Create(fake.Platform), screen: new StaticScreen(fake.Screen));

        var result = await t.Executor.Run(Intents.Command(action)).WaitAsync(Wait);

        Assert.Equal(ActionStatus.NotSupported, result.Status);
        Assert.Equal(ActionErrors.UnknownAction, result.Error);
        Assert.Equal(SayKeys.NotSupported, result.Say!.Key);
        Assert.Equal(ContractEnum.ToWire(action), Text(result.Say, "action"));
        Assert.Empty(fake.Input.Pressed);
        ContractSchema.AssertValid(result);
    }

    [Fact]
    public async Task Typing_a_password_end_to_end_never_logs_the_text()
    {
        var fake = new FakePlatform();
        fake.Body.IsPassword = true;
        using var t = new TestExecutor(HandlerSet.Create(fake.Platform), screen: new StaticScreen(fake.Screen));

        var result = await t.Executor.Run(Intents.Dictation("hunter2 swordfish")).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.True(result.Sensitive);
        Assert.Equal(["hunter2 swordfish"], fake.Input.Typed);
        ContractSchema.AssertValid(result);
        var line = JsonNode.Parse(Assert.Single(t.LogLines))!;
        Assert.Equal(17, line["text_length"]!.GetValue<int>());
        Assert.DoesNotContain("swordfish", File.ReadAllText(t.LogPath));
        Assert.DoesNotContain("swordfish", ContractJson.Serialize(result));
    }

    [Fact]
    public async Task Handler_results_through_the_executor_match_the_schema_and_use_known_keys()
    {
        var fake = new FakePlatform();
        var bold = fake.AddControl("Bold", "CheckBox");
        bold.ToggleState = ToggleValue.Off;
        fake.Body.VerticalScrollPercent = 0;
        fake.Launcher.OnStart = _ => fake.Windows.Add(5, 500, "Notepad", "Untitled - Notepad", "Notepad");
        fake.Window.OnClose = () => fake.Windows.Add(9, 100, "OUTLOOK", "Microsoft Outlook", "#32770");
        using var t = new TestExecutor(HandlerSet.Create(fake.Platform), screen: new StaticScreen(fake.Screen));

        Intent[] intents =
        [
            Intents.Command(IntentAction.Toggle, target: Bold),
            Intents.Command(IntentAction.Invoke, target: Intents.Send), // not there: target_gone
            Intents.Command(IntentAction.Scroll, args: new JsonObject { ["amount"] = 2 }),
            Intents.Command(IntentAction.Copy),
            Intents.Command(IntentAction.Select),
            Intents.Command(IntentAction.CloseWindow),
            Intents.Dictation("hello"),
            Intents.Command(IntentAction.OpenApp, args: App("notepad")),
            Intents.Command(IntentAction.OpenApp, args: App("minesweeper")),
        ];
        var results = new List<ActionResult>();
        foreach (var intent in intents)
        {
            var result = await t.Executor.Run(intent).WaitAsync(Wait);
            // Block 9 asks before close_window at any confidence: say yes, so its handler still runs.
            if (result.Status == ActionStatus.NeedsConfirm)
            {
                ContractSchema.AssertValid(result);
                result = await t.Executor.Confirm()!.WaitAsync(Wait);
            }
            results.Add(result);
        }

        Assert.Equal(
            [ActionStatus.Done, ActionStatus.Failed, ActionStatus.Done, ActionStatus.Done, ActionStatus.NotSupported,
             ActionStatus.Done, ActionStatus.Done, ActionStatus.Done, ActionStatus.Failed],
            results.Select(r => r.Status));
        var sayKeys = typeof(SayKeys).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToHashSet();
        foreach (var result in results)
        {
            ContractSchema.AssertValid(result);
            Assert.Contains(result.Say!.Key, sayKeys);
            if (result.Error is { } error) Assert.Contains(error, ActionErrors.All);
        }
    }
}
