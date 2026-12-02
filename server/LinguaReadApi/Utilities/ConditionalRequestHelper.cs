using System;
using System.Buffers.Binary;
using System.Globalization;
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

        public static (long High, long Low) ComputeWordDigest(
            int wordId,
            int status,
            bool hasTranslation,
            string? term,
            string? translation,
            int? textWordId = null)
        {
            var safeTerm = term ?? string.Empty;
            var safeTranslation = translation ?? string.Empty;
            var payload = textWordId.HasValue
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"{textWordId.Value}:{wordId}:{status}:{(hasTranslation ? '1' : '0')}:{Encoding.UTF8.GetByteCount(safeTerm)}:{safeTerm}:{safeTranslation}")
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"{wordId}:{status}:{(hasTranslation ? '1' : '0')}:{Encoding.UTF8.GetByteCount(safeTerm)}:{safeTerm}:{safeTranslation}");
            Span<byte> hash = stackalloc byte[16];
            MD5.HashData(Encoding.UTF8.GetBytes(payload), hash);
            return (
                BinaryPrimitives.ReadInt64BigEndian(hash[..8]),
                BinaryPrimitives.ReadInt64BigEndian(hash[8..16]));
        }

        public static string UserScopeFingerprint(Guid userId) =>
            Convert.ToHexString(SHA256.HashData(userId.ToByteArray()))[..8];
    }
}
