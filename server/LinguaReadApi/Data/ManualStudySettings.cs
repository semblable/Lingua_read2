using LinguaReadApi.Models;

namespace LinguaReadApi.Data;

internal static class ManualStudySettings
{
    public static UserSettings Create(Guid userId, DateTimeOffset now, bool legacy = false) => new()
    {
        UserId = userId,
        AutoTranslateWords = legacy,
        AutoTranslateOnOpen = false,
        CreatedAt = now.UtcDateTime
    };
}
