using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using VersOne.Epub;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LinguaReadApi.Tests
{
    public class BooksControllerChapterTests
    {
        [Fact]
        public void PreviewSplitManual_NoContent_ReturnsBadRequest()
        {
            using var context = CreateContext();
            var userId = Guid.NewGuid();
            var controller = CreateController(context, userId);

            var dto = new CreateBookDto { Content = "" };
            var result = controller.PreviewSplitManual(dto);

            Assert.IsType<BadRequestObjectResult>(result.Result);
        }

        [Fact]
        public void PreviewSplitManual_ValidContent_ReturnsSplitPreview()
        {
            using var context = CreateContext();
            var userId = Guid.NewGuid();
            var controller = CreateController(context, userId);

            var dto = new CreateBookDto
            {
                Content = "Chapter 1: The Beginning\nContent here.\n\nChapter 2: The Next Step\nMore content.",
                SplitMethod = "chapter",
                MaxSegmentSize = 3000,
                SubSplitOversized = true
            };

            var result = controller.PreviewSplitManual(dto);

            var okResult = Assert.IsType<OkObjectResult>(result.Result);
            var preview = Assert.IsType<SplitPreviewDto>(okResult.Value);
            
            Assert.Equal("text-heading", preview.DetectionMethod);
            Assert.Equal(2, preview.Chapters.Count);
            Assert.Equal("The Beginning", preview.Chapters[0].Title);
            Assert.Equal("The Next Step", preview.Chapters[1].Title);
        }

        [Fact]
        public async Task EpubPreviewAndUpload_SkipCommentedNavigationEnd_AndSplitOnCssBreak()
        {
            await using var context = CreateContext();
            var userId = Guid.NewGuid();
            SeedUserAndLanguage(context, userId);
            var webRoot = Path.Combine(Path.GetTempPath(), $"lingua-epub-{Guid.NewGuid():N}");
            try
            {
                var controller = CreateController(context, userId, webRoot);
                using var epub = BuildEpubWithCommentAndCssBreak();
                var upload = new UploadBookDto
                {
                    LanguageId = 1,
                    SplitMethod = "chapter",
                    File = new FormFile(epub, 0, epub.Length, "File", "reading.epub"),
                };

                var previewResult = await controller.PreviewSplit(upload);
                var preview = Assert.IsType<SplitPreviewDto>(Assert.IsType<OkObjectResult>(previewResult.Result).Value);
                Assert.Equal("epub-page-break", preview.DetectionMethod);
                string[] expected = ["Opening passage.", "A second passage."];
                Assert.Equal(expected, preview.Chapters.Select(chapter => chapter.Snippet));

                var importResult = await controller.UploadBook(upload);
                var book = Assert.IsType<BookDto>(Assert.IsType<CreatedAtActionResult>(importResult.Result).Value);
                var content = await context.Texts.Where(text => text.BookId == book.BookId)
                    .OrderBy(text => text.PartNumber).Select(text => text.Content).ToListAsync();
                Assert.Equal(expected, content);
            }
            finally
            {
                if (Directory.Exists(webRoot)) Directory.Delete(webRoot, recursive: true);
            }
        }

        private static MemoryStream BuildEpubWithCommentAndCssBreak()
        {
            var stream = new MemoryStream();
            using (var epub = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                void WriteEntry(string path, string content, CompressionLevel compression = CompressionLevel.Optimal)
                {
                    using var writer = new StreamWriter(epub.CreateEntry(path, compression).Open(), new UTF8Encoding(false));
                    writer.Write(content);
                }

                WriteEntry("mimetype", "application/epub+zip", CompressionLevel.NoCompression);
                WriteEntry("META-INF/container.xml", """
                    <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                      <rootfiles><rootfile full-path="content.opf" media-type="application/oebps-package+xml"/></rootfiles>
                    </container>
                    """);
                WriteEntry("content.opf", """
                    <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id">
                      <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                        <dc:title>Sample novel</dc:title><dc:language>en</dc:language><dc:identifier id="id">test-novel</dc:identifier>
                      </metadata>
                      <manifest>
                        <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                        <item id="reading" href="reading.xhtml" media-type="application/xhtml+xml"/>
                        <item id="style" href="style.css" media-type="text/css"/>
                      </manifest>
                      <spine><itemref idref="reading"/></spine>
                    </package>
                    """);
                WriteEntry("nav.xhtml", """
                    <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
                      <body><nav epub:type="toc"><ol><li><a href="reading.xhtml">Reading</a></li></ol></nav></body>
                    </html>
                    """);
                WriteEntry("reading.xhtml", """
                    <html xmlns="http://www.w3.org/1999/xhtml">
                      <head><link rel="stylesheet" href="style.css"/></head>
                      <body>
                        <nav><!-- </nav> --><p>Contents only.</p></nav>
                        <p>Opening passage.</p><p class="chapter">A second passage.</p>
                      </body>
                    </html>
                    """);
                WriteEntry("style.css", """
                    @media print { .chapter { content: "{"; /* } */ break-before: page; } }
                    .next { page-break-before: always; }
                    """);
            }
            stream.Position = 0;
            return stream;
        }

        [Fact]
        public async Task PreviewReSplitBook_ValidRequest_ReconstructsAndAppliesCustomTitles()
        {
            await using var context = CreateContext();
            var userId = Guid.NewGuid();
            SeedUserAndLanguage(context, userId);
            
            // Seed a book with two existing text parts
            var book = new Book { BookId = 10, UserId = userId, LanguageId = 1, Title = "My Novel" };
            context.Books.Add(book);
            context.Texts.AddRange(
                new Text { TextId = 100, BookId = 10, UserId = userId, LanguageId = 1, Title = "Old Title 1", Content = "Chapter 1: Part One\nOriginal content.", PartNumber = 1 },
                new Text { TextId = 101, BookId = 10, UserId = userId, LanguageId = 1, Title = "Old Title 2", Content = "Chapter 2: Part Two\nSecond original content.", PartNumber = 2 }
            );
            await context.SaveChangesAsync();

            var controller = CreateController(context, userId);
            var request = new ReSplitRequestDto
            {
                SplitMethod = "chapter",
                MaxSegmentSize = 3000,
                SubSplitOversized = false,
                ChapterTitles = new List<string> { "Custom Chapter 1", "Custom Chapter 2" }
            };

            var result = await controller.PreviewReSplitBook(10, request);

            var okResult = Assert.IsType<OkObjectResult>(result.Result);
            var preview = Assert.IsType<SplitPreviewDto>(okResult.Value);

            Assert.Equal(2, preview.Chapters.Count);
            Assert.Equal("Custom Chapter 1", preview.Chapters[0].Title);
            Assert.Equal("Custom Chapter 2", preview.Chapters[1].Title);
        }

        [Fact]
        public async Task PreviewReSplitBook_OtherUserBook_ReturnsNotFound()
        {
            await using var context = CreateContext();
            var ownerId = Guid.NewGuid();
            var intruderId = Guid.NewGuid();
            SeedUserAndLanguage(context, ownerId);
            SeedUserAndLanguage(context, intruderId);

            var book = new Book { BookId = 10, UserId = ownerId, LanguageId = 1, Title = "My Novel" };
            context.Books.Add(book);
            await context.SaveChangesAsync();

            var controller = CreateController(context, intruderId);
            var request = new ReSplitRequestDto { SplitMethod = "paragraph" };

            var result = await controller.PreviewReSplitBook(10, request);
            Assert.IsType<NotFoundResult>(result.Result);
        }

        [Fact]
        public async Task ReSplitBook_ExecutesDestructiveSplitAndResetsReadProgress()
        {
            await using var context = CreateContext();
            var userId = Guid.NewGuid();
            SeedUserAndLanguage(context, userId);

            // Seed a book with existing parts, and set a last read progress marker
            var book = new Book 
            { 
                BookId = 20, 
                UserId = userId, 
                LanguageId = 1, 
                Title = "My Novel",
                LastReadTextId = 200,
                LastReadPartId = 200
            };
            context.Books.Add(book);
            context.Texts.AddRange(
                new Text { TextId = 200, BookId = 20, UserId = userId, LanguageId = 1, Title = "Old 1", Content = "Paragraph one.\n\nParagraph two.", PartNumber = 1 },
                new Text { TextId = 201, BookId = 20, UserId = userId, LanguageId = 1, Title = "Old 2", Content = "Paragraph three.", PartNumber = 2 }
            );
            await context.SaveChangesAsync();

            var controller = CreateController(context, userId);
            
            // Set MaxSegmentSize = 20 to force splitting each paragraph into its own part
            var request = new ReSplitRequestDto
            {
                SplitMethod = "paragraph",
                MaxSegmentSize = 20,
                SubSplitOversized = false
            };

            var result = await controller.ReSplitBook(20, request);
            Assert.IsType<NoContentResult>(result);

            // Verify database state:
            context.ChangeTracker.Clear();
            var reloadedBook = await context.Books.Include(b => b.Texts).FirstAsync(b => b.BookId == 20);
            
            // Progress reset verification
            Assert.Null(reloadedBook.LastReadTextId);
            Assert.Null(reloadedBook.LastReadPartId);

            // Re-split partitions count (three paragraphs in total across old contents)
            Assert.Equal(3, reloadedBook.Texts.Count);
            
            var sortedTexts = reloadedBook.Texts.OrderBy(t => t.PartNumber).ToList();
            Assert.Equal("Paragraph one.", sortedTexts[0].Content);
            Assert.Equal("Paragraph two.", sortedTexts[1].Content);
            Assert.Equal("Paragraph three.", sortedTexts[2].Content);
        }

        [Fact]
        public async Task ReSplitBook_WithChapterGroupings_MergesChaptersCorrectly()
        {
            await using var context = CreateContext();
            var userId = Guid.NewGuid();
            SeedUserAndLanguage(context, userId);

            // Seed a book with existing parts
            var book = new Book 
            { 
                BookId = 30, 
                UserId = userId, 
                LanguageId = 1, 
                Title = "My Novel"
            };
            context.Books.Add(book);
            context.Texts.AddRange(
                new Text { TextId = 300, BookId = 30, UserId = userId, LanguageId = 1, Title = "Old 1", Content = "Paragraph one.\n\nParagraph two.", PartNumber = 1 },
                new Text { TextId = 301, BookId = 30, UserId = userId, LanguageId = 1, Title = "Old 2", Content = "Paragraph three.", PartNumber = 2 }
            );
            await context.SaveChangesAsync();

            var controller = CreateController(context, userId);
            
            // We split by paragraph with MaxSegmentSize = 20, which would normally create 3 parts.
            // We pass ChapterGroupings: [[1, 2], [3]], which merges Part 1 and Part 2 together.
            var request = new ReSplitRequestDto
            {
                SplitMethod = "paragraph",
                MaxSegmentSize = 20,
                SubSplitOversized = false,
                ChapterGroupings = new List<List<int>>
                {
                    new List<int> { 1, 2 },
                    new List<int> { 3 }
                },
                ChapterTitles = new List<string> { "Merged Part 1 & 2", "Part 3" }
            };

            var result = await controller.ReSplitBook(30, request);
            Assert.IsType<NoContentResult>(result);

            // Verify database state
            context.ChangeTracker.Clear();
            var reloadedBook = await context.Books.Include(b => b.Texts).FirstAsync(b => b.BookId == 30);
            
            // We should have 2 texts now (since Part 1 and 2 were merged)
            Assert.Equal(2, reloadedBook.Texts.Count);
            
            var sortedTexts = reloadedBook.Texts.OrderBy(t => t.PartNumber).ToList();
            Assert.Equal("Merged Part 1 & 2", sortedTexts[0].Title);
            Assert.Equal("Paragraph one.\n\nParagraph two.", sortedTexts[0].Content);
            Assert.Equal("Part 3", sortedTexts[1].Title);
            Assert.Equal("Paragraph three.", sortedTexts[1].Content);
        }

        // --- Helpers ---

        private static BooksController CreateController(AppDbContext context, Guid userId, string? webRoot = null)
        {
            return new BooksController(context, NullLogger<BooksController>.Instance, new ChapterDetectionService(), hardcoverService: null, wordLinkingChannel: null)
            {
                WebRoot = webRoot,
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(
                        new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString()) }, "TestAuth"))
                    }
                }
            };
        }

        private static AppDbContext CreateContext()
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
                .Options;
            return new AppDbContext(options);
        }

        private static void SeedUserAndLanguage(AppDbContext context, Guid userId)
        {
            if (!context.Users.Any(u => u.Id == userId))
            {
                context.Users.Add(new User { Id = userId, UserName = "tester", Email = $"{userId}@example.com" });
            }
            if (!context.Languages.Any(l => l.LanguageId == 1))
            {
                context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "ES" });
            }
            context.SaveChanges();
            context.ChangeTracker.Clear();
        }

        [Fact]
        public void ExtractStructuredBlocksFromHtml_InlineAndClassPageBreaks_TagsCorrectly()
        {
            // 1. Instantiate EpubLocalTextContentFile
            var textFile = CreateMockTextContentFile(
                @"<html>
                    <body>
                        <p>First paragraph.</p>
                        <p class=""page-break"">Second paragraph starts a chapter.</p>
                        <div style=""page-break-before: always"">
                            <p>Third paragraph also starts a chapter.</p>
                        </div>
                    </body>
                    </html>",
                "oebps/chapter1.html"
            );

            // 2. Get nested context type
            var contextType = typeof(BooksController).GetNestedType("EpubExtractionContext", System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(contextType);
            
            // 3. Create context instance using constructor
            var context = Activator.CreateInstance(contextType!, new object[] { null!, "", "" });

            // 4. Set the private field _pageBreakClasses using Reflection
            var pbClassesField = contextType!.GetField("_pageBreakClasses", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Assert.NotNull(pbClassesField);
            pbClassesField!.SetValue(context, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "page-break" });

            // 5. Invoke private static ExtractStructuredBlocksFromHtml
            var method = typeof(BooksController).GetMethod("ExtractStructuredBlocksFromHtml",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.NotNull(method);
            
            var blocksObj = method!.Invoke(null, new object[] { textFile, new HashSet<string>(), context! });
            var blocks = Assert.IsAssignableFrom<IEnumerable<ReaderContentBlock>>(blocksObj).ToList();

            // 6. Assertions
            // Expecting 3 blocks: 
            // - Paragraph: "First paragraph."
            // - Paragraph: "Second paragraph starts a chapter." with chapterBreak: "true"
            // - Paragraph: "Third paragraph also starts a chapter." with chapterBreak: "true"
            Assert.Equal(3, blocks.Count);

            Assert.Equal("First paragraph.", blocks[0].Text);
            Assert.Null(blocks[0].Meta);

            Assert.Equal("Second paragraph starts a chapter.", blocks[1].Text);
            Assert.NotNull(blocks[1].Meta);
            Assert.Equal("true", blocks[1].Meta!["chapterBreak"]);

            Assert.Equal("Third paragraph also starts a chapter.", blocks[2].Text);
            Assert.NotNull(blocks[2].Meta);
            Assert.Equal("true", blocks[2].Meta!["chapterBreak"]);
        }

        [Fact]
        public void ExtractStructuredBlocksFromHtml_TagBranches_ProduceExpectedBlocks()
        {
            // Pins every per-tag branch of the extraction loop (script/style/comment stripping,
            // headings, <br>, inline tags inside captions, table cells, upper-case tags, inline
            // page-break styles, whitespace and entity normalization).
            var textFile = CreateMockTextContentFile(
                @"<html><head><style>p { color: red; }</style><SCRIPT type=""text/javascript"">var x = ""<p>no</p>"";</SCRIPT></head><body>
                    <!-- <p>hidden comment</p> -->
                    <h2 class=""x"">Chapter&nbsp;One</h2>
                    <p>Line one<br/>line two &amp;   more</p>
                    <figure><img src=""data:image/png;base64,AAAA"" alt=""pic""/><figcaption><em>A</em> caption</figcaption></figure>
                    <table><tr><td>cell1</td><td>cell2</td></tr></table>
                    <P>Upper   case	tag</P>
                    <div style=""break-before: page""><p>Broken</p></div>
                    <hr/>
                    <blockquote>Quoted


                    text</blockquote>
                </body></html>",
                "oebps/chapter2.html");

            var blocks = ExtractBlocks(textFile, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

            Assert.Equal(
                new (string, string?)[]
                {
                    (ReaderContentBlockTypes.Title, "Chapter One"),
                    (ReaderContentBlockTypes.Paragraph, "Line one\nline two & more"),
                    (ReaderContentBlockTypes.Paragraph, "A caption"),
                    (ReaderContentBlockTypes.Paragraph, "cell1 cell2"),
                    (ReaderContentBlockTypes.Paragraph, "Upper case tag"),
                    (ReaderContentBlockTypes.Paragraph, "Broken"),
                    (ReaderContentBlockTypes.Paragraph, "Quoted\n\ntext"),
                },
                blocks.Select(b => (b.Type, b.Text)).ToArray());
            Assert.Equal("caption", blocks[2].Meta!["variant"]);
            Assert.Equal("true", blocks[5].Meta!["chapterBreak"]);
            Assert.All(blocks.Where((_, i) => i != 2 && i != 5), b => Assert.Null(b.Meta));
        }

        private static List<ReaderContentBlock> ExtractBlocks(EpubLocalTextContentFile textFile, HashSet<string> pageBreakClasses)
        {
            var contextType = typeof(BooksController).GetNestedType("EpubExtractionContext", System.Reflection.BindingFlags.NonPublic)!;
            var context = Activator.CreateInstance(contextType, new object[] { null!, "", "" });
            contextType.GetField("_pageBreakClasses", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .SetValue(context, pageBreakClasses);
            var method = typeof(BooksController).GetMethod("ExtractStructuredBlocksFromHtml",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            return ((IEnumerable<ReaderContentBlock>)method.Invoke(null, new object[] { textFile, new HashSet<string>(), context! })!).ToList();
        }

        [Fact]
        public void ExtractStructuredBlocksFromHtml_SkipsHeadTitleAndNav_KeepsHeader()
        {
            // Publisher files often carry a placeholder <title> ("ebook") and the EPUB 3
            // nav document sits in the spine; neither is reading material.
            var textFile = CreateMockTextContentFile(
                @"<html>
                    <head>
                        <title>ebook</title>
                    </head>
                    <body>
                        <nav epub:type=""toc"" id=""toc"">
                            <h1>Índice</h1>
                            <ol><li><a href=""ch1.xhtml"">Primeira parte</a></li></ol>
                        </nav>
                        <header><p>Kept header line.</p></header>
                        <p>Body paragraph.</p>
                    </body>
                    </html>",
                "OEBPS/Section0001.xhtml");

            var blocks = ExtractBlocks(textFile, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

            Assert.Equal(new[] { "Kept header line.", "Body paragraph." }, blocks.Select(b => b.Text));
        }

        [Fact]
        public async Task ReSplitBook_UsesEpubSourceFileFallback_WhenHeadingsAndPageBreaksAreAbsent()
        {
            await using var context = CreateContext();
            var userId = Guid.NewGuid();
            SeedUserAndLanguage(context, userId);

            // Seed a book with existing parts having structured content blocks but no headings/page-breaks, only different sourceFiles
            var book = new Book 
            { 
                BookId = 40, 
                UserId = userId, 
                LanguageId = 1, 
                Title = "No Headings Book"
            };
            context.Books.Add(book);

            var blocksPart1 = new List<ReaderContentBlock>
            {
                new ReaderContentBlock { Type = "paragraph", Text = "Paragraph one in file A.", Meta = new Dictionary<string, string> { { "sourceFile", "docA.html" } } }
            };
            var blocksPart2 = new List<ReaderContentBlock>
            {
                new ReaderContentBlock { Type = "paragraph", Text = "Paragraph two in file B.", Meta = new Dictionary<string, string> { { "sourceFile", "docB.html" } } }
            };

            context.Texts.AddRange(
                new Text 
                { 
                    TextId = 400, 
                    BookId = 40, 
                    UserId = userId, 
                    LanguageId = 1, 
                    Title = "Part 1", 
                    Content = "Paragraph one in file A.", 
                    StructuredContent = System.Text.Json.JsonSerializer.Serialize(blocksPart1), 
                    PartNumber = 1 
                },
                new Text 
                { 
                    TextId = 401, 
                    BookId = 40, 
                    UserId = userId, 
                    LanguageId = 1, 
                    Title = "Part 2", 
                    Content = "Paragraph two in file B.", 
                    StructuredContent = System.Text.Json.JsonSerializer.Serialize(blocksPart2), 
                    PartNumber = 2 
                }
            );
            await context.SaveChangesAsync();

            var controller = CreateController(context, userId);
            
            var request = new ReSplitRequestDto
            {
                SplitMethod = "chapter",
                MaxSegmentSize = 3000,
                SubSplitOversized = false
            };

            var result = await controller.ReSplitBook(40, request);
            Assert.IsType<NoContentResult>(result);

            // Verify database state: we should still have 2 texts split by sourceFile!
            context.ChangeTracker.Clear();
            var reloadedBook = await context.Books.Include(b => b.Texts).FirstAsync(b => b.BookId == 40);
            Assert.Equal(2, reloadedBook.Texts.Count);

            var sortedTexts = reloadedBook.Texts.OrderBy(t => t.PartNumber).ToList();
            Assert.Equal("Start", sortedTexts[0].Title);
            Assert.Equal("Paragraph one in file A.", sortedTexts[0].Content);

            Assert.Equal("Chapter 1", sortedTexts[1].Title);
            Assert.Equal("Paragraph two in file B.", sortedTexts[1].Content);
        }

        private static EpubLocalTextContentFile CreateMockTextContentFile(string content, string filePath)
        {
            var file = (EpubLocalTextContentFile)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(EpubLocalTextContentFile));
            
            var type = typeof(EpubLocalTextContentFile);
            
            var contentField = type.GetField("<Content>k__BackingField", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?? type.GetField("content", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            contentField?.SetValue(file, content);

            var filePathField = type.GetField("<FilePath>k__BackingField", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?? type.GetField("filePath", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?? type.BaseType?.GetField("<FilePath>k__BackingField", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?? type.BaseType?.GetField("filePath", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            filePathField?.SetValue(file, filePath);

            return file;
        }
    }
}
