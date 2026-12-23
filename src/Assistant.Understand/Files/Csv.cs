using System.Text;

namespace Assistant.Understand.Files;

/// <summary>Tables as text that Excel opens (24 Dec 2026). Write them as UTF-8 with its mark, so that Excel reads ₹ and Hindi right.</summary>
public static class Csv
{
    private static bool RunsInExcel(string text) => text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r';

    /// <summary>
    /// A text that Excel would run as a formula gets a ' in front, which it takes as "this is text": what was dictated can begin
    /// with anything.
    /// </summary>
    public static string Write(IEnumerable<IReadOnlyList<string>> rows)
    {
        var text = new StringBuilder();
        foreach (var row in rows) text.AppendJoin(',', row.Select(Field)).Append("\r\n");
        return text.ToString();

        static string Field(string value)
        {
            if (RunsInExcel(value)) value = "'" + value;
            return value.AsSpan().IndexOfAny(",;\"\r\n\t'") >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
        }
    }

    /// <summary>The rows, also with ; or tabs between the columns, as Excel writes them in some countries. Each has at least one field.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> Read(string text)
    {
        var rows = new List<IReadOnlyList<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var separator = Separator(text);
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') field.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') field.Append(text[++i]);
                else quoted = false;
            }
            else if (c == '"' && string.IsNullOrWhiteSpace(field.ToString()))
            {
                field.Clear();
                quoted = true;
            }
            else if (c == separator) EndField();
            else if (c == '\n') EndRow();
            else if (c != '\r') field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0) EndRow();
        return rows;

        void EndField()
        {
            var value = field.ToString();
            row.Add(value.StartsWith('\'') && RunsInExcel(value[1..]) ? value[1..] : value);
            field.Clear();
        }

        void EndRow()
        {
            EndField();
            rows.Add(row);
            row = [];
        }
    }

    // The first one outside of quotes; without any there is only one column.
    private static char Separator(string text)
    {
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '"') quoted = !quoted;
            else if (!quoted && c is ',' or ';' or '\t') return c;
        }
        return ',';
    }
}
