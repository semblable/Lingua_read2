using System;
using System.Collections.Generic;
using System.Linq;

namespace LinguaReadApi.Services.Srs;

/// <summary>Normalizes, validates, and applies delta edits to comma-separated SRS card tags.</summary>
public static class SrsTagHelpers
{
    public const int MaxTagLength = 64;
    public const int MaxTagEditsPerRequest = 50;

    public static List<string> Split(string? tags) =>
        (tags ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Length > 0)
            .ToList();

    public static bool TryValidateTagEdits(
        IEnumerable<string>? tags,
        out List<string> normalized,
        out string? error)
    {
        normalized = new List<string>();
        error = null;
        if (tags == null) return true;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rawCount = 0;
        foreach (var raw in tags)
        {
            if (rawCount >= MaxTagEditsPerRequest)
            {
                error = $"You can change at most {MaxTagEditsPerRequest} tags at once.";
                return false;
            }
            rawCount++;

            var trimmed = raw?.Trim() ?? string.Empty;
            if (trimmed.Length == 0)
            {
                error = "Tag names cannot be empty.";
                return false;
            }
            if (trimmed.Length > MaxTagLength)
            {
                error = $"Tag names must be at most {MaxTagLength} characters.";
                return false;
            }
            if (trimmed.Contains(',') || trimmed.Any(char.IsControl))
            {
                error = "Tag names cannot contain commas or control characters.";
                return false;
            }
            if (seen.Add(trimmed))
            {
                normalized.Add(trimmed);
            }
        }

        return true;
    }

    public static List<string> NormalizeList(IEnumerable<string>? tags)
    {
        var result = new List<string>();
        if (tags == null) return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in tags)
        {
            var trimmed = raw?.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxTagLength || trimmed.Contains(',') || trimmed.Any(char.IsControl))
                continue;
            if (seen.Add(trimmed))
                result.Add(trimmed);
        }
        return result;
    }

    public static string? Format(IEnumerable<string> tags)
    {
        var list = NormalizeList(tags);
        return list.Count == 0 ? null : string.Join(",", list);
    }

    public static string NormalizeForMatch(string? tags) =>
        "," + string.Join(",", Split(tags).Select(t => t.ToLowerInvariant())) + ",";

    public static bool ContainsTag(string? tags, string tag)
    {
        if (string.IsNullOrWhiteSpace(tags) || string.IsNullOrWhiteSpace(tag)) return false;
        return Split(tags).Contains(tag.Trim(), StringComparer.OrdinalIgnoreCase);
    }

    public static string? ApplyDelta(
        string? existingTags,
        IEnumerable<string>? addTags,
        IEnumerable<string>? removeTags)
    {
        var current = NormalizeList(Split(existingTags));
        if (removeTags != null)
        {
            var toRemove = new HashSet<string>(
                removeTags.Select(t => t?.Trim()).Where(t => !string.IsNullOrEmpty(t)).Select(t => t!),
                StringComparer.OrdinalIgnoreCase);
            if (toRemove.Count > 0)
                current.RemoveAll(t => toRemove.Contains(t));
        }

        if (addTags != null)
        {
            var present = new HashSet<string>(current, StringComparer.OrdinalIgnoreCase);
            foreach (var raw in addTags)
            {
                var trimmed = raw?.Trim();
                if (string.IsNullOrEmpty(trimmed)) continue;
                if (present.Add(trimmed))
                    current.Add(trimmed);
            }
        }

        return current.Count == 0 ? null : string.Join(",", current);
    }
}
