using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using TransLogWebApp.Data;

namespace TransLogWebApp.Ai;

/// <summary>
/// Part 7a3: reads values from the AI's json (numbers, dates, yes/no as South African slips write them) and puts them
/// in, or gets them from, a Document's typed slots (Money1, Num3, Text2 …).
/// </summary>
public static class DocumentSlots
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static readonly string[] DateFormats =
    [
        "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd",
        "yyyy/MM/dd HH:mm", "yyyy/MM/dd HH:mm:ss", "yyyy/MM/dd",
        "dd/MM/yyyy HH:mm", "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy", "d/M/yyyy HH:mm", "d/M/yyyy",
        "dd-MM-yyyy HH:mm", "dd-MM-yyyy", "dd.MM.yyyy HH:mm", "dd.MM.yyyy",
    ];

    /// <summary>Puts one value in its slot. False (nothing set) when the value cannot be read for that kind of slot.</summary>
    public static bool Set(Document d, string slot, JsonNode? value)
    {
        if (slot.StartsWith("Money", StringComparison.Ordinal) || slot.StartsWith("Num", StringComparison.Ordinal))
        {
            var n = Decimal(value);
            if (n is null)
                return false;
            var round = slot.StartsWith("Money", StringComparison.Ordinal) ? 2 : 3;
            return SetValue(d, slot, (object)Math.Round(n.Value, round, MidpointRounding.AwayFromZero));
        }
        if (slot.StartsWith("Text", StringComparison.Ordinal) || slot.StartsWith("Note", StringComparison.Ordinal))
        {
            var t = Text(value);
            if (t is null)
                return false;
            return SetValue(d, slot, Cut(t, slot.StartsWith("Text", StringComparison.Ordinal) ? 200 : 1000));
        }
        if (slot.StartsWith("Date", StringComparison.Ordinal))
        {
            var t = Date(value);
            return t is not null && SetValue(d, slot, t.Value);
        }
        if (slot.StartsWith("Bool", StringComparison.Ordinal))
        {
            var b = Bool(value);
            return b is not null && SetValue(d, slot, b.Value);
        }
        return false;
    }

    /// <summary>The value in a slot (decimal, string, DateTime or bool), or null.</summary>
    public static object? Get(Document d, string slot) =>
        typeof(Document).GetProperty(slot) is { } p && DocTypeDefinitions.IsSlot(slot) ? p.GetValue(d) : null;

    /// <summary>A slot's value as text for a page.</summary>
    public static string? Show(object? value) => value switch
    {
        null => null,
        decimal n => n.ToString("0.###", Inv),
        DateTime t => t.TimeOfDay == TimeSpan.Zero ? t.ToString("yyyy-MM-dd", Inv) : t.ToString("yyyy-MM-dd HH:mm", Inv),
        bool b => b ? "Yes" : "No",
        _ => value.ToString(),
    };

    private static bool SetValue(Document d, string slot, object value)
    {
        if (!DocTypeDefinitions.IsSlot(slot) || typeof(Document).GetProperty(slot) is not { } p)
            return false;
        p.SetValue(d, value);
        return true;
    }

    /// <summary>
    /// A number from json: a json number, or text like "R 1 234,50", "1,234.50", "412.5 L". With both "," and "." the
    /// last one is the decimal mark; a lone "," is a decimal mark unless exactly three digits follow it.
    /// </summary>
    public static decimal? Decimal(JsonNode? node)
    {
        if (node is not JsonValue v)
            return null;
        if (v.GetValueKind() == JsonValueKind.Number)
        {
            if (v.TryGetValue<decimal>(out var dec))
                return dec;
            if (v.TryGetValue<double>(out var dbl) && double.IsFinite(dbl) && Math.Abs(dbl) < 1e15)
                return (decimal)dbl;
            return null;
        }
        if (!v.TryGetValue<string>(out var s) || string.IsNullOrWhiteSpace(s))
            return null;

        var negative = s.Contains('-') || (s.Contains('(') && s.Contains(')'));
        var chars = s.Where(c => char.IsDigit(c) || c is ',' or '.').ToArray();
        var text = new string(chars).Trim(',', '.');
        if (text.Length == 0)
            return null;
        var lastComma = text.LastIndexOf(',');
        var lastDot = text.LastIndexOf('.');
        if (lastComma >= 0 && lastDot >= 0)
        {
            text = lastComma > lastDot
                ? text.Replace(".", "").Replace(',', '.')
                : text.Replace(",", "");
        }
        else if (lastComma >= 0)
        {
            var commas = text.Count(c => c == ',');
            var after = text.Length - lastComma - 1;
            text = commas == 1 && after != 3 ? text.Replace(',', '.') : text.Replace(",", "");
        }
        else if (text.Count(c => c == '.') > 1)
        {
            // "1.234.567" = thousands marks.
            text = text.Replace(".", "");
        }
        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, Inv, out var n))
            return null;
        return negative ? -n : n;
    }

    /// <summary>Text from json (a number becomes its text); empty becomes null.</summary>
    public static string? Text(JsonNode? node)
    {
        if (node is not JsonValue v)
            return null;
        string? s = v.GetValueKind() switch
        {
            JsonValueKind.String => v.GetValue<string>(),
            JsonValueKind.Number => v.ToJsonString(),
            JsonValueKind.True => "yes",
            JsonValueKind.False => "no",
            _ => null,
        };
        s = s?.Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    /// <summary>A date and time as written (South African time, no zone). A time with a zone is turned into South African time.</summary>
    public static DateTime? Date(JsonNode? node)
    {
        var s = Text(node);
        if (s is null)
            return null;
        DateTime t;
        if (DateTime.TryParseExact(s, DateFormats, Inv, DateTimeStyles.None, out t))
            return Sane(t);
        if (DateTimeOffset.TryParse(s, Inv, DateTimeStyles.None, out var off) && (s.EndsWith('Z') || s.Contains('+') || s.LastIndexOf('-') > 10))
            return Sane(Sast.FromUtc(off.UtcDateTime));
        if (DateTime.TryParse(s, Inv, DateTimeStyles.None, out t))
            return Sane(t);
        return null;
    }

    public static bool? Bool(JsonNode? node)
    {
        if (node is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
            return v.GetValueKind() == JsonValueKind.True;
        return Text(node)?.ToLowerInvariant() switch
        {
            "yes" or "y" or "true" or "1" or "ja" => true,
            "no" or "n" or "false" or "0" or "nee" => false,
            _ => null,
        };
    }

    public static double? Double(JsonNode? node)
    {
        if (node is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<double>(out var d) && double.IsFinite(d))
            return d;
        if (Decimal(node) is decimal m)
            return (double)m;
        return null;
    }

    public static string? Cut(string? text, int max) => text is null || text.Length <= max ? text : text[..max];

    /// <summary>Dates outside 2000–2100 are reading mistakes.</summary>
    private static DateTime? Sane(DateTime t) =>
        t.Year is >= 2000 and <= 2100 ? DateTime.SpecifyKind(t, DateTimeKind.Unspecified) : null;
}
