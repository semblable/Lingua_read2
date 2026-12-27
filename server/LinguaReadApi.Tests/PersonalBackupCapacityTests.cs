using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using LinguaReadApi.Authorization;
using LinguaReadApi.Models;
using LinguaReadApi.PersonalBackup;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace LinguaReadApi.Tests;

public sealed partial class PersonalBackupTests
{
    [Fact]
    public void LinkAndStudyBudgets_AreIndependentAndBounded()
    {
        var budget = new PersonalBackupSchema.RowBudget();
        budget.Reserve(typeof(Word), PersonalBackupSchema.RowLimit - 1);
        budget.Reserve(typeof(TextWord), PersonalBackupSchema.LinkLimit);
        budget.Reserve(typeof(Text), 1);
        Assert.Throws<InvalidDataException>(() => budget.Reserve(typeof(WordTranslation), 1));
        Assert.Throws<InvalidDataException>(() => budget.Reserve(typeof(TextWord), 1));
    }

    [Theory]
    [InlineData("\"Word\":[],\"Word\":[]", "duplicate table")]
    [InlineData("\"Word\":[{\"WordId\":1,\"WordId\":2}]", "duplicate fields")]
    [InlineData("\"Word\":[{\"UserId\":1}]", "unexpected")]
    [InlineData("\"Word\":[null]", "record is invalid")]
    public void StudyReader_RejectsMalformedTablesAndFields(string study, string reason)
    {
        var json = System.Text.Encoding.UTF8.GetBytes("{\"version\":1,\"study\":{" + study + "}}");
        var error = Assert.Throws<InvalidDataException>(() => PersonalBackupSchema.Decode(json, Guid.NewGuid(), default));
        Assert.Contains(reason, error.Message);
    }

    // Default CI size crosses the SQL batch boundary. Opt into the full synthetic
    // workload locally, with enough space for the source and four concurrent copies.
    [PostgresStudyFact]
    public async Task LargeLibrary_RestoresAcrossBatchesWhileDownloadIsOpen()
    {
        var full = Environment.GetEnvironmentVariable("LINGUA_PERSONAL_CAPACITY") == "1";
        const long MiB = 1024 * 1024;
        const int language = 271;
        var texts = full ? 2100 : 101;
        var words = full ? 80_000 : 101;
        var translations = full ? 52_000 : 50;
        var perText = full ? 325 : 101;
        await using var shared = await Installation.CreateAsync(AccountMode.Online, language, 5120 * MiB, 4);
        var source = await shared.AddAccountAsync();
        var target = await shared.AddAccountAsync();
        var owner = source.User.Id;
        var db = shared.Db;
        var book = new Book { Title = "Capacity", UserId = owner, LanguageId = language };
        db.Add(book);
        await db.SaveChangesAsync();
        var content = new string('a', full ? 5000 : 20);
        var blocks = JsonSerializer.Serialize(new[] { new ReaderContentBlock { Text = content } });
        var audioCount = full ? 90 : 1;
        var attached = new List<string>();
        string AddMedia(string relative, long size)
        {
            var path = shared.Storage.MediaPath(relative, create: true);
            using var file = File.Create(path);
            file.Write(BitConverter.GetBytes(attached.Count));
            file.SetLength(size);
            attached.Add(path);
            return relative;
        }

        for (var i = 0; i < texts; i++)
            db.Add(new Text
            {
                Title = $"Part {i}", Content = content, UserId = owner, LanguageId = language,
                BookId = book.BookId, PartNumber = i + 1, StructuredContent = blocks,
                IsAudioLesson = i < audioCount,
                SrtContent = i < audioCount ? new string('b', full ? 72_000 : 10) : null,
                AudioFilePath = i < audioCount ? AddMedia($"audio_lessons/{owner:D}/{i}.mp3", full ? 33 * MiB : 100) : null
            });
        for (var i = 0; i < (full ? 50 : 1); i++)
            db.Add(new AudiobookTrack { BookId = book.BookId, TrackNumber = i + 1,
                FilePath = AddMedia($"audiobooks/{book.BookId}/{i}.m4b", full ? 15 * MiB : 50) });
        book.CoverImagePath = AddMedia($"epub_assets/{owner:D}/{book.BookId}/cover.png", full ? 16 * MiB : 80);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        // Only the test fixture uses this timeout. The archive service uses
        // its normal connection and transaction settings throughout the drill.
        if (full) db.Database.SetCommandTimeout(180);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Words" ("Term","Status","CreatedAt","LanguageId","UserId")
              SELECT 'term-' || i, 2, now(), {language}, {owner} FROM generate_series(1, {words}) i;
            INSERT INTO "WordTranslations" ("WordId","Translation","CreatedAt","UpdatedAt")
              SELECT "WordId", 'definition', now(), now() FROM "Words" WHERE "UserId" = {owner} LIMIT {translations};
            INSERT INTO "TextWords" ("TextId","WordId","OccurrenceCount","CreatedAt")
              SELECT t."TextId", w."WordId", 2, now()
              FROM "Texts" t CROSS JOIN generate_series(0, {perText} - 1) i
              JOIN "Words" w ON w."WordId" = 1 + ((t."TextId" * {perText} + i) % {words})
              WHERE t."UserId" = {owner} AND w."UserId" = {owner};
            """);
        if (full)
        {
            var cardWords = await db.Words.Where(w => w.UserId == owner).Select(w => w.WordId).Take(4500).ToArrayAsync();
            db.AddRange(cardWords.Select(id => new SrsCardReview { WordId = id, UserId = owner }));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await db.Database.ExecuteSqlRawAsync("""ANALYZE "Texts", "Words", "TextWords", "WordTranslations" """);
        }

        var timer = Stopwatch.StartNew();
        var export = await shared.Service.ExportAsync(source, default);
        using var lease = export.Lease;
        await using var stream = export.Stream;
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
        {
            var length = zip.GetEntry("manifest.json")!.Length;
            output.WriteLine($"Capacity export {timer.Elapsed}, ZIP {stream.Length}, manifest {length}");
            if (full) Assert.True(length > 64 * MiB);
        }
        stream.Position = 0;
        timer.Restart();
        var preview = await shared.Service.PreviewAsync(target, stream, default);
        Assert.Empty(preview.Blockers);
        Assert.Equal(texts * perText, preview.Counts[nameof(TextWord)]);
        Assert.Equal(attached.Count, preview.MediaFiles);
        Assert.Equal(attached.Sum(file => new FileInfo(file).Length), preview.MediaBytes);
        output.WriteLine($"Capacity preview {timer.Elapsed}, media {preview.MediaBytes}, links {texts * perText}");
        var id = Assert.IsType<Guid>(preview.PreviewId);
        timer.Restart();
        var restore = shared.Service.RestoreAsync(target, id, default);
        Assert.Equal(429, (await Assert.ThrowsAsync<PersonalBackupConflict>(() =>
            shared.Service.RestoreAsync(target, id, default))).Status);
        Assert.True((await restore).Completed);
        output.WriteLine($"Capacity restore {timer.Elapsed}, peak process bytes {Process.GetCurrentProcess().PeakWorkingSet64}");
        Assert.False(Directory.Exists(shared.Storage.Stage(id)));
        Assert.True((await shared.Service.RestoreAsync(target, id, default)).Completed);
        // Inspect both accounts in one pass so a misdirected link cannot be hidden
        // by a correct count on the other side of the relationship.
        var groups = await db.TextWords.GroupBy(x => new { TextOwner = x.Text.UserId, WordOwner = x.Word.UserId, x.OccurrenceCount })
            .Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
        Assert.Equal(2, groups.Count);
        foreach (var expected in new[] { owner, target.User.Id })
        {
            var group = Assert.Single(groups, g => g.Key.TextOwner == expected);
            Assert.Equal(expected, group.Key.WordOwner);
            Assert.Equal(2, group.Key.OccurrenceCount);
            Assert.Equal(texts * perText, group.Count);
        }
        Assert.Equal(translations, await db.WordTranslations.CountAsync(x => x.Word.UserId == target.User.Id));
        if (full) Assert.Equal(4500, await db.SrsCardReviews.CountAsync(x => x.UserId == target.User.Id));
        static string Hash(string file)
        {
            using var input = File.OpenRead(file);
            return Convert.ToHexString(SHA256.HashData(input));
        }
        var restored = Directory.EnumerateFiles(shared.Storage.WebRoot, "*", SearchOption.AllDirectories)
            .Except(attached).Select(Hash).Order().ToArray();
        Assert.Equal(attached.Select(Hash).Order().ToArray(), restored);
    }
}
