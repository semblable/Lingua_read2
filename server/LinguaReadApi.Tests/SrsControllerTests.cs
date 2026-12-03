using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Tokenization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace LinguaReadApi.Tests;

public class SrsControllerTests
{
    private static AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(DateTime.Now.Ticks.ToString()) // Unique DB per test
            .Options;
        return new AppDbContext(options);
    }

    private static SrsController CreateController(AppDbContext context, Guid userId, IStoryGenerationServiceFactory? factory = null)
    {
        var controller = new SrsController(context, factory ?? Mock.Of<IStoryGenerationServiceFactory>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim(ClaimTypes.NameIdentifier, userId.ToString())
                    }, "TestAuth"))
                }
            }
        };
        return controller;
    }

    private static void SeedData(AppDbContext context, Guid userId, int languageId)
    {
        var lang = new Language { LanguageId = languageId, Name = "Spanish", Code = "ES" };
        context.Languages.Add(lang);

        var word1 = new Word { WordId = 1, UserId = userId, LanguageId = languageId, Term = "gato", Status = 1 };
        var word2 = new Word { WordId = 2, UserId = userId, LanguageId = languageId, Term = "perro", Status = 2 };
        context.Words.AddRange(word1, word2);

        var card1 = new SrsCardReview { WordId = 1, UserId = userId, NextReviewAt = DateTime.UtcNow.AddHours(-1), CreatedAt = DateTime.UtcNow };
        var card2 = new SrsCardReview { WordId = 2, UserId = userId, NextReviewAt = DateTime.UtcNow.AddHours(-1), CreatedAt = DateTime.UtcNow };
        context.SrsCardReviews.AddRange(card1, card2);

        context.SaveChanges();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OfflineReviewKeepsItsOrderRelativeToAnExplicitWordEdit(bool editAlreadySaved)
    {
        using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedData(context, userId, 1);
        var words = new WordsController(context, NullLogger<WordsController>.Instance)
        {
            ControllerContext = CreateController(context, userId).ControllerContext
        };
        var reviewTime = DateTime.UtcNow.AddMinutes(-5);
        reviewTime = reviewTime.AddTicks(-(reviewTime.Ticks % TimeSpan.TicksPerMillisecond));
        var word = await context.Words.SingleAsync(w => w.WordId == 1);
        word.CreatedAt = reviewTime.AddDays(-1);
        await context.SaveChangesAsync();
        var laterEdit = new UpdateWordDto { Status = 1, Translation = "domestic cat", ClientUpdatedAt = reviewTime.AddMinutes(1) };
        if (editAlreadySaved)
            Assert.IsType<NoContentResult>(await words.UpdateWord(1, laterEdit));

        var result = await CreateController(context, userId).SubmitReview(
            new SrsReviewSubmitDto { SrsCardReviewId = 1, Grade = 3, ClientEventId = "older-review", ReviewedAt = reviewTime });
        var review = Assert.IsType<SrsReviewResultDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(reviewTime, (await context.SrsReviewLogs.SingleAsync()).ReviewedAt);
        if (editAlreadySaved)
        {
            Assert.Null(review.WordStatusChange);
        }
        else
        {
            Assert.Equal(3, review.WordStatusChange!.To);
            Assert.Equal(reviewTime, word.LastEditedAt);
            Assert.IsType<NoContentResult>(await words.UpdateWord(1, laterEdit));
        }
        Assert.Equal(1, word.Status);
        Assert.Equal("domestic cat", word.Translation.Translation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReviewAndUndoRetry_WhenAWordSaveCommitsDuringTheirWrite(bool undo)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        var userId = Guid.NewGuid();
        var request = new SrsReviewSubmitDto
        {
            SrsCardReviewId = 1, Grade = 3, ClientEventId = "review-with-word-race", ReviewedAt = DateTime.UtcNow.AddMinutes(-2)
        };
        await using (var seed = new AppDbContext(options))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Users.Add(new User { Id = userId, UserName = "reader", Email = "reader@example.test" });
            seed.UserSettings.Add(new UserSettings { UserId = userId, SrsStatusSyncMode = "promote" });
            SeedData(seed, userId, 1);
            if (undo)
            {
                var saved = await CreateController(seed, userId).SubmitReview(request);
                Assert.Equal(3, Assert.IsType<SrsReviewResultDto>(Assert.IsType<OkObjectResult>(saved.Result).Value).WordStatusChange!.To);
            }
        }

        var writer = new ConcurrentSave(async () =>
        {
            await using var other = new AppDbContext(options);
            var words = new WordsController(other, NullLogger<WordsController>.Instance)
            {
                ControllerContext = CreateController(other, userId).ControllerContext
            };
            Assert.IsType<NoContentResult>(await words.UpdateWord(1, new UpdateWordDto { Status = 2, Translation = "new definition" }));
        });
        var retryOptions = new DbContextOptionsBuilder<AppDbContext>(options).AddInterceptors(writer).Options;
        await using var context = new AppDbContext(retryOptions);
        var controller = CreateController(context, userId);
        if (undo)
        {
            Assert.IsType<OkObjectResult>(await controller.UndoLastReview(new SrsUndoDto { ClientEventId = request.ClientEventId }));
            Assert.Empty(await context.SrsReviewLogs.ToListAsync());
            Assert.Null((await context.SrsCardReviews.SingleAsync(c => c.WordId == 1)).LastReviewedAt);
        }
        else
        {
            var result = await controller.SubmitReview(request);
            Assert.Null(Assert.IsType<SrsReviewResultDto>(Assert.IsType<OkObjectResult>(result.Result).Value).WordStatusChange);
            Assert.Null((await context.SrsReviewLogs.SingleAsync()).WordStatusAfter);
        }

        var savedWord = await context.Words.Include(w => w.Translation).SingleAsync(w => w.WordId == 1);
        Assert.Equal(2, savedWord.Status);
        Assert.Equal("new definition", savedWord.Translation.Translation);
        Assert.Equal(undo ? 0 : 1, (await controller.GetStats(languageId: 1)).Value!.StudiedNewCardsToday);
        Assert.Equal(2, writer.SaveAttempts);
    }

    [Fact]
    public async Task BuryCard_ReturnsConflictWhenTheExampleChangesDuringTheWrite()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        var userId = Guid.NewGuid();
        await using (var seed = new AppDbContext(options))
        {
            await seed.Database.EnsureCreatedAsync();
            seed.Users.Add(new User { Id = userId, UserName = "reader" });
            SeedData(seed, userId, 1);
        }

        var writer = new ConcurrentSave(async () =>
        {
            await using var other = new AppDbContext(options);
            var card = await other.SrsCardReviews.SingleAsync(c => c.WordId == 1);
            card.ExampleSentenceDisabled = true;
            await other.SaveChangesAsync();
        });
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>(options)
            .AddInterceptors(writer).Options);

        Assert.IsType<ConflictObjectResult>(await CreateController(context, userId).BuryCard(1));
        var saved = await context.SrsCardReviews.AsNoTracking().SingleAsync(c => c.WordId == 1);
        Assert.True(saved.ExampleSentenceDisabled);
        Assert.Null(saved.BuriedUntil);
    }

    private sealed class ConcurrentSave(Func<Task> write) : SaveChangesInterceptor
    {
        public int SaveAttempts { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (++SaveAttempts == 1) await write();
            return result;
        }
    }

    [Fact]
    public async Task GenerateStoryFromDueWords_ReturnsEmpty_WhenNoDueWords()
    {
        using var context = CreateContext();
        var userId = Guid.NewGuid();
        var controller = CreateController(context, userId);

        var request = new SrsStoryGenerateRequest { LanguageId = 1, MaxWords = 10 };
        var result = await controller.GenerateStoryFromDueWords(request);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var response = Assert.IsType<SrsStoryGenerateResponse>(okResult.Value);
        Assert.Empty(response.MicroContexts);
    }

    [Theory]
    [InlineData(null, "For each vocabulary word")]
    [InlineData("Write a {level} story about {prompt}.", "For each vocabulary word")]
    [InlineData("Return a JSON array for {wordList}.", "Return a JSON array for ")]
    public async Task GenerateStoryFromDueWords_UsesAVocabularyPromptAndParsesJsonOutput(string? customPrompt, string promptStart)
    {
        using var context = CreateContext();
        var userId = Guid.NewGuid();
        int languageId = 1;
        SeedData(context, userId, languageId);
        context.UserSettings.Add(new UserSettings { UserId = userId, CustomStoryPrompt = customPrompt });
        await context.SaveChangesAsync();

        var mockService = new Mock<IStoryGenerationService>();
        mockService.Setup(s => s.GenerateStoryAsync(It.IsAny<string>(), It.IsAny<int>()))
                   .ReturnsAsync(@"[
  {""term"": ""gato"", ""context"": ""El gato duerme en el sofá. Está muy tranquilo.""},
  {""term"": ""perro"", ""context"": ""Mi perro corre por el parque.""}
]");

        var mockFactory = new Mock<IStoryGenerationServiceFactory>();
        mockFactory.Setup(f => f.GetServiceForUserAsync(userId)).ReturnsAsync(mockService.Object);

        var controller = CreateController(context, userId, mockFactory.Object);

        var request = new SrsStoryGenerateRequest { LanguageId = languageId, MaxWords = 5 };
        var result = await controller.GenerateStoryFromDueWords(request);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var response = Assert.IsType<SrsStoryGenerateResponse>(okResult.Value);

        mockService.Verify(service => service.GenerateStoryAsync(It.Is<string>(prompt =>
            prompt.StartsWith(promptStart, StringComparison.Ordinal) &&
            prompt.Contains("- gato") && prompt.Contains("- perro") && !prompt.Contains("{wordList}")), 20000), Times.Once);
        Assert.Equal(2, response.MicroContexts.Count);
        Assert.Contains(response.MicroContexts, m => m.Term == "gato" && m.Context.StartsWith("El gato"));
        Assert.Contains(response.MicroContexts, m => m.Term == "perro" && m.Context.Contains("parque"));
        Assert.NotEqual(0, response.TextId);
        var saved = Assert.Single(context.Texts.AsNoTracking());
        Assert.Equal(response.TextId, saved.TextId);
        Assert.Equal("srs-story", saved.Tag);
        Assert.StartsWith("**gato**", saved.Content);
        Assert.Contains("Mi perro corre por el parque.", saved.Content);
    }

    [Fact]
    public async Task GenerateStoryFromDueWords_FiltersUnmatchedTerms()
    {
        using var context = CreateContext();
        var userId = Guid.NewGuid();
        int languageId = 1;
        SeedData(context, userId, languageId);

        // AI returns one matching term and one stray term not in the deck
        var mockService = new Mock<IStoryGenerationService>();
        mockService.Setup(s => s.GenerateStoryAsync(It.IsAny<string>(), It.IsAny<int>()))
                   .ReturnsAsync(@"[
  {""term"": ""gato"", ""context"": ""El gato corre.""},
  {""term"": ""elefante"", ""context"": ""El elefante es grande.""}
]");

        var mockFactory = new Mock<IStoryGenerationServiceFactory>();
        mockFactory.Setup(f => f.GetServiceForUserAsync(userId)).ReturnsAsync(mockService.Object);

        var controller = CreateController(context, userId, mockFactory.Object);

        var request = new SrsStoryGenerateRequest { LanguageId = languageId };
        var result = await controller.GenerateStoryFromDueWords(request);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var response = Assert.IsType<SrsStoryGenerateResponse>(okResult.Value);

        Assert.Single(response.MicroContexts);
        Assert.Equal("gato", response.MicroContexts[0].Term);
    }

    [Fact]
    public async Task GenerateStoryFromDueWords_PropagatesUsedFormAndFallsBackToTerm()
    {
        using var context = CreateContext();
        var userId = Guid.NewGuid();
        int languageId = 1;
        SeedData(context, userId, languageId);

        // First entry supplies usedForm; second omits it (controller should fall back to term).
        var mockService = new Mock<IStoryGenerationService>();
        mockService.Setup(s => s.GenerateStoryAsync(It.IsAny<string>(), It.IsAny<int>()))
                   .ReturnsAsync(@"[
  {""term"": ""gato"", ""usedForm"": ""gatos"", ""context"": ""Los gatos duermen mucho.""},
  {""term"": ""perro"", ""context"": ""El perro corre.""}
]");

        var mockFactory = new Mock<IStoryGenerationServiceFactory>();
        mockFactory.Setup(f => f.GetServiceForUserAsync(userId)).ReturnsAsync(mockService.Object);

        var controller = CreateController(context, userId, mockFactory.Object);

        var request = new SrsStoryGenerateRequest { LanguageId = languageId };
        var result = await controller.GenerateStoryFromDueWords(request);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var response = Assert.IsType<SrsStoryGenerateResponse>(okResult.Value);

        Assert.Equal(2, response.MicroContexts.Count);
        var gatoEntry = response.MicroContexts.Single(m => m.Term == "gato");
        var perroEntry = response.MicroContexts.Single(m => m.Term == "perro");
        Assert.Equal("gatos", gatoEntry.UsedForm);
        Assert.Equal("perro", perroEntry.UsedForm);
    }

    // A reply with nothing usable used to be saved as an empty srs-story text (which the startup
    // relink then looped on) and answered with an empty list the user couldn't make sense of.
    [Theory]
    [InlineData("Sorry, I can't help with that.")]                          // prose, no JSON
    [InlineData("[{\"term\": \"gato\", \"context\": ")]                      // truncated JSON
    [InlineData("[{\"term\": \"elefante\", \"context\": \"Es grande.\"}]")] // no due word in it
    [InlineData("")]
    public async Task GenerateStoryFromDueWords_UnusableReply_Returns502_AndSavesNothing(string reply)
    {
        var (context, controller, userId) = SetUpStoryReply(reply);
        using var _ = context;

        var result = await controller.GenerateStoryFromDueWords(new SrsStoryGenerateRequest { LanguageId = 1 });

        var error = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status502BadGateway, error.StatusCode);
        Assert.StartsWith("The AI reply couldn't be read", MessageOf(error));
        AssertNothingSaved(context, userId);
    }

    [Theory]
    [InlineData("Story generation error: TooManyRequests", StatusCodes.Status429TooManyRequests, "Provider rate limit reached. Try again in a few seconds.")]
    [InlineData("Story generation error: Unauthorized (Invalid API key)", StatusCodes.Status502BadGateway, "Story generation error: Unauthorized (Invalid API key)")]
    [InlineData("Story generation failed: Model returned empty response.", StatusCodes.Status502BadGateway, "Story generation failed: Model returned empty response.")]
    public async Task GenerateStoryFromDueWords_ProviderError_IsPassedOn_AndSavesNothing(string reply, int status, string message)
    {
        var (context, controller, userId) = SetUpStoryReply(reply);
        using var _ = context;

        var result = await controller.GenerateStoryFromDueWords(new SrsStoryGenerateRequest { LanguageId = 1 });

        var error = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(status, error.StatusCode);
        Assert.Equal(message, MessageOf(error));
        AssertNothingSaved(context, userId);
    }

    private static readonly DateTime StudyDate = DateTime.UtcNow.Date;

    /// <summary>Two due cards, a day's study counters, and an AI service answering <paramref name="reply"/>.</summary>
    private static (AppDbContext Context, SrsController Controller, Guid UserId) SetUpStoryReply(string reply)
    {
        var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedData(context, userId, 1);
        context.UserSettings.Add(new UserSettings
        {
            UserId = userId, SrsDailyStudyDate = StudyDate, SrsDailyNewCardsStudied = 3, SrsDailyReviewsStudied = 5,
        });
        context.SaveChanges();

        var service = new Mock<IStoryGenerationService>();
        service.Setup(s => s.GenerateStoryAsync(It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(reply);
        var factory = new Mock<IStoryGenerationServiceFactory>();
        factory.Setup(f => f.GetServiceForUserAsync(userId)).ReturnsAsync(service.Object);
        return (context, CreateController(context, userId, factory.Object), userId);
    }

    // No text, no review, and the day's new/review counters as they were.
    private static void AssertNothingSaved(AppDbContext context, Guid userId)
    {
        Assert.Empty(context.Texts.AsNoTracking());
        Assert.Empty(context.SrsReviewLogs.AsNoTracking());
        var settings = context.UserSettings.AsNoTracking().Single(s => s.UserId == userId);
        Assert.Equal(StudyDate, settings.SrsDailyStudyDate);
        Assert.Equal(3, settings.SrsDailyNewCardsStudied);
        Assert.Equal(5, settings.SrsDailyReviewsStudied);
        Assert.All(context.SrsCardReviews.AsNoTracking(), c => Assert.Null(c.LastReviewedAt));
    }

    private static string? MessageOf(ObjectResult result) =>
        result.Value?.GetType().GetProperty("Message")?.GetValue(result.Value) as string;

    [Fact]
    public async Task MineSentence_ForIgnoredWord_DoesNotCreateSrsCard()
    {
        using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "ES" });
        // An ignored word (Status 6) with no SRS card.
        context.Words.Add(new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "gato", Status = 6 });
        context.SaveChanges();

        var controller = CreateController(context, userId);
        var result = await controller.MineSentence(new SrsMineDto
        {
            WordId = 1,
            Sentence = "El gato duerme."
        });

        Assert.IsType<OkObjectResult>(result);
        // The mined phrase is still saved, but an ignored word must never enter the review queue.
        Assert.Single(context.SrsPhrases.Where(p => p.WordId == 1));
        Assert.Empty(context.SrsCardReviews.Where(c => c.WordId == 1));
    }

    [Fact]
    public async Task MineSentence_NormalizedCopyOfASentenceMinedBeforeV3_IsADuplicate()
    {
        using var context = CreateContext();
        var userId = Guid.NewGuid();
        var shy = ((char)0x00AD).ToString();
        context.Languages.Add(new Language { LanguageId = 1, Name = "Portuguese", Code = "pt" });
        context.Words.Add(new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "reparava", Status = 1 });
        // Mined before tokenizer v3, as the reader's raw segment text.
        context.SrsPhrases.Add(new SrsPhrase { WordId = 1, UserId = userId, Sentence = $"Fazal Elahi repa{shy}rava.", CreatedAt = DateTime.UtcNow });
        context.SaveChanges();

        var result = await CreateController(context, userId).MineSentence(new SrsMineDto
        {
            WordId = 1,
            Sentence = "Fazal Elahi reparava."
        });

        Assert.IsType<ConflictObjectResult>(result);
        Assert.Single(context.SrsPhrases);
    }

    // --- Cloze-card support (Feature 1) ---

    private static void SeedCardWithPhrase(
        AppDbContext context, Guid userId, int wordId, string term, string sentence,
        string cardType = "translation")
    {
        if (!context.Languages.Any(l => l.LanguageId == 1))
            context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "ES" });

        context.Words.Add(new Word { WordId = wordId, UserId = userId, LanguageId = 1, Term = term, Status = 1 });
        context.SrsCardReviews.Add(new SrsCardReview
        {
            WordId = wordId, UserId = userId,
            NextReviewAt = DateTime.UtcNow.AddHours(-1),
            CreatedAt = DateTime.UtcNow.AddDays(-1)
        });
        context.SrsPhrases.Add(new SrsPhrase
        {
            WordId = wordId, UserId = userId, Sentence = sentence,
            TextTitle = "Test source", CreatedAt = DateTime.UtcNow
        });
        context.UserSettings.Add(new UserSettings
        {
            UserId = userId, SrsCardType = cardType,
            SrsMaxNewCards = 20, SrsMaxReviews = 200, SrsReviewOrder = "mix",
            SrsLearningStepMinutes = "1,10"
        });
        context.SaveChanges();
    }

    [Fact]
    public void BuildClozeSentence_MasksFirstOccurrence_PreservingSurroundingText()
    {
        var masked = SrsController.BuildClozeSentence("The cat sat on the mat.", "cat");
        Assert.Equal("The ___ sat on the mat.", masked);
    }

    [Fact]
    public void BuildClozeSentence_MaskingIsCaseInsensitive()
    {
        var masked = SrsController.BuildClozeSentence("Cat sat.", "cat");
        Assert.Equal("___ sat.", masked);
    }

    [Fact]
    public void BuildClozeSentence_MasksOnlyFirstOccurrence()
    {
        // Second "cat" stays visible — gives the learner one cue from context.
        var masked = SrsController.BuildClozeSentence("A cat is a cat.", "cat");
        Assert.Equal("A ___ is a cat.", masked);
    }

    [Fact]
    public void BuildClozeSentence_ReturnsNull_WhenTermAbsent()
    {
        var masked = SrsController.BuildClozeSentence("The dog ran.", "cat");
        Assert.Null(masked);
    }

    [Fact]
    public void BuildClozeSentence_ReturnsNull_OnEmptyInputs()
    {
        Assert.Null(SrsController.BuildClozeSentence(null, "cat"));
        Assert.Null(SrsController.BuildClozeSentence("", "cat"));
        Assert.Null(SrsController.BuildClozeSentence("Some sentence.", null));
        Assert.Null(SrsController.BuildClozeSentence("Some sentence.", ""));
    }

    [Fact]
    public void BuildClozeSentence_DoesNotMaskSubstringWithinLargerWord()
    {
        // Term "es" must not mask the "es" inside "estas" — that would garble
        // the cloze. With no whole-word match, we return null so the cloze view
        // falls back to translation mode.
        Assert.Null(SrsController.BuildClozeSentence("Tú estas en casa.", "es"));
    }

    [Fact]
    public void BuildClozeSentence_MasksStandaloneWordEvenWhenSubstringAppearsElsewhere()
    {
        // "es" is a real word at position 0, AND a substring of "estas" later.
        // We must mask only the standalone occurrence.
        var masked = SrsController.BuildClozeSentence("Es lo que estas pensando.", "es");
        Assert.Equal("___ lo que estas pensando.", masked);
    }

    [Fact]
    public void BuildClozeSentence_ReturnsNull_ForCjkSubstringWithinLargerWord()
    {
        // Term 猫 (cat) appearing as a substring of 野猫 (wild cat) must NOT
        // mask — \b never falls between two CJK ideographs because both are
        // word characters under the Unicode \w definition.
        Assert.Null(SrsController.BuildClozeSentence("野猫が逃げた", "猫"));
    }

    [Fact]
    public void BuildClozeSentence_MasksCjkTermSeparatedByPunctuation()
    {
        // CJK punctuation is non-\w, so a CJK term flanked by it still has
        // valid word boundaries. The cloze should mask normally here.
        var masked = SrsController.BuildClozeSentence("猫。逃げた", "猫");
        Assert.Equal("___。逃げた", masked);
    }

    [Fact]
    public void BuildClozeSentence_EscapesRegexMetacharactersInTerm()
    {
        // A term that happens to contain regex metacharacters (e.g. dot in an
        // abbreviation, parens) must be treated as a literal, not as a pattern.
        var masked = SrsController.BuildClozeSentence("He said e.g. that is fine.", "e.g.");
        Assert.Equal("He said ___ that is fine.", masked);
    }

    // Mined sentences are the reader's raw segment text; terms are keyed from the
    // normalized tokens. Spelled by code point: a literal soft hyphen is invisible.
    private static readonly string Shy = ((char)0x00AD).ToString();
    private static readonly string Acute = ((char)0x0301).ToString();

    [Fact]
    public void BuildClozeSentence_FindsTermAcrossSoftHyphen()
    {
        // Regression (tokenizer v3): the reader now keys "reparava" whole, so the
        // cloze must look past the soft hyphen stored in the mined sentence.
        var masked = SrsController.BuildClozeSentence($"Fazal Elahi repa{Shy}rava no modo.", "reparava");
        Assert.Equal("Fazal Elahi ___ no modo.", masked);
    }

    [Fact]
    public void BuildClozeSentence_FindsTermInDecomposedSentence()
    {
        var masked = SrsController.BuildClozeSentence($"Il fait beau cet e{Acute}te{Acute}.", "été");
        Assert.Equal("Il fait beau cet ___.", masked);
    }

    [Fact]
    public void BuildClozeSentence_FindsElisionWrittenWithCurlyApostrophe()
    {
        var masked = SrsController.BuildClozeSentence("Il boit l’eau froide.", "l'eau");
        Assert.Equal("Il boit ___ froide.", masked);
    }

    [Fact]
    public void BuildClozeSentence_AppliesTheLanguageSubstitutions()
    {
        var portuguese = new Language { Code = "pt", CharacterSubstitutions = "´='|`='" };
        Assert.Null(SrsController.BuildClozeSentence("Voltou das terras d´África.", "d'áfrica"));
        Assert.Equal(
            "Voltou das terras ___.",
            SrsController.BuildClozeSentence("Voltou das terras d´África.", "d'áfrica", portuguese));
    }

    [Fact]
    public void NormalizeCardType_AcceptsTranslationClozeAndMixed()
    {
        Assert.Equal("translation", SrsController.NormalizeCardType("translation"));
        Assert.Equal("cloze", SrsController.NormalizeCardType("cloze"));
        Assert.Equal("mixed", SrsController.NormalizeCardType("mixed"));
        Assert.Equal("cloze", SrsController.NormalizeCardType("  CLOZE  "));
    }

    [Fact]
    public void NormalizeCardType_FallsBackToTranslation_ForUnknownOrEmpty()
    {
        Assert.Equal("translation", SrsController.NormalizeCardType(null));
        Assert.Equal("translation", SrsController.NormalizeCardType(""));
        Assert.Equal("translation", SrsController.NormalizeCardType("nonsense"));
    }

    [Theory]
    [InlineData("ja", "mecab", JapaneseSegmenter.Profile, "猫は魚を食べます。", "食べ", "は|猫|魚|を|ます", "猫は魚を___ます。")]
    [InlineData("th", "spacedel", ThaiSegmenter.Profile, "ฉันชอบอ่านหนังสือที่กรุงเทพฯ", "อ่าน", "ฉัน|ชอบ|หนังสือ|ที่|กรุงเทพฯ", "ฉันชอบ___หนังสือที่กรุงเทพฯ")]
    public async Task GetDueCards_UsesSourceProfileForClozeAndOneTarget(string code, string parser, string profile,
        string sentence, string term, string otherTerms, string masked)
    {
        using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Languages.Add(new Language { LanguageId = 1, Name = code, Code = code, ParserType = parser });
        context.SaveChanges();
        SeedCardWithPhrase(context, userId, 100, term, sentence, cardType: "cloze");
        context.Texts.Add(new Text { TextId = 200, UserId = userId, LanguageId = 1, Title = "Source", Content = sentence,
            SegmentationProfile = profile });
        var phrase = context.SrsPhrases.Single();
        phrase.TextId = 200;
        var otherWords = otherTerms.Split('|').Select(word => new Word
            { UserId = userId, LanguageId = 1, Term = word, Status = 5 }).ToArray();
        context.Words.AddRange(otherWords);
        context.SaveChanges();

        var controller = CreateController(context, userId);
        var review = Assert.Single((await controller.GetDueCards(onlyOneTarget: true)).Value!);
        Assert.Equal(masked, review.ClozeSentence);
        Assert.Equal(1, review.UnknownWordsInPhrase);

        context.Words.Remove(otherWords[0]);
        context.SaveChanges();
        Assert.Empty((await controller.GetDueCards(onlyOneTarget: true)).Value!);
        Assert.Equal(2, Assert.Single((await controller.GetDueCards()).Value!).UnknownWordsInPhrase);

        phrase.TextId = null;
        context.SaveChanges();
        Assert.Null(Assert.Single((await controller.GetDueCards()).Value!).ClozeSentence);
    }

    [Theory]
    [InlineData("고양이가 왔어요.", "고양이", "___가 왔어요.")]
    [InlineData("길을 걸어요.", "걷다", null)]
    public void BuildClozeSentence_LeavesKoreanAttachmentsWhenTheAnswerMatchesTheSpelling(string sentence, string term, string? expected)
    {
        Assert.Equal(expected, SrsController.BuildClozeSentence(sentence, term, new Language { Code = "ko" }, useReaderSpans: true));
    }

    [Theory]
    [InlineData("He said e.g. that is fine.", "e.g.", "He said ___ that is fine.")]
    [InlineData("A book in the library.", "in the library", "A book ___.")]
    public void BuildClozeSentence_PreservesAbbreviationsAndPhrasesWithReaderSpans(string sentence, string term, string expected)
    {
        Assert.Equal(expected, SrsController.BuildClozeSentence(sentence, term, new Language { Code = "en" }, useReaderSpans: true));
    }

    [Theory]
    [InlineData("tr", true)]
    [InlineData("tr", false)]
    [InlineData("az", true)]
    [InlineData("az", false)]
    public void BuildClozeSentence_UsesTheVocabularyKeysForDottedAndDotlessI(string code, bool useReaderSpans)
    {
        var language = new Language { Code = code };
        Assert.Equal("KIR ve ___.", SrsController.BuildClozeSentence("KIR ve kir.", "kir", language, useReaderSpans));
        Assert.Equal("___ ve kir.", SrsController.BuildClozeSentence("KIR ve kir.", "kır", language, useReaderSpans));
        Assert.Equal("___.", SrsController.BuildClozeSentence("KİR.", "kir", language, useReaderSpans));
        Assert.Null(SrsController.BuildClozeSentence("KIR.", "kir", language, useReaderSpans));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BuildClozeSentence_MasksTheFullDisplayLengthOfAMatchingKey(bool useReaderSpans)
    {
        Assert.Equal("Это ___.", SrsController.BuildClozeSentence("Это во́да.", "вода", new Language { Code = "ru" }, useReaderSpans));
    }

    [Fact]
    public async Task GetDueCards_WithSavedClozeSetting_ReturnsTranslationWithoutChangingSavedData()
    {
        using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedCardWithPhrase(context, userId, 100, "cat", "The cat sat on the mat.", cardType: "cloze");

        var controller = CreateController(context, userId);
        var result = await controller.GetDueCards();

        var cards = result.Value ?? Assert.IsType<List<SrsDueCardDto>>(((OkObjectResult)result.Result!).Value);
        var card = Assert.Single(cards);
        Assert.Equal("The ___ sat on the mat.", card.ClozeSentence);
        Assert.Equal("cat", card.Term);
        Assert.Equal("The cat sat on the mat.", Assert.Single(card.Phrases).Sentence);
        Assert.Equal("cloze", context.UserSettings.Single().SrsCardType);
        Assert.Equal("The cat sat on the mat.", context.SrsPhrases.Single().Sentence);
    }

    [Fact]
    public async Task GetDueCards_PausedCloze_PreservesLanguageSpecificSentence()
    {
        using var context = CreateContext();
        var userId = Guid.NewGuid();
        // Only the language's own substitution (´ for ') makes this term match.
        context.Languages.Add(new Language { LanguageId = 1, Name = "Portuguese", Code = "pt", CharacterSubstitutions = "´='" });
        context.SaveChanges();
        SeedCardWithPhrase(context, userId, 110, "d'áfrica", "Voltou das terras d´África.", cardType: "cloze");

        var controller = CreateController(context, userId);
        var result = await controller.GetDueCards();

        var cards = result.Value ?? Assert.IsType<List<SrsDueCardDto>>(((OkObjectResult)result.Result!).Value);
        var card = Assert.Single(cards);
        Assert.Equal("Voltou das terras ___.", card.ClozeSentence);
        Assert.Equal("Voltou das terras d´África.", Assert.Single(card.Phrases).Sentence);
    }

    [Fact]
    public async Task GetDueCards_WithSavedMixedSetting_ReturnsTranslationWithoutChangingPreference()
    {
        using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedCardWithPhrase(context, userId, 200, "perro", "Mi perro corre.", cardType: "mixed");

        var controller = CreateController(context, userId);
        var result = await controller.GetDueCards();

        var cards = result.Value ?? Assert.IsType<List<SrsDueCardDto>>(((OkObjectResult)result.Result!).Value);
        var card = Assert.Single(cards);
        Assert.Equal("Mi ___ corre.", card.ClozeSentence);
        Assert.Equal("Mi perro corre.", Assert.Single(card.Phrases).Sentence);
        Assert.Equal("mixed", context.UserSettings.Single().SrsCardType);
    }

    [Fact]
    public async Task GetDueCards_WithTranslationSetting_ClozeSentenceIsNull()
    {
        using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedCardWithPhrase(context, userId, 300, "gato", "El gato duerme.", cardType: "translation");

        var controller = CreateController(context, userId);
        var result = await controller.GetDueCards();

        var cards = result.Value ?? Assert.IsType<List<SrsDueCardDto>>(((OkObjectResult)result.Result!).Value);
        var card = Assert.Single(cards);
        Assert.Null(card.ClozeSentence);
        // Existing fields still populated — default behavior preserved.
        Assert.Equal("gato", card.Term);
    }

    [Fact]
    public async Task GetDueCards_DoesNotCrash_WhenVocabHasDuplicateTermRows()
    {
        // Regression for the production 500 caused by ToDictionary throwing on
        // duplicate keys (ArgumentException "An item with the same key has
        // already been added. Key: consola-me"). The user's vocab had two
        // Word rows with the same term — possibly a race during createWord, or
        // dirty data from an import. The SRS due endpoint must not 500 on this.
        using var context = CreateContext();
        var userId = Guid.NewGuid();
        if (!context.Languages.Any(l => l.LanguageId == 1))
            context.Languages.Add(new Language { LanguageId = 1, Name = "Portuguese", Code = "PT" });

        context.Words.Add(new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "consola-me", Status = 1 });
        context.Words.Add(new Word { WordId = 2, UserId = userId, LanguageId = 1, Term = "consola-me", Status = 5 });
        context.SrsCardReviews.Add(new SrsCardReview
        {
            WordId = 1, UserId = userId,
            NextReviewAt = DateTime.UtcNow.AddHours(-1),
            CreatedAt = DateTime.UtcNow.AddDays(-1)
        });
        context.SrsPhrases.Add(new SrsPhrase
        {
            WordId = 1, UserId = userId,
            Sentence = "Consola-me se puder.",
            TextTitle = "Test source",
            CreatedAt = DateTime.UtcNow
        });
        context.UserSettings.Add(new UserSettings
        {
            UserId = userId, SrsCardType = "translation",
            SrsMaxNewCards = 20, SrsMaxReviews = 200, SrsReviewOrder = "mix",
            SrsLearningStepMinutes = "1,10"
        });
        context.SaveChanges();

        var controller = CreateController(context, userId);
        var result = await controller.GetDueCards();

        var cards = result.Value ?? Assert.IsType<List<SrsDueCardDto>>(((OkObjectResult)result.Result!).Value);
        var card = Assert.Single(cards);
        Assert.Equal("consola-me", card.Term);
    }

    [Fact]
    public async Task GetDueCards_WithClozeSetting_FallsBackWhenTermAbsentFromPhrase()
    {
        using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedCardWithPhrase(context, userId, 400, "gato", "El gatote corre.", cardType: "cloze");
        context.Words.AddRange(new Word { UserId = userId, LanguageId = 1, Term = "el", Status = 5 },
            new Word { UserId = userId, LanguageId = 1, Term = "corre", Status = 5 });
        context.SaveChanges();

        var controller = CreateController(context, userId);
        var result = await controller.GetDueCards();

        var cards = result.Value ?? Assert.IsType<List<SrsDueCardDto>>(((OkObjectResult)result.Result!).Value);
        var card = Assert.Single(cards);
        // No matching surface form in the phrase → cloze unavailable; client should
        // fall back to translation rendering for this card.
        Assert.Null(card.ClozeSentence);
        Assert.Null(card.PrimaryExamplePhraseId);
        Assert.Equal("gato", card.Term);
        Assert.Equal(0, card.UnknownWordsInPhrase);
        Assert.Empty((await controller.GetDueCards(onlyOneTarget: true)).Value!);
    }

    [Fact]
    public async Task GetDueCards_WithClozeSetting_FallsBackToMatchingPhraseWhenNewestPhraseLacksTerm()
    {
        using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedCardWithPhrase(context, userId, 410, "gato", "El gato duerme.", cardType: "cloze");
        var knownVerb = new Word { UserId = userId, LanguageId = 1, Term = "duerme", Status = 5 };
        context.Words.AddRange(knownVerb, new Word { UserId = userId, LanguageId = 1, Term = "el", Status = 5 });
        // Add a newer phrase that lacks the exact surface form (ordered first by CreatedAt DESC).
        context.SrsPhrases.Add(new SrsPhrase
        {
            WordId = 410,
            UserId = userId,
            Sentence = "Los felinos duermen.",
            TextTitle = "Newer source",
            CreatedAt = DateTime.UtcNow.AddMinutes(5)
        });
        context.SaveChanges();

        var controller = CreateController(context, userId);
        var result = await controller.GetDueCards();

        var cards = result.Value ?? Assert.IsType<List<SrsDueCardDto>>(((OkObjectResult)result.Result!).Value);
        var card = Assert.Single(cards);
        Assert.Equal("El ___ duerme.", card.ClozeSentence);
        Assert.Equal("El gato duerme.", card.Phrases[0].Sentence);
        Assert.Equal(card.Phrases[0].SrsPhraseId, card.PrimaryExamplePhraseId);
        Assert.Null(card.SelectedExamplePhraseId);
        Assert.Equal(1, card.UnknownWordsInPhrase);
        Assert.Single((await controller.GetDueCards(onlyOneTarget: true)).Value!);

        knownVerb.Status = 1;
        context.SaveChanges();
        Assert.Equal(2, Assert.Single((await controller.GetDueCards()).Value!).UnknownWordsInPhrase);
        Assert.Empty((await controller.GetDueCards(onlyOneTarget: true)).Value!);
    }

    [Fact]
    public async Task CardContent_PersistsSelectedExampleAndCanHideItWithoutChangingSchedule()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var context = new AppDbContext(dbOptions);
        await context.Database.EnsureCreatedAsync();
        var userId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        context.Users.AddRange(
            new User { Id = userId, UserName = "reader" },
            new User { Id = otherUserId, UserName = "another_reader" });
        SeedCardWithPhrase(context, userId, 420, "gato", "El gato duerme.", cardType: "cloze");
        context.Texts.AddRange(
            new Text { TextId = 12, UserId = userId, LanguageId = 1, Title = "Chapter 1", Content = "Un perro come. El gato cuesta 3.14 euros." },
            new Text { TextId = 13, UserId = otherUserId, LanguageId = 1, Title = "Private", Content = "Otro gato salta." });
        context.SaveChanges();
        var card = await context.SrsCardReviews.SingleAsync();
        var cardId = card.SrsCardReviewId;
        var nextReviewAt = card.NextReviewAt;
        context.ChangeTracker.Clear();
        var controller = CreateController(context, userId);

        var options = Assert.IsType<SrsCardExampleOptionsDto>(
            Assert.IsType<OkObjectResult>((await controller.GetCardExamples(cardId, includeTexts: true)).Result).Value);
        var original = Assert.Single(options.Saved);
        var suggestion = Assert.Single(options.Sources);
        Assert.Equal("El gato cuesta 3.14 euros.", suggestion.Sentence);
        Assert.Equal("Chapter 1", suggestion.TextTitle);

        var foreign = await controller.UpdateCardContent(cardId, new()
        {
            Example = new() { Sentence = "Otro gato salta.", TextId = 13 },
            ExpectedExample = new(null, false)
        });
        Assert.IsType<NotFoundObjectResult>(foreign.Result);

        var edited = Assert.IsType<SrsCardContentDto>(
            Assert.IsType<OkObjectResult>((await controller.UpdateCardContent(cardId, new()
            {
                Translation = "cat",
                ExpectedTranslation = "",
                Example = new() { TextId = suggestion.TextId, Sentence = suggestion.Sentence },
                ExpectedExample = new(null, false)
            })).Result).Value);
        Assert.Equal("cat", edited.Translation);
        Assert.Equal("El ___ cuesta 3.14 euros.", edited.ClozeSentence);
        Assert.Equal(edited.Phrases[0].SrsPhraseId, edited.SelectedExamplePhraseId);
        Assert.Equal(edited.SelectedExamplePhraseId, edited.PrimaryExamplePhraseId);
        Assert.NotEqual(original.SrsPhraseId, edited.SelectedExamplePhraseId);
        Assert.Equal(edited.SelectedExamplePhraseId, Assert.Single((await controller.GetDueCards()).Value!).SelectedExamplePhraseId);

        var stale = await controller.UpdateCardContent(cardId, new()
        {
            Translation = "stale definition",
            ExpectedTranslation = "cat",
            Example = new() { Sentence = "El gato maulla." },
            ExpectedExample = new(null, false)
        });
        Assert.IsType<ConflictObjectResult>(stale.Result);
        Assert.Equal("cat", (await context.WordTranslations.SingleAsync()).Translation);
        Assert.Equal(2, await context.SrsPhrases.CountAsync());

        Assert.IsType<OkObjectResult>((await controller.UpdateCardContent(cardId, new()
        {
            Example = new() { PhraseId = original.SrsPhraseId },
            ExpectedExample = new(edited.SelectedExamplePhraseId, false)
        })).Result);
        var selected = Assert.Single((await controller.GetDueCards()).Value!);
        Assert.Equal("El ___ duerme.", selected.ClozeSentence);
        Assert.Equal(original.SrsPhraseId, selected.SelectedExamplePhraseId);
        Assert.Equal(original.SrsPhraseId, selected.PrimaryExamplePhraseId);

        Assert.IsType<OkObjectResult>((await controller.UpdateCardContent(cardId, new()
        {
            Example = new(),
            ExpectedExample = new(original.SrsPhraseId, false)
        })).Result);
        var staleHiddenState = await controller.UpdateCardContent(cardId, new()
        {
            Example = new() { PhraseId = original.SrsPhraseId },
            ExpectedExample = new(null, false)
        });
        Assert.IsType<ConflictObjectResult>(staleHiddenState.Result);
        var hidden = Assert.Single((await controller.GetDueCards()).Value!);
        Assert.Null(hidden.ClozeSentence);
        Assert.Null(hidden.PrimaryExamplePhraseId);
        Assert.Empty(hidden.Phrases);
        Assert.Equal(0, hidden.UnknownWordsInPhrase);
        Assert.Equal(nextReviewAt, hidden.NextReviewAt);
        Assert.Equal(2, await context.SrsPhrases.CountAsync());
        Assert.Empty(await context.SrsReviewLogs.ToListAsync());
    }

    [Fact]
    public async Task CardContent_SavesAdditionalExamplesAtomicallyAndKeepsThePrimary()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var context = new AppDbContext(dbOptions);
        await context.Database.EnsureCreatedAsync();
        var userId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        context.Users.AddRange(new User { Id = userId, UserName = "reader" },
            new User { Id = otherUserId, UserName = "other_reader" });
        SeedCardWithPhrase(context, userId, 421, "gato", "El gato duerme.", cardType: "cloze");
        context.Texts.AddRange(
            new Text { TextId = 12, UserId = userId, LanguageId = 1, Title = "Chapter 1", Content = "El gato salta. El gato juega." },
            new Text { TextId = 13, UserId = otherUserId, LanguageId = 1, Title = "Private", Content = "Otro gato come." });
        await context.SaveChangesAsync();

        var card = await context.SrsCardReviews.AsNoTracking().SingleAsync();
        var original = await context.SrsPhrases.AsNoTracking().SingleAsync();
        var controller = CreateController(context, userId);
        var textDraft = new SrsCardAdditionalExampleDto("El gato salta.", 12);
        var generatedDraft = new SrsCardAdditionalExampleDto("El gato mira la luna.");
        var request = new SrsCardContentUpdateDto
        {
            Example = new() { PhraseId = original.SrsPhraseId },
            ExpectedExample = new(null, false),
            AdditionalExamples = [textDraft, generatedDraft, new("Otro gato come.", 13)]
        };

        Assert.IsType<NotFoundObjectResult>((await controller.UpdateCardContent(card.SrsCardReviewId, request)).Result);
        Assert.Equal(1, await context.SrsPhrases.CountAsync());
        Assert.Null((await context.SrsCardReviews.AsNoTracking().SingleAsync()).SelectedExamplePhraseId);

        request.AdditionalExamples = [textDraft, generatedDraft, textDraft, generatedDraft, new("El gato juega.", 12)];
        var updated = Assert.IsType<SrsCardContentDto>(Assert.IsType<OkObjectResult>(
            (await controller.UpdateCardContent(card.SrsCardReviewId, request)).Result).Value);
        Assert.Equal(original.SrsPhraseId, updated.PrimaryExamplePhraseId);
        Assert.Equal("El ___ duerme.", updated.ClozeSentence);
        Assert.Equal(4, updated.Phrases.Count);
        var alternative = Assert.Single(updated.Phrases, phrase => phrase.Sentence == "El gato salta.");
        Assert.Equal("Chapter 1", alternative.TextTitle);
        var generated = Assert.Single(updated.Phrases, phrase => phrase.Sentence == generatedDraft.Sentence);
        Assert.Null(generated.TextTitle);
        Assert.Null((await context.SrsPhrases.AsNoTracking().SingleAsync(p => p.SrsPhraseId == generated.SrsPhraseId)).TextId);

        request.ExpectedExample = new(original.SrsPhraseId, false);
        Assert.IsType<OkObjectResult>((await controller.UpdateCardContent(card.SrsCardReviewId, request)).Result);
        Assert.Equal(4, await context.SrsPhrases.CountAsync());

        var switched = Assert.IsType<SrsCardContentDto>(Assert.IsType<OkObjectResult>(
            (await controller.UpdateCardContent(card.SrsCardReviewId, new()
            {
                Example = new() { PhraseId = alternative.SrsPhraseId }, ExpectedExample = request.ExpectedExample
            })).Result).Value);
        Assert.Equal(alternative.SrsPhraseId, switched.PrimaryExamplePhraseId);
        Assert.Contains(switched.Phrases, phrase => phrase.SrsPhraseId == original.SrsPhraseId);
        Assert.Equal(card.NextReviewAt, (await context.SrsCardReviews.AsNoTracking().SingleAsync()).NextReviewAt);
    }

    [Fact]
    public async Task CardExamples_GenerationReturnsOnlyMatchingSuggestionsUntilTheUserSaves()
    {
        using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedCardWithPhrase(context, userId, 421, "gato", "El gato duerme.");
        context.WordTranslations.Add(new WordTranslation { WordId = 421, Translation = "house cat" });
        await context.SaveChangesAsync();
        var service = new Mock<IStoryGenerationService>();
        service.Setup(s => s.GenerateStoryAsync(It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync("""
            [
                {"term":"gato","context":"Mi gato juega."},
                {"term":"gato","context":"El perro come."},
                {"term":"gato","context":"Mi gato juega."}
            ]
            """);
        var factory = new Mock<IStoryGenerationServiceFactory>();
        factory.Setup(f => f.GetServiceForUserAsync(userId)).ReturnsAsync(service.Object);
        var controller = CreateController(context, userId, factory.Object);
        var cardId = await context.SrsCardReviews.Select(c => c.SrsCardReviewId).SingleAsync();

        var response = Assert.IsType<OkObjectResult>(
            (await controller.GenerateCardExamples(cardId, new SrsCardExampleGenerationDto("  "))).Result);
        var suggestion = Assert.Single(Assert.IsType<List<SrsExampleSuggestionDto>>(response.Value));
        service.Verify(s => s.GenerateStoryAsync(
            It.Is<string>(prompt => prompt.Contains("\"meaning\":\"\"", StringComparison.Ordinal)), It.IsAny<int>()), Times.Once);
        Assert.Equal("Mi gato juega.", suggestion.Sentence);
        Assert.Null(suggestion.TextId);
        Assert.Equal(1, await context.SrsPhrases.CountAsync());
    }
}
