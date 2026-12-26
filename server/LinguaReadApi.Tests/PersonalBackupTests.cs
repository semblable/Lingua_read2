using System.IO.Compression;
using System.Text;
using System.Text.Json;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.PersonalBackup;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Tokenization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace LinguaReadApi.Tests;

[Collection("Postgres study database")]
public sealed class PersonalBackupTests
{
    [PostgresStudyFact]
    public async Task RoundTrip_BetweenAccountModes_RewritesStudyAndMediaWithoutMovingCredentials()
    {
        await using var shared = await Installation.CreateAsync(AccountMode.SharedLocal, languageId: 271);
        await using var online = await Installation.CreateAsync(AccountMode.Online, languageId: 382);
        await CheckRoundTripAsync(shared, online);
        await CheckRoundTripAsync(online, shared);
    }

    private static async Task CheckRoundTripAsync(Installation source, Installation destination)
    {
        var sourceAccount = await source.AddAccountAsync();
        var unrelated = await source.AddAccountAsync();
        var destinationAccount = await destination.AddAccountAsync();
        var destinationOther = await destination.AddAccountAsync();
        var sourceId = sourceAccount.User.Id;
        var to = destinationAccount.User.Id;
        var language = source.LanguageId;
        var media = "illustration and cover"u8.ToArray();
        var audio = "lesson recording"u8.ToArray();
        var trackBytes = "audiobook bytes"u8.ToArray();
        var folder = new Folder { UserId = sourceId, Name = "Parent" };
        source.Db.Add(folder);
        await source.Db.SaveChangesAsync();
        var child = new Folder { UserId = sourceId, Name = "Child", ParentFolderId = folder.FolderId };
        source.Db.Add(child);
        await source.Db.SaveChangesAsync();
        var book = new Book { UserId = sourceId, LanguageId = language, Title = "Illustrated EPUB", FolderId = child.FolderId };
        source.Db.Add(book);
        await source.Db.SaveChangesAsync();
        var coverPath = $"epub_assets/{sourceId:D}/{book.BookId}/cover.png";
        var audioLessonPath = $"audio_lessons/{sourceId:D}/recording.mp3";
        var trackPath = $"audiobooks/{book.BookId}/track.m4b";
        source.AddFile(coverPath, media);
        source.AddFile(audioLessonPath, audio);
        source.AddFile(trackPath, trackBytes);
        book.CoverImagePath = coverPath;

        var chapter = new Text { UserId = sourceId, LanguageId = language, Title = "Chapter", Content = "uno dos.",
            StructuredContent = JsonSerializer.Serialize(new[] { new ReaderContentBlock { Type = "image", ImageUrl = coverPath } }),
            BookId = book.BookId, PartNumber = 1 };
        var illustrationChapter = new Text { UserId = sourceId, LanguageId = language, Title = "Illustration", BookId = book.BookId,
            PartNumber = 2, StructuredContent = JsonSerializer.Serialize(new[] { new ReaderContentBlock { Type = "image", ImageUrl = coverPath } }) };
        var lesson = new Text { UserId = sourceId, LanguageId = language, Title = "Audio lesson", Content = "uno.",
            IsAudioLesson = true, AudioFilePath = audioLessonPath, SrtContent = "1\n00:00:00,000 --> 00:00:01,000\nuno." };
        var mpvTranscript = new Text { UserId = sourceId, LanguageId = language, Title = "Episode", Content = "uno.",
            IsAudioLesson = true, AudioFilePath = null, Tag = "mpv", SrtContent = "1\n00:00:00,000 --> 00:00:01,000\nuno." };
        var word = new Word { UserId = sourceId, LanguageId = language, Term = "uno", Status = 3 };
        var deck = new SrsNamedDeck { UserId = sourceId, LanguageId = language, Name = "Practice", NormalizedName = "practice" };
        var track = new AudiobookTrack { BookId = book.BookId, TrackNumber = 1, FilePath = trackPath, Duration = 120 };
        source.Db.AddRange(chapter, illustrationChapter, lesson, mpvTranscript, word, deck, track,
            new Word { UserId = unrelated.User.Id, LanguageId = language, Term = "unrelated-fixture" });
        var article = new Text { UserId = sourceId, LanguageId = language, Title = "Article", Content = "uno dos." };
        source.Db.Add(article);
        await source.Db.SaveChangesAsync();
        var articleImage = $"epub_assets/{sourceId:D}/news/{article.TextId}.png";
        article.ImagePath = articleImage;
        article.StructuredContent = JsonSerializer.Serialize(new[] { new ReaderContentBlock { Type = "image", ImageUrl = articleImage } });
        source.AddFile(articleImage, media);
        book.LastReadTextId = chapter.TextId;
        book.LastReadPartId = 1;
        var sentence = new SrsPhrase { UserId = sourceId, WordId = word.WordId, TextId = chapter.TextId, Sentence = "uno dos." };
        source.Db.Add(sentence);
        var activity = LessonStudyActivity.Record(source.Db, sourceId, lesson.TextId, lesson.Title, language,
            lesson.Content, lesson.AudioFilePath, "lesson-event", "listen", seconds: 17);
        var progress = new UserSentenceProgress { UserId = sourceId, TextId = lesson.TextId, CreditedWordCount = 1,
            LastSegmentIndex = 0, CreditedSegmentIndicesJson = "[0]" };
        Dictionary<string, SentenceSourceCoverage> coverage = [];
        SentenceSourceCoverage.BindCurrentSource(coverage, progress, lesson).Mark(new SentenceSourceRange(0, 3));
        progress.SourceCoverageJson = SentenceSourceCoverage.WriteVersions(coverage);
        source.Db.AddRange(progress, new UserAudioLessonProgress { UserId = sourceId, TextId = lesson.TextId, CurrentPosition = 3 },
            new TextBookmark { UserId = sourceId, TextId = chapter.TextId, SentenceIndex = 0 },
            new UserBookProgress { UserId = sourceId, BookId = book.BookId,
                CurrentAudiobookTrackId = track.Id, CurrentAudiobookPosition = 42 },
            new WordTranslation { WordId = word.WordId, Translation = "one" },
            new TextWord { TextId = chapter.TextId, WordId = word.WordId, OccurrenceCount = 1 },
            new SrsSavedSearch { UserId = sourceId, LanguageId = language, DeckId = deck.SrsNamedDeckId, Name = "New", FiltersJson = "{}" },
            new SrsSavedSearch { UserId = sourceId, LanguageId = language, DeckId = 0, Name = "Default deck", FiltersJson = "{}" },
            new UserSettings { UserId = sourceId, Theme = "dark", DefaultLanguageId = language,
                CurrentAudiobookTrackId = track.Id, CurrentAudiobookPosition = 42, GoogleTranslateApiKey = "source-key" },
            new UserAiProvider { UserId = sourceId, Provider = "openrouter", ApiKey = "source-provider-key" });
        await source.Db.SaveChangesAsync();
        var card = new SrsCardReview { UserId = sourceId, WordId = word.WordId, NamedDeckId = deck.SrsNamedDeckId,
            SelectedExamplePhraseId = sentence.SrsPhraseId, Interval = 8, Difficulty = 6.5 };
        source.Db.Add(card);
        await source.Db.SaveChangesAsync();
        var review = new SrsReviewLog { UserId = sourceId, SrsCardReviewId = card.SrsCardReviewId,
            Grade = 3, DurationMs = 820, OldNextReviewAt = DateTime.UtcNow };
        source.Db.Add(review);
        await source.Db.SaveChangesAsync();
        source.Db.Add(new SrsDeckStudyEntry { UserId = sourceId, LanguageId = language, SrsReviewLogId = review.SrsReviewLogId,
            StudyDay = new DateOnly(2026, 12, 21), IsNewCard = true });
        await source.Db.SaveChangesAsync();
        await WordLinker.LinkAsync(source.Db, chapter.TextId, chapter.Content, language, sourceId);
        Assert.True(await source.Db.Words.AnyAsync(row => row.UserId == sourceId && row.Term == "dos" && row.Status == 0));

        destination.Db.Add(new UserSettings { UserId = to, Theme = "light", GoogleTranslateApiKey = "destination-key" });
        destination.Db.Add(new Word { UserId = destinationOther.User.Id, LanguageId = destination.LanguageId, Term = "independent" });
        var independentBook = new Book { UserId = destinationOther.User.Id, LanguageId = destination.LanguageId, Title = "Independent book" };
        destination.Db.Add(independentBook);
        await destination.Db.SaveChangesAsync();
        destination.Db.Add(new Text { UserId = destinationOther.User.Id, BookId = independentBook.BookId,
            LanguageId = destination.LanguageId, Title = "Independent chapter", Content = "independent." });
        await destination.Db.SaveChangesAsync();
        destination.Db.ChangeTracker.Clear();

        var bytes = await ExportAsync(source, sourceAccount);
        using (var zip = new ZipArchive(new MemoryStream(bytes)))
        {
            using var reader = new StreamReader(zip.GetEntry("manifest.json")!.Open());
            var manifest = await reader.ReadToEndAsync();
            Assert.DoesNotContain("unrelated-fixture", manifest);
            Assert.DoesNotContain("source-key", manifest);
            Assert.DoesNotContain("source-provider-key", manifest);
            Assert.DoesNotContain(sourceAccount.User.Email!, manifest);
            Assert.DoesNotContain(sourceId.ToString(), manifest);
            Assert.Equal(5, zip.Entries.Count);
        }

        var preset = await destination.Db.Languages.SingleAsync(row => row.LanguageId == destination.LanguageId);
        preset.ParserType = "different";
        await destination.Db.SaveChangesAsync();
        var blocked = await destination.Service.PreviewAsync(destinationAccount, new MemoryStream(bytes), default);
        Assert.Null(blocked.PreviewId);
        Assert.Contains("different parser", Assert.Single(blocked.Blockers));
        preset.ParserType = "spacedel";
        await destination.Db.SaveChangesAsync();

        var preview = await destination.Service.PreviewAsync(destinationAccount, new MemoryStream(bytes), default);
        var previewId = Assert.IsType<Guid>(preview.PreviewId);
        Assert.Empty(preview.Blockers);
        Assert.Equal(4, preview.MediaFiles);
        Assert.Equal(404, (await Assert.ThrowsAsync<PersonalBackupConflict>(() =>
            destination.Service.RestoreAsync(destinationOther, previewId, default))).Status);
        var otherSession = destinationAccount with { Session = await destination.AddSessionAsync(destinationAccount.User) };
        Assert.Equal(404, (await Assert.ThrowsAsync<PersonalBackupConflict>(() =>
            destination.Service.RestoreAsync(otherSession, previewId, default))).Status);

        var interveningWord = new Word { UserId = to, LanguageId = destination.LanguageId, Term = "added after preview" };
        destination.Db.Add(interveningWord);
        await destination.Db.SaveChangesAsync();
        Assert.Equal(409, (await Assert.ThrowsAsync<PersonalBackupConflict>(() =>
            destination.Service.RestoreAsync(destinationAccount, previewId, default))).Status);
        destination.Db.Remove(interveningWord);
        await destination.Db.SaveChangesAsync();

        // Simulate a process interrupted after placing one file and before creating
        // subdirectories for remaining journaled media files.
        var staged = destination.Storage.Stage(previewId);
        var uncommitted = $"audio_lessons/{to:D}/personal-backup-{previewId:N}-{Guid.NewGuid():N}.mp3";
        var uncreated = $"epub_assets/{to:D}/999999/personal-backup-{previewId:N}-{Guid.NewGuid():N}.png";
        destination.AddFile(uncommitted, audio);
        await PersonalBackupStorage.WriteAsync(staged, "restore.json",
            new PersonalBackupStorage.Journal(to, [uncommitted, uncreated]), default);
        await destination.Service.SweepAsync(default);
        Assert.False(File.Exists(destination.Storage.MediaPath(uncommitted, create: false)));
        Assert.False(File.Exists(Path.Combine(staged, "restore.json")));
        Assert.Empty(await destination.Db.Texts.Where(row => row.UserId == to).ToListAsync());
        Assert.True((await destination.Service.RestoreAsync(destinationAccount, previewId, default)).Completed);
        Assert.True((await destination.Service.RestoreAsync(destinationAccount, previewId, default)).Completed);

        var restoredBook = await destination.Db.Books.SingleAsync(row => row.UserId == to);
        var restoredChapter = await destination.Db.Texts.SingleAsync(row => row.UserId == to && row.BookId == restoredBook.BookId && row.PartNumber == 1);
        var restoredIllustration = await destination.Db.Texts.SingleAsync(row => row.UserId == to && row.BookId == restoredBook.BookId && row.PartNumber == 2);
        Assert.Empty(restoredIllustration.Content);
        Assert.Contains(restoredBook.CoverImagePath!, restoredIllustration.StructuredContent);
        var restoredLesson = await destination.Db.Texts.SingleAsync(row => row.UserId == to && row.IsAudioLesson && row.AudioFilePath != null);
        var restoredMpv = await destination.Db.Texts.SingleAsync(row => row.UserId == to && row.IsAudioLesson && row.Tag == "mpv");
        Assert.Null(restoredMpv.AudioFilePath);
        Assert.Equal(mpvTranscript.SrtContent, restoredMpv.SrtContent);
        var restoredTrack = await destination.Db.AudiobookTracks.SingleAsync(row => row.BookId == restoredBook.BookId);
        var restoredCard = await destination.Db.SrsCardReviews.SingleAsync(row => row.UserId == to);
        var restoredPhrase = await destination.Db.SrsPhrases.SingleAsync(row => row.UserId == to);
        Assert.NotEqual(independentBook.BookId, restoredBook.BookId);
        Assert.Equal(independentBook.Title, (await destination.Db.Books.SingleAsync(row => row.BookId == independentBook.BookId)).Title);
        Assert.Equal(destination.LanguageId, restoredChapter.LanguageId);
        Assert.Equal(restoredChapter.TextId, restoredBook.LastReadTextId);
        var untracked = await destination.Db.Words.SingleAsync(row => row.UserId == to && row.Term == "dos");
        Assert.Equal(0, untracked.Status);
        Assert.True(await destination.Db.TextWords.AnyAsync(row => row.TextId == restoredChapter.TextId && row.WordId == untracked.WordId));
        Assert.StartsWith($"epub_assets/{to:D}/{restoredBook.BookId}/", restoredBook.CoverImagePath);
        var image = Assert.Single(JsonSerializer.Deserialize<List<ReaderContentBlock>>(restoredChapter.StructuredContent!, PersonalBackupSchema.Json)!);
        Assert.Equal(restoredBook.CoverImagePath, image.ImageUrl);
        Assert.Equal(media, destination.ReadFile(image.ImageUrl!));
        var restoredArticle = await destination.Db.Texts.SingleAsync(row => row.UserId == to && row.Title == article.Title);
        var restoredImage = Assert.Single(JsonSerializer.Deserialize<List<ReaderContentBlock>>(
            restoredArticle.StructuredContent!, PersonalBackupSchema.Json)!);
        Assert.Equal($"epub_assets/{to:D}/news/{restoredArticle.TextId}.png", restoredArticle.ImagePath);
        Assert.Equal(restoredArticle.ImagePath, restoredImage.ImageUrl);
        Assert.Equal(media, destination.ReadFile(restoredImage.ImageUrl!));
        Assert.Equal(audio, destination.ReadFile(restoredLesson.AudioFilePath!));
        Assert.Equal(trackBytes, destination.ReadFile(restoredTrack.FilePath));
        Assert.Equal(lesson.SrtContent, restoredLesson.SrtContent);
        var savedPosition = await destination.Db.UserBookProgresses.SingleAsync(row => row.UserId == to);
        Assert.Equal(42, savedPosition.CurrentAudiobookPosition);
        Assert.Equal(restoredTrack.Id, savedPosition.CurrentAudiobookTrackId);
        var newRevision = LessonStudyActivity.Revision(restoredLesson.Content, destination.LanguageId, restoredLesson.AudioFilePath);
        var movedHistory = await destination.Db.LessonStudyEvents.SingleAsync(row => row.UserId == to);
        Assert.NotEqual(activity.SourceRevision, newRevision);
        Assert.Equal(newRevision, movedHistory.SourceRevision);
        Assert.Equal(restoredLesson.TextId, movedHistory.SourceTextId);
        var movedProgress = await destination.Db.UserSentenceProgresses.SingleAsync(row => row.UserId == to);
        Assert.Equal(destination.LanguageId, SentenceSourceCoverage.ReadVersions(movedProgress.SourceCoverageJson)[newRevision].Source!.LanguageId);
        Assert.Equal(1, movedProgress.CreditedWordCount);
        Assert.Equal(restoredChapter.TextId, (await destination.Db.TextBookmarks.SingleAsync(row => row.UserId == to)).TextId);
        Assert.Equal(restoredPhrase.SrsPhraseId, restoredCard.SelectedExamplePhraseId);
        Assert.Equal(8, restoredCard.Interval);
        Assert.Equal(820, (await destination.Db.SrsReviewLogs.SingleAsync(row => row.UserId == to)).DurationMs);
        Assert.True(await destination.Db.SrsDeckStudyEntries.AnyAsync(entry => entry.UserId == to && entry.SrsReviewLogId != null));
        var restoredSearches = await destination.Db.SrsSavedSearches.Where(row => row.UserId == to).ToDictionaryAsync(row => row.Name, row => row.DeckId);
        Assert.Equal(restoredCard.NamedDeckId, restoredSearches["New"]);
        Assert.Equal(0, restoredSearches["Default deck"]);
        var settings = await destination.Db.UserSettings.SingleAsync(row => row.UserId == to);
        Assert.Equal("dark", settings.Theme);
        Assert.Equal(destination.LanguageId, settings.DefaultLanguageId);
        Assert.Equal("destination-key", settings.GoogleTranslateApiKey);
        Assert.Equal(destinationAccount.User.Email, (await destination.Db.Users.SingleAsync(row => row.Id == to)).Email);
        Assert.False(await destination.Db.UserAiProviders.AnyAsync(row => row.UserId == to));
        Assert.Equal("independent", (await destination.Db.Words.SingleAsync(row => row.UserId == destinationOther.User.Id)).Term);
        Assert.Equal("unrelated-fixture", (await source.Db.Words.SingleAsync(row => row.UserId == unrelated.User.Id)).Term);
        Assert.True(await source.Db.Books.AnyAsync(row => row.BookId == book.BookId && row.UserId == sourceId));
        Assert.Equal(409, (await Assert.ThrowsAsync<PersonalBackupConflict>(() =>
            destination.Service.PreviewAsync(destinationAccount, new MemoryStream(bytes), default))).Status);

        await destination.Db.AccountBrowserSessions.Where(row => row.Id == destinationAccount.Session.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.RevokedAt, DateTimeOffset.UtcNow));
        Assert.Equal(401, (await Assert.ThrowsAsync<PersonalBackupConflict>(() =>
            destination.Service.RestoreAsync(destinationAccount, previewId, default))).Status);
        Assert.Equal(401, (await Assert.ThrowsAsync<PersonalBackupConflict>(() =>
            destination.Service.ExportAsync(destinationAccount, default))).Status);
    }

    [PostgresStudyFact]
    public async Task Export_ClearsDanglingAudiobookTrackReferenceAndAllowsRestore()
    {
        await using var shared = await Installation.CreateAsync(AccountMode.SharedLocal, languageId: 271);
        var sourceAccount = await shared.AddAccountAsync();
        var destinationAccount = await shared.AddAccountAsync();
        shared.Db.Add(new UserSettings
        {
            UserId = sourceAccount.User.Id,
            Theme = "dark",
            DefaultLanguageId = shared.LanguageId,
            CurrentAudiobookTrackId = 99999,
            CurrentAudiobookPosition = 123
        });
        shared.Db.Add(new UserSettings { UserId = destinationAccount.User.Id, Theme = "light" });
        await shared.Db.SaveChangesAsync();

        var bytes = await ExportAsync(shared, sourceAccount);
        var preview = await shared.Service.PreviewAsync(destinationAccount, new MemoryStream(bytes), default);
        var previewId = Assert.IsType<Guid>(preview.PreviewId);
        Assert.Empty(preview.Blockers);
        Assert.True((await shared.Service.RestoreAsync(destinationAccount, previewId, default)).Completed);

        var restoredSettings = await shared.Db.UserSettings.AsNoTracking().SingleAsync(row => row.UserId == destinationAccount.User.Id);
        Assert.Equal("dark", restoredSettings.Theme);
        Assert.Null(restoredSettings.CurrentAudiobookTrackId);
        Assert.Null(restoredSettings.CurrentAudiobookPosition);
    }

    private static async Task<byte[]> ExportAsync(Installation source, VerifiedAccountSession account)
    {
        var export = await source.Service.ExportAsync(account, default);
        using var lease = export.Lease;
        await using var stream = export.Stream;
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    private sealed class Installation : IAsyncDisposable
    {
        private readonly string _admin;
        private readonly string _database;
        private readonly DirectoryInfo _root;
        private readonly AccountInstallation _installation;

        private Installation(string admin, string database, DirectoryInfo root, AppDbContext db, string mode, int languageId,
            IDataProtectionProvider protection)
        {
            _admin = admin;
            _database = database;
            _root = root;
            Db = db;
            LanguageId = languageId;
            _installation = new AccountInstallation { Id = Guid.NewGuid(), Generation = Guid.NewGuid(), Mode = mode,
                Ready = true, LearnerAccessEnabled = true };
            Storage = new PersonalBackupStorage(new TestHost(root.FullName), Options.Create(new PersonalBackupOptions()),
                NullLogger<PersonalBackupStorage>.Instance);
            Service = new PersonalBackupService(db, new AccountRuntime { Mode = mode, InstallationId = _installation.Id },
                Storage, protection, TimeProvider.System, NullLogger<PersonalBackupService>.Instance);
        }

        internal AppDbContext Db { get; }
        internal int LanguageId { get; }
        internal PersonalBackupService Service { get; }
        internal PersonalBackupStorage Storage { get; }

        internal static async Task<Installation> CreateAsync(string mode, int languageId)
        {
            var admin = Environment.GetEnvironmentVariable("LINGUA_STUDY_TEST_POSTGRES")!;
            var connection = new NpgsqlConnectionStringBuilder(admin);
            Assert.Equal("studycheck", connection.Database);
            var database = $"lingua_personal_{Guid.NewGuid():N}";
            await ExecuteAsync(admin, $"""CREATE DATABASE "{database}" WITH TEMPLATE template0""");
            connection.Database = database;
            connection.Pooling = false;
            var root = Directory.CreateTempSubdirectory("lingua-personal-tests-");
            var protection = new EphemeralDataProtectionProvider();
            var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection.ConnectionString).Options, protection);
            var result = new Installation(admin, database, root, db, mode, languageId, protection);
            try
            {
                await db.Database.MigrateAsync();
                db.AddRange(result._installation, new Language { LanguageId = languageId, Name = "Test language", Code = "zz-test" });
                await db.SaveChangesAsync();
                return result;
            }
            catch
            {
                await result.DisposeAsync();
                throw;
            }
        }

        internal async Task<VerifiedAccountSession> AddAccountAsync()
        {
            var id = Guid.NewGuid();
            var email = $"{id:N}@example.test";
            var user = new User { Id = id, Email = email, UserName = email, EmailConfirmed = true, SecurityStamp = $"stamp-{id:N}" };
            var sharedLocal = _installation.Mode == AccountMode.SharedLocal;
            var access = new AccountAccess { UserId = id, Enabled = true, Mode = _installation.Mode,
                DisplayName = email, Role = sharedLocal ? AccountAccess.Profile : AccountAccess.Learner,
                NormalizedProfileName = sharedLocal ? id.ToString("N").ToUpperInvariant() : null };
            Db.Users.Add(user);
            await Db.SaveChangesAsync();
            Db.Add(access);
            return new VerifiedAccountSession(_installation, access, user, await AddSessionAsync(user));
        }

        internal async Task<AccountBrowserSession> AddSessionAsync(User user)
        {
            var now = DateTimeOffset.UtcNow;
            var session = new AccountBrowserSession { Id = Guid.NewGuid(), Context = Guid.NewGuid(), UserId = user.Id,
                Stamp = user.SecurityStamp!, Generation = _installation.Generation, CreatedAt = now, LastActivityAt = now, ExpiresAt = now.AddHours(1) };
            Db.Add(session);
            await Db.SaveChangesAsync();
            return session;
        }

        internal void AddFile(string path, byte[] bytes)
        {
            var file = Storage.MediaPath(path, create: true);
            File.WriteAllBytes(file, bytes);
        }

        internal byte[] ReadFile(string path) => File.ReadAllBytes(Storage.MediaPath(path, create: false));

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await ExecuteAsync(_admin, $"""DROP DATABASE IF EXISTS "{_database}" WITH (FORCE)""");
            _root.Delete(recursive: true);
        }

        private static async Task ExecuteAsync(string connection, string sql)
        {
            await using var admin = new NpgsqlConnection(connection);
            await admin.OpenAsync();
            await using var command = new NpgsqlCommand(sql, admin);
            await command.ExecuteNonQueryAsync();
        }
    }

    private sealed class TestHost(string root) : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = Path.Combine(root, "wwwroot");
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "LinguaReadApi.Tests";
        public string EnvironmentName { get; set; } = "Testing";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
