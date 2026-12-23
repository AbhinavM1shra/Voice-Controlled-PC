using Assistant.Understand.Text;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Assistant.Understand.Dictation.Formatting;

/// <summary>A unit said after a number and how it is written: "percent" -> "%" (joined), "kilograms" -> "kg".</summary>
public sealed record UnitRule(IReadOnlyList<string> Said, string Written, bool Joined);

/// <summary>A word of the user's vocabulary: its written form and the forms it may be heard as (canonical keys).</summary>
public sealed record VocabularyEntry(string Written, IReadOnlyList<string> Keys);

/// <summary>
/// data/formatting.yaml (12 Dec 2026): the tables the dictation formatter decides with. Every
/// phrase list is kept simplified (lowercase, punctuation dropped, see <see cref="TextNorm.Simplify"/>).
/// A missing file means formatting is off (<see cref="Off"/>), so older data folders keep working.
/// </summary>
public sealed record FormattingRules
{
    public static readonly FormattingRules Off = new() { Enabled = false };

    public bool Enabled { get; init; }

    // ---- numbers
    public int WordsBelow { get; init; } = 10;
    public bool IndianGrouping { get; init; }
    public IReadOnlyList<IReadOnlyList<string>> DigitsPrefixes { get; init; } = [];
    public IReadOnlyList<IReadOnlyList<string>> WordsPrefixes { get; init; } = [];
    public int DigitRunMin { get; init; } = 3;
    public IReadOnlySet<string> LabelNouns { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> YearCues { get; init; } = new HashSet<string>();
    public IReadOnlyList<IReadOnlyList<string>> Idioms { get; init; } = [];
    public IReadOnlySet<string> Brands { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> ModelSuffixes { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> DigitsApps { get; init; } = new HashSet<string>();
    /// <summary>15 Dec 2026: numbers after these are identifiers, never grouped ("room 204", "order 12345");
    /// two or more single digits after one join ("room two four" -> "room 24").</summary>
    public IReadOnlySet<string> IdentifierWords { get; init; } = new HashSet<string>();
    /// <summary>Words that make a following long number a phone number: no thousands separators.</summary>
    public IReadOnlySet<string> PhoneCues { get; init; } = new HashSet<string>();
    public int PhoneMinDigits { get; init; } = 7;
    /// <summary>plain ("9876543210") or spaced ("98765 43210" for ten digits).</summary>
    public bool PhoneSpaced { get; init; }
    /// <summary>"SR 6 50" -> "SR650": an all-capital name of up to this many letters joins the digit groups after it.</summary>
    public int ModelCodeLetters { get; init; } = 3;
    /// <summary>Titles before a capitalised name: "Doctor Sandeep" -> "Dr. Sandeep".</summary>
    public IReadOnlyDictionary<string, string> Titles { get; init; } = new Dictionary<string, string>();
    /// <summary>Email addresses: top-level domains for a spoken "example dot com", and words that say an address follows.</summary>
    public IReadOnlySet<string> EmailTlds { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> EmailCues { get; init; } = new HashSet<string>();
    /// <summary>"$2.5 lakh" -> "₹2.5 lakh": these scales are rupees.</summary>
    public IReadOnlySet<string> RupeeScales { get; init; } = new HashSet<string>();
    public string Rupee { get; init; } = "₹";
    /// <summary>A list item of short fragments the recogniser cut with full stops ("Product. Demo") is one phrase.</summary>
    public int ListFragmentWords { get; init; } = 2;
    /// <summary>"first item", "item one": dropped from the start of a list item.</summary>
    public IReadOnlyList<IReadOnlyList<string>> ListItemLabels { get; init; } = [];

    // ---- currency
    public IReadOnlyList<(IReadOnlyList<string> Said, string Symbol)> Currencies { get; init; } = [];
    public IReadOnlySet<string> MinorUnits { get; init; } = new HashSet<string>();

    /// <summary>"cost", "paid", "price": "pounds" after an amount near one of these is money (£), else a weight.</summary>
    public IReadOnlySet<string> CostWords { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> ScaleWords { get; init; } = new HashSet<string>();

    /// <summary>Currency symbols whose amounts are grouped the Indian way ("₹1,29,990") whatever <see cref="IndianGrouping"/> says.</summary>
    public IReadOnlySet<string> IndianGroupingSymbols { get; init; } = new HashSet<string>();

    // ---- units and measures
    public IReadOnlyList<UnitRule> Units { get; init; } = [];
    public IReadOnlySet<string> MeasureNouns { get; init; } = new HashSet<string>();
    public IReadOnlyList<IReadOnlyList<string>> AgePhrases { get; init; } = [];

    // ---- time and dates
    public string Am { get; init; } = "AM";
    public string Pm { get; init; } = "PM";
    public IReadOnlySet<string> TimeCues { get; init; } = new HashSet<string>();
    public IReadOnlyDictionary<string, string> Months { get; init; } = new Dictionary<string, string>();
    public IReadOnlySet<string> AmbiguousMonths { get; init; } = new HashSet<string>();

    // ---- lists
    public bool ListsEnabled { get; init; }
    public int ListPauseMs { get; init; } = 250;
    public int ListMinScore { get; init; } = 6;
    /// <summary>Keep Block 7's full stop on a short list item ("Milk."); false drops it ("Milk").</summary>
    public bool ListItemFullStop { get; init; }
    public IReadOnlyList<IReadOnlyList<string>> ListCues { get; init; } = [];
    public IReadOnlySet<string> ContinuationWords { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> SingleLineFields { get; init; } = new HashSet<string>();

    // ---- vocabulary
    public IReadOnlyList<VocabularyEntry> Vocabulary { get; init; } = [];

    /// <summary>modes (20 Dec 2026): how dictation is written in some apps and websites.</summary>
    public IReadOnlyList<DictationMode> Modes { get; init; } = [];

    /// <summary>The user's own words (20 Dec 2026): learnt from corrections or imported. The host gives the one kept on disk.</summary>
    public UserVocabulary User { get; init; } = new();

    /// <summary>tech_terms (20 Dec 2026): "a p i" -> API, "github" -> GitHub; none when switched off.</summary>
    public IReadOnlyList<TechTerm> TechTerms { get; init; } = [];
    public IReadOnlyList<ScreenTerm> ScreenTerms { get; init; } = [];

    /// <summary>The words to send to the recogniser as hotwords while dictating: every written form, and the last ones of the user's own.</summary>
    public IReadOnlyList<string> Hotwords => Enabled ? Vocabulary.Select(v => v.Written).Concat(User.Hints).Distinct(StringComparer.Ordinal).ToList() : [];

    /// <summary>One vocabulary entry with the keys it matches by.</summary>
    public static VocabularyEntry Entry(string written, IEnumerable<string> spoken) => new(written,
        spoken.Append(written).SelectMany(p => new[] { VocabularyKeys.Key(p), VocabularyKeys.PlainKey(p) }).Where(k => k.Length >= 2).Distinct(StringComparer.Ordinal).ToList());

    /// <summary>data/formatting.yaml next to understand.yaml; <see cref="Off"/> when there is none.</summary>
    public static FormattingRules Load(string directory)
    {
        var path = Path.Combine(directory, "formatting.yaml");
        return File.Exists(path) ? Parse(File.ReadAllText(path)) : Off;
    }

    public static FormattingRules Parse(string yaml)
    {
        var dto = new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).Build()
            .Deserialize<Dto>(yaml) ?? throw new InvalidDataException("formatting.yaml is empty.");
        var n = dto.Numbers;
        if (n.WordsBelow is < 0 or > 1000) throw new InvalidDataException("formatting.yaml numbers.words_below must be 0 to 1000.");
        if (n.Grouping is not ("western" or "indian")) throw new InvalidDataException("formatting.yaml numbers.grouping must be western or indian.");
        if (n.DigitRunMin < 2) throw new InvalidDataException("formatting.yaml numbers.digit_run_min must be 2 or more.");
        if (n.Phone.Style is not ("plain" or "spaced")) throw new InvalidDataException("formatting.yaml numbers.phone.style must be plain or spaced.");
        if (dto.Lists.PauseMs < 0) throw new InvalidDataException("formatting.yaml lists.pause_ms must be 0 or more.");

        var months = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var m in dto.Dates.Months.Select(Key))
        {
            // The written month: full names capitalised as said; short forms keep their own spelling with a capital.
            months[m] = char.ToUpperInvariant(m[0]) + m[1..];
        }

        return new FormattingRules
        {
            Enabled = dto.Enabled,
            WordsBelow = n.WordsBelow,
            IndianGrouping = n.Grouping == "indian",
            DigitsPrefixes = Phrases(n.DigitsPrefixes),
            WordsPrefixes = Phrases(n.WordsPrefixes),
            DigitRunMin = n.DigitRunMin,
            LabelNouns = Set(n.LabelNouns),
            YearCues = Set(n.YearCues),
            Idioms = Phrases(n.Idioms),
            Brands = Set(n.Brands),
            ModelSuffixes = Set(n.ModelSuffixes),
            DigitsApps = Set(n.DigitsApps),
            IdentifierWords = Set(n.IdentifierWords),
            PhoneCues = Set(n.Phone.Cues),
            PhoneMinDigits = n.Phone.MinDigits,
            PhoneSpaced = n.Phone.Style == "spaced",
            ModelCodeLetters = n.ModelCodeLetters,
            EmailTlds = Set(dto.Email.Tlds),
            EmailCues = Set(dto.Email.Cues),
            RupeeScales = Set(dto.Currency.RupeeScales),
            Rupee = dto.Currency.Rupee,
            ListFragmentWords = dto.Lists.FragmentWords,
            ListItemLabels = Phrases(dto.Lists.ItemLabels),
            Currencies = dto.Currency.Symbols
                .Select(kv => ((IReadOnlyList<string>)Words(kv.Key), kv.Value))
                .Where(c => c.Item1.Count > 0)
                .OrderByDescending(c => c.Item1.Count)
                .ToList(),
            MinorUnits = Set(dto.Currency.MinorUnits),
            CostWords = Set(dto.Currency.CostWords),
            ScaleWords = Set(dto.Currency.ScaleWords),
            IndianGroupingSymbols = dto.Currency.IndianGrouping.Where(s => s.Length > 0).ToHashSet(StringComparer.Ordinal),
            Titles = dto.Titles.Where(kv => Key(kv.Key).Length > 0 && kv.Value.Trim().Length > 0)
                .ToDictionary(kv => Key(kv.Key), kv => kv.Value.Trim(), StringComparer.Ordinal),
            Units = dto.Units
                .Select(u => new UnitRule(u.Said.Select(Key).Where(s => s.Length > 0).ToList(), u.Written, u.Joined))
                .ToList(),
            MeasureNouns = Set(dto.MeasureNouns),
            AgePhrases = Phrases(dto.AgePhrases),
            Am = dto.Time.Am,
            Pm = dto.Time.Pm,
            TimeCues = Set(dto.Time.Cues),
            Months = months,
            AmbiguousMonths = Set(dto.Dates.AmbiguousMonths),
            ListsEnabled = dto.Lists.Enabled,
            ListPauseMs = dto.Lists.PauseMs,
            ListMinScore = dto.Lists.MinScore,
            ListItemFullStop = dto.Lists.ItemFullStop,
            ListCues = Phrases(dto.Lists.Cues),
            ContinuationWords = Set(dto.Lists.ContinuationWords),
            SingleLineFields = Set(dto.Lists.SingleLineFields),
            Vocabulary = dto.Vocabulary
                .Where(v => !string.IsNullOrWhiteSpace(v.Written))
                .Select(v => Entry(v.Written.Trim(), v.Spoken))
                .ToList(),
            TechTerms = !dto.TechTerms.Enabled ? [] : [.. dto.TechTerms.Terms.Select(t => new TechTerm(t, true, dto.TechTerms.Plurals.Contains(t))),
                .. dto.TechTerms.LettersOnly.Select(t => new TechTerm(t, false, dto.TechTerms.Plurals.Contains(t)))],
            Modes = [.. dto.Modes.Select(m => new DictationMode(m.Name,
                m.Apps.Select(Config.DictationYaml.Process).Where(a => a.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase),
                [.. m.Sites.Select(s => s.Trim().ToLowerInvariant()).Where(s => s.Length > 0)],
                m.Style switch
                {
                    null => null,
                    "clean" => Contracts.DictationStyle.Clean,
                    "verbatim" => Contracts.DictationStyle.Verbatim,
                    _ => throw new InvalidDataException($"formatting.yaml modes {m.Name}: style must be clean or verbatim."),
                }, m.FullStop, m.Capital))],
            ScreenTerms = !dto.TechTerms.Enabled ? [] : [.. dto.TechTerms.OnScreen.Select(t => new ScreenTerm(t.Written, Set(t.Spoken)))],
        };
    }

    private static string Key(string phrase) => TextNorm.Simplify(phrase);

    private static IReadOnlyList<string> Words(string phrase) => TextNorm.Parts(phrase);

    private static HashSet<string> Set(IEnumerable<string> phrases) =>
        phrases.Select(Key).Where(k => k.Length > 0).ToHashSet(StringComparer.Ordinal);

    private static List<IReadOnlyList<string>> Phrases(IEnumerable<string> phrases) =>
        phrases.Select(Words).Where(w => w.Count > 0).OrderByDescending(w => w.Count).ToList();

    // ---- YAML shapes ------------------------------------------------------------------------

    private sealed class Dto
    {
        public bool Enabled { get; set; }
        public NumbersDto Numbers { get; set; } = new();
        public CurrencyDto Currency { get; set; } = new();
        public List<UnitDto> Units { get; set; } = [];
        public List<string> MeasureNouns { get; set; } = [];
        public List<string> AgePhrases { get; set; } = [];
        public TimeDto Time { get; set; } = new();
        public DatesDto Dates { get; set; } = new();
        public ListsDto Lists { get; set; } = new();
        public List<VocabularyDto> Vocabulary { get; set; } = [];
        public Dictionary<string, string> Titles { get; set; } = [];
        public EmailDto Email { get; set; } = new();
        public TechTermsDto TechTerms { get; set; } = new();
        public List<ModeDto> Modes { get; set; } = [];
    }

    private sealed class ModeDto
    {
        public string Name { get; set; } = "";
        public List<string> Apps { get; set; } = [];
        public List<string> Sites { get; set; } = [];
        public string? Style { get; set; }
        public bool FullStop { get; set; } = true;
        public bool Capital { get; set; } = true;
    }

    private sealed class TechTermsDto
    {
        public bool Enabled { get; set; } = true;
        public List<string> Terms { get; set; } = [];
        public List<string> LettersOnly { get; set; } = [];
        public List<string> Plurals { get; set; } = [];
        public List<VocabularyDto> OnScreen { get; set; } = [];
    }

    private sealed class NumbersDto
    {
        public int WordsBelow { get; set; } = 10;
        public string Grouping { get; set; } = "western";
        public List<string> DigitsPrefixes { get; set; } = [];
        public List<string> WordsPrefixes { get; set; } = [];
        public int DigitRunMin { get; set; } = 3;
        public List<string> LabelNouns { get; set; } = [];
        public List<string> YearCues { get; set; } = [];
        public List<string> Idioms { get; set; } = [];
        public List<string> Brands { get; set; } = [];
        public List<string> ModelSuffixes { get; set; } = [];
        public List<string> DigitsApps { get; set; } = [];
        public List<string> IdentifierWords { get; set; } = [];
        public PhoneDto Phone { get; set; } = new();
        public int ModelCodeLetters { get; set; } = 3;
    }

    private sealed class PhoneDto
    {
        public List<string> Cues { get; set; } = [];
        public int MinDigits { get; set; } = 7;
        public string Style { get; set; } = "plain";
    }

    private sealed class EmailDto
    {
        public List<string> Tlds { get; set; } = [];
        public List<string> Cues { get; set; } = [];
    }

    private sealed class CurrencyDto
    {
        public Dictionary<string, string> Symbols { get; set; } = [];
        public List<string> MinorUnits { get; set; } = [];
        public List<string> ScaleWords { get; set; } = [];
        public List<string> CostWords { get; set; } = [];
        public List<string> IndianGrouping { get; set; } = [];
        public List<string> RupeeScales { get; set; } = [];
        public string Rupee { get; set; } = "₹";
    }

    private sealed class UnitDto
    {
        public List<string> Said { get; set; } = [];
        public string Written { get; set; } = "";
        public bool Joined { get; set; }
    }

    private sealed class TimeDto
    {
        public string Am { get; set; } = "AM";
        public string Pm { get; set; } = "PM";
        public List<string> Cues { get; set; } = [];
    }

    private sealed class DatesDto
    {
        public List<string> Months { get; set; } = [];
        public List<string> AmbiguousMonths { get; set; } = [];
    }

    private sealed class ListsDto
    {
        public bool Enabled { get; set; }
        public int PauseMs { get; set; } = 250;
        public int MinScore { get; set; } = 6;
        public bool ItemFullStop { get; set; }
        public List<string> Cues { get; set; } = [];
        public List<string> ContinuationWords { get; set; } = [];
        public List<string> SingleLineFields { get; set; } = [];
        public int FragmentWords { get; set; } = 2;
        public List<string> ItemLabels { get; set; } = [];
    }

    private sealed class VocabularyDto
    {
        public string Written { get; set; } = "";
        public List<string> Spoken { get; set; } = [];
    }
}
