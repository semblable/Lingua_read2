namespace LinguaReadApi.LegacyBackupImport;

public sealed class LegacyBackupImportOptions
{
    public const string SectionName = "LegacyBackupImport";

    public bool Enabled { get; set; }

    // Fits comfortably inside nginx's default 30M client_max_body_size and Kestrel's 30 MiB ceiling,
    // avoiding any nginx config edits while holding 2x+ headroom over typical full-library backups.
    public long MaxUploadBytes { get; set; } = 29L * 1024 * 1024;

    public int PreviewTtlMinutes { get; set; } = 15;
}

public sealed class LegacyBackupImportException(int statusCode, string code, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    public string Code { get; } = code;
}

public sealed record LegacyBackupCounts(
    int Books,
    int Texts,
    int Words,
    int WordTranslations,
    int SrsCards,
    int SrsReviewLogs,
    int SrsPhrases,
    int SrsNamedDecks,
    int SrsSavedSearches,
    int SrsDeckSettings,
    int SrsDeckStudyEntries,
    int Folders,
    int Tags,
    int Goals,
    int GoalPeriods,
    int Activities,
    int LessonStudyEvents,
    int Bookmarks,
    int SentenceProgresses,
    int LanguageStatistics);

public sealed record LegacyBackupMappedLanguage(
    int SourceLanguageId,
    string SourceCode,
    string SourceName,
    int TargetLanguageId,
    string TargetCode,
    string TargetName,
    int WordCount,
    int TextCount,
    int BookCount);

public sealed record LegacyBackupMissingLanguage(
    int SourceLanguageId,
    string SourceCode,
    string SourceName,
    int WordCount,
    int TextCount,
    int BookCount);

public sealed record LegacyBackupFixesSummary(
    int DuplicateTranslationsFixed,
    int CollidingTagsMerged,
    int BlankTagsRemoved,
    int LegacyTermsRekeyed,
    int Sm2CardsToUpgrade,
    int TextsToRelink,
    int DroppedAudioLessons,
    int DroppedBookCovers,
    int DroppedImageBlocks,
    int DroppedNewsPhotos,
    bool DroppedEncryptedSecrets);

public sealed record LegacyBackupPreviewResponse(
    Guid PreviewId,
    string Sha256,
    DateTimeOffset ExpiresAt,
    bool CanImport,
    string? BackupLatestMigration,
    IReadOnlyList<string> Blockers,
    IReadOnlyList<string> Warnings,
    LegacyBackupCounts Counts,
    IReadOnlyList<LegacyBackupMappedLanguage> MappedLanguages,
    IReadOnlyList<LegacyBackupMissingLanguage> MissingLanguages,
    LegacyBackupFixesSummary Fixes);

public sealed record LegacyBackupCommitRequest(Guid PreviewId, string Sha256);

public sealed record LegacyBackupImportSummary(
    LegacyBackupCounts Counts,
    LegacyBackupFixesSummary Fixes,
    int Sm2CardsUpgraded,
    int TextsQueuedForRelink);

public sealed record LegacyBackupJobResponse(
    Guid JobId,
    string Status,
    string Stage,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? Error,
    LegacyBackupImportSummary? Summary);
