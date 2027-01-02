using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.AspNetCore.DataProtection;
using LinguaReadApi.Models;
using LinguaReadApi.Services.Srs;
using LinguaReadApi.Utilities;

namespace LinguaReadApi.Data
{
    public class AppDbContext : DbContext
    {
        // Resolved from DI in the running app (Data Protection is registered there). Null when a
        // context is new-ed up with options only — e.g. unit tests — in which case the secret
        // columns are stored/read as plaintext, which is fine for in-memory test data.
        private readonly IDataProtector? _secretsProtector;

        // Single constructor with an optional provider: DI injects the registered
        // IDataProtectionProvider in the running app, while tests that new this up with options
        // only still compile (and store the secret columns as plaintext).
        public AppDbContext(
            DbContextOptions<AppDbContext> options,
            IDataProtectionProvider? dataProtectionProvider = null)
            : base(options)
        {
            SecretsProvider = dataProtectionProvider;
            _secretsProtector = dataProtectionProvider?.CreateProtector(UserSettingsSecretProtector.Purpose);
        }

        // Value converters capture their provider. Different host/key-ring instances
        // in one process must never reuse each other's encrypted model.
        internal IDataProtectionProvider? SecretsProvider { get; }
        internal bool SecretsEncryptionEnabled => SecretsProvider != null;

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            base.OnConfiguring(optionsBuilder);
            optionsBuilder.ReplaceService<IModelCacheKeyFactory, SecretsAwareModelCacheKeyFactory>();
        }

        public DbSet<User> Users { get; set; }
        public DbSet<AccountInstallation> AccountInstallations { get; set; }
        public DbSet<AccountDeepLQuota> AccountDeepLQuotas { get; set; }
        public DbSet<AccountAccess> AccountAccess { get; set; }
        public DbSet<AccountEmailClaim> AccountEmailClaims { get; set; }
        public DbSet<AccountEnrollment> AccountEnrollments { get; set; }
        public DbSet<AccountGrant> AccountGrants { get; set; }
        public DbSet<AccountBrowserSession> AccountBrowserSessions { get; set; }
        public DbSet<AccountAudit> AccountAudits { get; set; }
        public DbSet<Language> Languages { get; set; }
        public DbSet<Text> Texts { get; set; }
        public DbSet<Word> Words { get; set; }
        public DbSet<WordTranslation> WordTranslations { get; set; }
        public DbSet<TextWord> TextWords { get; set; }
        public DbSet<Book> Books { get; set; }
        public DbSet<UserActivity> UserActivities { get; set; }
        public DbSet<LessonStudyEvent> LessonStudyEvents { get; set; }
        public DbSet<UserSettings> UserSettings { get; set; }
        public DbSet<UserAiProvider> UserAiProviders { get; set; }
        public DbSet<Tag> Tags { get; set; }
        public DbSet<BookTag> BookTags { get; set; }
        public DbSet<AudiobookTrack> AudiobookTracks { get; set; } // Added for Audiobook feature
        public DbSet<UserBookProgress> UserBookProgresses { get; set; } // Added for per-book audiobook progress
        public DbSet<LanguageDictionary> LanguageDictionaries { get; set; } // Added for Language Config feature
        public DbSet<LanguageSentenceSplitException> LanguageSentenceSplitExceptions { get; set; } // Added for Language Config feature
        public DbSet<UserLanguageStatistics> UserLanguageStatistics { get; set; } // Added for aggregated stats
        public DbSet<UserAudioLessonProgress> UserAudioLessonProgresses { get; set; } // Added for audio lesson progress
        public DbSet<UserSentenceProgress> UserSentenceProgresses { get; set; }
        public DbSet<TextBookmark> TextBookmarks { get; set; }
        public DbSet<SrsDeckSettings> SrsDeckSettings { get; set; }
        public DbSet<SrsNamedDeck> SrsNamedDecks { get; set; }
        public DbSet<SrsSavedSearch> SrsSavedSearches { get; set; }
        public DbSet<SrsDeckStudyEntry> SrsDeckStudyEntries { get; set; }
        public DbSet<SrsCardReview> SrsCardReviews { get; set; }
        public DbSet<SrsBulkOperation> SrsBulkOperations { get; set; }
        public DbSet<SrsBulkOperationItem> SrsBulkOperationItems { get; set; }
        public DbSet<SrsPhrase> SrsPhrases { get; set; }
        public DbSet<SrsReviewLog> SrsReviewLogs { get; set; }
        public DbSet<Folder> Folders { get; set; }
        public DbSet<UserGoal> UserGoals { get; set; }
        public DbSet<UserGoalPeriod> UserGoalPeriods { get; set; }
        public DbSet<NewsFeed> NewsFeeds { get; set; }
        public DbSet<NewsFeedItem> NewsFeedItems { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<AccountDeepLQuota>()
                .HasOne<AccountAccess>().WithOne().HasForeignKey<AccountDeepLQuota>(q => q.UserId);
            modelBuilder.Entity<AccountDeepLQuota>().ToTable(t => t.HasCheckConstraint("CK_AccountDeepLQuotas_Bounds",
                "\"LearnerLimit\" >= 1 AND \"TotalLimit\" >= \"LearnerLimit\" AND \"Used\" >= 0 AND \"Month\" >= 0"));
            AccountModel.Configure(modelBuilder);

            modelBuilder.Entity<LessonStudyEvent>().HasIndex(e => new { e.UserId, e.ClientEventId }).IsUnique();
            modelBuilder.Entity<LessonStudyEvent>().HasIndex(e => new { e.UserId, e.SourceTextId, e.Kind });
            modelBuilder.Entity<LessonStudyEvent>().HasOne<User>().WithMany().HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            
            // Configure relationships
            
            // User - Text: One-to-Many
            modelBuilder.Entity<Text>()
                .HasOne(t => t.User)
                .WithMany(u => u.Texts)
                .HasForeignKey(t => t.UserId)
                .OnDelete(DeleteBehavior.Cascade);
                
            // Language - Text: One-to-Many
            modelBuilder.Entity<Text>()
                .HasOne(t => t.Language)
                .WithMany(l => l.Texts)
                .HasForeignKey(t => t.LanguageId)
                .OnDelete(DeleteBehavior.Restrict);
            
            // Book - Text: One-to-Many
            modelBuilder.Entity<Text>()
                .HasOne(t => t.Book)
                .WithMany(b => b.Texts)
                .HasForeignKey(t => t.BookId)
                .OnDelete(DeleteBehavior.Cascade) // Changed from Restrict to Cascade
                .IsRequired(false);
            
            // User - Book: One-to-Many
            modelBuilder.Entity<Book>()
                .HasOne(b => b.User)
                .WithMany(u => u.Books)
                .HasForeignKey(b => b.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Book>()
                .HasIndex(b => b.UserId);

            modelBuilder.Entity<Book>()
                .HasIndex(b => new { b.UserId, b.HardcoverBookId })
                .HasFilter("\"HardcoverBookId\" IS NOT NULL")
                .IsUnique();

            modelBuilder.Entity<Book>()
                .HasIndex(b => b.BookId, "IX_Books_PendingHardcoverSync")
                .HasFilter("\"HardcoverPendingRatingId\" IS NOT NULL OR \"HardcoverPendingFinishAfterReadId\" IS NOT NULL");

            modelBuilder.Entity<Book>()
                .Property(b => b.HardcoverPendingRating)
                .HasPrecision(2, 1);
            
            // Language - Book: One-to-Many
            modelBuilder.Entity<Book>()
                .HasOne(b => b.Language)
                .WithMany(l => l.Books) // Correct: Specify the inverse navigation property
                .HasForeignKey(b => b.LanguageId)
                .OnDelete(DeleteBehavior.Restrict);
                
            // Word - Language: Many-to-One
            modelBuilder.Entity<Word>()
                .HasOne(w => w.Language)
                .WithMany(l => l.Words)
                .HasForeignKey(w => w.LanguageId)
                .OnDelete(DeleteBehavior.Restrict);
                
            // Word - User: Many-to-One
            modelBuilder.Entity<Word>()
                .HasOne(w => w.User)
                .WithMany(u => u.Words)
                .HasForeignKey(w => w.UserId)
                .OnDelete(DeleteBehavior.Cascade);
                
            // Word - WordTranslation: One-to-One
            modelBuilder.Entity<Word>()
                .HasOne(w => w.Translation)
                .WithOne(wt => wt.Word)
                .HasForeignKey<WordTranslation>(wt => wt.WordId)
                .OnDelete(DeleteBehavior.Cascade);
                
            // Text - Word: Many-to-Many through TextWord
            modelBuilder.Entity<TextWord>()
                .HasKey(tw => tw.TextWordId);

            modelBuilder.Entity<TextWord>()
                .HasIndex(tw => new { tw.TextId, tw.WordId })
                .IsUnique();
                
            modelBuilder.Entity<TextWord>()
                .HasOne(tw => tw.Text)
                .WithMany(t => t.TextWords)
                .HasForeignKey(tw => tw.TextId)
                .OnDelete(DeleteBehavior.Cascade);
                
            modelBuilder.Entity<TextWord>()
                .HasOne(tw => tw.Word)
                .WithMany(w => w.TextWords)
                .HasForeignKey(tw => tw.WordId)
                .OnDelete(DeleteBehavior.Restrict);
                
            // Configure Book.LastReadText relationship
            modelBuilder.Entity<Book>()
                .HasOne(b => b.LastReadText)
                .WithMany()
                .HasForeignKey(b => b.LastReadTextId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull);
                
            // Configure unique constraints
            modelBuilder.Entity<User>()
                .HasIndex(u => u.Email)
                .IsUnique();

            modelBuilder.Entity<Language>()
                .HasIndex(l => l.Name)
                .IsUnique();

            modelBuilder.Entity<Language>()
                .HasIndex(l => l.Code)
                .IsUnique();
            
            // UserActivity - Language: Many-to-One
            modelBuilder.Entity<UserActivity>()
                .HasOne(ua => ua.Language)
                .WithMany()
                .HasForeignKey(ua => ua.LanguageId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<UserActivity>()
                .HasIndex(a => new { a.UserId, a.Timestamp })
                .HasDatabaseName("IX_UserActivities_UserId_Timestamp");

            modelBuilder.Entity<UserActivity>()
                .HasIndex(a => new { a.UserId, a.LanguageId, a.Timestamp })
                .HasDatabaseName("IX_UserActivities_UserId_LanguageId_Timestamp");

            // Idempotency guard for offline listening-activity replays: a given
            // (UserId, ClientEventId) may be logged at most once. Filtered so the
            // many rows without a client event id (manual/reading activity, legacy
            // listening rows) are not constrained.
            modelBuilder.Entity<UserActivity>()
                .HasIndex(a => new { a.UserId, a.ClientEventId })
                .IsUnique()
                .HasDatabaseName("IX_UserActivities_UserId_ClientEventId")
                .HasFilter("\"ClientEventId\" IS NOT NULL");

            // User - UserSettings: One-to-One
            modelBuilder.Entity<UserSettings>()
                .HasOne(us => us.User)
                .WithOne(u => u.Settings)
                .HasForeignKey<UserSettings>(us => us.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            // Upgrade existing accounts without changing the hover-shortcut default.
            modelBuilder.Entity<UserSettings>()
                .Property(us => us.ReaderCharacterShortcutsEnabled)
                .HasDefaultValue(true);
            modelBuilder.Entity<UserSettings>()
                .Property(us => us.ReaderStatusMarkersEnabled)
                .HasDefaultValue(false);
            modelBuilder.Entity<UserSettings>()
                .Property(us => us.SrsNewCardOrder)
                .HasDefaultValue("recent_frequent");
            modelBuilder.Entity<UserSettings>()
                .Property(us => us.SrsNewCardsIgnoreReviewLimit)
                .HasDefaultValue(false);
            modelBuilder.Entity<UserSettings>()
                .Property(us => us.SrsAutoCaptureExampleSentence)
                .HasDefaultValue(true);

            // Encrypt secret UserSettings columns at rest. Transparent to every reader/writer; the
            // columns are unbounded text (see UserSettings) because ciphertext is longer than input.
            if (_secretsProtector != null)
            {
                var secretConverter = UserSettingsSecretProtector.CreateConverter(_secretsProtector);
                var userSettings = modelBuilder.Entity<UserSettings>();
                userSettings.Property(s => s.DeepLApiKey).HasConversion(secretConverter);
                userSettings.Property(s => s.AzureTranslatorKey).HasConversion(secretConverter);
                userSettings.Property(s => s.GoogleTranslateApiKey).HasConversion(secretConverter);
                userSettings.Property(s => s.WiktionaryAccessToken).HasConversion(secretConverter);
                userSettings.Property(s => s.HardcoverApiToken).HasConversion(secretConverter);
                userSettings.Property(s => s.DiscordWebhookUrl).HasConversion(secretConverter);
                modelBuilder.Entity<UserAiProvider>().Property(p => p.ApiKey).HasConversion(secretConverter);
            }

            // One row per (user, AI provider); see UserAiProvider.
            modelBuilder.Entity<UserAiProvider>()
                .HasKey(p => new { p.UserId, p.Provider });

            modelBuilder.Entity<UserAiProvider>()
                .HasOne(p => p.User)
                .WithMany()
                .HasForeignKey(p => p.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            // Configure Tag entity
            modelBuilder.Entity<Tag>()
                .HasIndex(t => new { t.UserId, t.NormalizedName })
                .IsUnique();
            modelBuilder.Entity<Tag>()
                .HasOne<User>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);

            // Configure unique index for Words to speed up lookups and prevent duplicates
            modelBuilder.Entity<Word>()
                .HasIndex(w => new { w.UserId, w.LanguageId, w.Term })
                .IsUnique();

            // Configure BookTag join entity (Many-to-Many: Book <-> Tag)
            modelBuilder.Entity<BookTag>()
                .HasKey(bt => new { bt.BookId, bt.TagId }); // Composite primary key

            modelBuilder.Entity<BookTag>()
                .HasOne(bt => bt.Book)
                .WithMany(b => b.BookTags) // Navigation property in Book
                .HasForeignKey(bt => bt.BookId)
                .OnDelete(DeleteBehavior.Cascade); // If a book is deleted, remove its tag associations

            modelBuilder.Entity<BookTag>()
                .HasOne(bt => bt.Tag)
                .WithMany(t => t.BookTags) // Navigation property in Tag
                .HasForeignKey(bt => bt.TagId)
                .OnDelete(DeleteBehavior.Cascade); // If a tag is deleted, remove its associations with books

            // Configure UserBookProgress entity
            modelBuilder.Entity<UserBookProgress>()
                .HasKey(ubp => new { ubp.UserId, ubp.BookId }); // Composite primary key

            modelBuilder.Entity<UserBookProgress>()
                .HasOne(ubp => ubp.User)
                .WithMany() // No collection navigation property in User for this
                .HasForeignKey(ubp => ubp.UserId)
                .OnDelete(DeleteBehavior.Cascade); // If user is deleted, delete their progress

            modelBuilder.Entity<UserBookProgress>()
                .HasOne(ubp => ubp.Book)
                .WithMany() // No collection navigation property in Book for this
                .HasForeignKey(ubp => ubp.BookId)
                .OnDelete(DeleteBehavior.Cascade); // If book is deleted, delete its progress records

            modelBuilder.Entity<UserBookProgress>()
                .HasOne(ubp => ubp.CurrentAudiobookTrack)
                .WithMany() // No collection navigation property in AudiobookTrack for this
                .HasForeignKey(ubp => ubp.CurrentAudiobookTrackId)
                .IsRequired(false) // TrackId can be null
                .OnDelete(DeleteBehavior.SetNull); // If track is deleted, set FK to null

            // Configure Language -> LanguageDictionary: One-to-Many
            modelBuilder.Entity<LanguageDictionary>()
                .HasOne(ld => ld.Language)
                .WithMany(l => l.Dictionaries)
                .HasForeignKey(ld => ld.LanguageId)
                .OnDelete(DeleteBehavior.Cascade); // If Language is deleted, delete its dictionaries

            // Configure Language -> LanguageSentenceSplitException: One-to-Many
            modelBuilder.Entity<LanguageSentenceSplitException>()
                .HasOne(lse => lse.Language)
                .WithMany(l => l.SentenceSplitExceptions)
                .HasForeignKey(lse => lse.LanguageId)
                .OnDelete(DeleteBehavior.Cascade); // If Language is deleted, delete its exceptions

            // Configure UserLanguageStatistics
            modelBuilder.Entity<UserLanguageStatistics>()
                .HasKey(uls => uls.UserLanguageStatisticsId); // Use single primary key

            modelBuilder.Entity<UserLanguageStatistics>()
                .HasIndex(uls => new { uls.UserId, uls.LanguageId }) // Add unique index for User/Language combo
                .IsUnique();

            modelBuilder.Entity<UserLanguageStatistics>()
                .HasOne(uls => uls.User)
                .WithMany() // No collection navigation property in User
                .HasForeignKey(uls => uls.UserId)
                .OnDelete(DeleteBehavior.Cascade); // If user deleted, delete their stats

            modelBuilder.Entity<UserLanguageStatistics>()
                .HasOne(uls => uls.Language)
                .WithMany() // No collection navigation property in Language
                .HasForeignKey(uls => uls.LanguageId)
                .OnDelete(DeleteBehavior.Restrict); // Don't delete language if stats exist

            // Configure UserAudioLessonProgress entity
            modelBuilder.Entity<UserAudioLessonProgress>()
                .HasKey(ualp => new { ualp.UserId, ualp.TextId }); // Composite primary key

            modelBuilder.Entity<UserAudioLessonProgress>()
                .HasOne(ualp => ualp.User)
                .WithMany() // No collection navigation property in User for this
                .HasForeignKey(ualp => ualp.UserId)
                .OnDelete(DeleteBehavior.Cascade); // If user is deleted, delete their progress

            modelBuilder.Entity<UserAudioLessonProgress>()
                .HasOne(ualp => ualp.Text)
                .WithMany() // No collection navigation property in Text for this
                .HasForeignKey(ualp => ualp.TextId)
                .OnDelete(DeleteBehavior.Cascade); // If text (lesson) is deleted, delete its progress records

            // Configure UserSentenceProgress entity
            modelBuilder.Entity<UserSentenceProgress>()
                .HasKey(usp => new { usp.UserId, usp.TextId });

            modelBuilder.Entity<UserSentenceProgress>()
                .HasOne(usp => usp.User)
                .WithMany()
                .HasForeignKey(usp => usp.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<UserSentenceProgress>()
                .HasOne(usp => usp.Text)
                .WithMany()
                .HasForeignKey(usp => usp.TextId)
                .OnDelete(DeleteBehavior.Cascade);

            // Configure TextBookmark entity
            modelBuilder.Entity<TextBookmark>()
                .HasKey(tb => new { tb.UserId, tb.TextId, tb.SentenceIndex });

            modelBuilder.Entity<TextBookmark>()
                .HasOne(tb => tb.User)
                .WithMany()
                .HasForeignKey(tb => tb.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<TextBookmark>()
                .HasOne(tb => tb.Text)
                .WithMany()
                .HasForeignKey(tb => tb.TextId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SrsDeckSettings>(deck =>
            {
                deck.HasKey(settings => new { settings.UserId, settings.LanguageId });
                deck.HasOne<User>().WithMany().HasForeignKey(settings => settings.UserId)
                    .OnDelete(DeleteBehavior.Cascade);
                deck.HasOne<Language>().WithMany().HasForeignKey(settings => settings.LanguageId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<SrsDeckStudyEntry>(study =>
            {
                study.HasIndex(entry => new { entry.UserId, entry.StudyDay, entry.LanguageId });
                study.HasOne<User>().WithMany().HasForeignKey(entry => entry.UserId)
                    .OnDelete(DeleteBehavior.Cascade);
                study.HasOne<Language>().WithMany().HasForeignKey(entry => entry.LanguageId)
                    .OnDelete(DeleteBehavior.Cascade);
                study.HasOne(entry => entry.ReviewLog).WithOne(log => log.DeckStudyEntry)
                    .HasForeignKey<SrsDeckStudyEntry>(entry => entry.SrsReviewLogId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            modelBuilder.Entity<SrsNamedDeck>(deck =>
            {
                deck.HasIndex(row => new { row.UserId, row.LanguageId, row.NormalizedName }).IsUnique();
                deck.HasOne<User>().WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Cascade);
                deck.HasOne<Language>().WithMany().HasForeignKey(row => row.LanguageId).OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<SrsSavedSearch>(search =>
            {
                search.HasIndex(row => new { row.UserId, row.LanguageId });
                search.HasOne<User>().WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Cascade);
                search.HasOne<Language>().WithMany().HasForeignKey(row => row.LanguageId).OnDelete(DeleteBehavior.Cascade);
            });

            // Configure SrsCardReview entity
            modelBuilder.Entity<SrsCardReview>()
                .HasIndex(scr => new { scr.UserId, scr.WordId })
                .IsUnique();

            modelBuilder.Entity<SrsCardReview>()
                .HasIndex(scr => new { scr.UserId, scr.NextReviewAt });

            modelBuilder.Entity<SrsCardReview>().HasIndex(card => new { card.UserId, card.PortableSourceId }).IsUnique()
                .HasFilter("\"PortableSourceId\" IS NOT NULL");

            modelBuilder.Entity<SrsCardReview>()
                .HasOne<SrsNamedDeck>().WithMany().HasForeignKey(card => card.NamedDeckId)
                .OnDelete(DeleteBehavior.SetNull);

            // A card's FSRS stability changes with (nearly) every review, so it serves as the
            // card's version: an update computed from a stale read, like the FSRS backfill
            // converting a card the user reviewed meanwhile, or two grades of one card racing,
            // fails with DbUpdateConcurrencyException instead of overwriting the newer review.
            modelBuilder.Entity<SrsCardReview>()
                .Property(scr => scr.Stability)
                .IsConcurrencyToken();

            modelBuilder.Entity<SrsCardReview>()
                .HasOne(scr => scr.User)
                .WithMany()
                .HasForeignKey(scr => scr.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SrsCardReview>()
                .HasOne(scr => scr.Word)
                .WithMany()
                .HasForeignKey(scr => scr.WordId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SrsCardReview>()
                .Property(scr => scr.MetadataRevision)
                .HasDefaultValue(0);

            modelBuilder.Entity<SrsCardReview>()
                .HasOne(scr => scr.SelectedExamplePhrase)
                .WithMany()
                .HasForeignKey(scr => scr.SelectedExamplePhraseId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<SrsBulkOperation>(bulk =>
            {
                bulk.HasIndex(op => new { op.UserId, op.OperationId }).IsUnique();
                bulk.HasIndex(op => new { op.UserId, op.LanguageId, op.CreatedAt });
                bulk.HasOne(op => op.User).WithMany().HasForeignKey(op => op.UserId)
                    .OnDelete(DeleteBehavior.Cascade);
                bulk.HasOne(op => op.Language).WithMany().HasForeignKey(op => op.LanguageId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<SrsBulkOperationItem>(item =>
            {
                item.HasIndex(i => i.SrsBulkOperationId);
                item.HasOne(i => i.BulkOperation).WithMany(op => op.Items).HasForeignKey(i => i.SrsBulkOperationId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            // Configure SrsReviewLog entity
            modelBuilder.Entity<SrsReviewLog>()
                .HasOne(srl => srl.User)
                .WithMany()
                .HasForeignKey(srl => srl.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<SrsReviewLog>()
                .HasOne(srl => srl.SrsCardReview)
                .WithMany()
                .HasForeignKey(srl => srl.SrsCardReviewId)
                .OnDelete(DeleteBehavior.Cascade);

            // Idempotency guard for offline review replays, mirroring UserActivities.
            modelBuilder.Entity<SrsReviewLog>()
                .HasIndex(srl => new { srl.UserId, srl.ClientEventId })
                .IsUnique()
                .HasDatabaseName("IX_SrsReviewLogs_UserId_ClientEventId")
                .HasFilter("\"ClientEventId\" IS NOT NULL");

            // History replay and undo read a card's logs newest-first.
            modelBuilder.Entity<SrsReviewLog>()
                .HasIndex(srl => new { srl.SrsCardReviewId, srl.ReviewedAt });

            // Per-user date-range reads (heatmap, retention, analytics, streak undo). Also
            // stands in for the plain UserId FK index, which the filtered ClientEventId index
            // above can't serve because it skips rows without a client event id.
            modelBuilder.Entity<SrsReviewLog>()
                .HasIndex(srl => new { srl.UserId, srl.ReviewedAt });

            // Configure SrsPhrase entity
            modelBuilder.Entity<SrsPhrase>()
                .HasOne(sp => sp.User)
                .WithMany()
                .HasForeignKey(sp => sp.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SrsPhrase>()
                .HasOne(sp => sp.Word)
                .WithMany()
                .HasForeignKey(sp => sp.WordId)
                .OnDelete(DeleteBehavior.Restrict); // Don't cascade from Word to avoid multiple paths

            modelBuilder.Entity<SrsPhrase>()
                .HasOne(sp => sp.Text)
                .WithMany()
                .HasForeignKey(sp => sp.TextId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull); // If text deleted, keep phrase but null out TextId

            // Configure Folder entity
            modelBuilder.Entity<Folder>()
                .HasOne(f => f.User)
                .WithMany()
                .HasForeignKey(f => f.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Folder>()
                .HasOne(f => f.Language)
                .WithMany()
                .HasForeignKey(f => f.LanguageId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Folder>()
                .HasOne(f => f.ParentFolder)
                .WithMany(f => f.ChildFolders)
                .HasForeignKey(f => f.ParentFolderId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict); // Don't cascade delete children — move to parent instead

            modelBuilder.Entity<Folder>()
                .HasIndex(f => new { f.UserId, f.ParentFolderId });

            // Folder - Text: One-to-Many
            modelBuilder.Entity<Text>()
                .HasOne(t => t.Folder)
                .WithMany(f => f.Texts)
                .HasForeignKey(t => t.FolderId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull); // If folder deleted, texts move to root

            // Folder - Book: One-to-Many
            modelBuilder.Entity<Book>()
                .HasOne(b => b.Folder)
                .WithMany(f => f.Books)
                .HasForeignKey(b => b.FolderId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull); // If folder deleted, books move to root

            // Configure UserGoal entity
            modelBuilder.Entity<UserGoal>()
                .HasOne(g => g.User)
                .WithMany()
                .HasForeignKey(g => g.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<UserGoal>()
                .HasOne(g => g.Language)
                .WithMany()
                .HasForeignKey(g => g.LanguageId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull); // language removed -> goal auto-archived in code; FK set null

            modelBuilder.Entity<UserGoal>()
                .HasIndex(g => new { g.UserId, g.ArchivedAt });

            modelBuilder.Entity<UserGoal>()
                .HasIndex(g => new { g.UserId, g.LanguageId });

            // Configure UserGoalPeriod entity
            modelBuilder.Entity<UserGoalPeriod>()
                .HasOne(p => p.Goal)
                .WithMany(g => g.Periods)
                .HasForeignKey(p => p.GoalId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<UserGoalPeriod>()
                .HasIndex(p => new { p.GoalId, p.PeriodEnd }).IsUnique();

            // News feeds (see NewsFeed). Deleting a feed keeps its articles as ordinary texts and
            // forgets which entries it had seen; deleting its folder only unsets FolderId, and the
            // importer makes a new one.
            modelBuilder.Entity<NewsFeed>()
                .HasOne(f => f.User)
                .WithMany()
                .HasForeignKey(f => f.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<NewsFeed>()
                .HasOne(f => f.Language)
                .WithMany()
                .HasForeignKey(f => f.LanguageId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<NewsFeed>()
                .HasOne(f => f.Folder)
                .WithMany()
                .HasForeignKey(f => f.FolderId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<NewsFeed>()
                .HasIndex(f => f.UserId);

            modelBuilder.Entity<NewsFeedItem>()
                .HasOne(i => i.NewsFeed)
                .WithMany()
                .HasForeignKey(i => i.NewsFeedId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<NewsFeedItem>()
                .HasIndex(i => new { i.NewsFeedId, i.ItemKey })
                .IsUnique();

            modelBuilder.Entity<Text>()
                .HasOne(t => t.NewsFeed)
                .WithMany()
                .HasForeignKey(t => t.NewsFeedId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull);

            // Accent- and case-insensitive search (see SearchText): Fold(x) runs in the database as
            // unaccent(lower(x)), for the searched column and the query alike. Postgres only; on the
            // in-memory test provider the C# Fold runs instead.
            if (Database.IsNpgsql())
            {
                modelBuilder.HasPostgresExtension("unaccent");
                modelBuilder.HasDbFunction(typeof(SearchText).GetMethod(nameof(SearchText.Fold))!)
                    .HasTranslation(args =>
                    {
                        var text = args[0];
                        var lower = new SqlFunctionExpression("lower", [text], nullable: true,
                            argumentsPropagateNullability: [true], typeof(string), text.TypeMapping);
                        return new SqlFunctionExpression("unaccent", [lower], nullable: true,
                            argumentsPropagateNullability: [true], typeof(string), text.TypeMapping);
                    });
                modelBuilder.HasDbFunction(typeof(SrsTagHelpers).GetMethod(nameof(SrsTagHelpers.NormalizeForMatch))!)
                    .HasTranslation(args =>
                    {
                        var text = args[0];
                        var stringMapping = text.TypeMapping;
                        var lower = new SqlFunctionExpression("lower", [text], nullable: true,
                            argumentsPropagateNullability: [true], typeof(string), stringMapping);
                        var commaPattern = new SqlConstantExpression("[[:space:]]*(,[[:space:]]*)+", typeof(string), stringMapping);
                        var commaReplacement = new SqlConstantExpression(",", typeof(string), stringMapping);
                        var flags = new SqlConstantExpression("g", typeof(string), stringMapping);
                        var collapsed = new SqlFunctionExpression("regexp_replace", [lower, commaPattern, commaReplacement, flags],
                            nullable: true, argumentsPropagateNullability: [true, false, false, false],
                            typeof(string), stringMapping);
                        var edgeSpaceOrCommaPattern = new SqlConstantExpression("^[[:space:],]+|[[:space:],]+$", typeof(string), stringMapping);
                        var emptyReplacement = new SqlConstantExpression("", typeof(string), stringMapping);
                        var trimmed = new SqlFunctionExpression("regexp_replace", [collapsed, edgeSpaceOrCommaPattern, emptyReplacement, flags],
                            nullable: true, argumentsPropagateNullability: [true, false, false, false],
                            typeof(string), stringMapping);
                        var comma = new SqlConstantExpression(",", typeof(string), stringMapping);
                        return new SqlFunctionExpression("concat", [comma, trimmed, comma], nullable: false,
                            argumentsPropagateNullability: [false, false, false], typeof(string), stringMapping);
                    });
            }
        }
    }

    /// <summary>
    /// Keeps raw models and models compiled for different Data Protection providers separate.
    /// </summary>
    internal sealed class SecretsAwareModelCacheKeyFactory : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) =>
            (context.GetType(), (context as AppDbContext)?.SecretsProvider, designTime);

        public object Create(DbContext context) => Create(context, false);
    }
}
