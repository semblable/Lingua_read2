using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Utilities;
using Microsoft.Extensions.Logging;

namespace LinguaReadApi.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class FoldersController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly ILogger<FoldersController> _logger;
        private readonly IWebHostEnvironment? _env;

        public FoldersController(AppDbContext context, ILogger<FoldersController> logger, IWebHostEnvironment? env = null)
        {
            _context = context;
            _logger = logger;
            _env = env;
        }

        /// <summary>Where uploaded media lives; tests point it at a temp directory. Null is the app's wwwroot.</summary>
        internal string? WebRoot { get; init; }
        private string EffectiveWebRoot => WebRoot ?? (!string.IsNullOrEmpty(_env?.WebRootPath)
            ? _env.WebRootPath
            : _env != null
                ? Path.Combine(_env.ContentRootPath, "wwwroot")
                : Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"));
        private bool PilotSession => ControllerContext.HttpContext?.User.Identity?.AuthenticationType == AccountSessions.Scheme;

        // GET: api/folders
        [HttpGet]
        public async Task<ActionResult<IEnumerable<FolderDto>>> GetFolders()
        {
            var userId = GetUserId();

            var folders = await _context.Folders
                .Where(f => f.UserId == userId)
                .OrderBy(f => f.SortOrder)
                .Select(f => new FolderDto
                {
                    FolderId = f.FolderId,
                    Name = f.Name,
                    ParentFolderId = f.ParentFolderId,
                    SortOrder = f.SortOrder,
                    Color = f.Color,
                    LanguageId = f.LanguageId,
                    CreatedAt = f.CreatedAt,
                    ItemCount = f.Texts.Count(t => t.Tag != "srs-story" && t.BookId == null) + f.Books.Count + f.ChildFolders.Count
                })
                .ToListAsync();

            return folders;
        }

        // GET: api/folders/library?folderId=
        [HttpGet("library")]
        public async Task<ActionResult<LibraryContentsDto>> GetLibraryContents(
            [FromQuery] int? folderId = null)
        {
            var userId = GetUserId();

            // Build breadcrumbs
            var breadcrumbs = new List<BreadcrumbDto>();
            FolderDto? currentFolder = null;

            if (folderId.HasValue)
            {
                var folder = await _context.Folders
                    .Where(f => f.FolderId == folderId.Value && f.UserId == userId)
                    .Select(f => new FolderDto
                    {
                        FolderId = f.FolderId,
                        Name = f.Name,
                        ParentFolderId = f.ParentFolderId,
                        SortOrder = f.SortOrder,
                        Color = f.Color,
                        LanguageId = f.LanguageId,
                        CreatedAt = f.CreatedAt,
                        ItemCount = 0
                    })
                    .FirstOrDefaultAsync();

                if (folder == null)
                    return NotFound("Folder not found");

                // A news feed's folder gets a "Browse articles" button in the Library.
                folder.NewsFeedId = await _context.NewsFeeds
                    .Where(f => f.FolderId == folder.FolderId && f.UserId == userId)
                    .OrderBy(f => f.NewsFeedId)
                    .Select(f => (int?)f.NewsFeedId)
                    .FirstOrDefaultAsync();

                currentFolder = folder;
                breadcrumbs = BuildFolderChain(await LoadFolderLookupAsync(userId), folderId);
            }

            // Get child folders
            var folders = await _context.Folders
                .Where(f => f.UserId == userId && f.ParentFolderId == folderId)
                .OrderBy(f => f.SortOrder)
                .ThenBy(f => f.Name)
                .Select(f => new FolderDto
                {
                    FolderId = f.FolderId,
                    Name = f.Name,
                    ParentFolderId = f.ParentFolderId,
                    SortOrder = f.SortOrder,
                    Color = f.Color,
                    LanguageId = f.LanguageId,
                    CreatedAt = f.CreatedAt,
                    ItemCount = f.Texts.Count(t => t.Tag != "srs-story" && t.BookId == null) + f.Books.Count + f.ChildFolders.Count
                })
                .ToListAsync();

            // Get books in this folder
            var books = await _context.Books
                .Where(b => b.UserId == userId && b.FolderId == folderId)
                .Include(b => b.Language)
                .Include(b => b.Texts)
                .Include(b => b.BookTags).ThenInclude(bt => bt.Tag)
                .AsSplitQuery()
                .OrderBy(b => b.SortOrder)
                .ThenByDescending(b => b.CreatedAt)
                .Select(b => new LibraryBookDto
                {
                    BookId = b.BookId,
                    Title = b.Title,
                    Author = b.Author,
                    Description = b.Description,
                    CoverImagePath = b.CoverImagePath,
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
                    SortOrder = b.SortOrder,
                    FolderId = b.FolderId,
                    Tags = b.BookTags.Where(bt => bt.Tag.UserId == userId).Select(bt => bt.Tag.Name).ToList()
                })
                .ToListAsync();

            // Get standalone texts in this folder (not part of a book, not srs-story)
            var texts = await _context.Texts
                .Where(t => t.UserId == userId && t.BookId == null && t.Tag != "srs-story" && t.FolderId == folderId)
                .Include(t => t.Language)
                .OrderBy(t => t.SortOrder)
                .ThenByDescending(t => t.CreatedAt)
                .Select(t => new LibraryTextDto
                {
                    TextId = t.TextId,
                    Title = t.Title,
                    LanguageName = t.Language.Name,
                    CreatedAt = t.CreatedAt,
                    LastAccessedAt = t.LastAccessedAt,
                    Tag = t.Tag,
                    IsAudioLesson = t.IsAudioLesson,
                    IsFinished = t.IsFinished,
                    SortOrder = t.SortOrder,
                    FolderId = t.FolderId,
                    TotalWords = t.TotalWords,
                    KnownWords = t.KnownWords,
                    StatsUpdatedAt = t.StatsUpdatedAt,
                    ImagePath = t.ImagePath
                })
                .ToListAsync();

            var textIds = texts.Select(t => t.TextId).ToList();
            var studyCounts = await _context.LessonStudyEvents
                .Where(e => e.UserId == userId && textIds.Contains(e.SourceTextId) && e.CountsTowardStatistics)
                .GroupBy(e => e.SourceTextId)
                .Select(g => new
                {
                    TextId = g.Key,
                    Read = g.Sum(e => e.Kind == "read" || e.Kind == "read-set" ? (long)e.PassTenths : 0L),
                    Listen = g.Sum(e => e.Kind == "listen" || e.Kind == "list-set" || e.Kind == "playback" ? (long)e.PassTenths : 0L)
                }).ToDictionaryAsync(c => c.TextId);
            foreach (var text in texts)
            {
                if (!studyCounts.TryGetValue(text.TextId, out var counts)) continue;
                text.ReadCount = counts.Read / 10m;
                text.ListenCount = counts.Listen / 10m;
            }

            return new LibraryContentsDto
            {
                CurrentFolder = currentFolder,
                Breadcrumbs = breadcrumbs,
                Folders = folders,
                Books = books,
                Texts = texts
            };
        }

        private const int MinSearchLength = 2;
        private const int SearchLimitPerType = 20;

        // GET: api/folders/search?q=&excludeFolderId=
        // Finds folders, books (title or author) and standalone texts anywhere in the library, each
        // with the path of the folder it lives in, so the Library can point at matches outside the
        // folder being viewed. excludeFolderId leaves out that folder and what sits directly in it
        // (0 = the library root), which the Library already shows; left in, those matches would use
        // up the per-type limit and push the ones elsewhere out.
        [HttpGet("search")]
        public async Task<ActionResult<LibrarySearchResultDto>> SearchLibrary(
            [FromQuery] string? q = null, [FromQuery] int? excludeFolderId = null)
        {
            var userId = GetUserId();
            var query = q?.Trim() ?? string.Empty;
            if (query.Length < MinSearchLength)
                return new LibrarySearchResultDto();

            var exclude = excludeFolderId >= 0;
            int? excludedFolder = excludeFolderId > 0 ? excludeFolderId : null;

            // One row past the limit tells whether there were more.
            var folders = await FoldersMatching(_context.Folders, query)
                .Where(f => f.UserId == userId &&
                            (!exclude || (f.ParentFolderId != excludedFolder && f.FolderId != excludedFolder)))
                .OrderBy(f => f.Name)
                .Take(SearchLimitPerType + 1)
                .Select(f => new { f.FolderId, f.Name, f.ParentFolderId })
                .ToListAsync();

            // Books and texts carry what the Library's filters look at (language, tag, type, status,
            // comprehension), so the matches elsewhere can be filtered like the folder's own items.
            var books = await BooksMatching(_context.Books, query)
                .Where(b => b.UserId == userId && (!exclude || b.FolderId != excludedFolder))
                .OrderBy(b => b.Title)
                .Take(SearchLimitPerType + 1)
                .Select(b => new
                {
                    b.BookId, b.Title, b.Author, LanguageName = b.Language.Name, b.FolderId,
                    b.IsFinished, b.TotalWords, b.KnownWords,
                    Tags = b.BookTags.Where(bt => bt.Tag.UserId == userId).Select(bt => bt.Tag.Name).ToList()
                })
                .ToListAsync();

            var texts = await TextsMatching(_context.Texts, query)
                .Where(t => t.UserId == userId && t.BookId == null && t.Tag != "srs-story" &&
                            (!exclude || t.FolderId != excludedFolder))
                .OrderBy(t => t.Title)
                .Take(SearchLimitPerType + 1)
                .Select(t => new
                {
                    t.TextId, t.Title, LanguageName = t.Language.Name, t.IsAudioLesson, t.FolderId,
                    t.Tag, t.IsFinished, t.TotalWords, t.KnownWords
                })
                .ToListAsync();

            var lookup = await LoadFolderLookupAsync(userId);
            string PathOf(int? id) => string.Join(" / ", BuildFolderChain(lookup, id).Select(c => c.Name));

            return new LibrarySearchResultDto
            {
                HasMore = folders.Count > SearchLimitPerType || books.Count > SearchLimitPerType ||
                          texts.Count > SearchLimitPerType,
                Folders = folders.Take(SearchLimitPerType).Select(f => new LibrarySearchFolderDto
                {
                    FolderId = f.FolderId,
                    Name = f.Name,
                    ParentFolderId = f.ParentFolderId,
                    FolderPath = PathOf(f.ParentFolderId)
                }).ToList(),
                Books = books.Take(SearchLimitPerType).Select(b => new LibrarySearchBookDto
                {
                    BookId = b.BookId,
                    Title = b.Title,
                    Author = b.Author,
                    LanguageName = b.LanguageName,
                    Tags = b.Tags,
                    IsFinished = b.IsFinished,
                    TotalWords = b.TotalWords,
                    KnownWords = b.KnownWords,
                    FolderId = b.FolderId,
                    FolderPath = PathOf(b.FolderId)
                }).ToList(),
                Texts = texts.Take(SearchLimitPerType).Select(t => new LibrarySearchTextDto
                {
                    TextId = t.TextId,
                    Title = t.Title,
                    LanguageName = t.LanguageName,
                    IsAudioLesson = t.IsAudioLesson,
                    Tag = t.Tag,
                    IsFinished = t.IsFinished,
                    TotalWords = t.TotalWords,
                    KnownWords = t.KnownWords,
                    FolderId = t.FolderId,
                    FolderPath = PathOf(t.FolderId)
                }).ToList()
            };
        }

        // The search ignores case and accents (SearchText), so "sancao" finds "Sob sanção". Contains
        // becomes strpos on Npgsql, so % and _ in the query are literal.
        internal static IQueryable<Folder> FoldersMatching(IQueryable<Folder> folders, string query) =>
            folders.Where(f => SearchText.Fold(f.Name).Contains(SearchText.Fold(query)));

        internal static IQueryable<Book> BooksMatching(IQueryable<Book> books, string query) =>
            books.Where(b => SearchText.Fold(b.Title).Contains(SearchText.Fold(query)) ||
                             (b.Author != null && SearchText.Fold(b.Author).Contains(SearchText.Fold(query))));

        internal static IQueryable<Text> TextsMatching(IQueryable<Text> texts, string query) =>
            texts.Where(t => SearchText.Fold(t.Title).Contains(SearchText.Fold(query)));

        // POST: api/folders
        [HttpPost]
        public async Task<ActionResult<FolderDto>> CreateFolder(CreateFolderDto dto)
        {
            var userId = GetUserId();

            var name = dto.Name?.Trim() ?? string.Empty;
            if (FolderNameError(name) is { } nameError)
                return BadRequest(nameError);
            if (dto.Color?.Length > MaxFolderColorLength)
                return BadRequest("Folder color is too long");

            // Validate parent folder belongs to user
            if (dto.ParentFolderId.HasValue && !await _context.UserOwnsFolderAsync(userId, dto.ParentFolderId.Value))
                return BadRequest("Parent folder not found");

            // Get max sort order in target location
            var maxSortOrder = await GetMaxSortOrderInFolder(userId, dto.ParentFolderId);

            var folder = new Folder
            {
                Name = name,
                ParentFolderId = dto.ParentFolderId,
                Color = string.IsNullOrEmpty(dto.Color) ? null : dto.Color,
                LanguageId = dto.LanguageId,
                UserId = userId,
                SortOrder = maxSortOrder + 1,
                CreatedAt = DateTime.UtcNow
            };

            _context.Folders.Add(folder);
            await _context.SaveChangesAsync();

            return CreatedAtAction(nameof(GetFolders), new FolderDto
            {
                FolderId = folder.FolderId,
                Name = folder.Name,
                ParentFolderId = folder.ParentFolderId,
                SortOrder = folder.SortOrder,
                Color = folder.Color,
                LanguageId = folder.LanguageId,
                CreatedAt = folder.CreatedAt,
                ItemCount = 0
            });
        }

        // PUT: api/folders/5
        [HttpPut("{id}")]
        public async Task<IActionResult> UpdateFolder(int id, UpdateFolderDto dto)
        {
            var userId = GetUserId();

            var folder = await _context.Folders
                .FirstOrDefaultAsync(f => f.FolderId == id && f.UserId == userId);

            if (folder == null)
                return NotFound();

            if (dto.Name != null)
            {
                var name = dto.Name.Trim();
                if (FolderNameError(name) is { } nameError)
                    return BadRequest(nameError);
                folder.Name = name;
            }
            if (dto.Color?.Length > MaxFolderColorLength)
                return BadRequest("Folder color is too long");
            if (dto.Color != null) folder.Color = dto.Color == "" ? null : dto.Color;
            if (dto.ParentFolderId.HasValue)
            {
                // Prevent moving a folder into itself or its descendants
                if (dto.ParentFolderId.Value == id)
                    return BadRequest("Cannot move folder into itself");

                if (dto.ParentFolderId.Value != 0)
                {
                    if (!await _context.UserOwnsFolderAsync(userId, dto.ParentFolderId.Value))
                        return BadRequest("Target parent folder not found");

                    if (await WouldCreateCycle(id, dto.ParentFolderId.Value, userId))
                        return BadRequest("Cannot move a folder into its own descendant");
                }

                int? targetParent = dto.ParentFolderId.Value == 0 ? null : dto.ParentFolderId.Value;
                if (folder.ParentFolderId != targetParent)
                {
                    folder.SortOrder = await GetMaxSortOrderInFolder(userId, targetParent) + 1;
                    folder.ParentFolderId = targetParent;
                }
            }

            await _context.SaveChangesAsync();
            return NoContent();
        }

        // DELETE: api/folders/5
        [HttpDelete("{id}")]
        public async Task<IActionResult> DeleteFolder(int id)
        {
            var userId = GetUserId();

            var folder = await _context.Folders
                .FirstOrDefaultAsync(f => f.FolderId == id && f.UserId == userId);

            if (folder == null)
                return NotFound();

            await ReparentFolderContents(userId, folder);

            _context.Folders.Remove(folder);
            await _context.SaveChangesAsync();

            return NoContent();
        }

        // DELETE: api/folders/delete-items
        [HttpDelete("delete-items")]
        public async Task<IActionResult> DeleteItems([FromQuery] string? textIds = null, [FromQuery] string? bookIds = null, [FromQuery] string? folderIds = null)
        {
            var userId = GetUserId();

            // Parse comma-separated IDs, ignoring any non-integer values
            var textIdList = textIds?.Split(',').Select(s => int.TryParse(s, out var id) ? (int?)id : null).Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList() ?? new List<int>();
            var bookIdList = bookIds?.Split(',').Select(s => int.TryParse(s, out var id) ? (int?)id : null).Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList() ?? new List<int>();
            var folderIdList = folderIds?.Split(',').Select(s => int.TryParse(s, out var id) ? (int?)id : null).Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList() ?? new List<int>();

            // Media paths are collected before the delete so they can be removed from disk once the
            // database change has committed. Without this the Library grid — the usual way books are
            // deleted — leaves every EPUB image, audiobook track and cover on the volume forever.
            var audioFilePathsToDelete = new List<string>();
            var bookIdsToDelete = new List<int>();
            var textIdsToDelete = new List<int>();

            var texts = textIdList.Any()
                ? await _context.Texts.Where(t => textIdList.Contains(t.TextId) && t.UserId == userId).ToListAsync()
                : [];
            var books = bookIdList.Any()
                ? await _context.Books.Where(b => bookIdList.Contains(b.BookId) && b.UserId == userId).ToListAsync()
                : [];
            var foldersToDelete = folderIdList.Any()
                ? await _context.Folders.Where(f => folderIdList.Contains(f.FolderId) && f.UserId == userId).ToListAsync()
                : [];
            if (PilotSession && (texts.Count != textIdList.Count || books.Count != bookIdList.Count ||
                foldersToDelete.Count != folderIdList.Count))
            {
                return NotFound();
            }

            // Delete texts (and their TextWords via cascade)
            if (texts.Any())
            {
                audioFilePathsToDelete.AddRange(texts
                    .Where(t => t.IsAudioLesson && !string.IsNullOrEmpty(t.AudioFilePath))
                    .Select(t => t.AudioFilePath!));
                textIdsToDelete.AddRange(texts.Select(t => t.TextId));
                _context.Texts.RemoveRange(texts);
            }

            // Delete books (and their texts via cascade)
            if (books.Any())
            {
                bookIdsToDelete.AddRange(books.Select(b => b.BookId));

                // A book's lessons go with it via cascade, so their audio files have to go too.
                var bookAudioPaths = await _context.Texts
                    .Where(t => t.BookId != null && bookIdsToDelete.Contains(t.BookId.Value)
                             && t.UserId == userId && t.IsAudioLesson && t.AudioFilePath != null)
                    .Select(t => t.AudioFilePath!)
                    .ToListAsync();
                audioFilePathsToDelete.AddRange(bookAudioPaths);

                _context.Books.RemoveRange(books);
            }

            // Delete folders (move contents to parent first)
            if (folderIdList.Any())
            {
                var folderById = foldersToDelete.ToDictionary(f => f.FolderId);
                foreach (var fId in folderIdList)
                {
                    if (!folderById.TryGetValue(fId, out var folder)) continue;

                    await ReparentFolderContents(userId, folder);

                    _context.Folders.Remove(folder);
                }
            }

            await _context.SaveChangesAsync();

            // Best-effort, after the commit: a disk failure here must not undo the delete.
            foreach (var bookId in bookIdsToDelete)
            {
                BookAssetStorage.DeleteBookAssets(userId, bookId, _logger, EffectiveWebRoot);
            }
            // A lesson can be listed both directly and via its book; deleting twice would log a
            // spurious "not found on disk" warning for the second pass.
            foreach (var audioPath in audioFilePathsToDelete.Distinct())
            {
                BookAssetStorage.DeleteAudioLessonFile(audioPath, _logger, EffectiveWebRoot);
            }
            // News articles' lead photos. A book's own texts are never news articles.
            BookAssetStorage.DeleteNewsImages(userId, textIdsToDelete, _logger, EffectiveWebRoot);

            return NoContent();
        }

        // PUT: api/folders/move-items
        [HttpPut("move-items")]
        public async Task<IActionResult> MoveItems(MoveItemsDto dto)
        {
            var userId = GetUserId();

            // Validate target folder if specified
            if (dto.TargetFolderId.HasValue && !await _context.UserOwnsFolderAsync(userId, dto.TargetFolderId.Value))
                return BadRequest("Target folder not found");

            var requestedTextIds = dto.TextIds?.Distinct().ToList() ?? [];
            var requestedBookIds = dto.BookIds?.Distinct().ToList() ?? [];
            var requestedFolderIds = dto.FolderIds?.Distinct().ToList() ?? [];

            var texts = requestedTextIds.Count > 0
                ? await _context.Texts.Where(t => requestedTextIds.Contains(t.TextId) && t.UserId == userId && t.BookId == null).ToListAsync()
                : [];
            var books = requestedBookIds.Count > 0
                ? await _context.Books.Where(b => requestedBookIds.Contains(b.BookId) && b.UserId == userId).ToListAsync()
                : [];
            var folders = requestedFolderIds.Count > 0
                ? await _context.Folders.Where(f => requestedFolderIds.Contains(f.FolderId) && f.UserId == userId).ToListAsync()
                : [];

            if (PilotSession && (texts.Count != requestedTextIds.Count || books.Count != requestedBookIds.Count ||
                folders.Count != requestedFolderIds.Count))
                return NotFound();

            if (requestedFolderIds.Count > 0 && dto.TargetFolderId.HasValue)
            {
                foreach (var fId in requestedFolderIds)
                {
                    if (fId == dto.TargetFolderId.Value) continue;
                    if (await WouldCreateCycle(fId, dto.TargetFolderId.Value, userId))
                        return BadRequest($"Cannot move a folder into its own descendant");
                }
            }

            // Everything moved goes after what is already in the target, in one running order: each
            // type reading the target's maximum on its own would hand out the same numbers again,
            // since nothing is saved until the end.
            var maxSort = await GetMaxSortOrderInFolder(userId, dto.TargetFolderId);

            // Move texts
            foreach (var text in texts)
            {
                text.FolderId = dto.TargetFolderId;
                text.SortOrder = ++maxSort;
            }

            // Move books
            foreach (var book in books)
            {
                book.FolderId = dto.TargetFolderId;
                book.SortOrder = ++maxSort;
            }

            // Move folders
            foreach (var folder in folders)
            {
                // Prevent moving folder into itself
                if (folder.FolderId == dto.TargetFolderId) continue;
                folder.ParentFolderId = dto.TargetFolderId;
                folder.SortOrder = ++maxSort;
            }

            await _context.SaveChangesAsync();
            return NoContent();
        }

        // PUT: api/folders/reorder
        [HttpPut("reorder")]
        public async Task<IActionResult> ReorderItems(ReorderItemsDto dto)
        {
            var userId = GetUserId();

            if (dto.Items == null || !dto.Items.Any())
                return BadRequest("No items to reorder");

            // Group by type and update sort orders. Only rows that really sit in dto.FolderId are
            // touched: a reorder sent while the client still showed another folder's items must not
            // rewrite that folder's order.
            Dictionary<int, int> OrdersFor(string type) => dto.Items
                .Where(i => i.Type == type)
                .GroupBy(i => i.Id)
                .ToDictionary(g => g.Key, g => g.Last().SortOrder);

            var folderOrders = OrdersFor("folder");
            var bookOrders = OrdersFor("book");
            var textOrders = OrdersFor("text");

            var folders = folderOrders.Count > 0
                ? await _context.Folders.Where(f => folderOrders.Keys.Contains(f.FolderId) && f.UserId == userId && f.ParentFolderId == dto.FolderId).ToListAsync()
                : [];
            var books = bookOrders.Count > 0
                ? await _context.Books.Where(b => bookOrders.Keys.Contains(b.BookId) && b.UserId == userId && b.FolderId == dto.FolderId).ToListAsync()
                : [];
            var texts = textOrders.Count > 0
                ? await _context.Texts.Where(t => textOrders.Keys.Contains(t.TextId) && t.UserId == userId && t.FolderId == dto.FolderId && t.BookId == null).ToListAsync()
                : [];

            if (PilotSession && (folders.Count != folderOrders.Count || books.Count != bookOrders.Count ||
                texts.Count != textOrders.Count))
                return NotFound();

            foreach (var folder in folders)
                folder.SortOrder = folderOrders[folder.FolderId];

            foreach (var book in books)
                book.SortOrder = bookOrders[book.BookId];

            foreach (var text in texts)
                text.SortOrder = textOrders[text.TextId];

            await _context.SaveChangesAsync();
            return NoContent();
        }

        private const int MaxFolderNameLength = 200;
        private const int MaxFolderColorLength = 20;

        // Folder names are trimmed first; the column is varchar(200).
        private static string? FolderNameError(string name) =>
            name.Length == 0 ? "Folder name is required"
            : name.Length > MaxFolderNameLength ? $"Folder name must be at most {MaxFolderNameLength} characters"
            : null;

        private sealed record FolderNode(int FolderId, string Name, int? ParentFolderId);

        // All of the user's folders in one query, for walking parent chains without N+1 lookups.
        private async Task<Dictionary<int, FolderNode>> LoadFolderLookupAsync(Guid userId)
        {
            return await _context.Folders
                .Where(f => f.UserId == userId)
                .Select(f => new FolderNode(f.FolderId, f.Name, f.ParentFolderId))
                .ToDictionaryAsync(f => f.FolderId);
        }

        // Root-to-folder chain for folderId (empty for the library root).
        private static List<BreadcrumbDto> BuildFolderChain(IReadOnlyDictionary<int, FolderNode> lookup, int? folderId)
        {
            var chain = new List<BreadcrumbDto>();
            var visited = new HashSet<int>();
            var current = folderId;
            while (current.HasValue)
            {
                if (!visited.Add(current.Value)) break; // prevent infinite loop on corrupt data
                if (!lookup.TryGetValue(current.Value, out var node)) break;
                chain.Insert(0, new BreadcrumbDto { FolderId = node.FolderId, Name = node.Name });
                current = node.ParentFolderId;
            }
            return chain;
        }

        private async Task ReparentFolderContents(Guid userId, Folder folder)
        {
            var parent = folder.ParentFolderId;
            var maxSort = await GetMaxSortOrderInFolder(userId, parent);
            // Include moves made earlier in the same bulk deletion, before SaveChanges.
            maxSort = new[] { maxSort,
                _context.Folders.Local.Where(f => f.UserId == userId && f.ParentFolderId == parent).Select(f => f.SortOrder).DefaultIfEmpty(-1).Max(),
                _context.Books.Local.Where(b => b.UserId == userId && b.FolderId == parent).Select(b => b.SortOrder).DefaultIfEmpty(-1).Max(),
                _context.Texts.Local.Where(t => t.UserId == userId && t.FolderId == parent && t.BookId == null).Select(t => t.SortOrder).DefaultIfEmpty(-1).Max()
            }.Max();
            var folders = await _context.Folders.Where(f => f.UserId == userId && f.ParentFolderId == folder.FolderId).ToListAsync();
            foreach (var child in folders.Concat(_context.Folders.Local).DistinctBy(f => f.FolderId)
                .Where(f => f.UserId == userId && f.ParentFolderId == folder.FolderId && _context.Entry(f).State != EntityState.Deleted)
                .OrderBy(f => f.SortOrder).ThenBy(f => f.FolderId).ToList())
            { child.ParentFolderId = parent; child.SortOrder = ++maxSort; }
            var texts = await _context.Texts.Where(t => t.UserId == userId && t.FolderId == folder.FolderId).ToListAsync();
            foreach (var text in texts.Concat(_context.Texts.Local).DistinctBy(t => t.TextId)
                .Where(t => t.UserId == userId && t.FolderId == folder.FolderId && _context.Entry(t).State != EntityState.Deleted)
                .OrderBy(t => t.SortOrder).ThenBy(t => t.TextId).ToList())
            { text.FolderId = parent; text.SortOrder = ++maxSort; }
            var books = await _context.Books.Where(b => b.UserId == userId && b.FolderId == folder.FolderId).ToListAsync();
            foreach (var book in books.Concat(_context.Books.Local).DistinctBy(b => b.BookId)
                .Where(b => b.UserId == userId && b.FolderId == folder.FolderId && _context.Entry(b).State != EntityState.Deleted)
                .OrderBy(b => b.SortOrder).ThenBy(b => b.BookId).ToList())
            { book.FolderId = parent; book.SortOrder = ++maxSort; }
        }

        private Task<int> GetMaxSortOrderInFolder(Guid userId, int? folderId) =>
            LibrarySortOrder.MaxAsync(_context, userId, folderId);

        // Returns true if moving movingFolderId to targetParentId would create a cycle
        // (i.e., targetParentId is a descendant of movingFolderId)
        private async Task<bool> WouldCreateCycle(int movingFolderId, int targetParentId, Guid userId)
        {
            var visited = new HashSet<int>();
            int? current = targetParentId;
            while (current.HasValue)
            {
                if (!visited.Add(current.Value)) return false; // existing cycle guard
                if (current.Value == movingFolderId) return true;
                current = await _context.Folders
                    .Where(f => f.FolderId == current.Value && f.UserId == userId)
                    .Select(f => f.ParentFolderId)
                    .FirstOrDefaultAsync();
            }
            return false;
        }

        private Guid GetUserId()
        {
            var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userIdClaim) || !Guid.TryParse(userIdClaim, out var userId))
            {
                throw new UnauthorizedAccessException("User ID not found or invalid in token.");
            }
            return userId;
        }
    }

    // DTOs
    public class FolderDto
    {
        public int FolderId { get; set; }
        public string Name { get; set; } = string.Empty;
        public int? ParentFolderId { get; set; }
        public int SortOrder { get; set; }
        public string? Color { get; set; }
        public int? LanguageId { get; set; }
        public DateTime CreatedAt { get; set; }
        public int ItemCount { get; set; }
        // The news feed whose articles go here. Only filled for the Library's current folder.
        public int? NewsFeedId { get; set; }
    }

    public class BreadcrumbDto
    {
        public int FolderId { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    public class LibraryContentsDto
    {
        public FolderDto? CurrentFolder { get; set; }
        public List<BreadcrumbDto> Breadcrumbs { get; set; } = new();
        public List<FolderDto> Folders { get; set; } = new();
        public List<LibraryBookDto> Books { get; set; } = new();
        public List<LibraryTextDto> Texts { get; set; } = new();
    }

    public class LibraryBookDto
    {
        public int BookId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string? Author { get; set; }
        public DateTime CreatedAt { get; set; }
        public string Description { get; set; } = string.Empty;
        public string? CoverImagePath { get; set; }
        public string LanguageName { get; set; } = string.Empty;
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
        public int SortOrder { get; set; }
        public int? FolderId { get; set; }
        public List<string> Tags { get; set; } = new();
        public double CompletionPercentage => PartCount > 0
            ? Math.Round((double)FinishedPartCount / PartCount * 100, 1) : 0;
    }

    public class LibraryTextDto
    {
        public int TextId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string LanguageName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public DateTime? LastAccessedAt { get; set; }
        public string? Tag { get; set; }
        public bool IsAudioLesson { get; set; }
        public bool IsFinished { get; set; }
        public decimal ReadCount { get; set; }
        public decimal ListenCount { get; set; }
        public int SortOrder { get; set; }
        public int? FolderId { get; set; }
        public int TotalWords { get; set; }
        public int KnownWords { get; set; }
        public DateTime? StatsUpdatedAt { get; set; }
        // The card's picture (a news article's lead photo), relative to wwwroot.
        public string? ImagePath { get; set; }
        public int UnknownWords => Math.Max(TotalWords - KnownWords, 0);
        public double? UnknownWordPercentage =>
            TotalWords > 0 ? Math.Round((double)(TotalWords - KnownWords) / TotalWords * 100, 1) : (double?)null;
    }

    public class LibrarySearchResultDto
    {
        // True when a type had more matches than the per-type limit returns.
        public bool HasMore { get; set; }
        public List<LibrarySearchFolderDto> Folders { get; set; } = new();
        public List<LibrarySearchBookDto> Books { get; set; } = new();
        public List<LibrarySearchTextDto> Texts { get; set; } = new();
    }

    // FolderPath is the containing folder's path ("A / B"); empty = library root.
    public class LibrarySearchFolderDto
    {
        public int FolderId { get; set; }
        public string Name { get; set; } = string.Empty;
        public int? ParentFolderId { get; set; }
        public string FolderPath { get; set; } = string.Empty;
    }

    public class LibrarySearchBookDto
    {
        public int BookId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string? Author { get; set; }
        public string LanguageName { get; set; } = string.Empty;
        public List<string> Tags { get; set; } = new();
        public bool IsFinished { get; set; }
        public int TotalWords { get; set; }
        public int KnownWords { get; set; }
        public int? FolderId { get; set; }
        public string FolderPath { get; set; } = string.Empty;
    }

    public class LibrarySearchTextDto
    {
        public int TextId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string LanguageName { get; set; } = string.Empty;
        public bool IsAudioLesson { get; set; }
        public string? Tag { get; set; }
        public bool IsFinished { get; set; }
        public int TotalWords { get; set; }
        public int KnownWords { get; set; }
        public int? FolderId { get; set; }
        public string FolderPath { get; set; } = string.Empty;
    }

    public class CreateFolderDto
    {
        [Required]
        [StringLength(200)]
        public string Name { get; set; } = string.Empty;
        public int? ParentFolderId { get; set; }
        [StringLength(20)]
        public string? Color { get; set; }
        public int? LanguageId { get; set; }
    }

    public class UpdateFolderDto
    {
        [StringLength(200)]
        public string? Name { get; set; }
        [StringLength(20)]
        public string? Color { get; set; }
        // null = no change; 0 = move to root (library root); positive int = target folder ID
        public int? ParentFolderId { get; set; }
    }

    public class MoveItemsDto
    {
        public List<int>? TextIds { get; set; }
        public List<int>? BookIds { get; set; }
        public List<int>? FolderIds { get; set; }
        public int? TargetFolderId { get; set; }
    }

    public class ReorderItemsDto
    {
        public int? FolderId { get; set; }
        public List<ReorderItemDto> Items { get; set; } = new();
    }

    public class ReorderItemDto
    {
        public int Id { get; set; }
        public string Type { get; set; } = string.Empty; // "folder", "book", "text"
        public int SortOrder { get; set; }
    }
}
