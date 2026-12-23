using Assistant.Contracts;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist.V2;

/// <summary>
/// The goal path's request (slm.goal_lane, 22 Dec 2026): a page and solved goals of its own, and the same step words, so
/// <see cref="Read(string)"/> reads the answer. The page every command goes with is not touched: one word changed there
/// changes answers to other commands.
/// </summary>
public sealed partial class ShortPlanner
{
    /// <summary>Room for the goal line and eight steps, one of them with something to write.</summary>
    public const int GoalTokens = 160;

    /// <summary>Most steps the model may write for a goal (a switch is two in the queue: its page, then the switch).</summary>
    public const int GoalLines = 8;

    private const string GoalLine = "goal:";

    public const string GoalSystem = """
        You help someone who cannot use a mouse or keyboard with their Windows PC. They tell you a goal or a situation, not the steps. Decide what would really help them, then write the steps on this PC that get there.

        First line - goal: what is true at the end, in a few words
        Then one step per line, in order, 1 to 6 steps, only from this list, and nothing after the last step:
        open NAME - an app, or their documents, downloads, pictures folder
        minimize NAME, maximize NAME - that app's window
        click NAME - something listed under "On screen", by its exact name
        type TEXT - put these words where the cursor is
        compose WHAT - make up text (a letter, an email, a list, a plan) and write it where the cursor is
        keys COMBO - ctrl+t new tab, ctrl+n new document or email, ctrl+s save, ctrl+p print, ctrl+d bookmark the page, ctrl+w leave the web page, alt+left page before, ctrl+shift+t bring back a closed page, ctrl+j files got from the web, ctrl+l address or search box, ctrl+f find, ctrl+a select all, ctrl+c copy, ctrl+v paste, ctrl+shift+escape what is slowing the PC, win+d hide everything on the screen, win+left and win+right windows side by side, enter, tab, escape
        settings PAGE - network (internet trouble), bluetooth (a new device), storage (a full disk), windows security (a virus, a scam), text size (too small to read), mouse pointer, sound, display, battery, notifications, date and time, printers, camera, windows update, accessibility, startup apps
        volume N, brightness N - 0 to 100
        mute on, mute off
        media play_pause
        switch NAME on, switch NAME off - do not disturb (stops pop ups and pings), night light (warm, easier on the eyes in the evening), dark mode (no white pages), battery saver, magnifier (far away or too small), live captions, bluetooth, wifi, airplane mode (on a flight)
        calc SUM - work out a sum
        new_folder NAME, move NAME > FOLDER, copy NAME, rename NAME > NEW - files listed under "On screen"
        ask QUESTION - they left out something only they know (who, which one, how much); then it is the only step
        none - nothing on a PC helps

        How to:
        - Find something out, or find it online: open Google Chrome, keys ctrl+t, type SEARCH WORDS, keys enter. Search words are what a person would type into a search box, not the sentence they said.
        - Write something: open Word, keys ctrl+n, compose WHAT. An email or a message to someone: open Outlook, keys ctrl+n, compose WHAT. It is left for them to send.
        - Their own mail, meetings, files or notes: open the app that holds them (Outlook, Calendar, File Explorer), never a web search. A file they cannot find: open File Explorer, keys ctrl+f, type NAME, keys enter.
        - Hear music: open Spotify, keys ctrl+l, type WHAT, keys enter.
        - Trouble with this PC, or hard to see or use: the switch or the settings page for exactly that, never a web search.
        - "this", "this page", "this file" is what is in front: use it as it is, do not open another app first.
        - A time or a date to remember: open Clock or open Calendar.
        - Get ready for something: two or three things it needs, such as its app, do not disturb, sound or light.

        Every step must help the goal line. No switch, app or window that the goal does not need. Fewer steps are better. Never delete, send or buy anything, and never close or write in a document they already have open.
        """;

    /// <summary>Solved goals, one of each kind. None is, or is close to, a sentence of any bench.</summary>
    public static readonly IReadOnlyList<(string User, string Assistant)> GoalTurns =
    [
        ("In front: Word\nSaid: my tomato plants are going yellow", "goal: they can read why it happens\nopen Google Chrome\nkeys ctrl+t\ntype why tomato leaves turn yellow\nkeys enter"),
        ("In front: Notepad\nSaid: i'm about to record a voice note", "goal: nothing makes a sound and the recorder is open\nswitch do not disturb on\nmute on\nopen Sound Recorder"),
        ("In front: Google Chrome\nSaid: the sun is right on my screen", "goal: the screen is easy to see\nbrightness 100"),
        ("In front: File Explorer\nOn screen: beach (listitem), hotel bill (listitem), sunset (listitem)\nSaid: photos and bills are all mixed up in here", "goal: photos and bills are in folders of their own\nnew_folder Photos\nnew_folder Bills\nmove beach > Photos\nmove sunset > Photos\nmove hotel bill > Bills"),
        ("In front: Google Chrome\nSaid: we got a scanner for the family papers", "goal: the scanner can be set up\nsettings printers"),
        ("In front: Google Chrome\nSaid: our neighbour is moving away and i never said goodbye", "goal: a goodbye letter is written\nopen Word\nkeys ctrl+n\ncompose goodbye letter to our neighbour who is moving away"),
        ("In front: Google Chrome\nSaid: everyone in the carriage can hear my laptop", "goal: the laptop is silent\nmute on"),
        ("In front: Notepad\nSaid: get us tickets for the match", "goal: know which match\nask Which match is it, and how many tickets do you want?"),
        ("In front: Google Chrome\nSaid: tell the landlord the heating is broken", "goal: an email to the landlord is ready to send\nopen Outlook\nkeys ctrl+n\ncompose email to the landlord saying the heating is broken and asking for a repair"),
        ("In front: Google Chrome\nSaid: that link took me to the wrong place", "goal: the page before is showing\nkeys alt+left"),
        ("In front: Google Chrome\nSaid: my yoga class starts in five minutes", "goal: the class can be seen and heard and nothing interrupts\nswitch do not disturb on\nvolume 70\nbrightness 90\nmaximize Google Chrome"),
        ("In front: Google Chrome\nSaid: the school play is on the ninth", "goal: the date can be put in the calendar\nopen Calendar"),
        ("In front: Notepad\nSaid: six boxes at fourteen pounds each and the man is at the door", "goal: the total is showing\ncalc 6*14"),
        ("In front: Notepad\nSaid: i'd love to hear something calm", "goal: calm music is playing\nopen Spotify\nkeys ctrl+l\ntype calm music\nkeys enter"),
        ("In front: Google Chrome\nSaid: the touchpad jumps about under my hand", "goal: the touchpad can be set right\nsettings touchpad"),
        ("In front: Notepad\nSaid: we're painting the hall and have no ideas", "goal: hall ideas are on screen\nopen Google Chrome\nkeys ctrl+t\ntype hallway paint colour ideas\nkeys enter"),
        ("In front: Notepad\nSaid: well that was a long day", "none"),
    ];

    /// <summary>The same user part as a command gets, so the model sees the screen the same way.</summary>
    public string GoalUser(string heard, ScreenSnapshot screen, PipelineState state, string? after = null) => User(heard, screen, state, after);

    /// <summary>Said after a plan that deletes what nobody asked to delete.</summary>
    public const string NothingDeleted = "Your last plan deletes something. They did not ask for that. Write a plan for the same goal that deletes nothing.\n";

    /// <summary>The goal line's text, or null: what the model says should be true at the end.</summary>
    public static string? GoalOf(string answer) =>
        answer.Split('\n').Select(l => l.Trim()).FirstOrDefault(IsGoalLine) is { } line ? line[GoalLine.Length..].Trim() : null;

    private static bool IsGoalLine(string line) => line.TrimStart().StartsWith(GoalLine, StringComparison.OrdinalIgnoreCase);

    /// <summary>The answer's step lines: without the goal line, up to where it begins to repeat itself or says to ask.</summary>
    public static IReadOnlyList<string> GoalSteps(string answer)
    {
        var kept = new List<string>();
        foreach (var raw in answer.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || IsGoalLine(line)) continue;
            // A round written twice: the second one goes, with the lines of it already kept.
            if (LoopLength([.. kept, line]) is > 0 and var round) return kept[..^(round - 1)];
            if (RepeatsSelf(kept, line)) return kept;
            kept.Add(line);
            if (line.StartsWith("ask ", StringComparison.OrdinalIgnoreCase)) return [line];
        }
        return kept;
    }

    /// <summary>
    /// A line already written, unless it is one that means something each time (keys, type); or two lines or more written
    /// twice in a row ("keys ctrl+t, type x, keys enter, keys ctrl+t, type x, keys enter").
    /// </summary>
    private static bool RepeatsSelf(IReadOnlyList<string> lines, string next)
    {
        if (!Repeats(next) && lines.Contains(next, StringComparer.OrdinalIgnoreCase)) return true;
        return LoopLength([.. lines, next]) > 0;
    }

    private static int LoopLength(IReadOnlyList<string> lines)
    {
        for (var n = 2; n * 2 <= lines.Count; n++)
        {
            if (lines.Skip(lines.Count - n).SequenceEqual(lines.Skip(lines.Count - 2 * n).Take(n), StringComparer.OrdinalIgnoreCase)) return n;
        }
        return 0;
    }

    private static readonly HashSet<string> ExampleTexts = GoalTurns.SelectMany(t => t.Assistant.Split('\n'))
        .Where(l => l.StartsWith("type ", StringComparison.Ordinal) || l.StartsWith("compose ", StringComparison.Ordinal)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The answer writes the words of a solved example (open set, 22 Dec 2026: "sort out my email" gave the example's own
    /// email to a landlord). When fewer than half of them were said, the plan is not used.
    /// </summary>
    public static bool CopiesExample(string answer, string heard)
    {
        var said = TextNorm.Parts(TextNorm.Simplify(heard));
        return GoalSteps(answer).Any(line => ExampleTexts.Contains(line)
            && TextNorm.Parts(TextNorm.Simplify(line)).Skip(1).Where(w => w.Length > 3).ToList() is var words && words.Count(said.Contains) * 2 < words.Count);
    }

    /// <summary>The answer still being written needs no more: it repeats itself, asks, or has all the steps it may have.</summary>
    public static bool GoalWritten(string sofar)
    {
        var end = sofar.LastIndexOf('\n');
        if (end < 0) return false;
        var written = sofar[..end].Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !IsGoalLine(l)).ToList();
        if (written.Count == 0) return false;
        if (written.Count >= GoalLines || written[^1].StartsWith("ask ", StringComparison.OrdinalIgnoreCase) || Bare(written[^1]) == "none") return true;
        return RepeatsSelf(written[..^1], written[^1]);
    }

    /// <summary>
    /// The answer's steps as tool calls. Not the rewrites of <see cref="Read(string, string, ScreenSnapshot?)"/>, which hold
    /// an answer to the words said ("an app not named is not opened"): a goal's words name no step. Only what the screen
    /// says about files is kept (the File Explorer window first, the folder to move to made first).
    /// </summary>
    public IReadOnlyList<SlmToolCall> ReadGoal(string answer, string heard, ScreenSnapshot? screen)
    {
        var calls = Read(string.Join('\n', GoalSteps(answer).Take(GoalLines)));
        return calls.Any(c => c.Name == SlmPlanner.Files) ? OnScreen(calls, screen, heard) : calls;
    }
}
