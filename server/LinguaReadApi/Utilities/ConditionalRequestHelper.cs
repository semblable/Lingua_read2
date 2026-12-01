using System;
using System.Security.Cryptography;
using System.Text;

namespace LinguaReadApi.Utilities
{
    /// <summary>
    /// Shared RFC 9110 conditional-request (If-None-Match) and ETag watermark
    /// normalization helpers for controller read endpoints.
    /// </summary>
    internal static class ConditionalRequestHelper
    {
        public static bool MightMatchIfNoneMatchPrefix(string ifNoneMatch, string etagPrefix)
        {
            if (string.IsNullOrWhiteSpace(ifNoneMatch)) return false;
            foreach (var token in ifNoneMatch.Split(','))
            {
                var candidate = token.Trim();
                if (candidate == "*")
                    return true;

                if (candidate.StartsWith("W/", StringComparison.Ordinal))
                    candidate = candidate[2..];

                if (candidate.Length >= 2 && candidate[0] == '"' && candidate[^1] == '"'
                    && candidate.AsSpan(1, candidate.Length - 2).StartsWith(etagPrefix, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        public static bool MatchesIfNoneMatch(string ifNoneMatch, string etag)
        {
            if (string.IsNullOrWhiteSpace(ifNoneMatch)) return false;
            foreach (var token in ifNoneMatch.Split(','))
            {
                var candidate = token.Trim();
                if (candidate == "*" || candidate == etag || candidate == "W/" + etag)
                    return true;
            }
            return false;
        }

        public static DateTime ToUtc(DateTime value) => value.Kind == DateTimeKind.Local
            ? value.ToUniversalTime()
            : DateTime.SpecifyKind(value, DateTimeKind.Utc);

        public static long UtcTicksOrZero(DateTime? dt) => dt.HasValue ? ToUtc(dt.Value).Ticks : 0L;

        public static int CountLengthUnits(string? value, bool countUnicodeScalars)
        {
            if (string.IsNullOrEmpty(value))
                return 0;
            if (!countUnicodeScalars)
                return value.Length;

            var count = 0;
            foreach (var _ in value.EnumerateRunes())
                count++;
            return count;
        }

        public static string UserScopeFingerprint(Guid userId) =>
            Convert.ToHexString(SHA256.HashData(userId.ToByteArray()))[..8];
    }
}
