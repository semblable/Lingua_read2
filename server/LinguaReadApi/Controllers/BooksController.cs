using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using System.ComponentModel.DataAnnotations;
using System.IO; // Added for file streams
using System.Globalization;
using System.Net;
using System.Data;
using System.Text; // Added for StreamReader encoding
using System.Text.Json;
using System.Text.RegularExpressions; // Added for Regex HTML stripping
using VersOne.Epub; // Added for EPUB parsing
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Tokenization;
using LinguaReadApi.Utilities;

namespace LinguaReadApi.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize] // Restore authorization
    public class BooksController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly ILogger<BooksController> _logger;
        private readonly IHardcoverService? _hardcoverService;
        private readonly HardcoverSyncChannel? _hardcoverSyncChannel;
        private readonly HardcoverOperationLock? _hardcoverOperationLock;
        // Lesson study history preserves completion evidence across statistics resets.
        private static readonly DateTime LessonStudyHistoryIntroducedAt = new(2026, 11, 19, 19, 3, 42, DateTimeKind.Utc);
        private readonly WordLinkingChannel? _wordLinkingChannel;
        private readonly ChapterDetectionService _chapterDetectionService;
        private readonly IWebHostEnvironment? _env;
        /// <summary>Where uploaded audiobook media lives; tests use an isolated temp directory.</summary>
        internal string? WebRoot { get; init; }
        /// <summary>Override for tests simulating cross-platform asset directory deletion failures.</summary>
        internal Action<string>? DeleteAssetDirectory { get; init; }
        private string EffectiveWebRoot => BookAssetStorage.ResolveWebRoot(WebRoot, _env);
        private static readonly JsonSerializerOptions StructuredContentJsonOptions = new(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        public BooksController(AppDbContext context, ILogger<BooksController> logger, ChapterDetectionService chapterDetectionService, IHardcoverService? hardcoverService = null, WordLinkingChannel? wordLinkingChannel = null,
            HardcoverSyncChannel? hardcoverSyncChannel = null, HardcoverOperationLock? hardcoverOperationLock = null, IWebHostEnvironment? env = null)
        {
            _context = context;
            _logger = logger;
            _chapterDetectionService = chapterDetectionService;
            _hardcoverService = hardcoverService;
            _hardcoverSyncChannel = hardcoverSyncChannel;
            _hardcoverOperationLock = hardcoverOperationLock;
            _wordLinkingChannel = wordLinkingChannel;
            _env = env;
        }

        /// <summary>
        /// Queue every text in <paramref name="texts"/> for background
        /// word-linking. Matches the pattern TextsController uses for
        /// audio lessons. Without this, new books wait until the next
        /// app restart for WordLinkingMigrationService to catch them —
        /// which is why imported books showed no "% new" indicator
        /// until the service was restarted.
        ///
        /// The "processing" status is saved before the first request is
        /// written. The worker marks each text "completed" on its own
        /// DbContext as soon as it has linked it, so saving after the
        /// loop put parts it had already finished back to "processing"
        /// for good.
        /// </summary>
        private async Task QueueWordLinking(IEnumerable<Text> texts, Guid userId)
        {
            if (_wordLinkingChannel == null) return;
            var toLink = texts.Where(t => !string.IsNullOrWhiteSpace(t.Content)).ToList();
            if (toLink.Count == 0) return;

            foreach (var text in toLink)
            {
                text.WordLinkingStatus = "processing";
            }
            await _context.SaveChangesAsync();
            await EnqueueWordLinking(toLink, userId);
        }

        private bool PilotSession => ControllerContext.HttpContext?.Features
            .Get<Authorization.VerifiedAccountSession>() != null;

        private async Task MarkPendingAsync(IEnumerable<Text> texts)
        {
            foreach (var text in texts)
                text.WordLinkingStatus = "processing";
            await _context.SaveChangesAsync();
        }

        private async Task EnqueueWordLinking(IEnumerable<Text> texts, Guid userId)
        {
            if (_wordLinkingChannel == null) return;
            foreach (var text in texts)
            {
                await _wordLinkingChannel.Writer.WriteAsync(
                    new WordLinkingRequest(text.TextId, PilotSession ? string.Empty : text.Content, text.LanguageId, userId));
            }
        }

        // GET: api/books
        [HttpGet]
        public async Task<ActionResult<IEnumerable<BookDto>>> GetBooks()
        {
            var userId = GetUserId();
            
            var books = await _context.Books
                .Where(b => b.UserId == userId)
                .Include(b => b.Language)
                .Include(b => b.BookTags) // Include BookTags join entities
                    .ThenInclude(bt => bt.Tag) // Then include the actual Tag entities
                .Select(b => new BookDto
                {
                    BookId = b.BookId,
                    Title = b.Title,
                    Description = b.Description,
                    Author = b.Author,
                    Isbn13 = b.Isbn13,
                    Publisher = b.Publisher,
                    ReleaseDate = b.ReleaseDate,
                    PageCount = b.PageCount,
                    LanguageName = b.Language.Name,
                    CreatedAt = b.CreatedAt,
                    PartCount = b.Texts.Count,
                    FinishedPartCount = b.Texts.Count(t => t.IsFinished &&
                        (b.RereadStartedAt == null || t.LastCompletedAt >= b.RereadStartedAt)),
                    LastReadTextId = b.LastReadTextId,
                    LastReadAt = b.LastReadAt,
                    TotalWords = b.TotalWords,
                    KnownWords = b.KnownWords,
                    LearningWords = b.LearningWords,
                    StatsUpdatedAt = b.StatsUpdatedAt,
                    IsFinished = b.IsFinished,
                    CoverImagePath = b.CoverImagePath,
                    HardcoverBookId = b.HardcoverBookId,
                    HardcoverEditionId = b.HardcoverEditionId,
                    HardcoverSlug = b.HardcoverSlug,
                    HardcoverUserBookId = b.HardcoverUserBookId,
                    HardcoverMatchedAt = b.HardcoverMatchedAt,
                    HardcoverLastSyncedAt = b.HardcoverLastSyncedAt,
                    Tags = b.BookTags.Where(bt => bt.Tag.UserId == userId).Select(bt => bt.Tag.Name).ToList(), // Map Tag names
                    FolderId = b.FolderId,
                    SortOrder = b.SortOrder
                })
                .ToListAsync();
                
            return books;
        }

        // GET: api/books/5
        [HttpGet("{id}")]
        public async Task<ActionResult<BookDetailDto>> GetBook(int id)
        {
            var userId = GetUserId();
            
            var book = await _context.Books
                .Where(b => b.BookId == id && b.UserId == userId)
                .Include(b => b.Language)
                .Include(b => b.Texts)
                .Include(b => b.BookTags) // Include BookTags
                    .ThenInclude(bt => bt.Tag) // Then include Tags
                .Include(b => b.AudiobookTracks) // Include AudiobookTracks
                .AsSplitQuery()
                .FirstOrDefaultAsync();
                
            if (book == null)
            {
                return NotFound();
            }
            
            var bookDetail = new BookDetailDto
            {
                BookId = book.BookId,
                Title = book.Title,
                Description = book.Description,
                Author = book.Author,
                Isbn13 = book.Isbn13,
                Publisher = book.Publisher,
                ReleaseDate = book.ReleaseDate,
                PageCount = book.PageCount,
                LanguageName = book.Language.Name,
                LanguageId = book.LanguageId,
                FolderId = book.FolderId,
                CreatedAt = book.CreatedAt,
                LastReadTextId = book.LastReadTextId,
                CoverImagePath = book.CoverImagePath,
                HardcoverBookId = book.HardcoverBookId,
                HardcoverEditionId = book.HardcoverEditionId,
                HardcoverSlug = book.HardcoverSlug,
                HardcoverUserBookId = book.HardcoverUserBookId,
                HardcoverMatchedAt = book.HardcoverMatchedAt,
                HardcoverLastSyncedAt = book.HardcoverLastSyncedAt,
                TotalWords = book.TotalWords,
                KnownWords = book.KnownWords,
                LearningWords = book.LearningWords,
                StatsUpdatedAt = book.StatsUpdatedAt,
                IsFinished = book.IsFinished,
                RereadStartedAt = book.RereadStartedAt,
                UndoFinishAt = (await GetFinishUndoAsync(book))?.FinishedAt,
                Parts = book.Texts.OrderBy(t => t.PartNumber).Select(t => new TextPartDto
                {
                    TextId = t.TextId,
                    Title = t.Title,
                    PartNumber = t.PartNumber ?? 0,
                    CreatedAt = t.CreatedAt,
                    IsFinished = book.IsPartFinished(t),
                    TotalWords = t.TotalWords,
                    KnownWords = t.KnownWords,
                    StatsUpdatedAt = t.StatsUpdatedAt
                }).ToList(),
                Tags = book.BookTags.Where(bt => bt.Tag.UserId == userId).Select(bt => new TagDto // Map Tags to TagDto
                {
                    TagId = bt.TagId,
                    Name = bt.Tag.Name
                }).ToList(),
                AudiobookTracks = book.AudiobookTracks.OrderBy(at => at.TrackNumber).Select(at => new AudiobookTrackDto
                {
                    TrackId = at.Id,
                    FilePath = at.FilePath, // Assuming FilePath is relative and web-accessible
                    TrackNumber = at.TrackNumber,
                    Duration = at.Duration
                }).ToList()
            };
            
            return bookDetail;
        }

        // POST: api/books
        [HttpPost]
        public async Task<ActionResult<BookDto>> CreateBook([FromBody] CreateBookDto createBookDto)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            var userId = GetUserId();

            // Check if language exists
            var language = await _context.Languages.FindAsync(createBookDto.LanguageId);
            if (language == null) return BadRequest("Invalid language ID");
            var segmentationProfile = createBookDto.SegmentationProfile;
            if (segmentationProfile != null &&
                !IsValidSegmentationProfile(segmentationProfile, language.Code))
            {
                return BadRequest("SegmentationProfile must match the selected language (jieba-v1 for Chinese, tinysegmenter-ja-v1 for Japanese, thai-dict-v1 for Thai).");
            }

            if (PilotSession && Encoding.UTF8.GetByteCount(createBookDto.Content ?? string.Empty) > 8 * 1024 * 1024)
            {
                return StatusCode(StatusCodes.Status413PayloadTooLarge, new { message = "File exceeds the study import limit." });
            }

            if (createBookDto.FolderId.HasValue && !await _context.UserOwnsFolderAsync(userId, createBookDto.FolderId.Value))
            {
                return BadRequest("Folder not found");
            }

            List<DetectedChapter>? preparedChapters = null;
            if (!string.IsNullOrEmpty(createBookDto.Content))
            {
                preparedChapters = SplitBookContent(createBookDto.Content, null, null, createBookDto.SplitMethod, createBookDto.MaxSegmentSize, createBookDto.SubSplitOversized);
                if (createBookDto.ChapterGroupings != null && createBookDto.ChapterGroupings.Any())
                {
                    if (!TryValidateChapterGroupings(preparedChapters, createBookDto.ChapterGroupings, out var groupingError))
                    {
                        return BadRequest(new { message = groupingError });
                    }
                    preparedChapters = ApplyChapterGroupings(preparedChapters, createBookDto.ChapterGroupings, createBookDto.ChapterTitles);
                }
                else
                {
                    for (int i = 0; i < preparedChapters.Count; i++)
                    {
                        if (createBookDto.ChapterTitles != null && i < createBookDto.ChapterTitles.Count && !string.IsNullOrWhiteSpace(createBookDto.ChapterTitles[i]))
                        {
                            preparedChapters[i].Title = createBookDto.ChapterTitles[i];
                        }
                    }
                }
            }

            // 1. Declare variables to be assigned and used outside the transaction block
            Book book = null!;
            var tagsToAssociate = new List<Tag>();
            var createdTexts = new List<Text>();

            var strategy = _context.Database.CreateExecutionStrategy();
            try
            {
                await strategy.ExecuteAsync(async () =>
                {
                    _context.ChangeTracker.Clear();
                    await using var transaction = await _context.Database.BeginTransactionAsync();
                    await LessonStudyActivity.LockAsync(_context, userId);

                    // 1. Create Book entity (don't save yet)
                    book = new Book
                    {
                        Title = createBookDto.Title,
                        Description = createBookDto.Description,
                        LanguageId = createBookDto.LanguageId,
                        UserId = userId,
                        FolderId = createBookDto.FolderId,
                        SortOrder = await LibrarySortOrder.MaxAsync(_context, userId, createBookDto.FolderId) + 1,
                        CreatedAt = DateTime.UtcNow
                    };

                    // 2. Process Tags
                    tagsToAssociate.Clear();
                    var newTagsToCreate = new List<Tag>();
                    if (createBookDto.Tags != null && createBookDto.Tags.Any())
                    {
                        var distinctNormalizedTags = createBookDto.Tags
                            .Where(t => !string.IsNullOrWhiteSpace(t))
                            .Select(Tag.NormalizeName) // Normalize: trim, lowercase
                            .Distinct()                // Ensure uniqueness
                            .ToList();

                        if (distinctNormalizedTags.Any())
                        {
                            var existingTags = await _context.Tags
                                .Where(t => t.UserId == userId && distinctNormalizedTags.Contains(t.NormalizedName))
                                .ToListAsync();

                            tagsToAssociate.AddRange(existingTags);

                            var existingTagNames = existingTags.Select(t => t.NormalizedName).ToList();
                            var tagsToCreateNames = distinctNormalizedTags.Except(existingTagNames).ToList();

                            foreach (var tagName in tagsToCreateNames)
                            {
                                // Check length constraint before creating
                                if (tagName.Length <= 50) // Match StringLength(50) in Tag model
                                {
                                    var newTag = new Tag { UserId = userId, Name = tagName, NormalizedName = tagName }; // Store original casing or decide on a standard
                                    newTagsToCreate.Add(newTag);
                                    tagsToAssociate.Add(newTag); // Add to the list for association
                                }
                                else
                                {
                                    // Optionally handle tags that are too long (e.g., log, skip, return error)
                                    // For now, we'll just skip them to avoid database errors
                                    _logger.LogWarning("Skipping tag '{TagName}' because it exceeds the maximum length of 50 characters.", tagName);
                                }
                            }
                        }
                    }

                    // 3. Add Book and New Tags to Context
                    _context.Books.Add(book);
                    if (newTagsToCreate.Any())
                    {
                        _context.Tags.AddRange(newTagsToCreate);
                    }

                    // 4. Save Book and New Tags (Gets BookId and TagIds)
                    await _context.SaveChangesAsync();

                    // 5. Create BookTag Associations
                    if (tagsToAssociate.Any())
                    {
                        foreach (var tag in tagsToAssociate)
                        {
                            // Ensure the tag has an ID (it should after the previous SaveChanges)
                            if (tag.TagId > 0)
                            {
                                 _context.BookTags.Add(new BookTag { BookId = book.BookId, TagId = tag.TagId });
                            }
                            else
                            {
                                _logger.LogWarning("Could not associate tag '{TagName}' as it might have been skipped or failed to save.", tag.Name);
                            }
                        }
                        // 6. Save Associations
                        await _context.SaveChangesAsync();
                    }

                    // 7. Create initial text parts
                    createdTexts.Clear();
                    if (preparedChapters != null)
                    {
                        for (int i = 0; i < preparedChapters.Count; i++)
                        {
                            var chap = preparedChapters[i];
                            var text = new Text
                            {
                                Title = ClampTextTitle(chap.Title, $"Part {i + 1}"),
                                Content = chap.Content,
                                SegmentationProfile = segmentationProfile,
                                StructuredContent = null,
                                LanguageId = book.LanguageId,
                                UserId = userId,
                                BookId = book.BookId,
                                PartNumber = i + 1,
                                CreatedAt = DateTime.UtcNow
                            };
                            _context.Texts.Add(text);
                            createdTexts.Add(text);
                        }
                        await _context.SaveChangesAsync(); // Save Texts
                        if (PilotSession) await MarkPendingAsync(createdTexts);
                    }

                    await transaction.CommitAsync();
                });

                // Kick off background word-linking now that TextIds exist.
                // WordLinkingBackgroundService pulses StatsRecomputeService
                // ~15s after the last text finishes, so the % indicator
                // appears without waiting for the nightly sweep or a restart.
                if (PilotSession) await EnqueueWordLinking(createdTexts, userId);
                else await QueueWordLinking(createdTexts, userId);
            }
            catch (DbUpdateException ex)
            {
                _logger.LogError(ex, "Database error creating book '{Title}' for user {UserId}", createBookDto.Title, userId);
                return StatusCode(500, "A database error occurred while creating the book.");
            }

            // 8. Prepare Response DTO
            language ??= await _context.Languages.FindAsync(book.LanguageId);
            var bookDto = new BookDto
            {
                BookId = book.BookId,
                Title = book.Title,
                Description = book.Description,
                LanguageName = language?.Name ?? "Unknown",
                CreatedAt = book.CreatedAt,
                PartCount = await _context.Texts.CountAsync(t => t.BookId == book.BookId), // Recalculate or use count from loop
                LastReadTextId = null,
                LastReadAt = null,
                TotalWords = 0, // Stats will be calculated later
                KnownWords = 0,
                LearningWords = 0,
                Tags = tagsToAssociate.Select(t => t.Name).ToList() // Populate Tags for response
            };

            // 9. Return Response
            return CreatedAtAction(nameof(GetBook), new { id = book.BookId }, bookDto);
        }

        // POST: api/books/upload
        [HttpPost("upload")]
        [RequestSizeLimit(500L * 1024 * 1024)] // Increased to 500MB
        [RequestFormLimits(MultipartBodyLengthLimit = 500L * 1024 * 1024)]
        public async Task<ActionResult<BookDto>> UploadBook([FromForm] UploadBookDto uploadDto)
        {
            var userId = GetUserId();
            BookDto? pendingCommit = null;
            List<Text>? importedTexts = null;
            ActionResult<BookDto> result;

            async Task<bool> ImportWasCommitted() => pendingCommit != null &&
                await _context.Books.AsNoTracking().AnyAsync(b => b.BookId == pendingCommit.BookId && b.UserId == userId);

            ObjectResult RolledBack(Exception failure) =>
                LinguaReadNpgsqlRetryingExecutionStrategy.IsPostgresDiskFull(failure)
                    ? StatusCode(StatusCodes.Status507InsufficientStorage, new
                    {
                        message = "The database is out of space. No partial book was saved. Ask the host to free space before retrying."
                    })
                    : StatusCode(StatusCodes.Status500InternalServerError, "Failed to import book. No partial book was saved.");

            try
            {
                result = await _context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    _context.ChangeTracker.Clear();
                    if (pendingCommit != null)
                    {
                        // A commit can succeed on the database while its acknowledgement is
                        // lost. Verify that generated ID before retrying or deleting its assets.
                        if (await ImportWasCommitted())
                            return new ActionResult<BookDto>(CreatedAtAction(nameof(GetBook), new { id = pendingCommit.BookId }, pendingCommit));
                        CleanupBookAssets(userId, pendingCommit.BookId);
                        pendingCommit = null;
                        importedTexts = null;
                    }
                    return await UploadBookCore(uploadDto, (dto, texts) =>
                    {
                        pendingCommit = dto;
                        importedTexts = texts;
                    });
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error importing book");
                _context.ChangeTracker.Clear();
                if (pendingCommit == null)
                    return RolledBack(ex);

                try
                {
                    if (!await _context.Database.CreateExecutionStrategy().ExecuteAsync(ImportWasCommitted))
                    {
                        CleanupBookAssets(userId, pendingCommit.BookId);
                        return RolledBack(ex);
                    }
                }
                catch (Exception verificationError)
                {
                    _logger.LogError(verificationError, "Could not confirm book import {BookId}", pendingCommit.BookId);
                    // Keep the files while the outcome is unknown. Deleting them here
                    // could corrupt a successfully committed book.
                    return StatusCode(StatusCodes.Status500InternalServerError, "Unable to confirm book import. Check your library before retrying.");
                }
                result = CreatedAtAction(nameof(GetBook), new { id = pendingCommit.BookId }, pendingCommit);
            }

            // Publish after the transaction is disposed and outside the retry delegate.
            // A publication failure cannot undo or repeat the committed import.
            if (result.Result is CreatedAtActionResult && importedTexts != null)
            {
                try { await EnqueueWordLinking(importedTexts.Where(t => !string.IsNullOrWhiteSpace(t.Content)), userId); }
                catch (Exception ex) { _logger.LogError(ex, "Book imported but background linking could not be queued"); }
            }
            return result;
        }

        private async Task<ActionResult<BookDto>> UploadBookCore(UploadBookDto uploadDto, Action<BookDto, List<Text>> onCommitStarting)
        {
            if (uploadDto.File == null || uploadDto.File.Length == 0)
            {
                return BadRequest("No file uploaded.");
            }
            // Basic check for allowed extensions
            var allowedExtensions = new[] { ".txt", ".epub" };
            var uploadedFileName = UploadFileName.Get(uploadDto.File.FileName);
            var fileExtension = Path.GetExtension(uploadedFileName)?.ToLowerInvariant();
            if (string.IsNullOrEmpty(fileExtension) || !allowedExtensions.Contains(fileExtension))
            {
                 return BadRequest("Unsupported file type. Please upload .epub or .txt files.");
            }


            var userId = GetUserId();

            // Check if language exists
            var language = await _context.Languages.FindAsync(uploadDto.LanguageId);
            if (language == null) return BadRequest("Invalid language ID.");
            var segmentationProfile = uploadDto.SegmentationProfile;
            if (segmentationProfile != null &&
                !IsValidSegmentationProfile(segmentationProfile, language.Code))
            {
                return BadRequest("SegmentationProfile must match the selected language (jieba-v1 for Chinese, tinysegmenter-ja-v1 for Japanese, thai-dict-v1 for Thai).");
            }

            if (uploadDto.FolderId.HasValue && !await _context.UserOwnsFolderAsync(userId, uploadDto.FolderId.Value))
            {
                return BadRequest("Folder not found.");
            }

            string bookTitle = uploadDto.TitleOverride ?? "Untitled Upload";
            string bookContent = string.Empty;
            string? bookDescription = null;
            EpubBook? epubBook = null;
            string sourceFileStem = Path.GetFileNameWithoutExtension(uploadedFileName);

            using var processingTimeout = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
            processingTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            var processingCt = processingTimeout.Token;

            // --- File Processing ---
            try
            {
                if (PilotSession && !await IsWithinImportLimitsAsync(uploadDto.File, fileExtension, processingCt))
                    return BadRequest("Book exceeds the pilot import limits or is not a valid EPUB.");
                using var stream = uploadDto.File.OpenReadStream();

                if (fileExtension == ".epub")
                {
                    epubBook = await VersOne.Epub.EpubReader.ReadBookAsync(stream).WaitAsync(processingCt);
                    bookTitle = uploadDto.TitleOverride ?? epubBook.Title ?? sourceFileStem;
                    var normalizedDescription = NormalizeEpubHtmlToText(epubBook.Description ?? string.Empty);
                    bookDescription = string.IsNullOrWhiteSpace(normalizedDescription)
                        ? $"Uploaded from {uploadedFileName}"
                        : normalizedDescription;
                }
                else
                {
                    bookTitle = uploadDto.TitleOverride ?? sourceFileStem;
                    using (var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                    {
                        bookContent = await reader.ReadToEndAsync(processingCt);
                    }
                }
            }
            catch (OperationCanceledException) when (processingTimeout.IsCancellationRequested && !HttpContext.RequestAborted.IsCancellationRequested)
            {
                return StatusCode(StatusCodes.Status408RequestTimeout, "Book processing timed out.");
            }
            catch (RegexMatchTimeoutException)
            {
                return BadRequest("Book content could not be processed within the allowed time.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing uploaded file '{FileName}'", uploadDto.File.FileName);
                return StatusCode(StatusCodes.Status500InternalServerError, "Error processing uploaded file.");
            }

            if (fileExtension != ".epub" && string.IsNullOrWhiteSpace(bookContent))
            {
                 return BadRequest("Could not extract readable content from the uploaded file.");
            }

            // --- Book and Tag Creation (Similar to CreateBook) ---

            // 1. Create Book entity
            var fallbackDescription = bookDescription ?? $"Uploaded from {uploadedFileName}";
            var book = new Book
            {
                Title = bookTitle.Length > 200 ? bookTitle.Substring(0, 200) : bookTitle, // Ensure title fits DB constraint
                Description = fallbackDescription.Length > 1000
                    ? fallbackDescription.Substring(0, 1000)
                    : fallbackDescription,
                LanguageId = uploadDto.LanguageId,
                UserId = userId,
                FolderId = uploadDto.FolderId,
                SortOrder = await LibrarySortOrder.MaxAsync(_context, userId, uploadDto.FolderId) + 1,
                CreatedAt = DateTime.UtcNow
            };

            // All metadata, tags and chapters commit together. Dispose rolls back
            // on parsing/storage failures, without a compensating database write.
            await using var transaction = _context.Database.IsRelational()
                ? await _context.Database.BeginTransactionAsync() : null;
            await LessonStudyActivity.LockAsync(_context, userId);

            // 2. Process Tags inside the user lock so concurrent uploads never collide on IX_Tags_UserId_NormalizedName.
            var tagsToAssociate = new List<Tag>();
            var newTagsToCreate = new List<Tag>();
            if (uploadDto.Tags != null && uploadDto.Tags.Any())
            {
                var distinctNormalizedTags = uploadDto.Tags
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .Select(Tag.NormalizeName)
                    .Distinct()
                    .ToList();

                if (distinctNormalizedTags.Any())
                {
                    var existingTags = await _context.Tags
                        .Where(t => t.UserId == userId && distinctNormalizedTags.Contains(t.NormalizedName))
                        .ToListAsync();
                    tagsToAssociate.AddRange(existingTags);

                    var existingTagNames = existingTags.Select(t => t.NormalizedName).ToList();
                    var tagsToCreateNames = distinctNormalizedTags.Except(existingTagNames).ToList();

                    foreach (var tagName in tagsToCreateNames)
                    {
                        if (tagName.Length <= 50)
                        {
                            var newTag = new Tag { UserId = userId, Name = tagName, NormalizedName = tagName };
                            newTagsToCreate.Add(newTag);
                            tagsToAssociate.Add(newTag);
                        } else {
                             _logger.LogWarning("Skipping tag '{TagName}' during upload because it exceeds the maximum length of 50 characters.", tagName);
                        }
                    }
                }
            }

            // 3. Add Book and New Tags
            _context.Books.Add(book);
            if (newTagsToCreate.Any())
            {
                _context.Tags.AddRange(newTagsToCreate);
            }

            // 4. Get generated IDs inside the transaction.
            await _context.SaveChangesAsync();
            // An ID reused after a rollback must start with an empty asset directory.
            CleanupBookAssets(userId, book.BookId, bestEffort: false);

            // 5. Create BookTag Associations
            if (tagsToAssociate.Any())
            {
                foreach (var tag in tagsToAssociate)
                {
                     // Ensure tag has an ID (it should have one after the save above)
                     if (tag.TagId > 0) {
                         _context.BookTags.Add(new BookTag { BookId = book.BookId, TagId = tag.TagId });
                     } else {
                         // This might happen if a new tag failed to save for some reason
                         _logger.LogWarning("Could not associate tag '{TagName}' during upload as it lacks an ID.", tag.Name);
                     }
                }
                await _context.SaveChangesAsync();
            }

            // --- Text Splitting and Creation ---
            int partCount = 0;
            var createdTexts = new List<Text>();
            
            List<List<int>>? groupings = null;
            if (!string.IsNullOrEmpty(uploadDto.ChapterGroupingsJson))
            {
                try
                {
                    groupings = JsonSerializer.Deserialize<List<List<int>>>(uploadDto.ChapterGroupingsJson);
                }
                catch (Exception) { /* ignore */ }
            }

            var commitStarted = false;
            try
            {
                if (epubBook != null)
                {
                    var artifactKeys = BuildEpubArtifactKeys(book.Title, sourceFileStem);
                    var relativeAssetRoot = Path.Combine("epub_assets", userId.ToString(), book.BookId.ToString()).Replace('\\', '/');
                    var absoluteAssetRoot = Path.Combine(EffectiveWebRoot, "epub_assets", userId.ToString(), book.BookId.ToString());
                    Directory.CreateDirectory(absoluteAssetRoot);

                    var extractionContext = new EpubExtractionContext(epubBook, absoluteAssetRoot, relativeAssetRoot, allowSvg: !PilotSession, cancellationToken: processingCt);
                    var extractedBlocks = new List<ReaderContentBlock>();
                    string? coverImagePath = SaveEpubCoverImage(extractionContext);

                    foreach (EpubLocalTextContentFile textFile in epubBook.ReadingOrder)
                    {
                        processingCt.ThrowIfCancellationRequested();
                        var fileBlocks = ExtractStructuredBlocksFromHtml(textFile, artifactKeys, extractionContext).ToList();
                        foreach (var b in fileBlocks)
                        {
                            b.Meta ??= new Dictionary<string, string>();
                            b.Meta["sourceFile"] = textFile.FilePath;
                        }
                        extractedBlocks.AddRange(fileBlocks);
                    }

                    var filteredBlocks = FilterIgnorableArtifactBlocks(extractedBlocks, artifactKeys);
                    if (string.IsNullOrWhiteSpace(coverImagePath))
                    {
                        coverImagePath = filteredBlocks
                            .FirstOrDefault(block => string.Equals(block.Type, ReaderContentBlockTypes.Image, StringComparison.OrdinalIgnoreCase))
                            ?.ImageUrl;
                    }

                    book.CoverImagePath = coverImagePath;

                    var chapters = SplitBookContent(string.Empty, filteredBlocks, epubBook, uploadDto.SplitMethod, uploadDto.MaxSegmentSize, uploadDto.SubSplitOversized);
                    
                    if (groupings != null && groupings.Any())
                    {
                        if (!TryValidateChapterGroupings(chapters, groupings, out var groupingError))
                        {
                            CleanupBookAssets(userId, book.BookId);
                            return BadRequest(new { message = groupingError });
                        }
                        chapters = ApplyChapterGroupings(chapters, groupings, uploadDto.ChapterTitles);
                    }
                    else
                    {
                        for (int i = 0; i < chapters.Count; i++)
                        {
                            if (uploadDto.ChapterTitles != null && i < uploadDto.ChapterTitles.Count && !string.IsNullOrWhiteSpace(uploadDto.ChapterTitles[i]))
                            {
                                chapters[i].Title = uploadDto.ChapterTitles[i];
                            }
                        }
                    }
                    partCount = chapters.Count;

                    for (int i = 0; i < chapters.Count; i++)
                    {
                        var chap = chapters[i];
                        var text = new Text
                        {
                            Title = ClampTextTitle(chap.Title, $"Part {i + 1}"),
                            Content = chap.Content,
                            SegmentationProfile = segmentationProfile,
                            StructuredContent = chap.Blocks != null ? JsonSerializer.Serialize(chap.Blocks, StructuredContentJsonOptions) : null,
                            LanguageId = book.LanguageId,
                            UserId = userId,
                            BookId = book.BookId,
                            PartNumber = i + 1,
                            CreatedAt = DateTime.UtcNow
                        };
                        _context.Texts.Add(text);
                        createdTexts.Add(text);
                    }
                }
                else
                {
                    var chapters = SplitBookContent(bookContent, null, null, uploadDto.SplitMethod, uploadDto.MaxSegmentSize, uploadDto.SubSplitOversized);
                    
                    if (groupings != null && groupings.Any())
                    {
                        if (!TryValidateChapterGroupings(chapters, groupings, out var groupingError))
                        {
                            CleanupBookAssets(userId, book.BookId);
                            return BadRequest(new { message = groupingError });
                        }
                        chapters = ApplyChapterGroupings(chapters, groupings, uploadDto.ChapterTitles);
                    }
                    else
                    {
                        for (int i = 0; i < chapters.Count; i++)
                        {
                            if (uploadDto.ChapterTitles != null && i < uploadDto.ChapterTitles.Count && !string.IsNullOrWhiteSpace(uploadDto.ChapterTitles[i]))
                            {
                                chapters[i].Title = uploadDto.ChapterTitles[i];
                            }
                        }
                    }
                    partCount = chapters.Count;
                    
                    for (int i = 0; i < chapters.Count; i++)
                    {
                        var chap = chapters[i];
                        var text = new Text
                        {
                            Title = ClampTextTitle(chap.Title, $"Part {i + 1}"),
                            Content = chap.Content,
                            SegmentationProfile = segmentationProfile,
                            StructuredContent = null,
                            LanguageId = book.LanguageId,
                            UserId = userId,
                            BookId = book.BookId,
                            PartNumber = i + 1,
                            CreatedAt = DateTime.UtcNow
                        };
                        _context.Texts.Add(text);
                        createdTexts.Add(text);
                    }
                }
                if (createdTexts.Count == 0) throw new InvalidDataException("The book contains no readable chapters.");
                if (_wordLinkingChannel != null)
                    foreach (var text in createdTexts.Where(t => !string.IsNullOrWhiteSpace(t.Content)))
                        text.WordLinkingStatus = "processing";
                await _context.SaveChangesAsync();
                // --- Prepare Response ---
                var bookDto = new BookDto
                {
                    BookId = book.BookId,
                    Title = book.Title,
                    Description = book.Description,
                    LanguageName = language?.Name ?? "Unknown",
                    CreatedAt = book.CreatedAt,
                    PartCount = partCount, // Use calculated part count
                    LastReadTextId = null,
                    LastReadAt = null,
                    TotalWords = 0, // Stats calculated later
                    KnownWords = 0,
                    LearningWords = 0,
                    CoverImagePath = book.CoverImagePath,
                    Tags = tagsToAssociate.Select(t => t.Name).ToList() // Use names from processed tags
                };

                onCommitStarting(bookDto, createdTexts);
                commitStarted = true;
                if (transaction != null) await transaction.CommitAsync();
                return CreatedAtAction(nameof(GetBook), new { id = book.BookId }, bookDto);
            }
            catch (OperationCanceledException) when (processingTimeout.IsCancellationRequested && !HttpContext.RequestAborted.IsCancellationRequested)
            {
                if (!commitStarted) CleanupBookAssets(userId, book.BookId);
                return StatusCode(StatusCodes.Status408RequestTimeout, "Book processing timed out.");
            }
            catch (RegexMatchTimeoutException)
            {
                if (!commitStarted) CleanupBookAssets(userId, book.BookId);
                return BadRequest("Book content could not be processed within the allowed time.");
            }
            catch (IOException ex) when (epubBook != null && !commitStarted && IsDiskFull(ex))
            {
                _logger.LogWarning(ex, "Insufficient disk space while saving EPUB assets for book {BookId}", book.BookId);
                CleanupBookAssets(userId, book.BookId);
                return StatusCode(StatusCodes.Status507InsufficientStorage, new
                {
                    message = "There is not enough space to save this EPUB's images. Free space on the server or contact the host, then try again."
                });
            }
            catch (Exception ex)
            {
                 _logger.LogError(ex, "Error splitting or saving text parts during upload");
                 if (!commitStarted) CleanupBookAssets(userId, book.BookId);
                 throw;
            }

        }

        private static bool IsDiskFull(IOException error) => error.HResult is
            28 or                           // ENOSPC, reported as a native errno on Unix
            unchecked((int)0x80070070) or   // HRESULT_FROM_WIN32(ERROR_DISK_FULL)
            unchecked((int)0x80070027);     // HRESULT_FROM_WIN32(ERROR_HANDLE_DISK_FULL)

        internal static bool IsWithinImportLimits(IFormFile file, string extension) =>
            IsWithinImportLimitsAsync(file, extension, CancellationToken.None).GetAwaiter().GetResult();

        internal static async Task<bool> IsWithinImportLimitsAsync(IFormFile file, string extension, CancellationToken cancellationToken)
        {
            const long mb = 1024 * 1024;
            const long maxEntryBytes = 16 * mb;
            const long maxTotalBytes = 96 * mb;
            if (file.Length > 32 * mb) return false;
            if (extension != ".epub") return file.Length <= 8 * mb;
            try
            {
                using var stream = file.OpenReadStream();
                using var archive = new System.IO.Compression.ZipArchive(stream);
                if (archive.Entries.Count > 4096) return false;
                var buffer = new byte[81920];
                long total = 0;
                foreach (var entry in archive.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry.Length < 0 || entry.Length > maxEntryBytes || total + entry.Length > maxTotalBytes)
                    {
                        return false;
                    }

                    using var entryStream = entry.Open();
                    long entryBytes = 0;
                    int bytesRead;
                    while ((bytesRead = await entryStream.ReadAsync(buffer, cancellationToken)) > 0)
                    {
                        entryBytes += bytesRead;
                        total += bytesRead;
                        if (entryBytes > maxEntryBytes || total > maxTotalBytes)
                        {
                            return false;
                        }
                    }
                }
                return true;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                return false;
            }
        }

        // POST: api/books/preview-split
        [HttpPost("preview-split")]
        [RequestSizeLimit(500L * 1024 * 1024)]
        [RequestFormLimits(MultipartBodyLengthLimit = 500L * 1024 * 1024)]
        public async Task<ActionResult<SplitPreviewDto>> PreviewSplit([FromForm] UploadBookDto uploadDto)
        {
            if (uploadDto.File == null || uploadDto.File.Length == 0)
            {
                return BadRequest("No file uploaded.");
            }

            var allowedExtensions = new[] { ".txt", ".epub" };
            var fileExtension = Path.GetExtension(UploadFileName.Get(uploadDto.File.FileName))?.ToLowerInvariant();
            if (string.IsNullOrEmpty(fileExtension) || !allowedExtensions.Contains(fileExtension))
            {
                return BadRequest("Unsupported file type. Please upload .epub or .txt files.");
            }

            string content = string.Empty;
            List<ReaderContentBlock>? epubBlocks = null;
            EpubBook? epubBook = null;

            // Per-request scratch dir so concurrent previews don't overwrite each other's
            // extracted images and leftover files don't accumulate under wwwroot.
            string? absoluteTempDir = null;

            using var processingTimeout = CancellationTokenSource.CreateLinkedTokenSource(HttpContext.RequestAborted);
            processingTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            var processingCt = processingTimeout.Token;

            try
            {
                if (PilotSession && !await IsWithinImportLimitsAsync(uploadDto.File, fileExtension, processingCt))
                    return BadRequest("Book exceeds the pilot import limits or is not a valid EPUB.");
                using var stream = uploadDto.File.OpenReadStream();
                if (fileExtension == ".epub")
                {
                    epubBook = await EpubReader.ReadBookAsync(stream).WaitAsync(processingCt);
                    var artifactKeys = BuildEpubArtifactKeys(uploadDto.TitleOverride ?? epubBook.Title, Path.GetFileNameWithoutExtension(UploadFileName.Get(uploadDto.File.FileName)));

                    absoluteTempDir = Path.Combine(Path.GetTempPath(), "lingua-preview", Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(absoluteTempDir);
                    var extractionContext = new EpubExtractionContext(epubBook, absoluteTempDir, "preview_assets", allowSvg: !PilotSession, cancellationToken: processingCt);

                    var extractedBlocks = new List<ReaderContentBlock>();
                    foreach (EpubLocalTextContentFile textFile in epubBook.ReadingOrder)
                    {
                        processingCt.ThrowIfCancellationRequested();
                        var fileBlocks = ExtractStructuredBlocksFromHtml(textFile, artifactKeys, extractionContext).ToList();
                        foreach (var b in fileBlocks)
                        {
                            b.Meta ??= new Dictionary<string, string>();
                            b.Meta["sourceFile"] = textFile.FilePath;
                        }
                        extractedBlocks.AddRange(fileBlocks);
                    }
                    epubBlocks = FilterIgnorableArtifactBlocks(extractedBlocks, artifactKeys);
                }
                else
                {
                    using var reader = new StreamReader(stream, Encoding.UTF8, true);
                    content = await reader.ReadToEndAsync(processingCt);
                }

                var preview = GetSplitPreview(content, epubBlocks, epubBook, uploadDto.SplitMethod, uploadDto.MaxSegmentSize, uploadDto.SubSplitOversized);
                return Ok(preview);
            }
            catch (OperationCanceledException) when (processingTimeout.IsCancellationRequested && !HttpContext.RequestAborted.IsCancellationRequested)
            {
                return StatusCode(StatusCodes.Status408RequestTimeout, "Book processing timed out.");
            }
            catch (RegexMatchTimeoutException)
            {
                return BadRequest("Book content could not be processed within the allowed time.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing preview file '{FileName}'", uploadDto.File.FileName);
                return StatusCode(StatusCodes.Status500InternalServerError, "Error processing file.");
            }
            finally
            {
                if (absoluteTempDir != null && Directory.Exists(absoluteTempDir))
                {
                    try { Directory.Delete(absoluteTempDir, recursive: true); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Failed to clean up preview temp dir '{Dir}'", absoluteTempDir); }
                }
            }
        }

        // POST: api/books/preview-split-manual
        [HttpPost("preview-split-manual")]
        public ActionResult<SplitPreviewDto> PreviewSplitManual([FromBody] CreateBookDto createBookDto)
        {
            if (string.IsNullOrWhiteSpace(createBookDto.Content))
            {
                return BadRequest("No text content provided.");
            }
            if (PilotSession && Encoding.UTF8.GetByteCount(createBookDto.Content) > 8 * 1024 * 1024)
            {
                return StatusCode(StatusCodes.Status413PayloadTooLarge, new { message = "File exceeds the study import limit." });
            }

            var preview = GetSplitPreview(createBookDto.Content, null, null, createBookDto.SplitMethod, createBookDto.MaxSegmentSize, createBookDto.SubSplitOversized);
            return Ok(preview);
        }

        // POST: api/books/5/preview-re-split
        [HttpPost("{id}/preview-re-split")]
        public async Task<ActionResult<SplitPreviewDto>> PreviewReSplitBook(int id, [FromBody] ReSplitRequestDto request)
        {
            var userId = GetUserId();
            var book = await _context.Books
                .Where(b => b.BookId == id && b.UserId == userId)
                .Include(b => b.Texts)
                .FirstOrDefaultAsync();

            if (book == null)
            {
                return NotFound();
            }

            var (content, epubBlocks) = ReconstructBookContent(book);
            var chapters = SplitBookContent(content, epubBlocks, null, request.SplitMethod, request.MaxSegmentSize, request.SubSplitOversized);

            if (request.ChapterGroupings != null && request.ChapterGroupings.Any())
            {
                if (!TryValidateChapterGroupings(chapters, request.ChapterGroupings, out var groupingError))
                {
                    return BadRequest(new { message = groupingError });
                }
                chapters = ApplyChapterGroupings(chapters, request.ChapterGroupings, request.ChapterTitles);
            }
            else
            {
                for (int i = 0; i < chapters.Count; i++)
                {
                    if (request.ChapterTitles != null && i < request.ChapterTitles.Count && !string.IsNullOrWhiteSpace(request.ChapterTitles[i]))
                    {
                        chapters[i].Title = request.ChapterTitles[i];
                    }
                }
            }

            string detectionMethod = "fallback-" + request.SplitMethod.ToLower();
            if (string.Equals(request.SplitMethod, "chapter", StringComparison.OrdinalIgnoreCase))
            {
                if (epubBlocks != null && epubBlocks.Any())
                {
                    var headingChapters = _chapterDetectionService.DetectChaptersFromEpubHeadings(epubBlocks);
                    if (headingChapters.Any(c => c.Title != "Start"))
                    {
                        detectionMethod = "epub-heading";
                    }
                    else
                    {
                        var pbChapters = _chapterDetectionService.DetectChaptersFromPageBreaks(epubBlocks);
                        if (pbChapters.Any())
                        {
                            detectionMethod = "epub-page-break";
                        }
                    }
                }
                else if (!string.IsNullOrWhiteSpace(content))
                {
                    var headingChapters = _chapterDetectionService.DetectChaptersFromTextHeadings(content);
                    if (headingChapters.Any(c => c.Title != "Start"))
                    {
                        detectionMethod = "text-heading";
                    }
                    else
                    {
                        detectionMethod = "section-break";
                    }
                }
            }

            var previewDto = new SplitPreviewDto
            {
                DetectionMethod = detectionMethod,
                TotalCharacters = chapters.Sum(c => c.CharacterCount),
                Chapters = chapters.Select((c, idx) => new ChapterPreviewDto
                {
                    Index = idx + 1,
                    Title = c.Title,
                    CharacterCount = c.CharacterCount,
                    Snippet = c.Content.Length > 200 ? c.Content.Substring(0, 200) + "..." : c.Content
                }).ToList()
            };

            return Ok(previewDto);
        }

        // POST: api/books/5/re-split
        [HttpPost("{id}/re-split")]
        public async Task<IActionResult> ReSplitBook(int id, [FromBody] ReSplitRequestDto request, CancellationToken cancellationToken = default)
        {
            var userId = GetUserId();
            using var hardcoverLock = _hardcoverOperationLock == null ? null
                : await _hardcoverOperationLock.AcquireAsync(userId, cancellationToken);
            
            // 1. Reconstruct content (Use AsNoTracking to get a clean in-memory reconstruction without tracking issues)
            var bookForReconstruct = await _context.Books
                .Where(b => b.BookId == id && b.UserId == userId)
                .Include(b => b.Texts)
                .AsNoTracking()
                .FirstOrDefaultAsync();

            if (bookForReconstruct == null)
            {
                return NotFound();
            }

            var (content, epubBlocks) = ReconstructBookContent(bookForReconstruct);
            var segmentationProfile = bookForReconstruct.Texts
                .OrderBy(t => t.PartNumber)
                .Select(t => t.SegmentationProfile)
                .FirstOrDefault(p => p != null);

            // 2. Perform the split using reusable helper
            var chapters = SplitBookContent(content, epubBlocks, null, request.SplitMethod, request.MaxSegmentSize, request.SubSplitOversized);

            // 3. Apply custom titles / merges via groupings
            if (request.ChapterGroupings != null && request.ChapterGroupings.Any())
            {
                if (!TryValidateChapterGroupings(chapters, request.ChapterGroupings, out var groupingError))
                {
                    return BadRequest(new { message = groupingError });
                }
                chapters = ApplyChapterGroupings(chapters, request.ChapterGroupings, request.ChapterTitles);
            }
            else
            {
                for (int i = 0; i < chapters.Count; i++)
                {
                    if (request.ChapterTitles != null && i < request.ChapterTitles.Count && !string.IsNullOrWhiteSpace(request.ChapterTitles[i]))
                    {
                        chapters[i].Title = request.ChapterTitles[i];
                    }
                }
            }

            // Safety Check: If splitting produces absolutely zero chapters, abort to prevent destructive data loss.
            if (!chapters.Any())
            {
                return BadRequest("No text content could be extracted or split from this book.");
            }

            // Execute destructive split inside a single transaction to guarantee database atomicity
            var createdTexts = new List<Text>();
            var strategy = _context.Database.CreateExecutionStrategy();
            try
            {
                await strategy.ExecuteAsync(async () =>
                {
                    _context.ChangeTracker.Clear();
                    await using var transaction = await _context.Database.BeginTransactionAsync();

                    // Re-query the book inside the transaction to get a clean, tracked instance
                    var book = await _context.Books
                        .Where(b => b.BookId == id && b.UserId == userId)
                        .Include(b => b.Texts)
                        .FirstOrDefaultAsync();

                    if (book == null)
                    {
                        throw new InvalidOperationException("Book was deleted during re-splitting.");
                    }

                    // 4. Clear existing texts (cascades automatically delete TextWords, UserSentenceProgress, etc.)
                    var oldTexts = book.Texts.ToList();
                    _context.Texts.RemoveRange(oldTexts);
                    
                    // Explicitly set LastReadTextId/LastReadPartId to null to avoid constraint violation before saving
                    book.LastReadTextId = null;
                    book.LastReadPartId = null;
                    book.Texts.Clear(); // Clear in-memory navigation collection to avoid EF tracking issues
                    await _context.SaveChangesAsync();

                    // 5. Create new texts based on splitting / grouping results
                    createdTexts.Clear();
                    for (int i = 0; i < chapters.Count; i++)
                    {
                        var chap = chapters[i];
                        var text = new Text
                        {
                            Title = ClampTextTitle(chap.Title, $"Part {i + 1}"),
                            Content = chap.Content,
                            SegmentationProfile = segmentationProfile,
                            StructuredContent = chap.Blocks != null ? JsonSerializer.Serialize(chap.Blocks, StructuredContentJsonOptions) : null,
                            LanguageId = book.LanguageId,
                            UserId = userId,
                            BookId = book.BookId,
                            PartNumber = i + 1,
                            CreatedAt = DateTime.UtcNow
                        };
                        _context.Texts.Add(text);
                        createdTexts.Add(text);
                    }

                    await _context.SaveChangesAsync();

                    if (PilotSession) await MarkPendingAsync(createdTexts);

                    // 6. Reset stats (LastRead* already cleared in step 4)
                    book.TotalWords = 0;
                    book.KnownWords = 0;
                    book.LearningWords = 0;
                    book.IsFinished = false;
                    book.RereadStartedAt = null;
                    book.FinishUndoJson = null;
                    book.ClearPendingHardcoverFinish();
                    book.StatsUpdatedAt = null;
                    await _context.SaveChangesAsync();

                    await transaction.CommitAsync();
                });

                // 7. Queue word-linking to recalculate word connections and statistics in background
                if (PilotSession) await EnqueueWordLinking(createdTexts, userId);
                else await QueueWordLinking(createdTexts, userId);

                return NoContent();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to re-split book {BookId}", id);
                return StatusCode(StatusCodes.Status500InternalServerError, "Failed to re-split the book due to a database error.");
            }
        }

        // POST: api/books/{bookId}/audiobook
        [HttpPost("{bookId}/audiobook")]
        [RequestSizeLimit(5120L * 1024 * 1024)] // Increased to 5GB
        [RequestFormLimits(MultipartBodyLengthLimit = 5120L * 1024 * 1024)] // Increased to 5GB
        public async Task<IActionResult> UploadAudiobook(int bookId, [FromForm] UploadAudiobookDto uploadDto)
        {
            if (uploadDto.Files == null || !uploadDto.Files.Any())
            {
                return BadRequest("No audio files uploaded.");
            }
            if (PilotSession && uploadDto.Files.Count > AudioImportLimits.FileCount)
                return StatusCode(StatusCodes.Status413PayloadTooLarge, "Too many audio tracks in this upload.");

            var userId = GetUserId();
            var cancellationToken = ControllerContext.HttpContext?.RequestAborted ?? CancellationToken.None;

            // 1. Verify book exists and belongs to user
            var book = await _context.Books
                                     .Include(b => b.AudiobookTracks) // Include existing tracks
                                     .FirstOrDefaultAsync(b => b.BookId == bookId && b.UserId == userId);
            if (book == null)
            {
                return NotFound("Book not found or access denied.");
            }

            // 2. Store audiobook files under wwwroot/audiobooks/{bookId}.
            var relativeBookAudioPath = Path.Combine("audiobooks", bookId.ToString());
            var absoluteBookAudioPath = Path.Combine(EffectiveWebRoot, relativeBookAudioPath);

            // Ensure the directory exists
            Directory.CreateDirectory(absoluteBookAudioPath);

            // 3. Process uploaded files
            var addedTracks = new List<AudiobookTrack>();
            var savedFilePaths = new List<string>();
            int currentMaxTrackNumber = book.AudiobookTracks.Any() ? book.AudiobookTracks.Max(t => t.TrackNumber) : 0;
            var allowedAudioExtensions = new HashSet<string> { ".mp3", ".m4b", ".m4a", ".ogg", ".flac", ".wav" };

            try
            {
                foreach (var file in uploadDto.Files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (file.Length == 0) continue;

                    var fileExtension = Path.GetExtension(UploadFileName.Get(file.FileName))?.ToLowerInvariant();
                    if (string.IsNullOrEmpty(fileExtension) || !allowedAudioExtensions.Contains(fileExtension))
                    {
                        _logger.LogWarning("Skipping unsupported audio file: {FileName}", file.FileName);
                        continue;
                    }

                    currentMaxTrackNumber++;
                    var trackNumber = currentMaxTrackNumber;
                    // Unique, creation-only paths isolate overlapping uploads; TrackNumber still controls ordering.
                    var safeFileName = $"track_{trackNumber}_{Guid.NewGuid():N}{fileExtension}";
                    var relativeFilePath = Path.Combine(relativeBookAudioPath, safeFileName);
                    var absoluteFilePath = Path.Combine(absoluteBookAudioPath, safeFileName);

                    using (var stream = new FileStream(absoluteFilePath, FileMode.CreateNew))
                    {
                        // Cleanup owns a path only after this request has created it.
                        savedFilePaths.Add(absoluteFilePath);
                        await file.CopyToAsync(stream, cancellationToken);
                    }

                    var newTrack = new AudiobookTrack
                    {
                        BookId = bookId,
                        FilePath = relativeFilePath.Replace('\\', '/'),
                        TrackNumber = trackNumber,
                        Duration = null
                    };
                    addedTracks.Add(newTrack);
                }

                if (!addedTracks.Any())
                {
                    return BadRequest("No valid audio files were processed. Supported formats: MP3, M4B, M4A, OGG, FLAC, WAV.");
                }

                // 4. Add new tracks to context and save
                cancellationToken.ThrowIfCancellationRequested();
                _context.AudiobookTracks.AddRange(addedTracks);
                await _context.SaveChangesAsync();

                return NoContent();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during audiobook upload for book {BookId}. Cleaning up {FileCount} saved files.", bookId, savedFilePaths.Count);

                // Clean up any files written during this request
                foreach (var filePath in savedFilePaths)
                {
                    try { System.IO.File.Delete(filePath); }
                    catch (Exception deleteEx) { _logger.LogWarning(deleteEx, "Failed to clean up file: {FilePath}", filePath); }
                }

                return StatusCode(StatusCodes.Status500InternalServerError, "Failed to save audiobook tracks. Please try again.");
            }
        }

        // Helper method to split content into parts
        private static List<string> SplitContent(string content, string splitMethod, int maxSegmentSize)
        {
            var result = new List<string>();
            
            switch (splitMethod.ToLower())
            {
                case "paragraph":
                    // Split by paragraphs
                    var paragraphs = ImportRegex.ParagraphBreak.Split(content)
                        .Where(p => !string.IsNullOrWhiteSpace(p))
                        .ToArray();
                    
                    // Group paragraphs to respect max size
                    var currentPart = new List<string>();
                    int currentCharCount = 0;
                    
                    foreach (var para in paragraphs)
                    {
                        if (currentCharCount + para.Length > maxSegmentSize && currentPart.Count > 0)
                        {
                            // This paragraph would exceed max size, save current part and start a new one
                            result.Add(string.Join("\n\n", currentPart));
                            currentPart.Clear();
                            currentCharCount = 0;
                        }
                        
                        currentPart.Add(para);
                        currentCharCount += para.Length + 2; // +2 for newlines
                    }
                    
                    // Add the last part if it contains paragraphs
                    if (currentPart.Count > 0)
                    {
                        result.Add(string.Join("\n\n", currentPart));
                    }
                    break;
                    
                case "sentence":
                    // Split by sentences (roughly)
                    var sentences = ImportRegex.SentenceBreak.Split(content)
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .ToList();
                    
                    // Group sentences to respect max size
                    currentPart = new List<string>();
                    currentCharCount = 0;
                    
                    foreach (var sentence in sentences)
                    {
                        if (currentCharCount + sentence.Length > maxSegmentSize && currentPart.Count > 0)
                        {
                            // This sentence would exceed max size, save current part and start a new one
                            result.Add(string.Join(" ", currentPart));
                            currentPart.Clear();
                            currentCharCount = 0;
                        }
                        
                        currentPart.Add(sentence);
                        currentCharCount += sentence.Length + 1; // +1 for space
                    }
                    
                    // Add the last part if it contains sentences
                    if (currentPart.Count > 0)
                    {
                        result.Add(string.Join(" ", currentPart));
                    }
                    break;
                    
                case "length":
                default:
                    // Split by fixed character length
                    for (int i = 0; i < content.Length; i += maxSegmentSize)
                    {
                        var length = Math.Min(maxSegmentSize, content.Length - i);
                        
                        // Try to find a good breaking point (space, punctuation)
                        if (i + length < content.Length)
                        {
                            // Look for a space or punctuation within the last 20% of the segment
                            int searchStart = i + (int)(length * 0.8);
                            int searchEnd = i + length - 1;
                            int searchLength = searchEnd - searchStart + 1;
                            int breakPoint = searchLength > 0
                                ? content.LastIndexOfAny(new[] { ' ', '.', '!', '?', '\n' }, searchEnd, searchLength)
                                : -1;

                            if (breakPoint >= searchStart)
                            {
                                length = breakPoint - i + 1;
                            }
                        }
                        
                        result.Add(content.Substring(i, length));
                    }
                    break;
            }
            
            return result;
        }

        private static IEnumerable<ReaderContentBlock> ExtractStructuredBlocksFromHtml(
            EpubLocalTextContentFile textFile,
            HashSet<string> artifactKeys,
            EpubExtractionContext extractionContext)
        {
            if (string.IsNullOrWhiteSpace(textFile.Content))
            {
                return Enumerable.Empty<ReaderContentBlock>();
            }

            var normalizedHtml = StripCommentsAndElements(textFile.Content, ["script", "style", "head", "nav"], extractionContext.CancellationToken);

            var blocks = new List<ReaderContentBlock>();
            var textBuffer = new StringBuilder();
            var tokenMatches = ImportRegex.HtmlToken.Matches(normalizedHtml);
            bool inHeading = false;
            bool inCaption = false;
            bool inRubyAnnotation = false;
            bool inRubyContainer = false;
            bool pendingChapterBreak = false;
            var pageBreakClasses = extractionContext.PageBreakClasses;

            foreach (Match match in tokenMatches)
            {
                extractionContext.CancellationToken.ThrowIfCancellationRequested();
                var token = match.Value;
                if (string.IsNullOrEmpty(token))
                {
                    continue;
                }

                if (token[0] != '<')
                {
                    if (inRubyAnnotation || inRubyContainer)
                    {
                        continue;
                    }
                    textBuffer.Append(WebUtility.HtmlDecode(token));
                    continue;
                }

                if (ImportRegex.RubyAnnotationOpen.IsMatch(token))
                {
                    inRubyAnnotation = true;
                    continue;
                }

                if (ImportRegex.RubyAnnotationClose.IsMatch(token))
                {
                    inRubyAnnotation = false;
                    continue;
                }

                if (ImportRegex.RubyContainerOpen.IsMatch(token))
                {
                    inRubyContainer = true;
                    continue;
                }

                if (ImportRegex.RubyContainerClose.IsMatch(token))
                {
                    inRubyContainer = false;
                    inRubyAnnotation = false;
                    continue;
                }

                if (ImportRegex.RubyBaseOrBoundaryTag.IsMatch(token))
                {
                    inRubyAnnotation = false;
                    if (token.StartsWith("</ruby", StringComparison.OrdinalIgnoreCase) ||
                        token.StartsWith("<ruby", StringComparison.OrdinalIgnoreCase))
                    {
                        inRubyContainer = false;
                    }
                    continue;
                }

                if (ImportRegex.BrTag.IsMatch(token))
                {
                    if (inRubyAnnotation || inRubyContainer)
                    {
                        continue;
                    }
                    textBuffer.Append('\n');
                    continue;
                }

                if (ImportRegex.ImgTag.IsMatch(token))
                {
                    FlushBufferedText(blocks, textBuffer, inHeading ? ReaderContentBlockTypes.Title : ReaderContentBlockTypes.Paragraph, ref pendingChapterBreak);
                    inRubyAnnotation = false;
                    inRubyContainer = false;
                    var imageBlock = TryCreateImageBlock(token, textFile, extractionContext);
                    if (imageBlock != null)
                    {
                        if (pendingChapterBreak)
                        {
                            imageBlock.Meta ??= new Dictionary<string, string>();
                            imageBlock.Meta["chapterBreak"] = "true";
                            pendingChapterBreak = false;
                        }
                        blocks.Add(imageBlock);
                    }
                    continue;
                }

                if (ImportRegex.HeadingOpen.IsMatch(token))
                {
                    inRubyAnnotation = false;
                    inRubyContainer = false;
                    FlushBufferedText(blocks, textBuffer, ReaderContentBlockTypes.Paragraph, ref pendingChapterBreak);
                    if (HasPageBreak(token, pageBreakClasses))
                    {
                        pendingChapterBreak = true;
                    }
                    inHeading = true;
                    continue;
                }

                if (ImportRegex.HeadingClose.IsMatch(token))
                {
                    inRubyAnnotation = false;
                    inRubyContainer = false;
                    FlushBufferedText(blocks, textBuffer, ReaderContentBlockTypes.Title, ref pendingChapterBreak);
                    inHeading = false;
                    continue;
                }

                if (ImportRegex.FigcaptionOpen.IsMatch(token))
                {
                    FlushBufferedText(blocks, textBuffer, inHeading ? ReaderContentBlockTypes.Title : ReaderContentBlockTypes.Paragraph, ref pendingChapterBreak);
                    inRubyAnnotation = false;
                    inRubyContainer = false;
                    inCaption = true;
                    continue;
                }

                if (ImportRegex.FigcaptionClose.IsMatch(token))
                {
                    inRubyAnnotation = false;
                    inRubyContainer = false;
                    var caption = NormalizeTextFragment(textBuffer.ToString());
                    textBuffer.Clear();
                    if (!string.IsNullOrWhiteSpace(caption))
                    {
                        var lastImageBlock = blocks.LastOrDefault(block => string.Equals(block.Type, ReaderContentBlockTypes.Image, StringComparison.OrdinalIgnoreCase));
                        if (lastImageBlock != null && string.IsNullOrWhiteSpace(lastImageBlock.Caption))
                        {
                            lastImageBlock.Caption = caption;
                        }
                        else
                        {
                            var captionBlock = new ReaderContentBlock
                            {
                                Type = ReaderContentBlockTypes.Paragraph,
                                Text = caption,
                                Meta = new Dictionary<string, string> { ["variant"] = "caption" }
                            };
                            if (pendingChapterBreak)
                            {
                                captionBlock.Meta["chapterBreak"] = "true";
                                pendingChapterBreak = false;
                            }
                            blocks.Add(captionBlock);
                        }
                    }
                    inCaption = false;
                    continue;
                }

                if (ImportRegex.BlockOpen.IsMatch(token) ||
                    ImportRegex.BlockClose.IsMatch(token) ||
                    ImportRegex.HrTag.IsMatch(token))
                {
                    FlushBufferedText(blocks, textBuffer, inHeading ? ReaderContentBlockTypes.Title : ReaderContentBlockTypes.Paragraph, ref pendingChapterBreak);
                    inRubyAnnotation = false;
                    inRubyContainer = false;
                    if (token[1] != '/' && HasPageBreak(token, pageBreakClasses))
                    {
                        pendingChapterBreak = true;
                    }
                    continue;
                }

                if (ImportRegex.CellOpen.IsMatch(token) ||
                    ImportRegex.CellClose.IsMatch(token))
                {
                    inRubyAnnotation = false;
                    inRubyContainer = false;
                    textBuffer.Append(' ');
                    continue;
                }

                if (inCaption && ImportRegex.CaptionInlineTag.IsMatch(token))
                {
                    continue;
                }
            }

            FlushBufferedText(blocks, textBuffer, inHeading ? ReaderContentBlockTypes.Title : ReaderContentBlockTypes.Paragraph, ref pendingChapterBreak);

            return blocks;
        }

        /// <summary>
        /// Checks whether an HTML opening tag has a page-break-before style,
        /// either inline or via a CSS class that was resolved from the EPUB stylesheets.
        /// </summary>
        private static bool HasPageBreak(string tag, HashSet<string> pageBreakClasses)
        {
            // Check inline style for page-break-before: always or break-before: page/always
            var style = ExtractHtmlAttribute(tag, "style");
            if (!string.IsNullOrWhiteSpace(style) &&
                ImportRegex.PageBreakStyle.IsMatch(style))
            {
                return true;
            }

            // Check CSS class names against known page-break classes
            if (pageBreakClasses.Count > 0)
            {
                var classAttr = ExtractHtmlAttribute(tag, "class");
                if (!string.IsNullOrWhiteSpace(classAttr))
                {
                    var classNames = classAttr.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var cls in classNames)
                    {
                        if (pageBreakClasses.Contains(cls))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }



        private static ReaderContentBlock? TryCreateImageBlock(string imageTag, EpubLocalTextContentFile textFile, EpubExtractionContext extractionContext)
        {
            var source = ExtractHtmlAttribute(imageTag, "src");
            if (string.IsNullOrWhiteSpace(source))
            {
                return null;
            }

            var imageUrl = PersistReferencedEpubImage(source, textFile, extractionContext);
            if (string.IsNullOrWhiteSpace(imageUrl))
            {
                return null;
            }

            var altText = ExtractHtmlAttribute(imageTag, "alt");
            return new ReaderContentBlock
            {
                Type = ReaderContentBlockTypes.Image,
                ImageUrl = imageUrl,
                AltText = string.IsNullOrWhiteSpace(altText) ? null : WebUtility.HtmlDecode(altText).Trim()
            };
        }

        private static string? PersistReferencedEpubImage(string source, EpubLocalTextContentFile textFile, EpubExtractionContext extractionContext)
        {
            var normalizedSource = source.Trim();
            if (normalizedSource.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                normalizedSource.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                normalizedSource.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            normalizedSource = WebUtility.HtmlDecode(normalizedSource.Split('#')[0].Split('?')[0]);
            var candidatePaths = BuildEpubImageLookupCandidates(textFile.FilePath, normalizedSource);
            var cacheKey = candidatePaths.First();
            if (extractionContext.SavedImages.TryGetValue(cacheKey, out var existingPath))
            {
                return existingPath;
            }

            var imageFile = FindReferencedEpubImage(candidatePaths, extractionContext);

            if (imageFile == null || imageFile.Content.Length == 0)
            {
                return null;
            }

            // The archive path's extension is attacker-controlled (a manifest can call "x.html" an
            // image), so it only survives if it's an image extension.
            var extension = ImageFileExtension.From(imageFile.FilePath, imageFile.ContentMimeType);
            if (!extractionContext.AllowSvg &&
                (string.Equals(extension, ".svg", StringComparison.OrdinalIgnoreCase) || !IsAllowedRasterImage(imageFile.Content)))
            {
                return null;
            }
            var fileName = $"img_{extractionContext.NextImageIndex:D4}{extension}";
            extractionContext.NextImageIndex++;

            var absolutePath = Path.Combine(extractionContext.AbsoluteAssetRoot, fileName);
            System.IO.File.WriteAllBytes(absolutePath, imageFile.Content);

            var relativePath = $"{extractionContext.RelativeAssetRoot}/{fileName}";
            extractionContext.SavedImages[cacheKey] = relativePath;
            return relativePath;
        }

        private static EpubLocalByteContentFile? FindReferencedEpubImage(IEnumerable<string> candidatePaths, EpubExtractionContext extractionContext)
        {
            foreach (var candidatePath in candidatePaths)
            {
                if (extractionContext.Book.Content.Images.TryGetLocalFileByFilePath(candidatePath, out var fileByPath))
                {
                    return fileByPath;
                }

                if (extractionContext.Book.Content.Images.TryGetLocalFileByKey(candidatePath, out var fileByKey))
                {
                    return fileByKey;
                }

                if (extractionContext.Book.Content.AllFiles.TryGetLocalFileByFilePath(candidatePath, out var generalFile) && generalFile is EpubLocalByteContentFile byteFile)
                {
                    return byteFile;
                }

                var normalizedCandidate = NormalizeArchiveLookupValue(candidatePath);
                var imageMatch = extractionContext.Book.Content.Images.Local.FirstOrDefault(image =>
                    NormalizeArchiveLookupValue(image.FilePath) == normalizedCandidate ||
                    NormalizeArchiveLookupValue(image.Key) == normalizedCandidate);
                if (imageMatch != null)
                {
                    return imageMatch;
                }

                var allFilesMatch = extractionContext.Book.Content.AllFiles.Local
                    .OfType<EpubLocalByteContentFile>()
                    .FirstOrDefault(file =>
                        NormalizeArchiveLookupValue(file.FilePath) == normalizedCandidate ||
                        NormalizeArchiveLookupValue(file.Key) == normalizedCandidate);
                if (allFilesMatch != null)
                {
                    return allFilesMatch;
                }
            }

            return null;
        }

        private static List<string> BuildEpubImageLookupCandidates(string baseFilePath, string sourcePath)
        {
            var candidates = new List<string>();
            void AddCandidate(string value)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    return;
                }

                var normalizedValue = value.Replace('\\', '/');
                if (!candidates.Contains(normalizedValue, StringComparer.OrdinalIgnoreCase))
                {
                    candidates.Add(normalizedValue);
                }
            }

            var resolvedPath = ResolveEpubArchivePath(baseFilePath, sourcePath);
            AddCandidate(resolvedPath);
            AddCandidate(resolvedPath.TrimStart('/'));
            AddCandidate(sourcePath.Trim());
            AddCandidate(sourcePath.Trim().TrimStart('/'));

            return candidates;
        }

        private static string? SaveEpubCoverImage(EpubExtractionContext extractionContext)
        {
            if (extractionContext.Book.Content.Cover != null && extractionContext.Book.Content.Cover.Content.Length > 0)
            {
                var extension = ImageFileExtension.From(extractionContext.Book.Content.Cover.FilePath, extractionContext.Book.Content.Cover.ContentMimeType);
                if (!extractionContext.AllowSvg &&
                    (string.Equals(extension, ".svg", StringComparison.OrdinalIgnoreCase) || !IsAllowedRasterImage(extractionContext.Book.Content.Cover.Content)))
                {
                    return null;
                }
                var relativePath = $"{extractionContext.RelativeAssetRoot}/cover{extension}";
                var absolutePath = Path.Combine(extractionContext.AbsoluteAssetRoot, $"cover{extension}");
                System.IO.File.WriteAllBytes(absolutePath, extractionContext.Book.Content.Cover.Content);
                return relativePath;
            }

            if (extractionContext.Book.CoverImage != null && extractionContext.Book.CoverImage.Length > 0)
            {
                if (!extractionContext.AllowSvg && !IsAllowedRasterImage(extractionContext.Book.CoverImage))
                {
                    return null;
                }
                var extension = ImageFileExtension.From("cover", null);
                var relativePath = $"{extractionContext.RelativeAssetRoot}/cover{extension}";
                var absolutePath = Path.Combine(extractionContext.AbsoluteAssetRoot, $"cover{extension}");
                System.IO.File.WriteAllBytes(absolutePath, extractionContext.Book.CoverImage);
                return relativePath;
            }

            return null;
        }

        private static bool IsAllowedRasterImage(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length < 4) return false;
            // PNG: 89 50 4E 47 0D 0A 1A 0A
            if (bytes.Length >= 8 && bytes[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
                return true;
            // JPEG: FF D8 FF
            if (bytes[..3].SequenceEqual((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
                return true;
            // GIF87a / GIF89a
            if (bytes.Length >= 6 && (bytes[..6].SequenceEqual("GIF87a"u8) || bytes[..6].SequenceEqual("GIF89a"u8)))
                return true;
            // WebP: RIFF....WEBP
            if (bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8))
                return true;
            // BMP: BM (header >= 26 bytes)
            if (bytes.Length >= 26 && bytes[..2].SequenceEqual("BM"u8))
                return true;
            // ICO: 00 00 01 00
            if (bytes[..4].SequenceEqual((ReadOnlySpan<byte>)[0x00, 0x00, 0x01, 0x00]))
                return true;
            // TIFF: little-endian (II*\0) or big-endian (MM\0*)
            if (bytes[..4].SequenceEqual((ReadOnlySpan<byte>)[0x49, 0x49, 0x2A, 0x00]) ||
                bytes[..4].SequenceEqual((ReadOnlySpan<byte>)[0x4D, 0x4D, 0x00, 0x2A]))
                return true;
            // AVIF / HEIF: ....ftyp<brand>
            if (bytes.Length >= 12 && bytes.Slice(4, 4).SequenceEqual("ftyp"u8))
            {
                var brand = bytes.Slice(8, 4);
                return brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8) ||
                       brand.SequenceEqual("heic"u8) || brand.SequenceEqual("heix"u8) ||
                       brand.SequenceEqual("hevc"u8) || brand.SequenceEqual("hevx"u8) ||
                       brand.SequenceEqual("mif1"u8) || brand.SequenceEqual("msf1"u8);
            }
            return false;
        }

        private static List<ReaderContentBlock> FilterIgnorableArtifactBlocks(IEnumerable<ReaderContentBlock> blocks, HashSet<string> artifactKeys)
        {
            var filteredBlocks = new List<ReaderContentBlock>();
            var textBlockIndex = 0;

            foreach (var block in blocks)
            {
                if (string.Equals(block.Type, ReaderContentBlockTypes.Image, StringComparison.OrdinalIgnoreCase))
                {
                    filteredBlocks.Add(block);
                    continue;
                }

                var candidateText = GetBlockPlainText(block);
                if (IsIgnorableEpubArtifactBlock(candidateText, artifactKeys, textBlockIndex))
                {
                    textBlockIndex++;
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(candidateText) || !string.IsNullOrWhiteSpace(block.ImageUrl))
                {
                    filteredBlocks.Add(block);
                }
                textBlockIndex++;
            }

            return filteredBlocks;
        }

        private static List<StructuredTextPart> SplitStructuredContent(IEnumerable<ReaderContentBlock> blocks, string splitMethod, int maxSegmentSize)
        {
            var expandedBlocks = ExpandStructuredBlocksForSplit(blocks, splitMethod, maxSegmentSize);
            var parts = new List<StructuredTextPart>();
            var currentBlocks = new List<ReaderContentBlock>();
            var currentCharCount = 0;

            foreach (var block in expandedBlocks)
            {
                var blockText = GetBlockPlainText(block);
                var blockLength = blockText.Length;

                if (blockLength > 0 && currentCharCount > 0 && currentCharCount + blockLength > maxSegmentSize)
                {
                    parts.Add(new StructuredTextPart(CloneBlocks(currentBlocks), BuildPlainTextFromBlocks(currentBlocks)));
                    currentBlocks.Clear();
                    currentCharCount = 0;
                }

                currentBlocks.Add(CloneBlock(block));
                currentCharCount += Math.Max(0, blockLength) + 2;
            }

            if (currentBlocks.Count > 0)
            {
                parts.Add(new StructuredTextPart(CloneBlocks(currentBlocks), BuildPlainTextFromBlocks(currentBlocks)));
            }

            if (parts.Count == 0)
            {
                parts.Add(new StructuredTextPart(new List<ReaderContentBlock>(), string.Empty));
            }

            return parts;
        }

        private static List<ReaderContentBlock> ExpandStructuredBlocksForSplit(IEnumerable<ReaderContentBlock> blocks, string splitMethod, int maxSegmentSize)
        {
            var expandedBlocks = new List<ReaderContentBlock>();
            foreach (var block in blocks)
            {
                if (string.Equals(block.Type, ReaderContentBlockTypes.Image, StringComparison.OrdinalIgnoreCase))
                {
                    expandedBlocks.Add(CloneBlock(block));
                    continue;
                }

                var blockText = block.Text?.Trim();
                if (string.IsNullOrWhiteSpace(blockText))
                {
                    continue;
                }

                if (string.Equals(block.Type, ReaderContentBlockTypes.Title, StringComparison.OrdinalIgnoreCase))
                {
                    expandedBlocks.Add(CloneBlock(block));
                    continue;
                }

                IEnumerable<string> chunks = splitMethod.ToLowerInvariant() switch
                {
                    "sentence" => ImportRegex.SentenceChunk.Matches(blockText)
                        .Select(match => match.Value.Trim())
                        .Where(chunk => !string.IsNullOrWhiteSpace(chunk))
                        .DefaultIfEmpty(blockText),
                    "length" => SplitContent(blockText, "length", maxSegmentSize)
                        .Select(chunk => chunk.Trim())
                        .Where(chunk => !string.IsNullOrWhiteSpace(chunk))
                        .DefaultIfEmpty(blockText),
                    _ => new[] { blockText }
                };

                foreach (var chunk in chunks)
                {
                    expandedBlocks.Add(new ReaderContentBlock
                    {
                        Type = block.Type,
                        Text = chunk,
                        Caption = block.Caption,
                        AltText = block.AltText,
                        ImageUrl = block.ImageUrl,
                        Meta = block.Meta != null ? new Dictionary<string, string>(block.Meta) : null
                    });
                }
            }

            return expandedBlocks;
        }

        private static string BuildPlainTextFromBlocks(IEnumerable<ReaderContentBlock> blocks)
        {
            return string.Join(
                "\n\n",
                blocks
                    .Select(GetBlockPlainText)
                    .Where(text => !string.IsNullOrWhiteSpace(text))
                    .Select(text => text.Trim()));
        }

        private static string GetBlockPlainText(ReaderContentBlock block)
        {
            if (string.Equals(block.Type, ReaderContentBlockTypes.Image, StringComparison.OrdinalIgnoreCase))
            {
                return NormalizeTextFragment(block.Caption);
            }

            return NormalizeTextFragment(block.Text);
        }

        private static ReaderContentBlock CloneBlock(ReaderContentBlock block)
        {
            return new ReaderContentBlock
            {
                Type = block.Type,
                Text = block.Text,
                ImageUrl = block.ImageUrl,
                AltText = block.AltText,
                Caption = block.Caption,
                Meta = block.Meta != null ? new Dictionary<string, string>(block.Meta) : null
            };
        }

        private static List<ReaderContentBlock> CloneBlocks(IEnumerable<ReaderContentBlock> blocks)
        {
            return blocks.Select(CloneBlock).ToList();
        }

        private static void FlushBufferedText(List<ReaderContentBlock> blocks, StringBuilder textBuffer, string blockType, ref bool pendingChapterBreak)
        {
            var normalizedText = NormalizeTextFragment(textBuffer.ToString());
            textBuffer.Clear();

            if (string.IsNullOrWhiteSpace(normalizedText))
            {
                return;
            }

            var block = new ReaderContentBlock
            {
                Type = blockType,
                Text = normalizedText
            };
            if (pendingChapterBreak)
            {
                block.Meta = new Dictionary<string, string> { { "chapterBreak", "true" } };
                pendingChapterBreak = false;
            }
            blocks.Add(block);
        }

        private static string NormalizeTextFragment(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var text = WebUtility.HtmlDecode(value)
                .Replace("\r\n", "\n")
                .Replace('\r', '\n')
                .Replace('\u00A0', ' ');

            text = ImportRegex.HorizontalWhitespace.Replace(text, " ");
            text = ImportRegex.SpacesAroundNewline.Replace(text, "\n");
            text = ImportRegex.ExcessNewlines.Replace(text, "\n\n");
            return text.Trim();
        }

        private static string ExtractHtmlAttribute(string tag, string attributeName)
        {
            var match = Regex.Match(
                tag,
                $@"\b{attributeName}\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|(?<value>[^\s>]+))",
                RegexOptions.IgnoreCase,
                ImportRegex.Timeout);
            return match.Success ? match.Groups["value"].Value : string.Empty;
        }

        private static string ResolveEpubArchivePath(string baseFilePath, string relativePath)
        {
            var sanitizedRelativePath = relativePath.Replace('\\', '/');
            if (sanitizedRelativePath.StartsWith("/"))
            {
                return NormalizeArchivePath(sanitizedRelativePath);
            }

            var baseDirectory = NormalizeArchivePath(Path.GetDirectoryName(baseFilePath)?.Replace('\\', '/') ?? string.Empty);
            var combinedPath = $"{baseDirectory}/{sanitizedRelativePath}";
            return NormalizeArchivePath(combinedPath);
        }

        private static string NormalizeArchivePath(string path)
        {
            var sanitized = path.Replace('\\', '/');
            var segments = new List<string>();
            foreach (var segment in sanitized.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (segment == ".")
                {
                    continue;
                }

                if (segment == "..")
                {
                    if (segments.Count > 0)
                    {
                        segments.RemoveAt(segments.Count - 1);
                    }
                    continue;
                }

                segments.Add(segment);
            }

            return "/" + string.Join("/", segments);
        }

        private static string NormalizeArchiveLookupValue(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            return NormalizeArchivePath(WebUtility.UrlDecode(path) ?? path).TrimStart('/');
        }

        private void CleanupBookAssets(Guid userId, int bookId, bool bestEffort = true)
        {
            var assetDirectory = Path.Combine(EffectiveWebRoot, "epub_assets", userId.ToString(), bookId.ToString());
            if (!Directory.Exists(assetDirectory))
            {
                return;
            }

            try
            {
                (DeleteAssetDirectory ?? (path => Directory.Delete(path, recursive: true)))(assetDirectory);
            }
            catch (Exception ex) when (bestEffort)
            {
                _logger.LogWarning(ex, "Failed to clean up book assets at {AssetDirectory}", assetDirectory);
            }
        }

        private static int FindTagEnd(string html, int searchFrom, out int lastQuotePos, out bool sawGt)
        {
            var quote = '\0';
            lastQuotePos = -1;
            sawGt = false;
            for (var i = searchFrom; i < html.Length; i++)
            {
                var c = html[i];
                if (c == '>')
                {
                    sawGt = true;
                    if (quote == '\0') return i;
                }
                else if (quote != '\0')
                {
                    if (c == quote)
                    {
                        quote = '\0';
                        lastQuotePos = i;
                    }
                }
                else if (c is '\'' or '"')
                {
                    quote = c;
                    lastQuotePos = i;
                }
            }
            return -1;
        }

        private static Dictionary<int, int> BuildNestedElementMap(string html, string element, CancellationToken cancellationToken)
        {
            var map = new Dictionary<int, int>();
            var openStack = new Stack<int>();
            var openPrefix = $"<{element}";
            var closePrefix = $"</{element}";
            var i = 0;

            while (i < html.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candidate = html.IndexOf('<', i);
                if (candidate < 0) break;

                var span = html.AsSpan(candidate);
                if (span.StartsWith("<!--", StringComparison.Ordinal))
                {
                    var commentEnd = html.IndexOf("-->", candidate + 4, StringComparison.Ordinal);
                    if (commentEnd < 0) break;
                    i = commentEnd + 3;
                    continue;
                }

                if (candidate + openPrefix.Length <= html.Length &&
                    span.StartsWith(openPrefix, StringComparison.OrdinalIgnoreCase) &&
                    (candidate + openPrefix.Length == html.Length ||
                     char.IsWhiteSpace(html[candidate + openPrefix.Length]) ||
                     html[candidate + openPrefix.Length] is '>' or '/'))
                {
                    var searchFrom = candidate + openPrefix.Length;
                    var openEnd = FindTagEnd(html, searchFrom, out _, out _);
                    if (openEnd < 0) break;
                    var beforeEnd = openEnd - 1;
                    while (beforeEnd >= searchFrom && char.IsWhiteSpace(html[beforeEnd])) beforeEnd--;
                    if (beforeEnd >= searchFrom && html[beforeEnd] == '/')
                        map[candidate] = openEnd + 1;
                    else
                        openStack.Push(candidate);
                    i = openEnd + 1;
                    continue;
                }

                if (span.StartsWith(closePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    var afterName = candidate + closePrefix.Length;
                    while (afterName < html.Length && char.IsWhiteSpace(html[afterName])) afterName++;
                    if (afterName < html.Length && html[afterName] == '>')
                    {
                        if (openStack.Count > 0)
                            map[openStack.Pop()] = afterName + 1;
                        i = afterName + 1;
                        continue;
                    }
                    i = afterName;
                    continue;
                }

                i = candidate + 1;
            }

            return map;
        }

        private static int[] BuildTagEndTable(string html, CancellationToken cancellationToken)
        {
            var table = new int[html.Length];
            int endNone = -1, endSingle = -1, endDouble = -1;
            for (var i = html.Length - 1; i >= 0; i--)
            {
                if ((i & 0x3FFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                switch (html[i])
                {
                    case '>':
                        endNone = i;
                        break;
                    case '\'':
                        (endNone, endSingle) = (endSingle, endNone);
                        break;
                    case '"':
                        (endNone, endDouble) = (endDouble, endNone);
                        break;
                }
                table[i] = endNone;
            }
            return table;
        }

        internal static string StripCommentsAndElements(string html, string[] elements, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(html)) return string.Empty;

            var sb = new StringBuilder(html.Length);
            var index = 0;
            var cachedNoGtFrom = int.MaxValue;
            var cachedGtFrom = int.MaxValue;
            var cachedGt = -1;
            int[]? tagEndTable = null;
            var nestedMaps = new Dictionary<int, int>?[elements.Length];
            var cachedCloseSearchStart = new int[elements.Length];
            var cachedCloseStart = new int[elements.Length];
            var cachedCloseEnd = new int[elements.Length];
            var cachedCloseExhaustedFrom = new int[elements.Length];
            Array.Fill(cachedCloseExhaustedFrom, int.MaxValue);

            int FindOpenTagEnd(int searchFromPos)
            {
                if (searchFromPos >= html.Length) return -1;
                if (tagEndTable != null) return tagEndTable[searchFromPos];
                if (searchFromPos >= cachedNoGtFrom) return -1;
                if (searchFromPos >= cachedGtFrom && searchFromPos <= cachedGt) return cachedGt;
                var end = FindTagEnd(html, searchFromPos, out var lastQuotePos, out var sawGt);
                if (lastQuotePos >= 0)
                {
                    tagEndTable = BuildTagEndTable(html, cancellationToken);
                    return tagEndTable[searchFromPos];
                }
                if (end >= 0)
                {
                    cachedGtFrom = searchFromPos;
                    cachedGt = end;
                }
                else if (!sawGt)
                {
                    cachedNoGtFrom = Math.Min(cachedNoGtFrom, searchFromPos);
                }
                return end;
            }

            while (index < html.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var tagStart = html.IndexOf('<', index);
                if (tagStart < 0)
                {
                    sb.Append(html, index, html.Length - index);
                    break;
                }

                if (tagStart > index)
                {
                    sb.Append(html, index, tagStart - index);
                }

                if (html.AsSpan(tagStart).StartsWith("<!--", StringComparison.Ordinal))
                {
                    var endComment = html.IndexOf("-->", tagStart + 4, StringComparison.Ordinal);
                    if (endComment < 0)
                    {
                        // An unclosed comment runs to the end of the document.
                        break;
                    }
                    index = endComment + 3;
                    continue;
                }

                var matchedIndex = -1;
                for (var e = 0; e < elements.Length; e++)
                {
                    var element = elements[e];
                    if (tagStart + 1 + element.Length <= html.Length &&
                        html.AsSpan(tagStart + 1, element.Length).Equals(element, StringComparison.OrdinalIgnoreCase) &&
                        (tagStart + 1 + element.Length == html.Length ||
                         char.IsWhiteSpace(html[tagStart + 1 + element.Length]) ||
                         html[tagStart + 1 + element.Length] is '>' or '/'))
                    {
                        matchedIndex = e;
                        break;
                    }
                }

                if (matchedIndex >= 0)
                {
                    var matchedElement = elements[matchedIndex];
                    var isRawText = matchedElement.Equals("script", StringComparison.OrdinalIgnoreCase) ||
                        matchedElement.Equals("style", StringComparison.OrdinalIgnoreCase) ||
                        matchedElement.Equals("title", StringComparison.OrdinalIgnoreCase);
                    if (!isRawText)
                    {
                        var map = nestedMaps[matchedIndex] ??= BuildNestedElementMap(html, matchedElement, cancellationToken);
                        if (map.TryGetValue(tagStart, out var mappedCloseEnd))
                        {
                            index = mappedCloseEnd;
                            continue;
                        }
                        sb.Append('<');
                        index = tagStart + 1;
                        continue;
                    }

                    var openSearchFrom = tagStart + 1 + matchedElement.Length;
                    var openTagEnd = FindOpenTagEnd(openSearchFrom);
                    if (openTagEnd < 0)
                    {
                        sb.Append(html, tagStart, html.Length - tagStart);
                        break;
                    }

                    var beforeEnd = openTagEnd - 1;
                    while (beforeEnd >= openSearchFrom && char.IsWhiteSpace(html[beforeEnd])) beforeEnd--;
                    if (beforeEnd >= openSearchFrom && html[beforeEnd] == '/')
                    {
                        // Self-closing tag (e.g. <script src="a.js"/>) has no body or closing tag.
                        index = openTagEnd + 1;
                        continue;
                    }

                    var searchStart = openTagEnd + 1;
                    var closeEnd = -1;
                    if (searchStart < cachedCloseExhaustedFrom[matchedIndex])
                    {
                        if (cachedCloseEnd[matchedIndex] > 0 &&
                            searchStart >= cachedCloseSearchStart[matchedIndex] &&
                            searchStart <= cachedCloseStart[matchedIndex])
                        {
                            closeEnd = cachedCloseEnd[matchedIndex];
                        }
                        else
                        {
                            var closePrefix = $"</{matchedElement}";
                            var searchFrom = searchStart;
                            var foundCloseStart = -1;
                            while (searchFrom < html.Length)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                var candidate = html.IndexOf('<', searchFrom);
                                if (candidate < 0) break;
                                searchFrom = candidate + 1;

                                var tag = html.AsSpan(candidate);
                                if (!tag.StartsWith(closePrefix, StringComparison.OrdinalIgnoreCase)) continue;
                                var afterName = candidate + closePrefix.Length;
                                while (afterName < html.Length && char.IsWhiteSpace(html[afterName])) afterName++;
                                if (afterName < html.Length && html[afterName] == '>')
                                {
                                    foundCloseStart = candidate;
                                    closeEnd = afterName + 1;
                                    break;
                                }
                                searchFrom = afterName;
                            }

                            if (closeEnd > 0)
                            {
                                cachedCloseSearchStart[matchedIndex] = searchStart;
                                cachedCloseStart[matchedIndex] = foundCloseStart;
                                cachedCloseEnd[matchedIndex] = closeEnd;
                            }
                            else
                            {
                                cachedCloseExhaustedFrom[matchedIndex] = Math.Min(cachedCloseExhaustedFrom[matchedIndex], searchStart);
                            }
                        }
                    }

                    if (closeEnd < 0)
                    {
                        // Unclosed tag: skip just '<' while memoizing future close/gt lookups in O(N).
                        sb.Append('<');
                        index = tagStart + 1;
                        continue;
                    }

                    index = closeEnd;
                    continue;
                }

                sb.Append('<');
                index = tagStart + 1;
            }

            return sb.ToString();
        }

        private static string NormalizeEpubHtmlToText(string htmlContent)
        {
            if (string.IsNullOrWhiteSpace(htmlContent))
            {
                return string.Empty;
            }

            var normalizedHtml = StripCommentsAndElements(htmlContent, ["script", "style"]);
            normalizedHtml = ImportRegex.RubyAnnotationElement.Replace(normalizedHtml, string.Empty);
            normalizedHtml = ImportRegex.BrTagAnywhere.Replace(normalizedHtml, "\n");
            normalizedHtml = ImportRegex.DescriptionBlockClose.Replace(normalizedHtml, "\n\n");
            normalizedHtml = ImportRegex.TrClose.Replace(normalizedHtml, "\n");
            normalizedHtml = ImportRegex.HrTagAnywhere.Replace(normalizedHtml, "\n\n");
            normalizedHtml = ImportRegex.CellOpenAnywhere.Replace(normalizedHtml, " ");
            normalizedHtml = ImportRegex.CellCloseAnywhere.Replace(normalizedHtml, " ");
            normalizedHtml = ImportRegex.AnyTag.Replace(normalizedHtml, string.Empty);

            var plainText = WebUtility.HtmlDecode(normalizedHtml)
                .Replace("\r\n", "\n")
                .Replace('\r', '\n');

            plainText = ImportRegex.HorizontalWhitespace.Replace(plainText, " ");
            plainText = ImportRegex.SpacesAroundNewline.Replace(plainText, "\n");
            plainText = ImportRegex.ExcessNewlines.Replace(plainText, "\n\n");

            return plainText.Trim();
        }

        private static HashSet<string> BuildEpubArtifactKeys(string? bookTitle, string? sourceFileStem)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            AddArtifactKeyVariants(keys, bookTitle);
            AddArtifactKeyVariants(keys, sourceFileStem);
            return keys;
        }

        private static void AddArtifactKeyVariants(HashSet<string> keys, string? value)
        {
            var normalized = NormalizeArtifactKey(value);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return;
            }

            foreach (var variant in GetArtifactKeyVariants(normalized))
            {
                keys.Add(variant);
            }
        }

        private static IEnumerable<string> GetArtifactKeyVariants(string normalized)
        {
            var pending = new Queue<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            pending.Enqueue(normalized);

            while (pending.Count > 0)
            {
                var current = pending.Dequeue().Trim('_', '-');
                if (string.IsNullOrWhiteSpace(current) || !seen.Add(current))
                {
                    continue;
                }

                yield return current;

                var withoutTrailingSuffix = ImportRegex.ArtifactTrailingSuffix.Replace(current, string.Empty).Trim('_', '-');
                if (!string.IsNullOrWhiteSpace(withoutTrailingSuffix) && !string.Equals(withoutTrailingSuffix, current, StringComparison.Ordinal))
                {
                    pending.Enqueue(withoutTrailingSuffix);
                }

                var truncatedAfterFormatToken = ImportRegex.ArtifactAfterFormatToken.Replace(current, "$1");
                if (!string.IsNullOrWhiteSpace(truncatedAfterFormatToken) && !string.Equals(truncatedAfterFormatToken, current, StringComparison.Ordinal))
                {
                    pending.Enqueue(truncatedAfterFormatToken);
                }

                var withoutCommonSuffix = ImportRegex.ArtifactCommonSuffix.Replace(current, string.Empty).Trim('_', '-');
                if (!string.IsNullOrWhiteSpace(withoutCommonSuffix) && !string.Equals(withoutCommonSuffix, current, StringComparison.Ordinal))
                {
                    pending.Enqueue(withoutCommonSuffix);
                }
            }
        }

        private static bool IsIgnorableEpubArtifactBlock(string block, HashSet<string> artifactKeys, int blockIndex)
        {
            if (blockIndex > 12 || string.IsNullOrWhiteSpace(block))
            {
                return false;
            }

            var lines = block
                .Split('\n')
                .Select(line => line.Trim())
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .ToList();

            if (lines.Count == 0 || lines.Count > 2)
            {
                return false;
            }

            return lines.All(line => IsIgnorableEpubArtifactLine(line, artifactKeys));
        }

        private static bool IsIgnorableEpubArtifactLine(string line, HashSet<string> artifactKeys)
        {
            var normalizedLine = NormalizeArtifactKey(line);
            if (string.IsNullOrWhiteSpace(normalizedLine) || normalizedLine.Length > 80)
            {
                return false;
            }

            var genericArtifacts = new HashSet<string>(StringComparer.Ordinal)
            {
                "cover",
                "titlepage",
                "title_page",
                "half_title",
                "halftitle",
                "copyright",
                "toc",
                "table_of_contents",
                "contents"
            };

            if (genericArtifacts.Contains(normalizedLine))
            {
                return true;
            }

            if (LooksLikeFilenameArtifact(normalizedLine))
            {
                return true;
            }

            return artifactKeys.Any(key =>
                normalizedLine == key ||
                Regex.IsMatch(normalizedLine, $"^{Regex.Escape(key)}(?:[_-]?\\d+)?$"));
        }

        private static bool LooksLikeFilenameArtifact(string normalizedLine)
        {
            if (!normalizedLine.Contains('_'))
            {
                return false;
            }

            var parts = normalizedLine
                .Split('_', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            if (parts.Length < 3)
            {
                return false;
            }

            var hasFormatMarker = parts.Any(part =>
                part == "epub" ||
                part == "pdf" ||
                part == "mobi" ||
                part == "azw3");

            if (!hasFormatMarker)
            {
                return false;
            }

            return parts.All(part =>
                part.All(char.IsLetterOrDigit) &&
                part.Length <= 24);
        }

        private static string NormalizeArtifactKey(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var normalized = value.Normalize(NormalizationForm.FormD);
            var builder = new StringBuilder();

            foreach (var character in normalized)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
                {
                    continue;
                }

                if (char.IsLetterOrDigit(character))
                {
                    builder.Append(char.ToLowerInvariant(character));
                }
                else if (character == '_' || character == '-' || char.IsWhiteSpace(character))
                {
                    builder.Append('_');
                }
            }

            return ImportRegex.UnderscoreRun.Replace(builder.ToString(), "_").Trim('_');
        }

        // PUT: api/books/5/lastread
        [HttpPut("{id}/lastread")]
        public Task<IActionResult> UpdateLastRead(int id, [FromBody] UpdateLastReadDto updateDto)
        {
            var userId = GetUserId();
            return LessonStudyActivity.AtomicAsync(_context, userId, () => UpdateLastReadAsync(userId, id, updateDto));
        }

        private async Task<IActionResult> UpdateLastReadAsync(Guid userId, int id, UpdateLastReadDto updateDto)
        {
            
            var book = await _context.Books
                .Where(b => b.BookId == id && b.UserId == userId)
                .FirstOrDefaultAsync();
                
            if (book == null)
            {
                return NotFound();
            }
            
            // Verify the text belongs to this book
            var text = await _context.Texts
                .Where(t => t.TextId == updateDto.TextId && t.BookId == id)
                .FirstOrDefaultAsync();
                
            if (text == null)
            {
                return BadRequest("The specified text does not belong to this book");
            }

            // Clamp the client timestamp to server "now" so a device with a fast
            // clock can't persist a future LastReadAt — that would poison
            // LastActivity/ordering and silently reject subsequent legitimate saves
            // until wall-clock time catches up. Client time is still used for the
            // stale-vs-fresh comparison below.
            var nowUtc = DateTime.UtcNow;
            var effectiveClientTs = updateDto.ClientUpdatedAt.HasValue && updateDto.ClientUpdatedAt.Value <= nowUtc
                ? updateDto.ClientUpdatedAt.Value
                : nowUtc;

            // Stale-replay guard: a late-draining offline last-read save must not
            // clobber a newer marker the server already holds.
            if (updateDto.ClientUpdatedAt.HasValue &&
                (book.LastReadAt > effectiveClientTs || book.RereadStartedAt > effectiveClientTs))
            {
                return NoContent();
            }

            book.LastReadTextId = updateDto.TextId;
            book.LastReadAt = effectiveClientTs;
            // Cached reader responses can skip the usual LastAccessedAt update.
            if (book.RereadStartedAt.HasValue && (text.LastAccessedAt == null || text.LastAccessedAt < effectiveClientTs))
            {
                text.LastAccessedAt = effectiveClientTs;
            }

            await _context.SaveChangesAsync();

            return NoContent();
        }

        // PUT: api/books/5/complete-lesson
        [HttpPut("{id}/complete-lesson")]
        public async Task<ActionResult<BookStatsDto>> CompleteLesson(int id, [FromBody] CompleteLessonDto lessonDto)
        {
            var userId = GetUserId();
            if (!LessonStudyActivity.ValidId(lessonDto.ClientEventId) || (lessonDto.Repeat && (lessonDto.ClientEventId == null || lessonDto.SourceRevision == null)))
                return BadRequest("A repeat needs an action ID and lesson revision.");

            // Retry dedup: a completion of the same text within this window is treated as the
            // same logical action (double-click, connection retry, page reload on a flaky link)
            // and must not double-count. 10s is short enough that a deliberate re-read cannot
            // realistically fit inside it, even for very short texts.
            var retryWindow = TimeSpan.FromSeconds(10);

            try
            {
                var strategy = _context.Database.CreateExecutionStrategy();
                var lessonRecorded = false;
                var commitAttempted = false;

                var actionResult = await strategy.ExecuteAsync<ActionResult<BookStatsDto>>(async () =>
                {
                    lessonRecorded = false;
                    _context.ChangeTracker.Clear();
                    double completionPercentage;

                    await using var transaction = await _context.Database.BeginTransactionAsync(LessonStudyActivity.LockedIsolation(_context));
                    await LessonStudyActivity.LockAsync(_context, userId);
                    var utcNow = DateTime.UtcNow;
                    var now = utcNow.AddTicks(-(utcNow.Ticks % TimeSpan.TicksPerMicrosecond));

                    var book = await _context.Books
                        .Where(b => b.BookId == id && b.UserId == userId)
                        .Include(b => b.Language)
                        .FirstOrDefaultAsync();

                    if (book == null)
                    {
                        return NotFound();
                    }

                    if (book.Language == null)
                    {
                        return BadRequest("Book language not found");
                    }

                    // Verify the text belongs to this book
                    var text = await _context.Texts
                        .Where(t => t.TextId == lessonDto.TextId && t.BookId == id)
                        .Include(t => t.Language)
                        .FirstOrDefaultAsync();

                    if (text == null)
                    {
                        return NotFound("Text not found or does not belong to this book");
                    }

                    var previousEvent = lessonDto.ClientEventId == null ? null : await _context.LessonStudyEvents
                        .SingleOrDefaultAsync(e => e.UserId == userId && e.ClientEventId == lessonDto.ClientEventId);
                    if (previousEvent != null && (previousEvent.SourceTextId != text.TextId || previousEvent.Kind != "read"
                        || (lessonDto.SourceRevision != null && previousEvent.SourceRevision != lessonDto.SourceRevision)))
                        return Conflict(new { message = "This action ID belongs to a different study action." });
                    if (previousEvent == null && lessonDto.SourceRevision != null && lessonDto.SourceRevision != LessonStudyActivity.Revision(text.Content, text.LanguageId, text.AudioFilePath))
                        return Conflict(new { message = "This lesson changed. Reload it before recording another pass." });
                    var rereadStartedAt = book.RereadStartedAt;
                    bool isRetry = previousEvent != null || (!lessonDto.Repeat && text.LastCompletedAt.HasValue
                        && (rereadStartedAt == null || text.LastCompletedAt >= rereadStartedAt)
                        && now - text.LastCompletedAt.Value < retryWindow);

                    if (isRetry)
                    {
                        if (lessonDto.ClientEventId != null && previousEvent == null)
                        {
                            var suppressed = LessonStudyActivity.Record(_context, userId, text.TextId, text.Title, text.LanguageId,
                                text.Content, text.AudioFilePath, lessonDto.ClientEventId, "read");
                            suppressed.CountsTowardStatistics = false;
                            suppressed.IsCompletionCheckpoint = false;
                            await _context.SaveChangesAsync();
                            await transaction.CommitAsync();
                        }
                        var retryCounts = await _context.Texts
                            .Where(t => t.BookId == id)
                            .GroupBy(t => 1)
                            .Select(g => new { Total = g.Count(), Finished = g.Count(t => t.IsFinished &&
                                (rereadStartedAt == null || t.LastCompletedAt >= rereadStartedAt)) })
                            .FirstOrDefaultAsync();
                        int totalTextsRetry = retryCounts?.Total ?? 0;
                        int finishedTextsRetry = retryCounts?.Finished ?? 0;
                        double pctRetry = totalTextsRetry > 0
                            ? Math.Round((double)finishedTextsRetry / totalTextsRetry * 100, 2)
                            : 0;

                        if (commitAttempted)
                        {
                            lessonRecorded = true;
                        }

                        return new BookStatsDto
                        {
                            TotalWords = book.TotalWords,
                            KnownWords = book.KnownWords,
                            LearningWords = book.LearningWords,
                            CompletionPercentage = pctRetry,
                            IsFinished = book.IsFinished
                        };
                    }

                    // First-time completion increments the "unique texts finished" counter.
                    // A re-read (past the retry window, already finished) only bumps the "total completions"
                    // counter and credits reading volume/activity — not TotalTextsCompleted.
                    bool isFirstCompletion = !text.IsFinished;

                    // As on the standalone route, reconcile initial sentence credit in
                    // the text's study unit. Only a later reread earns the full volume.
                    var countingVersion = WordCountUtility.StudyCountingVersion(text.SegmentationProfile);
                    int totalWordCount = WordCountUtility.CountStudyWords(text.Content, text.Language, text.SegmentationProfile);
                    var (completionWordCredit, readingVolume) = await LessonStudyActivity.CompletionCreditAsync(_context, userId, text.TextId, text.LanguageId, totalWordCount, text.IsFinished,
                        countingVersion == WordCountUtility.SegmentationCountingVersion ? WordCountUtility.CountTotalWords(text.Content) : totalWordCount);
                    var completedRead = LessonStudyActivity.Record(_context, userId, text.TextId, text.Title, text.LanguageId,
                        text.Content, text.AudioFilePath, lessonDto.ClientEventId, "read", words: completionWordCredit);
                    completedRead.ReconcilesSentenceCredit = isFirstCompletion;
                    completedRead.CountingVersion = countingVersion;
                    completedRead.ReadingVolumeWords = readingVolume;

                    // book.Language was eager-loaded above; mutate it in place rather than refetching.
                    var language = book.Language;
                    if (language != null)
                    {

                        _context.UserActivities.Add(new UserActivity
                        {
                            UserId = userId,
                            LanguageId = language.LanguageId,
                            ActivityType = "TextCompleted",
                            WordCount = completionWordCredit,
                            Timestamp = now
                        });
                    }

                    // Update UserLanguageStatistics for completed lesson
                    var stats = await _context.UserLanguageStatistics
                        .FirstOrDefaultAsync(uls => uls.UserId == userId && uls.LanguageId == book.LanguageId);
                    if (stats == null)
                    {
                        stats = new UserLanguageStatistics
                        {
                            UserId = userId,
                            LanguageId = book.LanguageId,
                            TotalWordsRead = completionWordCredit,
                            TotalTextsCompleted = isFirstCompletion ? 1 : 0,
                            TotalTextCompletions = 1,
                            LastUpdatedAt = now
                        };
                        _context.UserLanguageStatistics.Add(stats);
                    }
                    else
                    {
                        stats.TotalWordsRead += completionWordCredit;
                        if (isFirstCompletion)
                        {
                            stats.TotalTextsCompleted += 1;
                        }
                        stats.TotalTextCompletions += 1;
                        stats.LastUpdatedAt = now;
                    }

                    // Count completed sections in this pass before updating the current section.
                    var partWasFinished = book.IsPartFinished(text);
                    var textCounts = await _context.Texts
                        .Where(t => t.BookId == id)
                        .GroupBy(t => 1)
                        .Select(g => new { Total = g.Count(), Finished = g.Count(t => t.IsFinished &&
                            (rereadStartedAt == null || t.LastCompletedAt >= rereadStartedAt)) })
                        .FirstOrDefaultAsync();
                    int totalTexts = textCounts?.Total ?? 0;
                    int existingFinished = textCounts?.Finished ?? 0;

                    // Sum running-token occurrences grouped by status across the book's
                    // texts. Running counts (not unique-word distinct counts) keep the
                    // book percentage consistent with per-text percentages — a long
                    // tail of rare unknown words no longer inflates the book number.
                    var bookStatusCounts = await _context.TextWords
                        .Where(tw => tw.Text.BookId == id && tw.Text.UserId == userId && tw.Word.UserId == userId && tw.Text.LanguageId == tw.Word.LanguageId)
                        .GroupBy(tw => tw.Word.Status)
                        .Select(g => new { Status = g.Key, Count = g.Sum(x => x.OccurrenceCount) })
                        .ToListAsync();

                    int bookTotal = 0, bookKnown = 0, bookLearning = 0;
                    foreach (var s in bookStatusCounts)
                    {
                        if (s.Status == 6) continue; // Ignored words are excluded from all book stats
                        bookTotal += s.Count;
                        if (s.Status >= 4) bookKnown += s.Count;
                        else if (s.Status >= 2) bookLearning += s.Count;
                    }
                    book.TotalWords = bookTotal;
                    book.KnownWords = bookKnown;
                    book.LearningWords = bookLearning;
                    book.StatsUpdatedAt = now;

                    book.LastReadAt = now;
                    book.LastReadTextId = text.TextId;
                    book.LastReadPartId = text.PartNumber;

                    // Mark the text/part as finished so FinishedPartCount updates in library
                    if (!text.IsFinished)
                    {
                        text.IsFinished = true;
                    }
                    text.LastCompletedAt = now;
                    if (text.LastAccessedAt == null || text.LastAccessedAt < now)
                    {
                        text.LastAccessedAt = now;
                    }

                    var wasFinished = book.IsFinished;
                    int finishedTexts = existingFinished + (partWasFinished ? 0 : 1);
                    if (totalTexts > 0 && finishedTexts >= totalTexts)
                    {
                        book.IsFinished = true;
                        if (!wasFinished && await MayQueueHardcoverSyncAsync(userId)) book.QueueHardcoverFinish(now);
                        completionPercentage = 100.0;
                    }
                    else
                    {
                        book.IsFinished = false;
                        if (!book.RereadStartedAt.HasValue)
                        {
                            book.ClearPendingHardcoverFinish();
                        }
                        completionPercentage = totalTexts > 0
                            ? Math.Round((double)finishedTexts / totalTexts * 100, 2)
                            : 0;
                    }

                    if (book.FinishUndoJson != null)
                    {
                        var undo = ReadFinishUndo(book);
                        var undoTextIds = undo?.Parts.Select(p => p.TextId).ToArray() ?? Array.Empty<int>();
                        var hasPendingUndoRating = undo?.RatingId is { } ratingId && book.HardcoverPendingRatingId == ratingId;
                        var hasRemainingUndoParts = undo != null && undoTextIds.Length > 0 &&
                            await _context.Texts.AnyAsync(t => t.BookId == id && t.TextId != text.TextId &&
                                undoTextIds.Contains(t.TextId) && t.LastCompletedAt == undo.FinishedAt);
                        if (!hasPendingUndoRating && !hasRemainingUndoParts)
                        {
                            book.FinishUndoJson = null;
                        }
                    }

                    await _context.SaveChangesAsync();
                    commitAttempted = true;
                    await transaction.CommitAsync();
                    lessonRecorded = true;

                    var result = new BookStatsDto
                    {
                        TotalWords = book.TotalWords,
                        KnownWords = book.KnownWords,
                        LearningWords = book.LearningWords,
                        CompletionPercentage = completionPercentage,
                        IsFinished = book.IsFinished
                    };

                    return result;
                });

                if (lessonRecorded)
                {
                    await TriggerHardcoverProgressSyncAsync(userId, id);
                }

                return actionResult;
            }
            catch (DbUpdateException ex)
            {
                _logger.LogError(ex, "Failed to complete lesson for book {BookId}, text {TextId}", id, lessonDto.TextId);
                return StatusCode(500, "Failed to record lesson completion.");
            }
        }

        // PUT: api/books/5/finish
        [HttpPut("{id}/finish")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<IActionResult> FinishBook(int id, [FromBody] FinishBookRequest? request)
        {
            var userId = GetUserId();

            var rating = request?.Rating;
            if (rating is < 0.5m or > 5.0m)
            {
                return BadRequest("Rating must be between 0.5 and 5.0.");
            }
            var errorResult = await LessonStudyActivity.AtomicAsync<IActionResult?>(_context, userId, async () =>
            {
                var book = await _context.Books
                    .Where(b => b.BookId == id && b.UserId == userId)
                    .Include(b => b.Texts)
                    .FirstOrDefaultAsync();
                if (book == null) return NotFound("Book not found");

                var mayQueueHardcover = await MayQueueHardcoverSyncAsync(userId);
                var undo = ReadFinishUndo(book);
                if (!book.IsFinished)
                {
                    // Keep receipt and database timestamps at PostgreSQL's precision.
                    var now = DateTime.UtcNow;
                    var finishedAt = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
                    var remaining = book.Texts.Where(text => !book.IsPartFinished(text)).ToArray();
                    var previousRating = new PendingFinishRating(book.HardcoverPendingRating,
                        book.HardcoverPendingRatingId, book.HardcoverPendingRatingBookId);
                    undo = new FinishUndo(finishedAt, book.LastReadAt,
                        remaining.Select(text => new FinishUndoPart(text.TextId, text.IsFinished, text.LastCompletedAt)).ToArray(),
                        previousRating, RatingId: null,
                        PreserveEarlierHardcoverFinish: book.HardcoverPendingFinishAfterReadId.HasValue);

                    // Mark the remaining sections complete without recording reading activity.
                    foreach (var text in remaining)
                    {
                        text.IsFinished = true;
                        text.LastCompletedAt = finishedAt;
                    }
                    book.LastReadAt = finishedAt;
                    book.IsFinished = true;
                    if (mayQueueHardcover) book.QueueHardcoverFinish(finishedAt);
                }

                if (mayQueueHardcover && rating is { } value)
                {
                    book.HardcoverPendingRating = Math.Round(value * 2m, MidpointRounding.AwayFromZero) / 2m;
                    book.HardcoverPendingRatingId = Guid.NewGuid();
                    book.HardcoverPendingRatingBookId = book.HardcoverBookId;
                    if (undo != null) undo = undo with { RatingId = book.HardcoverPendingRatingId };
                }
                if (undo != null)
                {
                    book.FinishUndoJson = CanRevertRecordedFinish(book, undo)
                        ? JsonSerializer.Serialize(undo)
                        : null;
                }

                await _context.SaveChangesAsync();
                return null;
            });

            if (errorResult != null) return errorResult;

            await TriggerHardcoverProgressSyncAsync(userId, id);

            return NoContent();
        }

        [HttpPut("{id}/undo-finish")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(StatusCodes.Status409Conflict)]
        public async Task<IActionResult> UndoBookFinish(int id, [FromBody] UndoBookFinishRequest request,
            CancellationToken cancellationToken = default)
        {
            var userId = GetUserId();
            using var hardcoverLock = _hardcoverOperationLock == null ? null
                : await _hardcoverOperationLock.AcquireAsync(userId, cancellationToken);
            return await LessonStudyActivity.AtomicAsync<IActionResult>(_context, userId, async () =>
            {
                var book = await _context.Books.Include(b => b.Texts)
                    .SingleOrDefaultAsync(b => b.BookId == id && b.UserId == userId, cancellationToken);
                if (book == null) return NotFound("Book not found");
                if (!book.IsFinished) return NoContent();

                var undo = await GetFinishUndoAsync(book);
                if (undo == null) return Conflict(new { message = "There is no manual finish to undo for this book." });
                if (undo.FinishedAt != request.FinishedAt.UtcDateTime)
                    return Conflict(new { message = "This book was finished again. Reload it before undoing the new finish." });

                var previousParts = undo.Parts.ToDictionary(part => part.TextId);
                foreach (var text in book.Texts)
                {
                    if (text.LastCompletedAt != undo.FinishedAt || !previousParts.TryGetValue(text.TextId, out var part)) continue;
                    text.IsFinished = part.IsFinished;
                    text.LastCompletedAt = part.LastCompletedAt;
                }

                if (book.LastReadAt == undo.FinishedAt) book.LastReadAt = undo.LastReadAt;
                if (undo.RatingId.HasValue && book.HardcoverPendingRatingId == undo.RatingId)
                {
                    book.HardcoverPendingRating = undo.PreviousRating?.Value;
                    book.HardcoverPendingRatingId = undo.PreviousRating?.Id;
                    book.HardcoverPendingRatingBookId = undo.PreviousRating?.BookId;
                }
                book.IsFinished = book.Texts.Count > 0 && book.Texts.All(book.IsPartFinished);
                book.FinishUndoJson = null;
                var undoCancelsPendingFinish = !undo.PreserveEarlierHardcoverFinish ||
                    book.HardcoverPendingFinishAt >= undo.FinishedAt;
                if (!book.IsFinished && undoCancelsPendingFinish)
                {
                    book.ClearPendingHardcoverFinish();
                }
                await _context.SaveChangesAsync(cancellationToken);
                return NoContent();
            });
        }

        [HttpPut("{id}/reread")]
        [ProducesResponseType(typeof(DateTime), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(StatusCodes.Status409Conflict)]
        public async Task<ActionResult<DateTime>> StartBookReread(int id, CancellationToken cancellationToken = default)
        {
            var userId = GetUserId();
            using var hardcoverLock = _hardcoverOperationLock == null ? null
                : await _hardcoverOperationLock.AcquireAsync(userId, cancellationToken);
            return await LessonStudyActivity.AtomicAsync<ActionResult<DateTime>>(_context, userId, async () =>
            {
                var book = await _context.Books.SingleOrDefaultAsync(b => b.BookId == id && b.UserId == userId, cancellationToken);
                if (book == null) return NotFound("Book not found");
                if (book.IsRereading) return Ok(book.RereadStartedAt!.Value);
                if (!book.IsFinished || !await _context.Texts.AnyAsync(t => t.BookId == id && t.UserId == userId, cancellationToken))
                {
                    return Conflict(new { message = "A reread starts from a completed book with at least one section." });
                }

                var now = DateTime.UtcNow;
                var startedAt = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
                if (book.HardcoverPendingFinishAfterReadId.HasValue && !book.HardcoverPendingFinishAt.HasValue)
                {
                    // Recover the date for pending syncs created before we stored it separately.
                    var lastCompletedAt = await _context.Texts
                        .Where(t => t.BookId == id && t.UserId == userId && t.IsFinished)
                        .MaxAsync(t => t.LastCompletedAt, cancellationToken);
                    book.HardcoverPendingFinishAt = lastCompletedAt ?? book.LastReadAt ?? startedAt;
                }
                book.RereadStartedAt = startedAt;
                book.IsFinished = false;
                book.LastReadAt = startedAt;
                book.LastReadTextId = null;
                book.LastReadPartId = null;
                book.FinishUndoJson = null;
                await _context.SaveChangesAsync(cancellationToken);
                return Ok(startedAt);
            });
        }

        private sealed record FinishUndoPart(int TextId, bool IsFinished, DateTime? LastCompletedAt);
        private sealed record PendingFinishRating(decimal? Value, Guid? Id, int? BookId);
        private sealed record FinishUndo(DateTime FinishedAt, DateTime? LastReadAt, FinishUndoPart[] Parts,
            PendingFinishRating? PreviousRating, Guid? RatingId, bool PreserveEarlierHardcoverFinish = false);

        private static FinishUndo? ReadFinishUndo(Book book) => book.FinishUndoJson == null
            ? null : JsonSerializer.Deserialize<FinishUndo>(book.FinishUndoJson);

        private static bool CanRevertRecordedFinish(Book book, FinishUndo recorded)
        {
            if (recorded.RatingId.HasValue && book.HardcoverPendingRatingId == recorded.RatingId)
            {
                return true;
            }

            var recordedPartIds = recorded.Parts.Select(part => part.TextId).ToHashSet();
            return recordedPartIds.Count > 0 &&
                book.Texts.Any(text => recordedPartIds.Contains(text.TextId) && text.LastCompletedAt == recorded.FinishedAt);
        }

        private async Task<FinishUndo?> GetFinishUndoAsync(Book book)
        {
            if (!book.IsFinished) return null;
            var recorded = ReadFinishUndo(book);
            if (recorded != null) return CanRevertRecordedFinish(book, recorded) ? recorded : null;

            // Older manual finishes stamped only their remaining sections with the book's
            // last-read time. A real completion also left an activity row or study event.
            if (book.RereadStartedAt.HasValue || book.LastReadAt is not { } finishedAt || finishedAt < LessonStudyHistoryIntroducedAt)
                return null;
            var parts = book.Texts.Where(text => text.IsFinished && text.LastCompletedAt == finishedAt)
                .Select(text => new FinishUndoPart(text.TextId, false, null)).ToArray();
            if (parts.Length == 0) return null;

            var textIds = parts.Select(part => part.TextId).ToArray();
            if (await _context.UserActivities.AnyAsync(a => a.UserId == book.UserId && a.LanguageId == book.LanguageId
                    && (a.ActivityType == "TextCompleted" || a.ActivityType == "BookFinished") && a.Timestamp == finishedAt)
                || await _context.LessonStudyEvents.AnyAsync(e => e.UserId == book.UserId && textIds.Contains(e.SourceTextId)
                    && e.Kind == "read" && e.IsCompletionCheckpoint && e.CreatedAt >= finishedAt))
            {
                return null;
            }

            // The old action did not save the pre-finish last-read timestamp.
            return new FinishUndo(finishedAt, book.LastReadAt, parts, PreviousRating: null, RatingId: book.HardcoverPendingRatingId);
        }

        // GET: api/books/5/next-lesson
        [HttpGet("{id}/next-lesson")]
        public async Task<ActionResult<NextLessonDto>> GetNextLesson(int id, [FromQuery] int currentTextId)
        {
            var userId = GetUserId();
            
            // Retrieve the book and ensure it belongs to the user
            var book = await _context.Books
                .Include(b => b.Texts)
                .Where(b => b.BookId == id && b.UserId == userId)
                .FirstOrDefaultAsync();
                
            if (book == null)
            {
                return NotFound("Book not found");
            }
            
            // Order texts by their part number
            var orderedTexts = book.Texts.OrderBy(t => t.PartNumber).ToList();
            
            // Find the current text index
            var currentIndex = orderedTexts.FindIndex(t => t.TextId == currentTextId);
            
            if (currentIndex == -1)
            {
                return NotFound("Current text not found in this book");
            }
            
            // Check if this is the last text
            if (currentIndex >= orderedTexts.Count - 1)
            {
                return Ok(new NextLessonDto { TextId = null });
            }
            
            // Return the next text
            var nextText = orderedTexts[currentIndex + 1];
            return Ok(new NextLessonDto { TextId = nextText.TextId });
        }

        // PUT: api/books/5
        [HttpPut("{id}")]
        public async Task<IActionResult> UpdateBook(int id, [FromBody] UpdateBookDto updateBookDto)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            var userId = GetUserId();
            try
            {
                return await LessonStudyActivity.AtomicAsync<IActionResult>(_context, userId, async () =>
                {
                    // 1. Fetch Book with current Tags inside the user lock
                    var book = await _context.Books
                        .Include(b => b.BookTags)
                            .ThenInclude(bt => bt.Tag)
                        .Where(b => b.BookId == id && b.UserId == userId)
                        .FirstOrDefaultAsync();

                    if (book == null)
                    {
                        return NotFound();
                    }

                    // 2. Update basic properties
                    book.Title = updateBookDto.Title;
                    book.Description = updateBookDto.Description ?? book.Description;

                    // 3. Process Incoming Tags
                    var desiredTags = new List<Tag>();
                    var newTagsToCreate = new List<Tag>();
                    var desiredTagNamesLower = new List<string>();

                    if (updateBookDto.Tags != null)
                    {
                        desiredTagNamesLower = updateBookDto.Tags
                            .Where(t => !string.IsNullOrWhiteSpace(t))
                            .Select(Tag.NormalizeName)
                            .Distinct()
                            .ToList();

                        if (desiredTagNamesLower.Any())
                        {
                            var existingTags = await _context.Tags
                                .Where(t => t.UserId == userId && desiredTagNamesLower.Contains(t.NormalizedName))
                                .ToListAsync();

                            desiredTags.AddRange(existingTags);

                            var existingTagNamesLower = existingTags.Select(t => t.NormalizedName).ToList();
                            var tagsToCreateNames = desiredTagNamesLower.Except(existingTagNamesLower).ToList();

                            foreach (var tagName in tagsToCreateNames)
                            {
                                if (tagName.Length <= 50)
                                {
                                    var newTag = new Tag { UserId = userId, Name = tagName, NormalizedName = tagName };
                                    newTagsToCreate.Add(newTag);
                                    desiredTags.Add(newTag);
                                }
                                else
                                {
                                    _logger.LogWarning("Skipping tag '{TagName}' during update because it exceeds the maximum length of 50 characters.", tagName);
                                }
                            }
                        }
                    }

                    if (newTagsToCreate.Any())
                    {
                        _context.Tags.AddRange(newTagsToCreate);
                    }

                    // 4. Synchronize BookTag Associations
                    var currentTagsLower = book.BookTags.Where(bt => bt.Tag.UserId == userId).Select(bt => bt.Tag.NormalizedName).ToList();
                    var tagsToRemove = book.BookTags
                        .Where(bt => bt.Tag.UserId != userId || !desiredTagNamesLower.Contains(bt.Tag.NormalizedName))
                        .ToList();

                    if (tagsToRemove.Any())
                    {
                        _context.BookTags.RemoveRange(tagsToRemove);
                    }

                    var tagNamesToAdd = desiredTagNamesLower.Except(currentTagsLower).ToList();

                    // 5. Save Changes inside the transaction
                    await _context.SaveChangesAsync();

                    if (tagNamesToAdd.Any())
                    {
                        var finalTagsToAdd = await _context.Tags
                            .Where(t => t.UserId == userId && tagNamesToAdd.Contains(t.NormalizedName))
                            .ToListAsync();

                        foreach (var tag in finalTagsToAdd)
                        {
                            if (!book.BookTags.Any(bt => bt.TagId == tag.TagId))
                            {
                                _context.BookTags.Add(new BookTag { BookId = book.BookId, TagId = tag.TagId });
                            }
                        }
                        await _context.SaveChangesAsync();
                    }

                    return NoContent();
                });
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!await BookExists(id, userId))
                {
                    return NotFound();
                }
                throw;
            }
            catch (DbUpdateException ex)
            {
                _logger.LogError(ex, "Error updating book tags");
                return StatusCode(StatusCodes.Status500InternalServerError, "An error occurred while updating tags.");
            }
        }

        // DELETE: api/books/5
        [HttpDelete("{id}")]
        public async Task<IActionResult> DeleteBook(int id)
        {
            var userId = GetUserId();
            var book = await _context.Books
                .Where(b => b.BookId == id && b.UserId == userId)
                .FirstOrDefaultAsync();

            if (book == null)
            {
                return NotFound();
            }

            var lessonAudioPaths = await _context.Texts
                .Where(t => t.BookId == id && t.UserId == userId && t.IsAudioLesson && t.AudioFilePath != null)
                .Select(t => t.AudioFilePath!).ToListAsync();
            _context.Books.Remove(book);

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex) // Catches errors like constraint violations
            {
                // Check if the error is due to the Restrict constraint
                // This check might need refinement based on the specific database provider (e.g., PostgreSQL error codes)
                if (ex.InnerException?.Message.Contains("constraint") ?? false)
                {
                     return BadRequest("Cannot delete book. Ensure all associated texts/lessons are removed first.");
                }
                return StatusCode(StatusCodes.Status500InternalServerError, "Error deleting book.");
            }

            // Clean up the book's media from disk — audiobook tracks, extracted EPUB assets and the
            // Hardcover cover. Runs after the DB delete committed and never fails the request.
            BookAssetStorage.DeleteBookAssets(userId, id, _logger, EffectiveWebRoot);
            foreach (var path in lessonAudioPaths)
                BookAssetStorage.DeleteAudioLessonFile(path, _logger, EffectiveWebRoot);

            return NoContent();
        }

        private Guid GetUserId()
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userIdClaim) || !Guid.TryParse(userIdClaim, out var userId))
            {
                throw new UnauthorizedAccessException("User ID not found in token");
            }

            return userId;
        }

        private static bool IsChineseLanguage(string code) =>
            string.Equals(code.Trim().Split('-', '_')[0], "zh", StringComparison.OrdinalIgnoreCase);

        private static bool IsJapaneseLanguage(string code) =>
            string.Equals(code.Trim().Split('-', '_')[0], "ja", StringComparison.OrdinalIgnoreCase);

        private static bool IsThaiLanguage(string code) =>
            string.Equals(code.Trim().Split('-', '_')[0], "th", StringComparison.OrdinalIgnoreCase);

        private static bool IsValidSegmentationProfile(string profile, string languageCode) =>
            (profile == ChineseSegmenter.Profile && IsChineseLanguage(languageCode)) ||
            (profile == JapaneseSegmenter.Profile && IsJapaneseLanguage(languageCode)) ||
            (profile == ThaiSegmenter.Profile && IsThaiLanguage(languageCode));

        private async Task<bool> BookExists(int id, Guid userId)
        {
            return await _context.Books.AnyAsync(e => e.BookId == id && e.UserId == userId);
        }

        private async Task TriggerHardcoverProgressSyncAsync(Guid userId, int bookId)
        {
            if (!await MayQueueHardcoverSyncAsync(userId)) return;
            if (_hardcoverSyncChannel != null)
            {
                if (!_hardcoverSyncChannel.TryEnqueue(new HardcoverSyncRequest(userId, bookId)))
                {
                    _logger.LogWarning("Hardcover sync queue rejected progress sync for user {UserId}, book {BookId}.", userId, bookId);
                }
                return;
            }

            if (_hardcoverService == null)
            {
                return;
            }

            try
            {
                await _hardcoverService.SyncProgressAsync(userId, bookId, requireSyncEnabled: true, cancellationToken: CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Hardcover progress sync failed for book {BookId}", bookId);
            }
        }

        private async Task<bool> MayQueueHardcoverSyncAsync(Guid userId)
        {
            if (!PilotSession) return true;
            var services = HttpContext.RequestServices;
            if (services.GetService<Microsoft.Extensions.Options.IOptions<ExternalWritesOptions>>()?.Value.Disabled == true)
                return false;
            if (services.GetService<AccountRuntime>() is not { IsNewMode: true } runtime)
                return false;

            var activeOwners = AccountWorkEligibility.ActiveOwners(_context, runtime);
            var token = await _context.UserSettings.AsNoTracking()
                .Where(settings => settings.UserId == userId && settings.HardcoverSyncEnabled && activeOwners.Contains(settings.UserId))
                .Select(settings => settings.HardcoverApiToken).SingleOrDefaultAsync();
            return !string.IsNullOrWhiteSpace(token);
        }

        private sealed class StructuredEpubImportResult
        {
            public StructuredEpubImportResult(List<StructuredTextPart> parts, string plainText, string? coverImagePath)
            {
                Parts = parts;
                PlainText = plainText;
                CoverImagePath = coverImagePath;
            }

            public List<StructuredTextPart> Parts { get; }
            public string PlainText { get; }
            public string? CoverImagePath { get; }
        }

        private sealed class StructuredTextPart
        {
            public StructuredTextPart(List<ReaderContentBlock> blocks, string plainText)
            {
                Blocks = blocks;
                PlainText = plainText;
            }

            public List<ReaderContentBlock> Blocks { get; }
            public string PlainText { get; }
        }

        /// <summary>
        /// Import/split patterns, built once. As static <c>Regex.*</c> calls they went through the
        /// framework's 15-entry pattern cache, which the ~20 patterns of the per-tag loop kept evicting,
        /// so patterns were re-parsed during every import. A nested class so the controller's other
        /// endpoints don't pay for constructing them. Per-file/per-tag/per-block patterns are Compiled;
        /// the ones that run a few times per upload stay interpreted. Options are unchanged from the
        /// original call sites.
        /// </summary>
        private static class ImportRegex
        {
            public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
            private const RegexOptions Hot = RegexOptions.Compiled;

            public static readonly Regex HtmlToken = new(@"<img\b[^>]*>|</?[^>]+>|[^<]+", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex RubyAnnotationOpen = new(@"^<(rt|rp)\b(?![^>]*/>)", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex RubyAnnotationClose = new(@"^</(rt|rp)\s*>$", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex RubyContainerOpen = new(@"^<rtc\b(?![^>]*/>)", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex RubyContainerClose = new(@"^</rtc\s*>$", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex RubyBaseOrBoundaryTag = new(@"^(?:</?ruby\b|</?rb\b)", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex BrTag = new(@"^<br\s*/?>$", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex ImgTag = new(@"^<img\b", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex HeadingOpen = new(@"^<h[1-6]\b", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex HeadingClose = new(@"^</h[1-6]\s*>$", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex FigcaptionOpen = new(@"^<figcaption\b", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex FigcaptionClose = new(@"^</figcaption\s*>$", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex BlockOpen = new(@"^<(p|div|section|article|aside|header|footer|nav|figure|blockquote|pre|li|tr)\b", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex BlockClose = new(@"^</(p|div|section|article|aside|header|footer|nav|figure|blockquote|pre|li|tr)\s*>$", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex HrTag = new(@"^<hr\b", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex CellOpen = new(@"^<(td|th)\b", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex CellClose = new(@"^</(td|th)\s*>$", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex CaptionInlineTag = new(@"^</?(span|em|strong|b|i|small|a)\b", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex PageBreakStyle = new(@"(?:page-break-before\s*:\s*always|break-before\s*:\s*(?:page|always))", Hot | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex SentenceChunk = new(@"[^.!?…]+(?:[.!?…]+(?:""|”|'|’)?|$)", Hot, Timeout);
            public static readonly Regex HorizontalWhitespace = new(@"[ \t\f\v]+", Hot, Timeout);
            public static readonly Regex SpacesAroundNewline = new(@" *\n *", Hot, Timeout);
            public static readonly Regex ExcessNewlines = new(@"\n{3,}", Hot, Timeout);
            public static readonly Regex ParagraphBreak = new(@"\r?\n\s*\r?\n+", Hot, Timeout);
            public static readonly Regex SentenceBreak = new(@"(?<=[.!?])\s+", Hot, Timeout);

            // Book description (NormalizeEpubHtmlToText): once per upload.
            public static readonly Regex RubyAnnotationElement = new(@"<(?:rtc\b[^>]*>.*?(?:</rtc\s*>|(?=</?(?:ruby|rb|rtc|p|div|h[1-6]|li|td|th|blockquote)\b))|(?:rt|rp)\b[^>]*>.*?(?:</(?:rt|rp)\s*>|(?=</?(?:ruby|rb|rt|rp|rtc|p|div|h[1-6]|li|td|th|blockquote)\b)))", Hot | RegexOptions.Singleline | RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex BrTagAnywhere = new(@"<br\s*/?>", RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex DescriptionBlockClose = new(@"</(p|div|section|article|aside|header|footer|nav|figure|figcaption|blockquote|pre|li|h[1-6])\s*>", RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex TrClose = new(@"</(tr)\s*>", RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex HrTagAnywhere = new(@"<(hr)\b[^>]*>", RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex CellOpenAnywhere = new(@"<(td|th)\b[^>]*>", RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex CellCloseAnywhere = new(@"</(td|th)\s*>", RegexOptions.IgnoreCase, Timeout);
            public static readonly Regex AnyTag = new(@"<[^>]*>", RegexOptions.None, Timeout);

            // Artifact keys (title / file stem variants): a handful of short strings per upload.
            public static readonly Regex ArtifactTrailingSuffix = new(@"(?:_|-)(?:\d+|[a-f0-9]{6,}|part\d+|page\d+|copy)$", RegexOptions.None, Timeout);
            public static readonly Regex ArtifactAfterFormatToken = new(@"^(.+?_(?:epub|pdf|mobi|azw3))(?:_.+)$", RegexOptions.None, Timeout);
            public static readonly Regex ArtifactCommonSuffix = new(@"(?:_|-)?(?:epub|pdf|mobi|azw3|book|novel)$", RegexOptions.None, Timeout);
            public static readonly Regex UnderscoreRun = new(@"_+", RegexOptions.None, Timeout);
        }

        private sealed class EpubExtractionContext
        {
            public EpubExtractionContext(EpubBook book, string absoluteAssetRoot, string relativeAssetRoot)
                : this(book, absoluteAssetRoot, relativeAssetRoot, true, default)
            {
            }

            public EpubExtractionContext(EpubBook book, string absoluteAssetRoot, string relativeAssetRoot,
                bool allowSvg = true, CancellationToken cancellationToken = default)
            {
                Book = book;
                AbsoluteAssetRoot = absoluteAssetRoot;
                RelativeAssetRoot = relativeAssetRoot;
                AllowSvg = allowSvg;
                CancellationToken = cancellationToken;
            }

            public EpubBook Book { get; }
            public string AbsoluteAssetRoot { get; }
            public string RelativeAssetRoot { get; }
            public bool AllowSvg { get; }
            public CancellationToken CancellationToken { get; }
            public int NextImageIndex { get; set; } = 1;
            public Dictionary<string, string> SavedImages { get; } = new(StringComparer.OrdinalIgnoreCase);

            private HashSet<string>? _pageBreakClasses;
            /// <summary>
            /// CSS class names whose rules include page-break-before:always or break-before:page.
            /// Lazily built from all CSS content files in the EPUB.
            /// </summary>
            public HashSet<string> PageBreakClasses
            {
                get
                {
                    if (_pageBreakClasses == null)
                    {
                        var cssTexts = new List<string>();
                        try
                        {
                            foreach (var file in Book.Content.Css.Local)
                            {
                                cssTexts.Add(file.Content);
                            }
                        }
                        catch { /* EPUB may not have CSS */ }
                        _pageBreakClasses = ChapterDetectionService.BuildPageBreakClasses(cssTexts, CancellationToken);
                    }
                    return _pageBreakClasses;
                }
            }
        }

        private static bool TryValidateChapterGroupings(
            List<DetectedChapter> chapters,
            List<List<int>>? groupings,
            out string? error)
        {
            error = null;
            if (groupings == null || groupings.Count == 0) return true;
            if (groupings.Count > chapters.Count)
            {
                error = "Too many chapter groups.";
                return false;
            }
            var seen = new HashSet<int>();
            foreach (var group in groupings)
            {
                if (group == null || group.Count == 0)
                {
                    error = "Chapter groups cannot be empty.";
                    return false;
                }
                foreach (var idx in group)
                {
                    if (idx < 1 || idx > chapters.Count)
                    {
                        error = "Chapter grouping index is out of range.";
                        return false;
                    }
                    if (!seen.Add(idx))
                    {
                        error = "Chapter groupings cannot repeat chapters.";
                        return false;
                    }
                }
            }
            return true;
        }

        internal static string ClampTextTitle(string? title, string fallback, string? suffix = null)
        {
            const int maxLength = 200;
            var cleanSuffix = suffix ?? string.Empty;
            var clean = string.IsNullOrWhiteSpace(title) ? fallback : title.Trim();
            if (clean.Length + cleanSuffix.Length <= maxLength)
                return clean + cleanSuffix;
            var budget = Math.Max(0, maxLength - cleanSuffix.Length);
            if (budget > 0 && char.IsHighSurrogate(clean[budget - 1]))
                budget--;
            return clean[..budget] + cleanSuffix;
        }

        private List<DetectedChapter> ApplyChapterGroupings(
            List<DetectedChapter> chapters,
            List<List<int>>? groupings,
            List<string>? titles)
        {
            if (groupings == null || !groupings.Any()) return chapters;

            var mergedChapters = new List<DetectedChapter>();
            for (int g = 0; g < groupings.Count; g++)
            {
                var groupIndices = groupings[g];
                var groupChapters = new List<DetectedChapter>();
                var filePaths = new List<string>();

                foreach (var idx in groupIndices)
                {
                    // Convert 1-based index from UI to 0-based list index
                    int listIdx = idx - 1;
                    if (listIdx >= 0 && listIdx < chapters.Count)
                    {
                        var chap = chapters[listIdx];
                        groupChapters.Add(chap);
                        if (chap.FilePaths != null)
                        {
                            filePaths.AddRange(chap.FilePaths);
                        }
                    }
                }

                if (groupChapters.Any())
                {
                    var merged = new DetectedChapter
                    {
                        Title = ClampTextTitle(
                            titles != null && g < titles.Count && !string.IsNullOrWhiteSpace(titles[g])
                                ? titles[g]
                                : groupChapters.First().Title,
                            $"Part {mergedChapters.Count + 1}"),
                        Content = string.Join("\n\n", groupChapters.Select(c => c.Content).Where(t => !string.IsNullOrWhiteSpace(t))),
                        Blocks = groupChapters.Any(c => c.Blocks != null)
                            ? groupChapters.SelectMany(c => c.Blocks ?? new List<ReaderContentBlock>()).ToList()
                            : null,
                        FilePaths = filePaths.Any() ? filePaths.Distinct().ToList() : null
                    };
                    mergedChapters.Add(merged);
                }
            }

            return mergedChapters;
        }

        private List<DetectedChapter> SplitBookContent(
            string content,
            List<ReaderContentBlock>? epubBlocks,
            EpubBook? epubBook,
            string splitMethod,
            int maxSegmentSize,
            bool subSplitOversized)
        {
            var chapters = new List<DetectedChapter>();

            if (string.Equals(splitMethod, "chapter", StringComparison.OrdinalIgnoreCase))
            {
                if (epubBook != null)
                {
                    chapters = _chapterDetectionService.DetectChaptersFromEpubToc(epubBook);
                    if (chapters.Count > 1)
                    {
                        FillEpubChaptersContent(chapters, epubBook, epubBlocks);
                        chapters = _chapterDetectionService.ConsolidateFrontMatter(chapters);
                    }
                    else if (epubBlocks != null && epubBlocks.Any())
                    {
                        chapters = _chapterDetectionService.DetectChaptersFromEpubHeadings(epubBlocks);
                        // Fallback to page-break detection if heading detection only found "Start"
                        if (!chapters.Any(c => c.Title != "Start"))
                        {
                            var pbChapters = _chapterDetectionService.DetectChaptersFromPageBreaks(epubBlocks);
                            if (pbChapters.Any())
                            {
                                chapters = pbChapters;
                            }
                        }
                        chapters = _chapterDetectionService.ConsolidateFrontMatter(chapters);
                    }
                }
                else if (epubBlocks != null && epubBlocks.Any())
                {
                    chapters = _chapterDetectionService.DetectChaptersFromEpubHeadings(epubBlocks);
                    // Fallback to page-break detection if heading detection only found "Start"
                    if (!chapters.Any(c => c.Title != "Start"))
                    {
                        var pbChapters = _chapterDetectionService.DetectChaptersFromPageBreaks(epubBlocks);
                        if (pbChapters.Any())
                        {
                            chapters = pbChapters;
                        }
                        else
                        {
                            var sfChapters = _chapterDetectionService.DetectChaptersFromEpubSourceFiles(epubBlocks);
                            if (sfChapters.Any())
                            {
                                chapters = sfChapters;
                            }
                        }
                    }
                    chapters = _chapterDetectionService.ConsolidateFrontMatter(chapters);
                }
                else if (!string.IsNullOrWhiteSpace(content))
                {
                    chapters = _chapterDetectionService.DetectChaptersFromTextHeadings(content);
                    if (!chapters.Any(c => c.Title != "Start"))
                    {
                        chapters = _chapterDetectionService.DetectChaptersFromSectionBreaks(content);
                    }
                }

                // Consolidate empty/textless chapters (e.g. those consisting only of image blocks)
                chapters = _chapterDetectionService.ConsolidateEmptyChapters(chapters);
            }

            // Fallback if no chapters detected or if not splitting by chapter
            if (!chapters.Any())
            {
                if (epubBlocks != null && epubBlocks.Any())
                {
                    var parts = SplitStructuredContent(epubBlocks, splitMethod, maxSegmentSize);
                    for (int i = 0; i < parts.Count; i++)
                    {
                        chapters.Add(new DetectedChapter
                        {
                            Title = $"Part {i + 1}",
                            Content = parts[i].PlainText,
                            Blocks = parts[i].Blocks
                        });
                    }
                }
                else
                {
                    var textParts = SplitContent(content, splitMethod, maxSegmentSize);
                    for (int i = 0; i < textParts.Count; i++)
                    {
                        chapters.Add(new DetectedChapter
                        {
                            Title = $"Part {i + 1}",
                            Content = textParts[i]
                        });
                    }
                }
            }
            else if (subSplitOversized)
            {
                var subSplitChapters = new List<DetectedChapter>();
                foreach (var chap in chapters)
                {
                    if (chap.CharacterCount > maxSegmentSize)
                    {
                        if (chap.Blocks != null && chap.Blocks.Any())
                        {
                            var parts = SplitStructuredContent(chap.Blocks, "paragraph", maxSegmentSize);
                            if (parts.Count > 1)
                            {
                                for (int i = 0; i < parts.Count; i++)
                                {
                                    subSplitChapters.Add(new DetectedChapter
                                    {
                                        Title = ClampTextTitle(chap.Title, "Chapter", $" - Part {i + 1}"),
                                        Content = parts[i].PlainText,
                                        Blocks = parts[i].Blocks
                                    });
                                }
                                continue;
                            }
                        }
                        else
                        {
                            var textParts = SplitContent(chap.Content, "paragraph", maxSegmentSize);
                            if (textParts.Count > 1)
                            {
                                for (int i = 0; i < textParts.Count; i++)
                                {
                                    subSplitChapters.Add(new DetectedChapter
                                    {
                                        Title = ClampTextTitle(chap.Title, "Chapter", $" - Part {i + 1}"),
                                        Content = textParts[i]
                                    });
                                }
                                continue;
                            }
                        }
                    }
                    subSplitChapters.Add(chap);
                }
                chapters = subSplitChapters;
            }

            return chapters;
        }

        private SplitPreviewDto GetSplitPreview(
            string content,
            List<ReaderContentBlock>? epubBlocks,
            EpubBook? epubBook,
            string splitMethod,
            int maxSegmentSize,
            bool subSplitOversized)
        {
            var chapters = SplitBookContent(content, epubBlocks, epubBook, splitMethod, maxSegmentSize, subSplitOversized);
            
            string detectionMethod = "fallback-" + splitMethod.ToLower();
            if (string.Equals(splitMethod, "chapter", StringComparison.OrdinalIgnoreCase))
            {
                if (epubBook != null)
                {
                    var tocChapters = _chapterDetectionService.DetectChaptersFromEpubToc(epubBook);
                    if (tocChapters.Count > 1)
                    {
                        detectionMethod = "epub-toc";
                    }
                    else if (epubBlocks != null && epubBlocks.Any())
                    {
                        // DetectChaptersFromEpubHeadings always returns at least one chapter (titled "Start")
                        // when blocks exist, so we have to check for a real heading match.
                        var headingChapters = _chapterDetectionService.DetectChaptersFromEpubHeadings(epubBlocks);
                        if (headingChapters.Any(c => c.Title != "Start"))
                        {
                            detectionMethod = "epub-heading";
                        }
                        else
                        {
                            var pbChapters = _chapterDetectionService.DetectChaptersFromPageBreaks(epubBlocks);
                            if (pbChapters.Any())
                            {
                                detectionMethod = "epub-page-break";
                            }
                        }
                    }
                }
                else if (epubBlocks != null && epubBlocks.Any())
                {
                    var headingChapters = _chapterDetectionService.DetectChaptersFromEpubHeadings(epubBlocks);
                    if (headingChapters.Any(c => c.Title != "Start"))
                    {
                        detectionMethod = "epub-heading";
                    }
                    else
                    {
                        var pbChapters = _chapterDetectionService.DetectChaptersFromPageBreaks(epubBlocks);
                        if (pbChapters.Any())
                        {
                            detectionMethod = "epub-page-break";
                        }
                    }
                }
                else if (!string.IsNullOrWhiteSpace(content))
                {
                    var headingChapters = _chapterDetectionService.DetectChaptersFromTextHeadings(content);
                    if (headingChapters.Any(c => c.Title != "Start"))
                    {
                        detectionMethod = "text-heading";
                    }
                    else
                    {
                        var sectionChapters = _chapterDetectionService.DetectChaptersFromSectionBreaks(content);
                        if (sectionChapters.Any())
                        {
                            detectionMethod = "section-break";
                        }
                    }
                }
            }

            var previewDto = new SplitPreviewDto
            {
                DetectionMethod = detectionMethod,
                TotalCharacters = chapters.Sum(c => c.CharacterCount),
                Chapters = chapters.Select((c, idx) => new ChapterPreviewDto
                {
                    Index = idx + 1,
                    Title = c.Title,
                    CharacterCount = c.CharacterCount,
                    Snippet = c.Content.Length > 200 ? c.Content.Substring(0, 200) + "..." : c.Content
                }).ToList()
            };

            return previewDto;
        }

        private void FillEpubChaptersContent(List<DetectedChapter> chapters, EpubBook epubBook, List<ReaderContentBlock>? allBlocks)
        {
            if (allBlocks == null || !allBlocks.Any() || epubBook?.Navigation == null) return;

            foreach (var chap in chapters)
            {
                if (chap.FilePaths == null || !chap.FilePaths.Any()) continue;
                var filePathsSet = new HashSet<string>(chap.FilePaths, StringComparer.OrdinalIgnoreCase);

                chap.Blocks = allBlocks
                    .Where(b => b.Meta != null && 
                                b.Meta.TryGetValue("sourceFile", out var sourceFile) && 
                                filePathsSet.Contains(sourceFile))
                    .ToList();

                if (chap.Blocks.Any())
                {
                    chap.Content = BuildPlainTextFromBlocks(chap.Blocks);
                }
            }
        }

        private List<EpubNavigationItem> FlattenNavItems(List<EpubNavigationItem> items)
        {
            var result = new List<EpubNavigationItem>();
            if (items == null) return result;

            foreach (var item in items)
            {
                result.Add(item);
                if (item.NestedItems != null && item.NestedItems.Any())
                {
                    result.AddRange(FlattenNavItems(item.NestedItems));
                }
            }

            return result;
        }

        private (string content, List<ReaderContentBlock>? epubBlocks) ReconstructBookContent(Book book)
        {
            var texts = book.Texts.OrderBy(t => t.PartNumber).ToList();
            var hasStructured = texts.Any(t => !string.IsNullOrEmpty(t.StructuredContent));

            if (hasStructured)
            {
                var epubBlocks = new List<ReaderContentBlock>();
                foreach (var t in texts)
                {
                    if (!string.IsNullOrEmpty(t.StructuredContent))
                    {
                        try
                        {
                            var blocks = JsonSerializer.Deserialize<List<ReaderContentBlock>>(t.StructuredContent, StructuredContentJsonOptions);
                            if (blocks != null)
                            {
                                epubBlocks.AddRange(blocks);
                            }
                            else if (!string.IsNullOrEmpty(t.Content))
                            {
                                epubBlocks.Add(new ReaderContentBlock { Type = "paragraph", Text = t.Content });
                            }
                        }
                        catch (Exception)
                        {
                            if (!string.IsNullOrEmpty(t.Content))
                            {
                                epubBlocks.Add(new ReaderContentBlock { Type = "paragraph", Text = t.Content });
                            }
                        }
                    }
                    else if (!string.IsNullOrEmpty(t.Content))
                    {
                        epubBlocks.Add(new ReaderContentBlock { Type = "paragraph", Text = t.Content });
                    }
                }
                var content = BuildPlainTextFromBlocks(epubBlocks);
                return (content, epubBlocks);
            }
            else
            {
                var content = string.Join("\n\n", texts.Select(t => t.Content));
                return (content, null);
            }
        }
    }

    // DTO for Tag information
    public class TagDto
    {
        public int TagId { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    public class BookDto
    {
        public int BookId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string? CoverImagePath { get; set; }
        public string? Author { get; set; }
        public string? Isbn13 { get; set; }
        public string? Publisher { get; set; }
        public DateTime? ReleaseDate { get; set; }
        public int? PageCount { get; set; }
        public string LanguageName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public int PartCount { get; set; }
        public int FinishedPartCount { get; set; }
        public int? LastReadTextId { get; set; }
        public DateTime? LastReadAt { get; set; }
        public int TotalWords { get; set; }
        public int KnownWords { get; set; }
        public int LearningWords { get; set; }
        public DateTime? StatsUpdatedAt { get; set; }
        public int UnknownWords => Math.Max(TotalWords - KnownWords, 0);
        public double? UnknownWordPercentage =>
            TotalWords > 0 ? Math.Round((double)(TotalWords - KnownWords) / TotalWords * 100, 1) : (double?)null;
        public bool IsFinished { get; set; }
        public int? HardcoverBookId { get; set; }
        public int? HardcoverEditionId { get; set; }
        public string? HardcoverSlug { get; set; }
        public int? HardcoverUserBookId { get; set; }
        public DateTime? HardcoverMatchedAt { get; set; }
        public DateTime? HardcoverLastSyncedAt { get; set; }
        public double CompletionPercentage => PartCount > 0 ?
            Math.Round((double)FinishedPartCount / PartCount * 100, 1) : (IsFinished ? 100 : 0);
        public List<string> Tags { get; set; } = new List<string>(); // Added Tags
        public int? FolderId { get; set; }
        public int SortOrder { get; set; }
    }

    public sealed class UndoBookFinishRequest
    {
        public required DateTimeOffset FinishedAt { get; init; }
    }

    public class BookDetailDto
    {
        public int BookId { get; set; }
        public int? FolderId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string? CoverImagePath { get; set; }
        public string? Author { get; set; }
        public string? Isbn13 { get; set; }
        public string? Publisher { get; set; }
        public DateTime? ReleaseDate { get; set; }
        public int? PageCount { get; set; }
        public string LanguageName { get; set; } = string.Empty;
        public int LanguageId { get; set; }
        public DateTime CreatedAt { get; set; }
        public int? LastReadTextId { get; set; }
        public int? HardcoverBookId { get; set; }
        public int? HardcoverEditionId { get; set; }
        public string? HardcoverSlug { get; set; }
        public int? HardcoverUserBookId { get; set; }
        public DateTime? HardcoverMatchedAt { get; set; }
        public DateTime? HardcoverLastSyncedAt { get; set; }
        public int TotalWords { get; set; }
        public int KnownWords { get; set; }
        public int LearningWords { get; set; }
        public DateTime? StatsUpdatedAt { get; set; }
        public bool IsFinished { get; set; }
        public DateTime? RereadStartedAt { get; set; }
        public DateTime? UndoFinishAt { get; set; }
        public int UnknownWords => Math.Max(TotalWords - KnownWords, 0);
        public double? UnknownWordPercentage =>
            TotalWords > 0 ? Math.Round((double)(TotalWords - KnownWords) / TotalWords * 100, 1) : (double?)null;
        public List<TextPartDto> Parts { get; set; } = new List<TextPartDto>();
        public List<TagDto> Tags { get; set; } = new List<TagDto>();
        public List<AudiobookTrackDto> AudiobookTracks { get; set; } = new List<AudiobookTrackDto>(); // Added for Audiobook feature
    }

    // DTO for Audiobook Track details
    public class AudiobookTrackDto
    {
        public int TrackId { get; set; }
        public string FilePath { get; set; } = string.Empty;
        public int TrackNumber { get; set; }
        public double? Duration { get; set; }
    }

    public class TextPartDto
    {
        public int TextId { get; set; }
        public string Title { get; set; } = string.Empty;
        public int PartNumber { get; set; }
        public DateTime CreatedAt { get; set; }
        public bool IsFinished { get; set; }
        public int TotalWords { get; set; }
        public int KnownWords { get; set; }
        public DateTime? StatsUpdatedAt { get; set; }
        public int UnknownWords => Math.Max(TotalWords - KnownWords, 0);
        public double? UnknownWordPercentage =>
            TotalWords > 0 ? Math.Round((double)(TotalWords - KnownWords) / TotalWords * 100, 1) : (double?)null;
    }

    public class CreateBookDto
    {
        [Required]
        [StringLength(200)]
        public string Title { get; set; } = string.Empty;
        
        [StringLength(1000)]
        public string Description { get; set; } = string.Empty;
        
        [Required]
        public int LanguageId { get; set; }
        
        public string Content { get; set; } = string.Empty;

        [StringLength(32)]
        public string? SegmentationProfile { get; set; }
        
        [Required]
        public string SplitMethod { get; set; } = "paragraph"; // paragraph, sentence, length, chapter
        
        [Required]
        [Range(500, 50000)]
        public int MaxSegmentSize { get; set; } = 3000; // Default max characters per segment
        public bool SubSplitOversized { get; set; } = false;
        public List<string> Tags { get; set; } = new List<string>(); // Added Tags
        public List<string>? ChapterTitles { get; set; }
        public List<List<int>>? ChapterGroupings { get; set; }
        // Library folder to file the new book in; null = library root.
        public int? FolderId { get; set; }
    }

    public class UpdateLastReadDto
    {
        [Required]
        public int TextId { get; set; }
        // Client timestamp for last-write-wins; lets a late offline replay be
        // rejected when the server already holds a newer last-read marker.
        public DateTime? ClientUpdatedAt { get; set; }
    }

    public class CompleteLessonDto
    {
        [Required]
        public int TextId { get; set; }
        [StringLength(64)] public string? ClientEventId { get; set; }
        public bool Repeat { get; set; }
        [StringLength(64)] public string? SourceRevision { get; set; }
    }

    public class BookStatsDto
    {
        public int TotalWords { get; set; }
        public int KnownWords { get; set; }
        public int LearningWords { get; set; }
        public double CompletionPercentage { get; set; }
        public bool IsFinished { get; set; }
    }

    public sealed class FinishBookRequest
    {
        public decimal? Rating { get; set; }
    }

    public class NextLessonDto
    {
        public int? TextId { get; set; }
    }

    public class UpdateBookDto
    {
        [Required]
        [StringLength(200)]
        public string Title { get; set; } = string.Empty;

        // Add other fields if they should be updatable, e.g.:
        [StringLength(1000)]
        public string? Description { get; set; } // Uncommented Description
        public List<string> Tags { get; set; } = new List<string>(); // Added Tags
    }

    // DTO for Book Upload Request
    public class UploadBookDto
    {
        [Required]
        public int LanguageId { get; set; }

        public List<string>? Tags { get; set; } // Optional tags

        [Required]
        public IFormFile File { get; set; } = null!; // The uploaded file

        [StringLength(32)]
        public string? SegmentationProfile { get; set; }

        // Optional: Allow overriding title extracted from file
        [StringLength(200)]
        public string? TitleOverride { get; set; }

        // Optional: Allow specifying split method and size for upload
        [Required]
        public string SplitMethod { get; set; } = "paragraph"; // Default

        [Required]
        [Range(500, 50000)]
        public int MaxSegmentSize { get; set; } = 3000; // Default
        public bool SubSplitOversized { get; set; } = false;
        public List<string>? ChapterTitles { get; set; }
        public string? ChapterGroupingsJson { get; set; }
        // Library folder to file the new book in; null = library root.
        public int? FolderId { get; set; }
    }

    // DTO for Audiobook Upload
    public class UploadAudiobookDto
    {
        [Required]
        public List<IFormFile> Files { get; set; } = new List<IFormFile>();
    }

    public class SplitPreviewDto
    {
        public List<ChapterPreviewDto> Chapters { get; set; } = new List<ChapterPreviewDto>();
        public int TotalCharacters { get; set; }
        public string DetectionMethod { get; set; } = string.Empty; // "epub-toc", "epub-heading", "text-heading", "section-break", "fallback-paragraph"
    }

    public class ChapterPreviewDto
    {
        public int Index { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Snippet { get; set; } = string.Empty; // First ~200 chars
        public int CharacterCount { get; set; }
        public int EstimatedWordCount { get; set; }
    }

    public class ReSplitRequestDto
    {
        [Required]
        public string SplitMethod { get; set; } = "chapter";
        
        [Required]
        [Range(500, 50000)]
        public int MaxSegmentSize { get; set; } = 3000;
        
        public bool SubSplitOversized { get; set; } = false;
        
        public List<string>? ChapterTitles { get; set; }
        public List<List<int>>? ChapterGroupings { get; set; }
    }
}
