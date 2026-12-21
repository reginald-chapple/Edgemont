using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Edgemont.Modules.Playbooks.Contracts;

namespace Edgemont.Modules.Research.Domain;

/// <summary>
/// Deterministic parser that extracts matching numeric Playbook field values from
/// pasted notes (<c>key: value</c> or <c>key = value</c>), CSV tables, or flat JSON objects,
/// clamping every extracted value to the Playbook field's valid min/max bounds.
/// </summary>
public static partial class NotesAndCsvExtractor
{
    [GeneratedRegex(@"^\s*([A-Za-z0-9_ \-]{2,64})\s*[:=]\s*([-+]?\d+(?:\.\d+)?)\s*%?\s*$", RegexOptions.Multiline)]
    private static partial Regex KeyValueLineRegex();

    /// <summary>
    /// Extracts numeric field values matching <paramref name="specification"/> from raw text, CSV, or JSON.
    /// </summary>
    public static IReadOnlyDictionary<string, double> ExtractValues(
        string rawText,
        PlaybookSpecificationDto specification)
    {
        ArgumentNullException.ThrowIfNull(specification);
        Dictionary<string, double> extracted = new(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return extracted;
        }

        Dictionary<string, PlaybookFieldSpecDto> byKey = specification.Fields
            .ToDictionary(f => f.Key, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, PlaybookFieldSpecDto> byNormalizedLabel = specification.Fields
            .ToDictionary(f => NormalizeToken(f.Label), StringComparer.OrdinalIgnoreCase);

        string trimmed = rawText.Trim();

        // 1. Flat JSON object support
        if (trimmed.StartsWith('{') && trimmed.EndsWith('}'))
        {
            TryExtractJson(trimmed, byKey, byNormalizedLabel, extracted);
        }

        // 2. CSV header + value row support
        TryExtractCsv(trimmed, byKey, byNormalizedLabel, extracted);

        // 3. Plain-text key: value / key = value lines
        foreach (Match match in KeyValueLineRegex().Matches(trimmed))
        {
            string rawKey = match.Groups[1].Value.Trim();
            string rawVal = match.Groups[2].Value.Trim();
            if (!double.TryParse(rawVal, NumberStyles.Float, CultureInfo.InvariantCulture, out double num) ||
                !double.IsFinite(num))
            {
                continue;
            }

            if (TryMatchField(rawKey, byKey, byNormalizedLabel, out PlaybookFieldSpecDto? field))
            {
                extracted[field!.Key] = Math.Clamp(num, field.MinValue, field.MaxValue);
            }
        }

        return extracted;
    }

    private static void TryExtractJson(
        string json,
        Dictionary<string, PlaybookFieldSpecDto> byKey,
        Dictionary<string, PlaybookFieldSpecDto> byNormalizedLabel,
        Dictionary<string, double> extracted)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
            {
                double val;
                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetDouble(out val))
                {
                    // ok
                }
                else if (prop.Value.ValueKind == JsonValueKind.String &&
                         double.TryParse(prop.Value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out val))
                {
                    // ok
                }
                else
                {
                    continue;
                }

                if (double.IsFinite(val) && TryMatchField(prop.Name, byKey, byNormalizedLabel, out PlaybookFieldSpecDto? field))
                {
                    extracted[field!.Key] = Math.Clamp(val, field.MinValue, field.MaxValue);
                }
            }
        }
        catch (JsonException)
        {
            // Fall through to text/CSV extraction if malformed JSON
        }
    }

    private static void TryExtractCsv(
        string text,
        Dictionary<string, PlaybookFieldSpecDto> byKey,
        Dictionary<string, PlaybookFieldSpecDto> byNormalizedLabel,
        Dictionary<string, double> extracted)
    {
        string[] lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 2 || !lines[0].Contains(',', StringComparison.Ordinal))
        {
            return;
        }

        string[] headers = lines[0].Split(',', StringSplitOptions.TrimEntries);
        string[] values = lines[1].Split(',', StringSplitOptions.TrimEntries);

        // Support both 2-column (key,value) CSV and horizontal (header1,header2 \n val1,val2) CSV
        if (headers.Length == 2 &&
            headers[0].Equals("key", StringComparison.OrdinalIgnoreCase) &&
            headers[1].Equals("value", StringComparison.OrdinalIgnoreCase))
        {
            for (int i = 1; i < lines.Length; i++)
            {
                string[] pair = lines[i].Split(',', 2, StringSplitOptions.TrimEntries);
                if (pair.Length == 2 &&
                    double.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double num) &&
                    double.IsFinite(num) &&
                    TryMatchField(pair[0], byKey, byNormalizedLabel, out PlaybookFieldSpecDto? field))
                {
                    extracted[field!.Key] = Math.Clamp(num, field.MinValue, field.MaxValue);
                }
            }

            return;
        }

        int count = Math.Min(headers.Length, values.Length);
        for (int i = 0; i < count; i++)
        {
            if (double.TryParse(values[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double num) &&
                double.IsFinite(num) &&
                TryMatchField(headers[i], byKey, byNormalizedLabel, out PlaybookFieldSpecDto? field))
            {
                extracted[field!.Key] = Math.Clamp(num, field.MinValue, field.MaxValue);
            }
        }
    }

    private static bool TryMatchField(
        string candidate,
        Dictionary<string, PlaybookFieldSpecDto> byKey,
        Dictionary<string, PlaybookFieldSpecDto> byNormalizedLabel,
        out PlaybookFieldSpecDto? field)
    {
        if (byKey.TryGetValue(candidate, out field))
        {
            return true;
        }

        string normalized = NormalizeToken(candidate);
        if (byKey.TryGetValue(normalized, out field) || byNormalizedLabel.TryGetValue(normalized, out field))
        {
            return true;
        }

        field = null;
        return false;
    }

    private static string NormalizeToken(string raw) =>
        new(raw.Trim().ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
}
