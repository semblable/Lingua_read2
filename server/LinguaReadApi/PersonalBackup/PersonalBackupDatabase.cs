using System.Globalization;
using LinguaReadApi.Data;
using LinguaReadApi.LegacyBackupImport;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static LinguaReadApi.PersonalBackup.PersonalBackupSchema;

namespace LinguaReadApi.PersonalBackup;

internal static class PersonalBackupDatabase
{
    internal static async Task<Dictionary<int, PortableLanguage>> ReadPresetsAsync(AppDbContext db, CancellationToken ct)
    {
        var records = await db.Languages.AsNoTracking().ToDictionaryAsync(language => language.LanguageId, language => new PortableLanguage(
            language.Code, language.ParserType, language.CharacterSubstitutions, language.SplitSentences,
            language.WordCharacters, new List<string>()), ct);
        var exceptions = await db.LanguageSentenceSplitExceptions.AsNoTracking()
            .Select(rule => new { rule.LanguageId, rule.ExceptionString }).ToListAsync(ct);
        foreach (var group in exceptions.GroupBy(rule => rule.LanguageId))
            records[group.Key].SentenceSplitExceptions.AddRange(group.Select(rule => rule.ExceptionString).Order(StringComparer.Ordinal));
        return records;
    }

    internal static (Dictionary<int, int> Map, List<string> Blockers) MapLanguages(
        Dictionary<int, PortableLanguage> source, Dictionary<int, PortableLanguage> current)
    {
        var map = new Dictionary<int, int>();
        var blockers = new List<string>();
        foreach (var (oldId, preset) in source)
        {
            Check(oldId > 0 && preset != null && !string.IsNullOrWhiteSpace(preset.Code) && preset.Code.Length <= 10 &&
                preset.Code.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_') &&
                preset.ParserType is { Length: > 0 and <= 50 } && preset.SplitSentences is { Length: <= 50 } &&
                preset.WordCharacters is { Length: <= 200 } && preset.CharacterSubstitutions is null or { Length: <= 500 } &&
                preset.SentenceSplitExceptions is { Count: <= 50_000 } && preset.SentenceSplitExceptions.All(rule => rule != null),
                "The archive contains an invalid language preset.");

            var matches = current.Where(pair => string.Equals(pair.Value.Code, preset!.Code, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1)
            {
                blockers.Add($"A single language preset for {preset!.Code} is required.");
                continue;
            }
            var (newId, target) = matches[0];
            if (preset!.ParserType != target.ParserType || preset.CharacterSubstitutions != target.CharacterSubstitutions ||
                preset.SplitSentences != target.SplitSentences || preset.WordCharacters != target.WordCharacters ||
                !preset.SentenceSplitExceptions.SequenceEqual(target.SentenceSplitExceptions, StringComparer.Ordinal))
            {
                blockers.Add($"The language preset for {preset.Code} uses different parser settings.");
                continue;
            }
            Check(!map.ContainsValue(newId), "Multiple backup language presets refer to the same language.");
            map.Add(oldId, newId);
        }
        return (map, blockers);
    }

    internal static async Task<bool> IsEmptyAsync(AppDbContext db, Guid owner, CancellationToken ct)
    {
        return await LegacyAccountRemapper.IsTargetAccountEmptyAsync(db, owner, ct) &&
            !await db.SrsDeckSettings.AnyAsync(row => row.UserId == owner, ct) &&
            !await db.SrsBulkOperations.AnyAsync(row => row.UserId == owner, ct) &&
            !await db.UserBookProgresses.AnyAsync(row => row.UserId == owner, ct) &&
            !await db.UserAudioLessonProgresses.AnyAsync(row => row.UserId == owner, ct) &&
            !await db.NewsFeeds.AnyAsync(row => row.UserId == owner, ct);
    }

    internal static async Task LockContentWritesAsync(AppDbContext db, Guid owner, CancellationToken ct)
    {
        // Even writers outside the account advisory lock need KEY SHARE on the user
        // for a new direct FK. Wait for in-flight inserts before rechecking emptiness
        // at READ COMMITTED. Settings can already exist, so protect updates too.
        await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '10s'", ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""SELECT "Id" FROM "Users" WHERE "Id" = {owner} FOR UPDATE""", ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""SELECT "UserId" FROM "UserSettings" WHERE "UserId" = {owner} FOR UPDATE""", ct);

        // Keep the conservative fallback for indirect children, shared presets and
        // any future table without a required FK to this user.
        var helper = db.GetService<ISqlGenerationHelper>();
        var names = Tables.Select(table => table.Type).Concat([typeof(SrsBulkOperation), typeof(NewsFeed),
            typeof(Language), typeof(LanguageSentenceSplitException)])
            .Select(type => db.Model.FindEntityType(type)!)
            .Where(type => !type.GetForeignKeys().Any(fk => fk.IsRequired &&
                fk.PrincipalEntityType.ClrType == typeof(User) && fk.Properties is [{ Name: "UserId" }]))
            .Select(type => helper.DelimitIdentifier(type.GetTableName()!, type.GetSchema()))
            .Distinct().Order(StringComparer.Ordinal);
        var command = "LOCK TABLE " + string.Join(", ", names) + " IN SHARE ROW EXCLUSIVE MODE";
        await db.Database.ExecuteSqlRawAsync(command, ct);
    }

    internal static async Task RemapAsync(AppDbContext db, Rows rows, IReadOnlyDictionary<int, int> languages,
        Guid owner, Func<string, PersonalBackupMedia.Use, string> publishPath, CancellationToken ct)
    {
        var ids = new Dictionary<Type, Dictionary<long, long>>();
        foreach (var table in Tables.Where(table => table.Id != null))
        {
            var sourceIds = rows.Data[table.Type].Select(row => Convert.ToInt64(table.Id!.GetValue(row))).Order().ToArray();
            if (table.Type == typeof(Text))
            {
                // Reserve IDs for deleted lessons too, keeping historical groups intact
                // without letting a later-created live lesson inherit their events.
                sourceIds = sourceIds.Concat(rows.Get<LessonStudyEvent>().Select(row => (long)row.SourceTextId)
                    .Where(id => id > 0)).Distinct().Order().ToArray();
            }
            ids.Add(table.Type, await AllocateAsync(db, table, sourceIds, ct));
        }

        foreach (var table in Tables)
        {
            var refs = Relations(db.Model, table).ToArray();
            foreach (var row in rows.Data[table.Type])
            {
                if (table.Id is { } pk)
                {
                    var target = ids[table.Type][Convert.ToInt64(pk.GetValue(row))];
                    pk.SetValue(row, Convert.ChangeType(target, pk.PropertyType, CultureInfo.InvariantCulture));
                }
                foreach (var (field, target) in refs)
                {
                    if (field.GetValue(row) is not int id || IsSentinelZero(table, field, id)) continue;
                    field.SetValue(row, target == typeof(Language) ? languages[id] : checked((int)ids[target][id]));
                }
            }
        }

        PersonalBackupMedia.Transform(rows, owner, publishPath);
        var oldRevisions = rows.Manifest.StudyRevisions.ToDictionary(pair => checked((int)ids[typeof(Text)][pair.Key]), pair => pair.Value);
        var revisions = new Dictionary<int, (string OldRevision, string NewRevision)>();
        foreach (var text in rows.Get<Text>())
        {
            var oldRevision = oldRevisions[text.TextId];
            revisions.Add(text.TextId, (oldRevision, LessonStudyActivity.Revision(text.Content, text.LanguageId, text.AudioFilePath)));
        }
        foreach (var study in rows.Get<LessonStudyEvent>())
        {
            if (study.SourceTextId > 0) study.SourceTextId = checked((int)ids[typeof(Text)][study.SourceTextId]);
            if (revisions.TryGetValue(study.SourceTextId, out var revision) && study.SourceRevision == revision.OldRevision)
                study.SourceRevision = revision.NewRevision;
        }
        foreach (var progress in rows.Get<UserSentenceProgress>())
            progress.SourceCoverageJson = LegacyAccountRemapper.RemapSentenceCoverage(progress.SourceCoverageJson,
                progress.CreditedSegmentIndicesJson, progress.TextId, revisions, languages);
    }

    private static async Task<Dictionary<long, long>> AllocateAsync(AppDbContext db, Table table, long[] sourceIds, CancellationToken ct)
    {
        if (sourceIds.Length == 0) return [];
        var entity = db.Model.FindEntityType(table.Type)!;
        var identity = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
        var relation = db.GetService<ISqlGenerationHelper>().DelimitIdentifier(identity.Name, identity.Schema);
        var column = entity.FindProperty(table.Id!.Name)!.GetColumnName(identity);
        // These are identifiers from trusted EF metadata, passed to PostgreSQL as values.
        await using var cmd = new NpgsqlCommand("""
            SELECT nextval(pg_get_serial_sequence(@table, @column)::regclass)
            FROM generate_series(1, @count)
            """, (NpgsqlConnection)db.Database.GetDbConnection(),
            (NpgsqlTransaction)db.Database.CurrentTransaction!.GetDbTransaction())
        {
            CommandTimeout = db.Database.GetCommandTimeout() ?? 60
        };
        cmd.Parameters.AddWithValue("table", relation);
        cmd.Parameters.AddWithValue("column", column!);
        cmd.Parameters.AddWithValue("count", sourceIds.Length);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var ids = new Dictionary<long, long>(sourceIds.Length);
        foreach (var id in sourceIds)
        {
            Check(await reader.ReadAsync(ct) && !reader.IsDBNull(0), $"Could not allocate {table.Name} IDs.");
            ids.Add(id, reader.GetInt64(0));
        }
        return ids;
    }

    internal static async Task InsertAsync(AppDbContext db, Rows rows, Guid owner, CancellationToken ct)
    {
        var folders = rows.Get<Folder>().Where(row => row.ParentFolderId.HasValue)
            .Select(row => (Row: row, Parent: row.ParentFolderId!.Value)).ToArray();
        foreach (var folder in folders) folder.Row.ParentFolderId = null;
        var readPositions = rows.Get<Book>().Where(row => row.LastReadTextId.HasValue)
            .Select(row => (Row: row, Text: row.LastReadTextId!.Value)).ToArray();
        foreach (var book in readPositions) book.Row.LastReadTextId = null;

        foreach (var table in Tables.Where(table => table.Type != typeof(UserSettings)))
        {
            if (table.Type == typeof(TextWord))
            {
                // These links can outnumber all other rows combined. Insert the
                // validated, remapped values in the same publication transaction
                // without tracking hundreds of thousands of individual inserts.
                foreach (var batch in rows.Get<TextWord>().Chunk(10_000))
                {
                    var ids = batch.Select(link => link.TextWordId).ToArray();
                    var texts = batch.Select(link => link.TextId).ToArray();
                    var words = batch.Select(link => link.WordId).ToArray();
                    var counts = batch.Select(link => link.OccurrenceCount).ToArray();
                    var dates = batch.Select(link => link.CreatedAt).ToArray();
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO "TextWords" ("TextWordId", "TextId", "WordId", "OccurrenceCount", "CreatedAt")
                        SELECT * FROM unnest({ids}, {texts}, {words}, {counts}, {dates})
                        """, ct);
                }
                continue;
            }
            foreach (var batch in rows.Data[table.Type].Chunk(500))
            {
                db.AddRange(batch);
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }
        }
        if (folders.Length != 0)
        {
            var ids = folders.Select(entry => entry.Row.FolderId).ToArray();
            var parents = folders.Select(entry => entry.Parent).ToArray();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "Folders" f SET "ParentFolderId" = v.parent
                FROM unnest({ids}, {parents}) v(id, parent)
                WHERE f."FolderId" = v.id AND f."UserId" = {owner}
                """, ct);
        }
        if (readPositions.Length != 0)
        {
            var ids = readPositions.Select(entry => entry.Row.BookId).ToArray();
            var texts = readPositions.Select(entry => entry.Text).ToArray();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "Books" b SET "LastReadTextId" = v.text
                FROM unnest({ids}, {texts}) v(id, text)
                WHERE b."BookId" = v.id AND b."UserId" = {owner}
                """, ct);
        }
        if (rows.Get<UserSettings>().SingleOrDefault() is { } preferences)
        {
            var current = await db.UserSettings.SingleOrDefaultAsync(row => row.UserId == owner, ct);
            if (current == null)
                db.UserSettings.Add(preferences);
            else
                foreach (var field in Tables.Single(table => table.Type == typeof(UserSettings)).Fields.Values)
                    field.SetValue(current, field.GetValue(preferences));
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
    }
}
