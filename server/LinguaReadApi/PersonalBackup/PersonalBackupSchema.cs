using System.Reflection;
using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Serialization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace LinguaReadApi.PersonalBackup;

internal sealed record PortableLanguage(
    string Code, string ParserType, string? CharacterSubstitutions, string SplitSentences,
    string WordCharacters, List<string> SentenceSplitExceptions);

internal sealed record PortableBackup(
    int Version,
    Dictionary<int, PortableLanguage> Languages,
    Dictionary<Type, List<object>> Study,
    Dictionary<int, string> StudyRevisions);

internal static class PersonalBackupSchema
{
    internal const int Version = 1;
    internal const int RowLimit = 300_000;
    internal const int LinkLimit = 1_000_000;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 32,
        AllowDuplicateProperties = false
    };

    // Archive fields are explicit. New application fields require a format review before inclusion.
    internal static readonly Table[] Tables =
    [
        Owned<Folder>("FolderId", "FolderId Name ParentFolderId SortOrder Color LanguageId CreatedAt"),
        Owned<Tag>("TagId", "TagId NormalizedName Name"),
        Owned<Book>("BookId", "BookId Title Description CoverImagePath Author Isbn13 Publisher ReleaseDate PageCount CreatedAt LastReadPartId TotalWords KnownWords LearningWords LastReadAt IsFinished RereadStartedAt StatsUpdatedAt LanguageId LastReadTextId FolderId SortOrder"),
        Owned<Text>("TextId", "TextId Title Content StructuredContent SegmentationProfile CreatedAt LastAccessedAt PartNumber Tag LanguageId BookId FolderId SortOrder SourceUrl ImagePath IsAudioLesson AudioFilePath SrtContent IsFinished LastCompletedAt WordLinkingStatus TotalWords KnownWords StatsUpdatedAt WordLinkingTokenizerVersion"),
        Owned<Word>("WordId", "WordId Term Status CreatedAt LastEditedAt LastStatusEditedAt LastTranslationEditedAt LastManualStatusAt LanguageId"),
        Child<WordTranslation>(null, "WordId Translation CreatedAt UpdatedAt", (db, user) => db.WordTranslations.Where(x => x.Word.UserId == user)),
        Child<TextWord>("TextWordId", "TextWordId TextId WordId OccurrenceCount CreatedAt", (db, user) => db.TextWords.Where(x => x.Text.UserId == user)),
        Child<BookTag>(null, "BookId TagId", (db, user) => db.BookTags.Where(x => x.Book.UserId == user)),
        Child<AudiobookTrack>("Id", "Id BookId FilePath TrackNumber Duration", (db, user) => db.AudiobookTracks.Where(x => x.Book.UserId == user)),
        Owned<UserBookProgress>(null, "BookId CurrentAudiobookTrackId CurrentAudiobookPosition UpdatedAt"),
        Owned<UserAudioLessonProgress>(null, "TextId CurrentPosition UpdatedAt"),
        Owned<UserSentenceProgress>(null, "TextId CreditedSegmentIndicesJson SourceCoverageJson CreditedWordCount LastSegmentIndex UpdatedAt"),
        Owned<TextBookmark>(null, "TextId SentenceIndex IsActive BookmarkedAt UpdatedAt"),
        Owned<LessonStudyEvent>("LessonStudyEventId", "LessonStudyEventId SourceTextId SourceTitle LanguageId SourceRevision ClientEventId Kind PassTenths PlaybackPasses TargetPassTenths ReconcilesSentenceCredit CreditedWords ReadingVolumeWords CreditedListeningSeconds CountingVersion CountsTowardStatistics IsCompletionCheckpoint CreatedAt"),
        Owned<UserActivity>("ActivityId", "ActivityId LanguageId ActivityType WordCount Timestamp ListeningDurationSeconds ClientEventId"),
        Owned<UserLanguageStatistics>("UserLanguageStatisticsId", "UserLanguageStatisticsId LanguageId TotalWordsRead TotalTextsCompleted TotalTextCompletions TotalBooksCompleted TotalSecondsListened LastUpdatedAt"),
        Owned<UserGoal>("GoalId", "GoalId LanguageId GoalType Mode Recurrence TargetValue BaselineValue CurrentPeriodStart CurrentPeriodBaseline Deadline CreatedAt CreatedTzOffsetMin CompletedAt ArchivedAt Title"),
        Child<UserGoalPeriod>("PeriodId", "PeriodId GoalId PeriodStart PeriodEnd FinalProgress TargetAtTime Completed ClosedAt", (db, user) => db.UserGoalPeriods.Where(x => x.Goal.UserId == user)),
        Owned<SrsDeckSettings>(null, "LanguageId MaxNewCards MaxReviews NewCardsIgnoreReviewLimit ExampleSentenceDisplay TodayStudyDay TodayExpiresAt TodayMaxNewCards TodayMaxReviews"),
        Owned<SrsNamedDeck>("SrsNamedDeckId", "SrsNamedDeckId LanguageId Name NormalizedName"),
        Owned<SrsSavedSearch>("SrsSavedSearchId", "SrsSavedSearchId LanguageId DeckId Name FiltersJson"),
        Owned<SrsPhrase>("SrsPhraseId", "SrsPhraseId WordId Sentence TextId TextTitle CreatedAt"),
        Owned<SrsCardReview>("SrsCardReviewId", "SrsCardReviewId WordId NamedDeckId PortableSourceId Interval Repetitions Stability Difficulty Lapses LastReviewedAt NextReviewAt CreatedAt IsLearning CurrentLearningStepIndex IsRemoved IsSuspended SuspendReason BuriedUntil HasEverGraduated Flag Tags SelectedExamplePhraseId ExampleSentenceDisabled MetadataRevision SchedulingRevision"),
        Owned<SrsReviewLog>("SrsReviewLogId", "SrsReviewLogId SrsCardReviewId Grade ReviewedAt SchedulingRevision IsImported StudyDay OldInterval OldRepetitions OldNextReviewAt OldIsLearning OldCurrentLearningStepIndex OldLastReviewedAt OldHasEverGraduated OldStability OldDifficulty OldLapses Kind NewInterval DurationMs WordStatusBefore WordStatusAfter WordStatusIntentAt ClientEventId"),
        Owned<SrsDeckStudyEntry>("SrsDeckStudyEntryId", "SrsDeckStudyEntryId LanguageId StudyDay IsNewCard SrsReviewLogId"),
        Owned<UserSettings>(null, """
            Theme TextSize TextFont ReadingUiMode ReaderContentWidth ReadingDensity LineSpacing ParagraphSpacing
            ShowWordInfoPanel TooltipOnlyForSavedWords ReaderParagraphIndent ReaderTextAlignment LeftPanelWidth
            AutoTranslateWords AutoTranslateOnOpen AutoTranslateWordStatus PauseOnWordClick HighlightKnownWords
            ReaderCharacterShortcutsEnabled ReaderStatusMarkersEnabled SentenceMode SentenceAudioRepeats
            SentenceTtsEnabled SentenceTtsRate DefaultLanguageId TranslationTargetLanguageCode WordTranslationProvider
            WiktionaryRichDisplay AutoAdvanceToNextLesson ShowProgressStats AutoMoveFinishedLessons ShowDesktopLessonControls
            CurrentAudiobookTrackId CurrentAudiobookPosition AutoAdvanceAudiobookTracks AiProvider OpenRouterReasoningEnabled
            OpenRouterReasoningEffort OpenRouterStoryReasoningEnabled OpenRouterStoryReasoningEffort CustomTranslationPrompt
            CustomExplanationPrompt CustomStoryPrompt CustomSummarizationPrompt SrsMaxNewCards SrsMaxReviews SrsReviewOrder
            SrsNewCardOrder SrsNewCardsIgnoreReviewLimit SrsDailyStudyDate SrsDailyNewCardsStudied SrsDailyReviewsStudied
            SrsLearningStepMinutes SrsRelearningStepMinutes SrsMaxIntervalDays SrsLapseMinimumIntervalDays SrsDesiredRetention
            SrsDayStartHour SrsFsrsWeights SrsAutoCreateCards SrsStatusSyncMode SrsStatusLevel3Days SrsStatusLevel4Days
            SrsAutoKnownDays SrsKnownCardAction SrsLeechThreshold SrsLeechAction SrsCurrentStreak SrsLongestStreak
            SrsCardType SrsAutoCaptureExampleSentence SrsExampleSentenceDisplay
            """)
    ];

    internal sealed class Table(Type type, string? id, string properties,
        Func<AppDbContext, Guid, CancellationToken, Task<List<object>>> load)
    {
        internal Type Type { get; } = type;
        internal string Name => Type.Name;
        internal PropertyInfo? Id { get; } = id == null ? null : Field(type, id);
        internal PropertyInfo? Owner { get; } = type.GetProperty("UserId");
        internal Dictionary<string, PropertyInfo> Fields { get; } =
            properties.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .ToDictionary(name => name, name => Field(type, name), StringComparer.Ordinal);
        internal Task<List<object>> LoadAsync(AppDbContext db, Guid userId, CancellationToken ct) => load(db, userId, ct);

        internal void WriteEncoded(Utf8JsonWriter writer, object row)
        {
            writer.WriteStartObject();
            foreach (var (name, field) in Fields)
            {
                writer.WritePropertyName(name);
                JsonSerializer.Serialize(writer, field.GetValue(row), field.PropertyType, Json);
            }
            writer.WriteEndObject();
        }

        internal object Decode(ref Utf8JsonReader reader, Guid owner, HashSet<string> seen)
        {
            Check(reader.TokenType == JsonTokenType.StartObject, "A study record is invalid.");
            seen.Clear();
            var row = Activator.CreateInstance(Type)!;
            Owner?.SetValue(row, owner);
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString()!;
                if (!Fields.TryGetValue(name, out var field) || !seen.Add(name) || !reader.Read())
                    throw new InvalidDataException($"The {Name} record has unexpected or duplicate fields.");
                if (reader.TokenType == JsonTokenType.Null && field.PropertyType.IsValueType)
                    Check(Nullable.GetUnderlyingType(field.PropertyType) != null, $"The {Name} record contains an unexpected null.");
                var parsed = JsonSerializer.Deserialize(ref reader, field.PropertyType, Json);
                if (parsed is DateTime dt)
                {
                    if (dt.Kind == DateTimeKind.Local)
                        parsed = dt.ToUniversalTime();
                    else if (dt.Kind == DateTimeKind.Unspecified)
                        Check(dt == DateTime.MinValue || dt == DateTime.MaxValue, $"The {Name} record contains a timestamp without UTC offset.");
                }
                field.SetValue(row, parsed);
            }
            Check(reader.TokenType == JsonTokenType.EndObject && seen.Count == Fields.Count,
                $"The {Name} record is missing a required field.");
            Check(Validator.TryValidateObject(row, new ValidationContext(row), null, validateAllProperties: true),
                $"The backup contains an invalid {Name} record.");
            return row;
        }
    }

    internal sealed class Rows(PortableBackup manifest, Dictionary<Type, List<object>> data)
    {
        public PortableBackup Manifest { get; } = manifest;
        public Dictionary<Type, List<object>> Data { get; } = data;
        public IEnumerable<TEntity> Get<TEntity>() where TEntity : class => Data[typeof(TEntity)].Cast<TEntity>();
        public Dictionary<string, int> Counts() => Tables.ToDictionary(table => table.Name, table => Data[table.Type].Count);
    }

    internal static async Task<Dictionary<Type, List<object>>> LoadAsync(AppDbContext db, Guid userId, CancellationToken ct)
    {
        var budget = new RowBudget();
        var data = new Dictionary<Type, List<object>>();
        foreach (var table in Tables)
        {
            var rows = await table.LoadAsync(db, userId, ct);
            budget.Reserve(table.Type, rows.Count);
            data.Add(table.Type, rows);
        }
        return data;
    }

    // TextWord is a many-to-many index. Keep its growth independent of the
    // more expensive study records, with identical limits in both directions.
    internal sealed class RowBudget
    {
        private int _study = RowLimit;
        private int _links = LinkLimit;

        internal void Reserve(Type type, int count)
        {
            if (type == typeof(TextWord))
                Check((_links -= count) >= 0, "The backup exceeds the text-word link limit.");
            else
                Check((_study -= count) >= 0, "The backup exceeds the study record limit.");
        }
    }

    // Read the original v1 JSON directly into the allowlisted model. Materializing a
    // dictionary of JsonElements for every row can exhaust a small host before validation.
    private sealed class StudyReader(Guid owner, CancellationToken ct) : JsonConverter<Dictionary<Type, List<object>>>
    {
        public override Dictionary<Type, List<object>> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            Check(reader.TokenType == JsonTokenType.StartObject, "The study data is invalid.");
            var data = new Dictionary<Type, List<object>>();
            var budget = new RowBudget();
            var fields = new HashSet<string>(StringComparer.Ordinal);
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString();
                var table = Tables.SingleOrDefault(t => t.Name == name);
                if (table == null || !data.TryAdd(table.Type, []) ||
                    !reader.Read() || reader.TokenType != JsonTokenType.StartArray)
                    throw new InvalidDataException("The backup contains an unsupported or duplicate table.");
                var rows = data[table.Type];
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                {
                    ct.ThrowIfCancellationRequested();
                    budget.Reserve(table.Type, 1);
                    rows.Add(table.Decode(ref reader, owner, fields));
                }
                Check(reader.TokenType == JsonTokenType.EndArray, "The study data is incomplete.");
            }
            Check(reader.TokenType == JsonTokenType.EndObject && data.Count == Tables.Length,
                "The backup is missing a required table.");
            return data;
        }

        public override void Write(Utf8JsonWriter writer, Dictionary<Type, List<object>> value, JsonSerializerOptions options)
            => throw new NotSupportedException();
    }

    internal static Rows Decode(ReadOnlySpan<byte> manifest, Guid userId, CancellationToken ct)
    {
        var options = new JsonSerializerOptions(Json) { Converters = { new StudyReader(userId, ct) } };
        var backup = JsonSerializer.Deserialize<PortableBackup>(manifest, options);
        Check(backup?.Version == Version, "This backup format version is unsupported.");
        Check(backup!.Study != null && backup.Languages != null && backup.StudyRevisions != null,
            "The backup manifest is incomplete.");
        Check(backup.Languages!.Count <= 250 && backup.StudyRevisions!.Count <= RowLimit, "The backup metadata exceeds its limit.");
        Check(backup.Study![typeof(UserSettings)].Count <= 1, "The backup contains multiple preference records.");
        return new Rows(backup with { Study = [] }, backup.Study);
    }

    internal static Dictionary<Type, HashSet<long>> Inventory(Rows rows) => Tables.Where(t => t.Id != null)
        .ToDictionary(table => table.Type, table =>
        {
            var ids = rows.Data[table.Type].Select(row => Convert.ToInt64(table.Id!.GetValue(row))).ToHashSet();
            Check(ids.Count == rows.Data[table.Type].Count && ids.All(id => id > 0),
                $"The backup contains invalid or duplicate {table.Name} IDs.");
            return ids;
        });

    internal static IEnumerable<(PropertyInfo Field, Type Target)> Relations(IModel model, Table table)
    {
        foreach (var relation in model.FindEntityType(table.Type)!.GetForeignKeys())
        {
            if (relation.Properties.Count == 1 && table.Fields.TryGetValue(relation.Properties[0].Name, out var field))
                yield return (field, relation.PrincipalEntityType.ClrType);
        }
        if (table.Type == typeof(UserSettings))
        {
            yield return (table.Fields[nameof(UserSettings.DefaultLanguageId)], typeof(Language));
            yield return (table.Fields[nameof(UserSettings.CurrentAudiobookTrackId)], typeof(AudiobookTrack));
        }
        if (table.Type == typeof(LessonStudyEvent))
            yield return (table.Fields[nameof(LessonStudyEvent.LanguageId)], typeof(Language));
        if (table.Type == typeof(SrsSavedSearch))
            yield return (table.Fields[nameof(SrsSavedSearch.DeckId)], typeof(SrsNamedDeck));
    }

    internal static HashSet<int> ReferencedLanguages(AppDbContext db, Rows rows)
    {
        var result = new HashSet<int>();
        foreach (var table in Tables)
        {
            foreach (var (field, _) in Relations(db.Model, table).Where(relation => relation.Target == typeof(Language)))
                foreach (var row in rows.Data[table.Type])
                    if (field.GetValue(row) is int id && id != 0) result.Add(id);
        }
        foreach (var progress in rows.Get<UserSentenceProgress>())
            foreach (var coverage in Coverage(progress).Values)
                if (coverage.Source is { LanguageId: not 0 } source) result.Add(source.LanguageId);
        return result;
    }

    internal static Dictionary<string, SentenceSourceCoverage> Coverage(UserSentenceProgress progress)
    {
        if (string.IsNullOrWhiteSpace(progress.SourceCoverageJson)) return [];
        using var document = JsonDocument.Parse(progress.SourceCoverageJson);
        Check(document.RootElement.ValueKind == JsonValueKind.Object, "The backup contains unsupported sentence coverage.");
        var coverage = SentenceSourceCoverage.ReadVersions(progress.SourceCoverageJson);
        Check(coverage.Count > 0 || !document.RootElement.EnumerateObject().Any(), "The backup contains unsupported sentence coverage.");
        // These offsets are used to index reader text and must be valid half-open ranges.
        foreach (var item in coverage.Values)
        {
            Check(item.Ranges != null && item.LegacyIndices != null && item.CreditedWordCount >= 0 &&
                item.Ranges.All(range => range != null && range.Start >= 0 && range.End > range.Start),
                "The backup contains invalid sentence coverage.");
        }
        return coverage;
    }

    internal static bool IsSentinelZero(Table table, PropertyInfo field, int id) =>
        id == 0 && (
            (table.Type == typeof(UserSettings) && field.Name == nameof(UserSettings.DefaultLanguageId)) ||
            (table.Type == typeof(SrsSavedSearch) && field.Name == nameof(SrsSavedSearch.DeckId)));

    internal static void ValidateReferences(AppDbContext db, Rows rows)
    {
        var ids = Inventory(rows);
        foreach (var table in Tables)
        {
            var relations = Relations(db.Model, table).ToArray();
            foreach (var row in rows.Data[table.Type])
            {
                foreach (var (field, target) in relations)
                {
                    if (field.GetValue(row) is not int id || IsSentinelZero(table, field, id)) continue;
                    Check(target == typeof(Language) ? rows.Manifest.Languages.ContainsKey(id) :
                        ids.TryGetValue(target, out var validIds) && validIds.Contains(id),
                        $"A {table.Name} record references missing {target.Name} data.");
                }
            }
        }

        var seenTags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tag in rows.Get<Tag>())
        {
            var normalized = Tag.NormalizeName(tag.Name);
            Check(normalized.Length is > 0 and <= 50 &&
                string.Equals(tag.NormalizedName, normalized, StringComparison.Ordinal) &&
                seenTags.Add(normalized),
                "The backup contains invalid or duplicate book tags.");
        }

        var seenDecks = new HashSet<(int LanguageId, string NormalizedName)>();
        foreach (var deck in rows.Get<SrsNamedDeck>())
        {
            var normalized = (deck.Name ?? string.Empty).Trim().ToLowerInvariant();
            Check(normalized.Length is > 0 and <= 80 && normalized != "default" &&
                string.Equals(deck.NormalizedName, normalized, StringComparison.Ordinal) &&
                seenDecks.Add((deck.LanguageId, normalized)),
                "The backup contains invalid or duplicate named decks.");
        }

        Check(ReferencedLanguages(db, rows).SetEquals(rows.Manifest.Languages.Keys),
            "The backup language inventory does not match its study data.");
        Check(ids[typeof(Text)].SetEquals(rows.Manifest.StudyRevisions.Keys.Select(id => (long)id)) &&
            rows.Manifest.StudyRevisions.Values.All(revision => revision is { Length: 64 } && revision.All(Uri.IsHexDigit)),
            "The backup text revision inventory is invalid.");

        var booksByText = rows.Get<Text>().ToDictionary(text => text.TextId, text => text.BookId);
        foreach (var book in rows.Get<Book>())
            Check(book.LastReadTextId == null || booksByText[book.LastReadTextId.Value] == book.BookId,
                "A book's saved reading position refers to a different book.");
        var booksByTrack = rows.Get<AudiobookTrack>().ToDictionary(track => track.Id, track => track.BookId);
        foreach (var progress in rows.Get<UserBookProgress>())
            Check(progress.CurrentAudiobookTrackId == null || booksByTrack[progress.CurrentAudiobookTrackId.Value] == progress.BookId,
                "An audiobook's saved position refers to a different book.");
        var wordsByPhrase = rows.Get<SrsPhrase>().ToDictionary(phrase => phrase.SrsPhraseId, phrase => phrase.WordId);
        foreach (var card in rows.Get<SrsCardReview>())
            Check(card.SelectedExamplePhraseId == null || wordsByPhrase[card.SelectedExamplePhraseId.Value] == card.WordId,
                "A card's selected sentence refers to a different word.");

        var folderParents = rows.Get<Folder>().ToDictionary(folder => folder.FolderId, folder => folder.ParentFolderId);
        var visited = new HashSet<int>();
        foreach (var folder in folderParents.Keys)
        {
            var chain = new HashSet<int>();
            for (int? cursor = folder; cursor.HasValue && !visited.Contains(cursor.Value); cursor = folderParents[cursor.Value])
                Check(chain.Add(cursor.Value), "The backup contains a circular folder hierarchy.");
            visited.UnionWith(chain);
        }

        // Cross-entity language consistency and enum bounds.
        var bookLanguages = rows.Get<Book>().ToDictionary(book => book.BookId, book => book.LanguageId);
        foreach (var text in rows.Get<Text>())
            Check(text.BookId == null || bookLanguages[text.BookId.Value] == text.LanguageId,
                "A chapter's language does not match its book.");
        var wordLanguages = rows.Get<Word>().ToDictionary(word => word.WordId, word => word.LanguageId);
        var deckLanguages = rows.Get<SrsNamedDeck>().ToDictionary(deck => deck.SrsNamedDeckId, deck => deck.LanguageId);
        foreach (var card in rows.Get<SrsCardReview>())
            Check(card.NamedDeckId == null || deckLanguages[card.NamedDeckId.Value] == wordLanguages[card.WordId],
                "A card's named deck uses a different language than its word.");
        foreach (var search in rows.Get<SrsSavedSearch>())
            Check(search.DeckId is not int deckId || deckId == 0 || deckLanguages[deckId] == search.LanguageId,
                "A saved search's deck uses a different language than the search.");
        foreach (var goal in rows.Get<UserGoal>())
            Check(Enum.IsDefined(goal.GoalType) && Enum.IsDefined(goal.Mode) && Enum.IsDefined(goal.Recurrence),
                "The backup contains an invalid goal setting.");

        // Composite PK and unique index invariants so malformed backups fail cleanly in preview.
        CheckUnique(rows.Get<Word>().Select(w => (w.LanguageId, w.Term)), "The backup contains duplicate vocabulary entries.");
        CheckUnique(rows.Get<WordTranslation>().Select(t => t.WordId), "The backup contains duplicate word translations.");
        CheckUnique(rows.Get<TextWord>().Select(tw => (tw.TextId, tw.WordId)), "The backup contains duplicate text-word links.");
        CheckUnique(rows.Get<BookTag>().Select(bt => (bt.BookId, bt.TagId)), "The backup contains duplicate book-tag links.");
        CheckUnique(rows.Get<UserBookProgress>().Select(p => p.BookId), "The backup contains duplicate audiobook progress records.");
        CheckUnique(rows.Get<UserAudioLessonProgress>().Select(p => p.TextId), "The backup contains duplicate audio lesson progress records.");
        CheckUnique(rows.Get<UserSentenceProgress>().Select(p => p.TextId), "The backup contains duplicate sentence progress records.");
        CheckUnique(rows.Get<TextBookmark>().Select(b => (b.TextId, b.SentenceIndex)), "The backup contains duplicate bookmarks.");
        CheckUnique(rows.Get<SrsDeckSettings>().Select(s => s.LanguageId), "The backup contains duplicate deck settings.");
        CheckUnique(rows.Get<UserLanguageStatistics>().Select(s => s.LanguageId), "The backup contains duplicate language statistics.");
        CheckUnique(rows.Get<UserGoalPeriod>().Select(p => (p.GoalId, p.PeriodEnd)), "The backup contains duplicate goal periods.");
        CheckUnique(rows.Get<SrsCardReview>().Select(c => c.WordId), "The backup contains duplicate review cards for a word.");
        CheckUnique(rows.Get<SrsCardReview>().Where(c => c.PortableSourceId != null).Select(c => c.PortableSourceId!),
            "The backup contains duplicate portable card IDs.");
        CheckUnique(rows.Get<SrsReviewLog>().Where(r => r.ClientEventId != null).Select(r => r.ClientEventId!),
            "The backup contains duplicate review event IDs.");
        CheckUnique(rows.Get<SrsDeckStudyEntry>().Where(e => e.SrsReviewLogId != null).Select(e => e.SrsReviewLogId!.Value),
            "The backup contains duplicate deck study entries.");
        CheckUnique(rows.Get<LessonStudyEvent>().Where(e => e.ClientEventId != null).Select(e => e.ClientEventId!),
            "The backup contains duplicate lesson study event IDs.");
        CheckUnique(rows.Get<UserActivity>().Where(a => a.ClientEventId != null).Select(a => a.ClientEventId!),
            "The backup contains duplicate activity event IDs.");
    }

    private static void CheckUnique<T>(IEnumerable<T> keys, string message)
    {
        var seen = new HashSet<T>();
        foreach (var key in keys) Check(seen.Add(key), message);
    }

    internal static void Check(bool allowed, string message)
    {
        if (!allowed) throw new InvalidDataException(message);
    }

    private static PropertyInfo Field(Type entity, string name) =>
        entity.GetProperty(name) ?? throw new InvalidOperationException($"Backup field {entity.Name}.{name} has no model property.");

    private static Table Owned<TEntity>(string? id, string properties) where TEntity : class =>
        Child<TEntity>(id, properties, (db, user) => db.Set<TEntity>().Where(x => EF.Property<Guid>(x, "UserId") == user));

    private static Table Child<TEntity>(string? id, string properties,
        Func<AppDbContext, Guid, IQueryable<TEntity>> query) where TEntity : class
    {
        var type = typeof(TEntity);
        var row = Expression.Parameter(type);
        var fields = properties.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(name => Field(type, name));
        var body = Expression.MemberInit(Expression.New(type),
            fields.Select(field => Expression.Bind(field, Expression.Property(row, field))));
        var projection = Expression.Lambda<Func<TEntity, TEntity>>(body, row);
        var limit = type == typeof(TextWord) ? LinkLimit : RowLimit;
        return new(type, id, properties, async (db, user, ct) =>
            (await query(db, user).AsNoTracking().Select(projection).Take(limit + 1).ToListAsync(ct)).Cast<object>().ToList());
    }
}
