using System.Text;

namespace TestMap.Experiments.Reporting;

/// <summary>Splits the text of a CSV file into its records, and writes a field of one. A record can be longer than a line, because a quoted field can have line breaks.</summary>
internal static class CsvRecords
{
    /// <summary>
    /// Every whole record as it is in the text, with the end of its line. The last one is left out when its line has no end: whoever
    /// wrote it was stopped at that moment.
    /// </summary>
    public static IEnumerable<string> Split(string text)
    {
        var start = 0;
        var isQuoted = false;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '"') isQuoted = !isQuoted;
            if (text[index] != '\n' || isQuoted) continue;

            var record = text[start..(index + 1)];
            start = index + 1;
            if (!string.IsNullOrWhiteSpace(record)) yield return record;
        }
    }

    public static List<string> Fields(string record)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        var isQuoted = false;
        var end = record.TrimEnd('\r', '\n').Length;
        for (var index = 0; index < end; index++)
        {
            var character = record[index];
            if (character == '"')
            {
                if (isQuoted && index + 1 < end && record[index + 1] == '"')
                    field.Append(record[index++]);
                else
                    isQuoted = !isQuoted;
            }
            else if (character == ',' && !isQuoted)
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else
            {
                field.Append(character);
            }
        }

        fields.Add(field.ToString());
        return fields;
    }

    /// <summary>The value as one field, in quotes when it needs them.</summary>
    public static string Escape(string value) =>
        value.AsSpan().IndexOfAny(",\"\r\n") < 0 ? value : $"\"{value.Replace("\"", "\"\"")}\"";
}
