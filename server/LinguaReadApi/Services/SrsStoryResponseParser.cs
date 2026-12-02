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
                        string? term = null;
                        string? context = null;
                        string? usedForm = null;
                        foreach (var property in element.EnumerateObject())
                        {
                            switch (ReadPropertyName(property))
                            {
                                case "term": term = ReadString(property.Value)?.Trim(); break;
                                case "context": context = ReadString(property.Value)?.Trim(); break;
                                case "usedForm": usedForm = ReadString(property.Value)?.Trim(); break;
                            }
                        }
                        if (string.IsNullOrEmpty(term) || string.IsNullOrEmpty(context)) continue;

                        // Use the term when the optional used form is absent or not in the context.
                        if (string.IsNullOrEmpty(usedForm) || context.IndexOf(usedForm, StringComparison.OrdinalIgnoreCase) < 0)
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

        internal static string? ReadString(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.String) return null;
            try
            {
                return element.GetString();
            }
            catch (InvalidOperationException)
            {
                // JSON can parse successfully while a string contains a lone surrogate escape.
                return null;
            }
        }

        internal static string? ReadPropertyName(JsonProperty property)
        {
            try
            {
                return property.Name;
            }
            catch (InvalidOperationException)
            {
                // Skip a property whose name contains a lone surrogate escape.
                return null;
            }
        }

        internal static IEnumerable<string> ExtractJsonArrays(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) yield break;
            var trimmed = raw.Trim();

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
