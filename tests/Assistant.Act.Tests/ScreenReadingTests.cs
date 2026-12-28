using System.ComponentModel;
using System.Runtime.InteropServices;
using Assistant.Act.Execution;
using Assistant.Act.Platform.Windows;
using Assistant.Contracts;
using FlaUI.Core.Tools;
using Seen = Assistant.Act.Platform.Windows.ScreenReading.SeenControl;

namespace Assistant.Act.Tests;

/// <summary>What the live screen model (the Part 3 stand-in) keeps from a UI Automation read.</summary>
public class ScreenReadingTests
{
    [Theory]
    [InlineData("WindowsTerminal", "TermControl", "Document", FieldKind.Terminal)]
    [InlineData("cmd", "ConsoleWindowClass", "Document", FieldKind.Terminal)]
    [InlineData("Code", "Chrome_RenderWidgetHostHWND", "Edit", FieldKind.Code)]
    [InlineData("Notepad", "RichEditD2DPT", "Document", FieldKind.PlainText)]
    [InlineData("WINWORD", "_WwG", "Document", FieldKind.RichText)]
    [InlineData("OUTLOOK", "RichEdit20WPT", "Edit", FieldKind.RichText)]
    [InlineData("mspaint", "Edit", "Edit", FieldKind.PlainText)]
    public void Field_kind_from_process_class_and_type(string process, string className, string controlType, FieldKind expected) =>
        Assert.Equal(expected, ScreenReading.GuessKind(process, className, controlType));

    [Theory]
    [InlineData("WINWORD", "Microsoft Word", "Word")]
    [InlineData("Notepad", "Notepad", "Notepad")]
    [InlineData("OUTLOOK", "Microsoft Outlook", "Outlook")]
    [InlineData("WhatsApp", "WhatsApp", "WhatsApp")]
    [InlineData("someapp", null, "someapp")]
    public void App_name_as_part_2_knows_it(string process, string? description, string expected) =>
        Assert.Equal(expected, ScreenReading.AppName(process, description));

    [Theory]
    [InlineData("mspaint", "Untitled - Paint", "Paint")]          // packaged: no file description
    [InlineData("mspaint.exe", "Untitled - Paint", "Paint")]
    [InlineData("Spotify", "Artist - Song", "Spotify")]           // a title that is not the app's name
    [InlineData("someapp", "", "someapp")]
    public void Without_a_description_the_title_names_the_app_when_the_process_holds_it(string process, string title, string expected) =>
        Assert.Equal(expected, ScreenReading.AppName(process, null, title));

    [Fact]
    public void A_packaged_app_in_application_frame_host_is_named_by_its_title() =>
        Assert.Equal("Calculator", ScreenReading.AppName("ApplicationFrameHost", "Application Frame Host", "Calculator"));

    [Theory]
    [InlineData("Report.docx - Word", "Word")]
    [InlineData("Page - Personal - Microsoft Edge", "Microsoft Edge")]
    [InlineData("Chat | Microsoft Teams", "Microsoft Teams")]
    [InlineData("Calculator", "Calculator")]
    [InlineData("", null)]
    public void Title_app_is_the_titles_last_part(string title, string? expected) =>
        Assert.Equal(expected, ScreenReading.TitleApp(title));

    [Theory]
    [InlineData("Edit", false, true)]
    [InlineData("Document", false, true)]
    [InlineData("Document", true, false)]
    [InlineData("Button", false, false)]
    [InlineData("MenuItem", false, false)]
    public void Only_a_writable_edit_or_document_is_a_text_field(string controlType, bool readOnly, bool expected) =>
        Assert.Equal(expected, ScreenReading.IsTextField(controlType, readOnly));

    /// <summary>
    /// Captured on Windows 11 build 26300 (11 Dec 2026), Notepad on a scratch file: the editor is
    /// still a writable Document (class RichEditD2DPT, name "Text editor", Value and Text patterns,
    /// keyboard focus) inside a Pane "NotepadTextBox". What changed is a lone Alt: Notepad's menu bar
    /// takes the focus ("File", a MenuBarItem), which BringToFront used to send. Both reads:
    /// </summary>
    [Fact]
    public void Notepad_on_26300_is_a_text_field_until_its_menu_has_the_focus()
    {
        Assert.True(ScreenReading.IsTextField("Document", readOnly: false));
        Assert.Equal(FieldKind.PlainText, ScreenReading.GuessKind("Notepad", "RichEditD2DPT", "Document"));
        Assert.False(ScreenReading.IsTextField("MenuItem", readOnly: false)); // MenuBarItem "File" after an Alt tap
        Assert.False(ScreenReading.IsTextField("Pane", readOnly: false));     // NotepadTextBox, the editor's parent
    }

    [Fact]
    public void Controls_are_the_window_then_usable_ones_nearest_the_focus()
    {
        var window = new Seen("Document1 - Word", "Window", "", [0, 0, 1000, 800], [ControlPattern.Window], true, false);
        Seen[] seen =
        [
            new("Far", "Button", "", [900, 700, 20, 20], [ControlPattern.Invoke], true, false),
            new("Bold", "Button", "Bold", [110, 110, 20, 20], [ControlPattern.Toggle], true, false),
            new("Disabled", "Button", "", [100, 100, 20, 20], [ControlPattern.Invoke], false, false),
            new("Hidden", "Button", "", [100, 100, 20, 20], [ControlPattern.Invoke], true, true),
            new("Label", "Text", "", [100, 100, 20, 20], [], true, false),
            new("", "Button", "", [100, 100, 20, 20], [ControlPattern.Invoke], true, false),
            new("Zero size", "Button", "", [100, 100, 0, 0], [ControlPattern.Invoke], true, false),
            new("Italic", "Button", "Italic", [140, 110, 20, 20], [ControlPattern.Toggle], true, false),
        ];

        var controls = ScreenReading.Choose(window, seen, focus: [100, 100, 20, 20], max: 3);

        Assert.Equal(["Document1 - Word", "Bold", "Italic"], controls.Select(c => c.Name));
        Assert.Equal(["c1", "c2", "c3"], controls.Select(c => c.Id));
        Assert.Equal([ControlPattern.Toggle], controls[1].Patterns);
        Assert.Equal([110, 110, 20, 20], controls[1].Rect);
    }

    [Theory]
    [InlineData("Letter.docx - Word", "Word", "Letter.docx")]
    [InlineData("News - Google Chrome", "Google Chrome", "News")]
    [InlineData("Calculator", "Calculator", "")]
    [InlineData("Artist - Song", "Spotify", "Artist - Song")]
    public void A_short_title_leaves_out_the_apps_name(string title, string app, string expected) =>
        Assert.Equal(expected, ScreenReading.ShortTitle(title, app));

    /// <summary>E_UNEXPECTED as FlaUI hands it on: a Win32Exception, thrown in Com.Call (the log of 28 Dec 2026, 15:38:50).</summary>
    private static int AppFails() => Com.Call<int>(() => throw new COMException("", unchecked((int)0x8000FFFF)));

    [Fact]
    public void An_apps_own_failure_while_it_is_read_is_a_screen_that_changed_so_it_is_read_again()
    {
        Assert.Throws<Win32Exception>(() => AppFails());
        var e = Assert.Throws<ActException>(() => ScreenReading.Whole(AppFails));
        Assert.Equal(ActionErrors.TargetGone, e.Error);
        Assert.IsType<Win32Exception>(e.InnerException);
    }

    /// <summary>28 Dec 2026, 17:50: Explorer emptied the Recycle Bin and did not answer, and nine sentences in a row were lost, whatever they were.</summary>
    [Theory]
    [InlineData("ok", "", "whole", "whole")]
    [InlineData("gone ok", "", "whole", "whole whole")]
    [InlineData("gone gone", "ok", "focus", "whole whole focus")]
    [InlineData("busy", "ok", "focus", "whole focus")] // everything a second time would take seconds more
    [InlineData("gone busy", "gone", "unread", "whole whole focus unread")]
    [InlineData("busy", "busy", "unread", "whole focus unread")]
    [InlineData(null, "ok", "focus", "focus")]
    [InlineData(null, "busy", "unread", "focus unread")]
    public void An_app_that_does_not_answer_still_leaves_what_Windows_knows(string? whole, string focus, string expected, string asked)
    {
        var calls = new List<string>();
        var got = ScreenReading.Safely(whole is null ? null : Reads("whole", whole), Reads("focus", focus), Reads("unread", "ok"));
        Assert.Equal((expected, asked), (got, string.Join(' ', calls)));

        Func<string> Reads(string what, string answers)
        {
            var each = new Queue<string>(answers.Split(' '));
            return () =>
            {
                calls.Add(what);
                return each.Dequeue() switch { "gone" => throw ActException.TargetGone("gone"), "busy" => throw ActException.NotResponding("busy"), _ => what };
            };
        }
    }

    [Fact]
    public void A_failure_that_is_not_the_apps_is_not_hidden() =>
        Assert.Throws<InvalidCastException>(() => ScreenReading.Safely<int>(() => throw new InvalidCastException(), () => 1, () => 2));

    /// <summary>An app that has ended or hangs: codes that UiaThread doesn't know, such as RPC_E_DISCONNECTED.</summary>
    [Fact]
    public void A_connection_that_broke_while_it_was_read_is_a_screen_that_changed() =>
        Assert.Equal(ActionErrors.TargetGone, Assert.Throws<ActException>(() => ScreenReading.Whole<int>(() => throw new COMException("", unchecked((int)0x80010108)))).Error);

    [Fact]
    public void A_read_that_works_or_fails_in_another_way_is_left_as_it_is()
    {
        Assert.Equal(5, ScreenReading.Whole(() => 5));
        Assert.Throws<InvalidCastException>(() => ScreenReading.Whole<int>(() => throw new InvalidCastException()));
        var gone = ActException.NotResponding("");
        Assert.Same(gone, Assert.Throws<ActException>(() => ScreenReading.Whole<int>(() => throw gone)));
    }

    [Fact]
    public void An_apps_own_failure_at_the_text_before_the_caret_only_means_no_text()
    {
        Assert.True(ScreenReading.NoTextToGive(Assert.Throws<Win32Exception>(() => AppFails())));
        Assert.False(ScreenReading.NoTextToGive(new InvalidCastException()));
    }
}
