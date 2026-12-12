using System.Security.Claims;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LinguaReadApi.Tests;

/// <summary>
/// The Library grid's organising endpoints: reorder, move, folder create/rename and search.
/// DeleteItems has its own file.
/// </summary>
public class FoldersControllerLibraryTests
{
    private const int RootBook = 1;
    private const int FolderBook = 2;
    private const int RootText = 10;
    private const int FolderText = 11;
    private const int BookPart = 12;
    private const int FolderA = 100;
    private const int FolderB = 101;
    private const int ChildOfA = 200;

    [Fact]
    public async Task Library_ReturnsStudyTotalsForVisibleTextsAndOnlyTheCurrentUser()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);
        context.LessonStudyEvents.AddRange(
            new LessonStudyEvent { UserId = userId, SourceTextId = RootText, Kind = "read", PassTenths = 10, ClientEventId = "read" },
            new LessonStudyEvent { UserId = userId, SourceTextId = RootText, Kind = "read-set", PassTenths = 15, ClientEventId = "adjust" },
            new LessonStudyEvent { UserId = userId, SourceTextId = RootText, Kind = "playback", PassTenths = 6, ClientEventId = "playback" },
            new LessonStudyEvent { UserId = userId, SourceTextId = RootText, Kind = "read", CountsTowardStatistics = false, ClientEventId = "reset" },
            new LessonStudyEvent { UserId = Guid.NewGuid(), SourceTextId = RootText, Kind = "read", ClientEventId = "other-user" });
        await context.SaveChangesAsync();
        var root = (await CreateController(context, userId).GetLibraryContents()).Value!;
        var text = Assert.Single(root.Texts);
        Assert.Equal(2.5m, text.ReadCount);
        Assert.Equal(0.6m, text.ListenCount);
        var folder = (await CreateController(context, userId).GetLibraryContents(FolderA)).Value!;
        Assert.Equal(0, Assert.Single(folder.Texts).ReadCount);
    }

    [Fact]
    public async Task ReorderItems_UpdatesItemsInTheRequestedFolder()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);
        var controller = CreateController(context, userId);

        var result = await controller.ReorderItems(new ReorderItemsDto
        {
            FolderId = null,
            Items =
            {
                new ReorderItemDto { Id = FolderB, Type = "folder", SortOrder = 0 },
                new ReorderItemDto { Id = FolderA, Type = "folder", SortOrder = 1 },
                new ReorderItemDto { Id = RootBook, Type = "book", SortOrder = 5 },
                new ReorderItemDto { Id = RootText, Type = "text", SortOrder = 7 }
            }
        });

        Assert.IsType<NoContentResult>(result);
        context.ChangeTracker.Clear();
        Assert.Equal(0, (await context.Folders.FindAsync(FolderB))!.SortOrder);
        Assert.Equal(1, (await context.Folders.FindAsync(FolderA))!.SortOrder);
        Assert.Equal(5, (await context.Books.FindAsync(RootBook))!.SortOrder);
        Assert.Equal(7, (await context.Texts.FindAsync(RootText))!.SortOrder);
    }

    [Fact]
    public async Task ReorderItems_IgnoresItemsThatAreNotInTheRequestedFolder()
    {
        // A reorder sent while the grid still showed another folder (or a stale tab) must not
        // rewrite the order of items that live somewhere else.
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);
        var controller = CreateController(context, userId);

        var result = await controller.ReorderItems(new ReorderItemsDto
        {
            FolderId = null,
            Items =
            {
                new ReorderItemDto { Id = ChildOfA, Type = "folder", SortOrder = 9 },
                new ReorderItemDto { Id = FolderBook, Type = "book", SortOrder = 9 },
                new ReorderItemDto { Id = FolderText, Type = "text", SortOrder = 9 },
                new ReorderItemDto { Id = BookPart, Type = "text", SortOrder = 9 }
            }
        });

        Assert.IsType<NoContentResult>(result);
        context.ChangeTracker.Clear();
        Assert.Equal(3, (await context.Folders.FindAsync(ChildOfA))!.SortOrder);
        Assert.Equal(3, (await context.Books.FindAsync(FolderBook))!.SortOrder);
        Assert.Equal(3, (await context.Texts.FindAsync(FolderText))!.SortOrder);
        Assert.Equal(3, (await context.Texts.FindAsync(BookPart))!.SortOrder);
    }

    [Fact]
    public async Task ReorderItems_IgnoresAnotherUsersItems()
    {
        await using var context = CreateContext();
        var ownerId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        Seed(context, ownerId);
        var controller = CreateController(context, otherId);

        await controller.ReorderItems(new ReorderItemsDto
        {
            FolderId = null,
            Items = { new ReorderItemDto { Id = RootBook, Type = "book", SortOrder = 42 } }
        });

        context.ChangeTracker.Clear();
        Assert.Equal(3, (await context.Books.FindAsync(RootBook))!.SortOrder);
    }

    [Fact]
    public async Task SearchLibrary_MatchesTitlesAndAuthors_CaseInsensitively()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);
        var controller = CreateController(context, userId);

        var byAuthor = (await controller.SearchLibrary("AUTORA")).Value!;
        Assert.Equal(new[] { RootBook }, byAuthor.Books.Select(b => b.BookId));
        Assert.Equal("Ana Autora", byAuthor.Books[0].Author);

        var byTitle = (await controller.SearchLibrary("foldered")).Value!;
        Assert.Equal(new[] { FolderBook }, byTitle.Books.Select(b => b.BookId));
        Assert.Equal(new[] { FolderText }, byTitle.Texts.Select(t => t.TextId));
        Assert.Equal("Alpha", byTitle.Books[0].FolderPath);
        Assert.Equal(FolderA, byTitle.Texts[0].FolderId);
    }

    [Fact]
    public async Task SearchLibrary_IgnoresAccents()
    {
        // Typed without a Portuguese, French or German keyboard.
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);
        context.Folders.Add(new Folder { FolderId = 300, UserId = userId, Name = "Músicas" });
        context.Books.Add(new Book { BookId = 30, UserId = userId, LanguageId = 1, Title = "Sob sanção", Author = "José Saramago" });
        context.Books.Add(new Book { BookId = 31, UserId = userId, LanguageId = 1, Title = "Straße der Ölsardinen" });
        context.Texts.Add(new Text { TextId = 40, UserId = userId, LanguageId = 1, Title = "Être ou ne pas être", Content = "x" });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var controller = CreateController(context, userId);

        Assert.Equal(new[] { 30 }, (await controller.SearchLibrary("sob sancao")).Value!.Books.Select(b => b.BookId));
        Assert.Equal(new[] { 30 }, (await controller.SearchLibrary("JOSE SARAMAGO")).Value!.Books.Select(b => b.BookId));
        Assert.Equal(new[] { 31 }, (await controller.SearchLibrary("strasse")).Value!.Books.Select(b => b.BookId));
        Assert.Equal(new[] { 300 }, (await controller.SearchLibrary("MUSICAS")).Value!.Folders.Select(f => f.FolderId));
        Assert.Equal(new[] { 40 }, (await controller.SearchLibrary("etre")).Value!.Texts.Select(t => t.TextId));
        // A query with the accents still finds them.
        Assert.Equal(new[] { 30 }, (await controller.SearchLibrary("Sanção")).Value!.Books.Select(b => b.BookId));
    }

    [Fact]
    public async Task SearchLibrary_SkipsBookPartsSrsStoriesAndOtherUsers()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        Seed(context, userId);
        context.Texts.Add(new Text { TextId = 30, UserId = userId, LanguageId = 1, Title = "Root story", Content = "x", Tag = "srs-story" });
        context.Texts.Add(new Text { TextId = 31, UserId = otherId, LanguageId = 1, Title = "Root other", Content = "x" });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var result = (await CreateController(context, userId).SearchLibrary("root")).Value!;

        Assert.Equal(new[] { RootBook }, result.Books.Select(b => b.BookId));
        Assert.Equal(new[] { RootText }, result.Texts.Select(t => t.TextId));
        Assert.Equal(string.Empty, result.Texts[0].FolderPath);
    }

    [Fact]
    public async Task SearchLibrary_GivesAFolderTheParentsPath()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);

        var result = (await CreateController(context, userId).SearchLibrary("chi")).Value!;

        var folder = Assert.Single(result.Folders);
        Assert.Equal(ChildOfA, folder.FolderId);
        Assert.Equal(FolderA, folder.ParentFolderId);
        Assert.Equal("Alpha", folder.FolderPath);
    }

    [Fact]
    public async Task SearchLibrary_LeavesOutWhatSitsInTheExcludedFolder()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);
        var controller = CreateController(context, userId);

        var everywhere = (await controller.SearchLibrary("book")).Value!;
        Assert.Equal(new[] { FolderBook, RootBook }, everywhere.Books.Select(b => b.BookId));

        // 0 is the library root.
        var outsideRoot = (await controller.SearchLibrary("book", excludeFolderId: 0)).Value!;
        Assert.Equal(new[] { FolderBook }, outsideRoot.Books.Select(b => b.BookId));
        Assert.Equal(new[] { ChildOfA }, (await controller.SearchLibrary("chi", excludeFolderId: 0)).Value!.Folders.Select(f => f.FolderId));

        var outsideA = (await controller.SearchLibrary("book", excludeFolderId: FolderA)).Value!;
        Assert.Equal(new[] { RootBook }, outsideA.Books.Select(b => b.BookId));
        Assert.Empty((await controller.SearchLibrary("chi", excludeFolderId: FolderA)).Value!.Folders);
        Assert.Equal(new[] { RootText }, (await controller.SearchLibrary("text", excludeFolderId: FolderA)).Value!.Texts.Select(t => t.TextId));
        // Nor the folder being viewed itself.
        Assert.Empty((await controller.SearchLibrary("alpha", excludeFolderId: FolderA)).Value!.Folders);
        // A negative id excludes nothing.
        Assert.Equal(2, (await controller.SearchLibrary("book", excludeFolderId: -1)).Value!.Books.Count);
    }

    [Fact]
    public async Task SearchLibrary_SaysWhenATypeHadMoreMatchesThanTheLimit()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);
        for (var i = 0; i < 20; i++)
            context.Texts.Add(new Text { TextId = 1000 + i, UserId = userId, LanguageId = 1, Title = $"Many {i:D2}", Content = "x" });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var controller = CreateController(context, userId);

        var exactlyTheLimit = (await controller.SearchLibrary("many")).Value!;
        Assert.Equal(20, exactlyTheLimit.Texts.Count);
        Assert.False(exactlyTheLimit.HasMore);

        context.Texts.Add(new Text { TextId = 1020, UserId = userId, LanguageId = 1, Title = "Many 20", Content = "x" });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var overTheLimit = (await controller.SearchLibrary("many")).Value!;
        Assert.Equal(20, overTheLimit.Texts.Count);
        Assert.True(overTheLimit.HasMore);
    }

    [Fact]
    public async Task SearchLibrary_CarriesWhatTheLibraryFiltersOn()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);
        context.Tags.Add(new Tag { TagId = 1, UserId = userId, Name = "novel", NormalizedName = "novel" });
        context.BookTags.Add(new BookTag { BookId = RootBook, TagId = 1 });
        var book = await context.Books.FindAsync(RootBook);
        book!.IsFinished = true;
        book.TotalWords = 100;
        book.KnownWords = 90;
        var text = await context.Texts.FindAsync(RootText);
        text!.Tag = "news";
        text.TotalWords = 50;
        text.KnownWords = 10;
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var result = (await CreateController(context, userId).SearchLibrary("root")).Value!;

        var foundBook = Assert.Single(result.Books);
        Assert.Equal(new[] { "novel" }, foundBook.Tags);
        Assert.Equal((true, 100, 90), (foundBook.IsFinished, foundBook.TotalWords, foundBook.KnownWords));
        var foundText = Assert.Single(result.Texts);
        Assert.Equal(("news", false, 50, 10), (foundText.Tag, foundText.IsFinished, foundText.TotalWords, foundText.KnownWords));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" o ")]
    public async Task SearchLibrary_IgnoresQueriesShorterThanTwoCharacters(string? query)
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);

        var result = (await CreateController(context, userId).SearchLibrary(query)).Value!;

        Assert.Empty(result.Folders);
        Assert.Empty(result.Books);
        Assert.Empty(result.Texts);
    }

    [Fact]
    public async Task GetLibraryContents_IncludesAuthorAndReadingDates()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);
        var lastOpened = new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
        var text = await context.Texts.FindAsync(RootText);
        text!.LastAccessedAt = lastOpened;
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var contents = (await CreateController(context, userId).GetLibraryContents()).Value!;

        var book = Assert.Single(contents.Books);
        Assert.Equal("Ana Autora", book.Author);
        Assert.NotEqual(default, book.CreatedAt);
        Assert.Equal(lastOpened, Assert.Single(contents.Texts).LastAccessedAt);
    }

    [Fact]
    public async Task GetLibraryContents_GivesATextsCardPicture_AndMarksANewsFeedsFolder()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);
        var article = (await context.Texts.FindAsync(FolderText))!;
        article.ImagePath = $"epub_assets/{userId}/news/{FolderText}.jpg";
        context.NewsFeeds.Add(new NewsFeed { NewsFeedId = 7, UserId = userId, Url = "https://news.example.com/rss", Title = "Alpha", LanguageId = 1, FolderId = FolderA });
        // Another user's feed pointing at a folder id means nothing here.
        context.NewsFeeds.Add(new NewsFeed { NewsFeedId = 8, UserId = Guid.NewGuid(), Url = "https://news.example.com/rss", Title = "Beta", LanguageId = 1, FolderId = FolderB });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var controller = CreateController(context, userId);

        var feedFolder = (await controller.GetLibraryContents(FolderA)).Value!;
        var otherFolder = (await controller.GetLibraryContents(FolderB)).Value!;
        var root = (await controller.GetLibraryContents()).Value!;

        Assert.Equal(7, feedFolder.CurrentFolder!.NewsFeedId);
        Assert.Equal($"epub_assets/{userId}/news/{FolderText}.jpg", Assert.Single(feedFolder.Texts).ImagePath);
        Assert.Null(otherFolder.CurrentFolder!.NewsFeedId);
        Assert.Null(Assert.Single(root.Texts).ImagePath);
        // Child folders don't carry it; only the folder being shown does.
        Assert.All(root.Folders, f => Assert.Null(f.NewsFeedId));
    }

    [Fact]
    public async Task GetLibraryContents_BuildsTheBreadcrumbChain()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);

        var contents = (await CreateController(context, userId).GetLibraryContents(ChildOfA)).Value!;

        Assert.Equal(new[] { "Alpha", "Child" }, contents.Breadcrumbs.Select(b => b.Name));
    }

    [Fact]
    public async Task MoveItems_PutsMovedFoldersAfterTheTargetsItems()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);

        var result = await CreateController(context, userId).MoveItems(new MoveItemsDto
        {
            FolderIds = [FolderB],
            TargetFolderId = FolderA
        });

        Assert.IsType<NoContentResult>(result);
        context.ChangeTracker.Clear();
        var moved = (await context.Folders.FindAsync(FolderB))!;
        Assert.Equal(FolderA, moved.ParentFolderId);
        // Folder A already holds items with sort order 3.
        Assert.Equal(4, moved.SortOrder);
    }

    [Fact]
    public async Task MoveItems_GivesEverythingMovedItsOwnPlaceAfterTheTargetsItems()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);

        await CreateController(context, userId).MoveItems(new MoveItemsDto
        {
            TextIds = [RootText],
            BookIds = [RootBook],
            FolderIds = [FolderB],
            TargetFolderId = FolderA
        });

        context.ChangeTracker.Clear();
        // Folder A already holds items with sort order 3; the moved ones follow, one order each.
        Assert.Equal(4, (await context.Texts.FindAsync(RootText))!.SortOrder);
        Assert.Equal(5, (await context.Books.FindAsync(RootBook))!.SortOrder);
        Assert.Equal(6, (await context.Folders.FindAsync(FolderB))!.SortOrder);
    }

    [Fact]
    public async Task MoveItems_LeavesBookPartsInTheirBook()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);

        await CreateController(context, userId).MoveItems(new MoveItemsDto
        {
            TextIds = [RootText, BookPart],
            TargetFolderId = FolderB
        });

        context.ChangeTracker.Clear();
        Assert.Equal(FolderB, (await context.Texts.FindAsync(RootText))!.FolderId);
        Assert.Null((await context.Texts.FindAsync(BookPart))!.FolderId);
    }

    [Fact]
    public async Task MoveItems_RejectsMovingAFolderIntoItsOwnDescendant()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);

        var result = await CreateController(context, userId).MoveItems(new MoveItemsDto
        {
            FolderIds = [FolderA],
            TargetFolderId = ChildOfA
        });

        Assert.IsType<BadRequestObjectResult>(result);
        context.ChangeTracker.Clear();
        Assert.Null((await context.Folders.FindAsync(FolderA))!.ParentFolderId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task CreateFolder_RejectsABlankName(string name)
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);

        var result = await CreateController(context, userId).CreateFolder(new CreateFolderDto { Name = name });

        Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Equal(3, await context.Folders.CountAsync());
    }

    [Fact]
    public async Task CreateFolder_RejectsANameLongerThanTheColumn()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);

        var result = await CreateController(context, userId).CreateFolder(new CreateFolderDto { Name = new string('x', 201) });

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    [Fact]
    public async Task CreateFolder_TrimsTheName()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);

        var result = await CreateController(context, userId).CreateFolder(new CreateFolderDto { Name = "  Novels  ", Color = "" });

        var created = Assert.IsType<CreatedAtActionResult>(result.Result);
        Assert.Equal("Novels", ((FolderDto)created.Value!).Name);
        context.ChangeTracker.Clear();
        var folder = await context.Folders.SingleAsync(f => f.Name == "Novels");
        Assert.Null(folder.Color);
    }

    [Fact]
    public async Task UpdateFolder_RejectsABlankNameOrAnOverlongColor()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        Seed(context, userId);
        var controller = CreateController(context, userId);

        Assert.IsType<BadRequestObjectResult>(await controller.UpdateFolder(FolderA, new UpdateFolderDto { Name = " " }));
        Assert.IsType<BadRequestObjectResult>(await controller.UpdateFolder(FolderA, new UpdateFolderDto { Color = new string('c', 21) }));

        context.ChangeTracker.Clear();
        var folder = (await context.Folders.FindAsync(FolderA))!;
        Assert.Equal("Alpha", folder.Name);
        Assert.Null(folder.Color);
    }

    // ---- helpers ----

    internal static void Seed(AppDbContext context, Guid userId)
    {
        context.Users.Add(new User { Id = userId, UserName = "tester", Email = "tester@example.com" });
        context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "ES" });

        // Root: folders A and B, one book, one text. Folder A: child folder, one book, one text.
        context.Folders.Add(new Folder { FolderId = FolderA, UserId = userId, Name = "Alpha", SortOrder = 3 });
        context.Folders.Add(new Folder { FolderId = FolderB, UserId = userId, Name = "Beta", SortOrder = 3 });
        context.Folders.Add(new Folder { FolderId = ChildOfA, UserId = userId, Name = "Child", ParentFolderId = FolderA, SortOrder = 3 });

        context.Books.Add(new Book { BookId = RootBook, UserId = userId, LanguageId = 1, Title = "Root book", Author = "Ana Autora", SortOrder = 3 });
        context.Books.Add(new Book { BookId = FolderBook, UserId = userId, LanguageId = 1, Title = "Foldered book", FolderId = FolderA, SortOrder = 3 });

        context.Texts.Add(new Text { TextId = RootText, UserId = userId, LanguageId = 1, Title = "Root text", Content = "hola", SortOrder = 3 });
        context.Texts.Add(new Text { TextId = FolderText, UserId = userId, LanguageId = 1, Title = "Foldered text", Content = "hola", FolderId = FolderA, SortOrder = 3 });
        // A book part sits at the root (FolderId null) but is not a Library item.
        context.Texts.Add(new Text { TextId = BookPart, UserId = userId, LanguageId = 1, BookId = FolderBook, Title = "Root book part", Content = "hola", SortOrder = 3 });

        context.SaveChanges();
        context.ChangeTracker.Clear();
    }

    internal static FoldersController CreateController(AppDbContext context, Guid userId)
    {
        return new FoldersController(context, NullLogger<FoldersController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, userId.ToString())
                    ], "TestAuth"))
                }
            }
        };
    }

    internal static AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new AppDbContext(options);
    }
}
