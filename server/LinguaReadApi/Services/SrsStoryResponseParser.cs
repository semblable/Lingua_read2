using System;
using System.Collections.Generic;
using System.Text.Json;

namespace LinguaReadApi.Controllers
{
    /// <summary>
    /// Parses the raw AI response from SRS micro-context generation.
    /// Expects a JSON array of {term, context} objects, optionally wrapped in a markdown fence
    /// or surrounded by commentary. Returns an empty list on any parse failure.
    /// </summary>
    public static class SrsStoryResponseParser
    {
        public readonly record struct MicroContext(string Term, string Context, string UsedForm);

        public static List<MicroContext> ParseMicroContexts(string rawResponse)
        {
            if (string.IsNullOrWhiteSpace(rawResponse)) return new List<MicroContext>();

            foreach (var jsonText in ExtractJsonArrays(rawResponse))
            {
                var result = new List<MicroContext>();
                try
                {
                    using var doc = JsonDocument.Parse(jsonText);
                    if (doc.RootElement.ValueKind != JsonValueKind.Array) continue;

                    foreach (var element in doc.RootElement.EnumerateArray())
                    {
                        if (element.ValueKind != JsonValueKind.Object) continue;
                        if (!element.TryGetProperty("term", out var termProp)) continue;
                        if (!element.TryGetProperty("context", out var contextProp)) continue;
                        if (termProp.ValueKind != JsonValueKind.String) continue;
                        if (contextProp.ValueKind != JsonValueKind.String) continue;

                        var term = termProp.GetString()?.Trim() ?? "";
                        var context = contextProp.GetString()?.Trim() ?? "";
                        if (term.Length == 0 || context.Length == 0) continue;

                        // usedForm is optional; default to the term when absent or empty.
                        var usedForm = term;
                        if (element.TryGetProperty("usedForm", out var usedFormProp)
                            && usedFormProp.ValueKind == JsonValueKind.String)
                        {
                            var raw = usedFormProp.GetString()?.Trim() ?? "";
                            if (raw.Length > 0) usedForm = raw;
                        }

                        // Validate: usedForm must be a substring of context (case-insensitive).
                        // If the model lied or hallucinated, drop back to the term and let the
                        // frontend's substring search degrade gracefully.
                        if (context.IndexOf(usedForm, StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            usedForm = term;
                        }

                        result.Add(new MicroContext(term, context, usedForm));
                    }

                    if (result.Count > 0) return result;
                }
                catch (JsonException)
                {
                    // Try the next balanced bracket span if commentary contained brackets.
                }
            }

            return new List<MicroContext>();
        }

        internal static string? ExtractJsonArray(string raw)
        {
            foreach (var candidate in ExtractJsonArrays(raw))
                return candidate;
            return null;
        }

        internal static IEnumerable<string> ExtractJsonArrays(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) yield break;
            var trimmed = raw.Trim();

            // Strip ```json … ``` or ``` … ``` fence
            if (trimmed.StartsWith("```"))
            {
                var firstNewline = trimmed.IndexOf('\n');
                trimmed = firstNewline >= 0 ? trimmed[(firstNewline + 1)..] : trimmed[3..];
                var fenceEnd = trimmed.LastIndexOf("```", StringComparison.Ordinal);
                if (fenceEnd >= 0) trimmed = trimmed[..fenceEnd];
                trimmed = trimmed.Trim();
            }

            for (var start = 0; start < trimmed.Length; start++)
            {
                if (trimmed[start] != '[') continue;

                var depth = 0;
                var inString = false;
                var escaped = false;
                var matchedEnd = -1;

                for (var i = start; i < trimmed.Length; i++)
                {
                    var ch = trimmed[i];
                    if (inString)
                    {
                        if (escaped)
                        {
                            escaped = false;
                        }
                        else if (ch == '\\')
                        {
                            escaped = true;
                        }
                        else if (ch == '"')
                        {
                            inString = false;
                        }
                        continue;
                    }

                    if (ch == '"')
                    {
                        inString = true;
                        continue;
                    }

                    if (ch == '[')
                    {
                        depth++;
                    }
                    else if (ch == ']')
                    {
                        depth--;
                        if (depth == 0)
                        {
                            matchedEnd = i;
                            break;
                        }
                    }
                }

                if (matchedEnd > start)
                {
                    yield return trimmed[start..(matchedEnd + 1)];
                }
            }
        }
    }
}
