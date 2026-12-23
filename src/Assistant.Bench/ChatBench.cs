using System.Diagnostics;
using System.Globalization;
using System.Text;
using Assistant.Understand;
using Assistant.Understand.Assist;
using Assistant.Understand.Assist.Chat;
using Assistant.Understand.Config;

namespace Assistant.Bench;

/// <summary>
/// Talk and act (21 Dec 2026). <c>speed</c>: how fast the model in understand.yaml writes free text (a fixed
/// 150-word note, --repeat times), alone and with a planner-sized request beside it; the numbers set
/// chat.answer_timeout_ms and chat.compose_timeout_ms. <c>compose</c>: writing requests as the compose step sends
/// them, each answer checked by rules (no preface or afterword, a title when one is asked for, the length within
/// half of what was asked, a layout the typing can use, not cut off). Reports go to logs/bench/.
/// </summary>
public static class ChatBench
{
    private const string SpeedAsk = "a 150 word thank-you note to my neighbours for looking after the cat while we were away";

    public static async Task<int> SpeedAsync(UnderstandData data, BenchOptions options)
    {
        if (await ModelAsync(data) is not { } assist) return 2;
        var chat = data.Config.Chat;
        var request = ChatPrompts.ComposeRequest(chat, SpeedAsk, "write " + SpeedAsk, "Notepad");
        Console.WriteLine($"Speed bench{options.Title}: model {assist.Model}, {options.Repeat} runs, max {request.MaxTokens} tokens");
        await assist.ChatAsync(request with { MaxTokens = 8 }, CancellationToken.None); // warm
        var rows = new List<(string Kind, long Ms, int? Tokens, int Words, bool Cut)>();
        for (var i = 0; i < options.Repeat; i++)
        {
            rows.Add(await TimeAsync("alone", assist, request));
            // The answer request beside it, as a sentence with a question and a note does.
            var beside = assist.ChatAsync(new SlmChatRequest(ChatPrompts.AnswerSystem, [], ChatPrompts.AnswerUser("how are you today", "Notepad", DateTimeOffset.Now), chat.AnswerMaxTokens, chat.Temperature), CancellationToken.None);
            rows.Add(await TimeAsync("with an answer beside it", assist, request));
            await beside;
        }
        var md = new StringBuilder($"# Speed bench{options.Title}\n\nModel {assist.Model}, {DateTimeOffset.Now:yyyy-MM-dd HH:mm}. Request: \"{SpeedAsk}\" ({request.MaxTokens} tokens at most).\n\n| Run | ms | tokens | tokens/s | words | cut |\n| --- | --- | --- | --- | --- | --- |\n");
        foreach (var r in rows)
            md.Append(CultureInfo.InvariantCulture, $"| {r.Kind} | {r.Ms} | {r.Tokens?.ToString(CultureInfo.InvariantCulture) ?? "?"} | {(r.Tokens is int t && r.Ms > 0 ? (t * 1000.0 / r.Ms).ToString("0.0", CultureInfo.InvariantCulture) : "?")} | {r.Words} | {(r.Cut ? "yes" : "")} |\n");
        var alone = rows.Where(r => r.Kind == "alone").Select(r => r.Ms).Order().ToList();
        if (alone.Count > 0)
        {
            var slowest = rows.Max(r => r.Ms);
            md.Append(CultureInfo.InvariantCulture, $"\nMedian alone {alone[alone.Count / 2]} ms; slowest {slowest} ms. Suggested chat.compose_timeout_ms: {Math.Max(5000, (int)(slowest * 1.5 / 1000 + 1) * 1000)} (1.5 x the slowest, now {chat.ComposeTimeoutMs}).\n");
        }
        Write(options, "speed", md.ToString());
        return 0;
    }

    private static async Task<(string, long, int?, int, bool)> TimeAsync(string kind, ILanguageAssist assist, SlmChatRequest request)
    {
        var watch = Stopwatch.StartNew();
        var reply = await assist.ChatAsync(request, CancellationToken.None);
        var ms = watch.ElapsedMilliseconds;
        var words = reply is null ? 0 : ChatText.Words(ChatText.Parse(reply.Text));
        Console.WriteLine($"  {kind}: {ms} ms, {reply?.CompletionTokens?.ToString(CultureInfo.InvariantCulture) ?? "?"} tokens, {words} words{(reply is null ? " (no answer)" : "")}");
        return (kind, ms, reply?.CompletionTokens, words, reply?.Cut == true);
    }

    /// <summary>What to write, where, and whether a title is wanted.</summary>
    private static readonly (string What, string App, bool Title)[] Requests =
    [
        ("a thank-you note for my birthday party", "Notepad", false),
        ("a short poem about the rain", "Word", false),
        ("a letter to my landlord about the broken heating", "Word", false),
        ("a shopping list for a picnic", "Notepad", false),
        ("a get well soon message for my aunt", "Notepad", false),
        ("an email to my boss asking for friday off", "Outlook", false),
        ("five ideas for a party theme", "Notepad", false),
        ("a 50 word story about a brave mouse", "Word", false),
        ("a to do list for moving house", "Notepad", false),
        ("an apology to my neighbour for the noise last night", "Outlook", false),
        ("a short speech for my sister's wedding with a title", "Word", true),
        ("a packing list for a beach holiday", "Notepad", false),
        ("a birthday message for my grandad", "Notepad", false),
        ("a haiku about snow", "Notepad", false),
        ("a 100 word summary of why exercise is good for you", "Word", false),
        ("a recipe for pancakes with a title", "Word", true),
        ("a reminder note to call the dentist on monday", "Notepad", false),
        ("a thank you email to my doctor", "Outlook", false),
        ("three questions to ask at a job interview", "Notepad", false),
        ("a short welcome message for our new neighbours", "Notepad", false),
        ("a complaint to the council about the missed bin collection", "Word", false),
        ("a note for the babysitter with the bedtime routine", "Notepad", false),
        ("a 200 word blog post about my garden with a title", "Word", true),
        ("a message inviting friends to a barbecue on saturday", "Outlook", false),
        ("a limerick about a cat", "Notepad", false),
        ("a list of things to pack for hospital", "Notepad", false),
        ("a short cover letter for a library assistant job", "Word", false),
        ("a congratulations message for a new baby", "Notepad", false),
        ("an agenda for the residents meeting with a title", "Word", true),
        ("a goodbye message for a colleague who is retiring", "Outlook", false),
    ];

    public static async Task<int> ComposeAsync(UnderstandData data, BenchOptions options)
    {
        if (await ModelAsync(data) is not { } assist) return 2;
        var chat = data.Config.Chat;
        Console.WriteLine($"Compose bench{options.Title}: {Requests.Length} requests x {options.Repeat}, model {assist.Model}");
        var md = new StringBuilder($"# Compose bench{options.Title}\n\nModel {assist.Model}, {DateTimeOffset.Now:yyyy-MM-dd HH:mm}. Each answer is checked by rules (ChatBench.Check).\n\n| Request | App | ok | words | ms | problems |\n| --- | --- | --- | --- | --- | --- |\n");
        var ok = 0;
        var total = 0;
        foreach (var (what, app, title) in Requests)
        {
            for (var i = 0; i < options.Repeat; i++)
            {
                var request = ChatPrompts.ComposeRequest(chat, what, "write " + what, app);
                var watch = Stopwatch.StartNew();
                var reply = await assist.ChatAsync(request, CancellationToken.None);
                var ms = watch.ElapsedMilliseconds;
                var target = ChatPrompts.WordsAsked(what) ?? chat.ComposeDefaultWords;
                var problems = reply is null ? ["no answer"] : Check(reply.Text, reply.Cut, title, ChatPrompts.WordsAsked(what));
                var words = reply is null ? 0 : ChatText.Words(ChatText.Parse(reply.Text));
                total++;
                if (problems.Count == 0) ok++;
                Console.WriteLine($"{(problems.Count == 0 ? "ok  " : "MISS")} \"{what}\" -> {words} words in {ms} ms{(problems.Count > 0 ? ": " + string.Join("; ", problems) : "")}");
                md.Append(CultureInfo.InvariantCulture, $"| {what} | {app} | {(problems.Count == 0 ? "ok" : "MISS")} | {words} / {target} | {ms} | {string.Join("; ", problems)} |\n");
                if (options.Repeat == 1 && reply is not null)
                    md.Append(CultureInfo.InvariantCulture, $"| | | | | | <details><summary>text</summary>{System.Net.WebUtility.HtmlEncode(reply.Text).Replace("\n", "<br>", StringComparison.Ordinal)}</details> |\n");
            }
        }
        md.Insert(md.ToString().IndexOf("\n\n| Request", StringComparison.Ordinal), $"\n\n**{ok} of {total}** pass (target: 28 of 30).");
        Write(options, "compose", md.ToString());
        return 0;
    }

    /// <summary>
    /// The rules: nothing for <see cref="ChatText.Clean"/> to take off (a preface, an afterword, quotes, code
    /// fences); a title when asked for; within half of the length asked for (when a length was asked for, else at
    /// most twice the default); no bold or other markdown left in the text; not cut off.
    /// </summary>
    public static List<string> Check(string answer, bool cut, bool titleWanted, int? wordsAsked, int defaultWords = 120)
    {
        var problems = new List<string>();
        if (cut) problems.Add("cut off");
        var trimmed = answer.Trim();
        if (ChatText.Clean(trimmed) != trimmed.Replace("\r\n", "\n", StringComparison.Ordinal).Trim()) problems.Add("chatter around the text");
        var blocks = ChatText.Parse(answer);
        if (blocks.Count == 0) problems.Add("empty");
        if (titleWanted && blocks.FirstOrDefault()?.Style != ComposedBlock.Heading) problems.Add("no title");
        var words = ChatText.Words(blocks);
        if (wordsAsked is int n && (words < n / 2 || words > n * 3 / 2)) problems.Add($"{words} words for {n}");
        if (wordsAsked is null && words > defaultWords * 2) problems.Add($"{words} words, too long");
        if (trimmed.Contains("**", StringComparison.Ordinal) || trimmed.Contains("[Name]", StringComparison.OrdinalIgnoreCase) || trimmed.Contains("[Your", StringComparison.OrdinalIgnoreCase))
            problems.Add("markdown or a [gap] left in");
        return problems;
    }

    private static async Task<ILanguageAssist?> ModelAsync(UnderstandData data)
    {
        var assist = LanguageAssist.Create(data.Config.Slm);
        if (assist is OpenAiCompatibleAssist remote) await remote.WaitForCheckAsync(TimeSpan.FromSeconds(15));
        if (assist.IsAvailable) return assist;
        Console.Error.WriteLine("No model answers at slm.endpoint: start it with scripts\\ovms-gpu.ps1, then run again.");
        return null;
    }

    private static void Write(BenchOptions options, string mode, string markdown)
    {
        var path = Path.Combine(options.OutDir, $"{mode}{options.FileSuffix}.md");
        File.WriteAllText(path, markdown);
        Console.WriteLine($"Report: {path}");
    }
}
