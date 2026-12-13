using LinguaReadApi.Models;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore; // <-- Add this for DbUpdateException
using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;

namespace LinguaReadApi.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize] // Require authentication for language management
    public class LanguagesController : ControllerBase
    {
        private readonly ILanguageService _languageService;
        private readonly ILogger<LanguagesController> _logger;
        private bool BrowserAccount => ControllerContext.HttpContext?.User.Identity?.AuthenticationType == AccountSessions.Scheme;

        public LanguagesController(ILanguageService languageService, ILogger<LanguagesController> logger)
        {
            _languageService = languageService;
            _logger = logger;
        }

        // GET: api/languages
        /// <summary>
        /// Gets a list of all configured languages with their details.
        /// </summary>
        [HttpGet]
        public async Task<ActionResult<IEnumerable<Language>>> GetAllLanguages()
        {
            try
            {
                var languages = await _languageService.GetAllLanguagesAsync();
                return Ok(BrowserAccount ? languages.Select(ToPreset) : languages);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in GetAllLanguages");
                return StatusCode(500, "An error occurred while retrieving languages.");
            }
        }

        // GET: api/languages/{id}
        /// <summary>
        /// Gets a specific language by its ID.
        /// </summary>
        [HttpGet("{id}")]
        public async Task<ActionResult<Language>> GetLanguageById(int id)
        {
            try
            {
                var language = await _languageService.GetLanguageByIdAsync(id);
                if (language == null)
                {
                    return NotFound($"Language with ID {id} not found.");
                }
                return Ok(BrowserAccount ? ToPreset(language) : language);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting language by ID {LanguageId}", id);
                return StatusCode(500, "An error occurred while retrieving the language.");
            }
        }

        // POST: api/languages
        /// <summary>
        /// Creates a new language configuration.
        /// </summary>
        [HttpPost]
        [Authorize(Policy = AdminOnlyRequirement.PresetPolicyName)]
        public async Task<ActionResult<Language>> CreateLanguage([FromBody] Language language) // Use a DTO later if needed
        {
            if (language == null)
            {
                return BadRequest("Language data is required.");
            }

            // Basic validation (could be expanded or moved to service/DTOs)
            if (string.IsNullOrWhiteSpace(language.Name) || string.IsNullOrWhiteSpace(language.Code))
            {
                return BadRequest("Language Name and Code are required.");
            }

            try
            {
                if (BrowserAccount)
                {
                    var db = HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                    var accounts = HttpContext.RequestServices.GetRequiredService<AccountLifecycle>();
                    var clock = HttpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
                    var ct = HttpContext.RequestAborted;
                    var preset = await AccountLifecycle.AtomicAsync(db, async () =>
                    {
                        var (actor, access) = await accounts.RecheckSessionAsync(HttpContext);
                        if (access.Role != AccountAccess.Operator)
                            throw AccountLifecycle.Failure(403, "capability_unavailable", "This action requires the installation operator.");
                        var entity = ToPreset(language);
                        entity.LanguageId = 0;
                        db.Languages.Add(entity);
                        AccountLifecycle.Audit(db, actor.Id, null, "create-preset", clock.GetUtcNow());
                        await db.SaveChangesAsync(ct);
                        return entity;
                    });
                    (_languageService as LanguageService)?.InvalidateLanguagesCache();
                    return CreatedAtAction(nameof(GetLanguageById), new { id = preset.LanguageId }, ToPreset(preset));
                }
                // Ensure LanguageId is 0 for creation
                language.LanguageId = 0;
                var createdLanguage = await _languageService.CreateLanguageAsync(language);
                // Return 201 Created with the location of the new resource and the created object
                return CreatedAtAction(nameof(GetLanguageById), new { id = createdLanguage.LanguageId }, createdLanguage);
            }
            catch (AccountOperationException) { throw; }
            catch (DbUpdateException ex) // Catch potential unique constraint violations
            {
                 _logger.LogError(ex, "Error creating language");
                 // Check if it's a unique constraint violation (specific error code/message depends on DB)
                 if (ex.InnerException?.Message.Contains("duplicate key value violates unique constraint") ?? false)
                 {
                     return Conflict("A language with the same Name or Code already exists.");
                 }
                 return StatusCode(500, "An error occurred while creating the language.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating language");
                return StatusCode(500, "An error occurred while creating the language.");
            }
        }


        // PUT: api/languages/{id}
        /// <summary>
        /// Updates an existing language configuration.
        /// </summary>
        [HttpPut("{id}")]
        [Authorize(Policy = AdminOnlyRequirement.PresetPolicyName)]
        public async Task<IActionResult> UpdateLanguage(int id, [FromBody] Language language) // Use a DTO later
        {
            if (id != language?.LanguageId)
            {
                return BadRequest("Language ID mismatch in request body vs URL.");
            }
            if (language == null)
            {
                return BadRequest("Language data is required.");
            }

            // Basic validation (could be expanded)
            if (string.IsNullOrWhiteSpace(language.Name) || string.IsNullOrWhiteSpace(language.Code))
            {
                return BadRequest("Language Name and Code are required.");
            }

            try
            {
                if (BrowserAccount)
                {
                    var clock = HttpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
                    var result = await ChangeUnusedPresetAsync(id, async (db, actor, existing) =>
                    {
                        var ct = HttpContext.RequestAborted;
                        await db.Entry(existing).Collection(x => x.SentenceSplitExceptions).LoadAsync(ct);
                        var preset = ToPreset(language);
                        existing.Name = preset.Name;
                        existing.Code = preset.Code;
                        existing.ShowRomanization = preset.ShowRomanization;
                        existing.RightToLeft = preset.RightToLeft;
                        existing.ParserType = preset.ParserType;
                        existing.CharacterSubstitutions = preset.CharacterSubstitutions;
                        existing.SplitSentences = preset.SplitSentences;
                        existing.WordCharacters = preset.WordCharacters;

                        db.LanguageSentenceSplitExceptions.RemoveRange(existing.SentenceSplitExceptions);
                        foreach (var splitException in preset.SentenceSplitExceptions)
                        {
                            splitException.LanguageId = existing.LanguageId;
                            splitException.ExceptionId = 0;
                            existing.SentenceSplitExceptions.Add(splitException);
                        }

                        AccountLifecycle.Audit(db, actor.Id, null, "update-preset", clock.GetUtcNow());
                        await db.SaveChangesAsync(ct);
                        return NoContent();
                    });
                    if (result is NoContentResult)
                    {
                        (_languageService as LanguageService)?.InvalidateLanguagesCache();
                    }
                    return result;
                }
                var success = await _languageService.UpdateLanguageAsync(id, language);
                if (!success)
                {
                    // The service returns false if the language wasn't found
                    return NotFound($"Language with ID {id} not found.");
                }
                // Return 204 No Content on successful update
                return NoContent();
            }
            catch (AccountOperationException) { throw; }
            catch (DbUpdateException ex) // Catch potential unique constraint violations on update
            {
                 _logger.LogError(ex, "Error updating language {LanguageId}", id);
                 if (ex.InnerException?.Message.Contains("duplicate key value violates unique constraint") ?? false)
                 {
                     return Conflict("A language with the same Name or Code already exists.");
                 }
                 return StatusCode(500, "An error occurred while updating the language.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating language {LanguageId}", id);
                return StatusCode(500, "An error occurred while updating the language.");
            }
        }

        // DELETE: api/languages/{id}
        /// <summary>
        /// Deletes a language configuration.
        /// </summary>
        [HttpDelete("{id}")]
        [Authorize(Policy = AdminOnlyRequirement.PresetPolicyName)]
        public async Task<IActionResult> DeleteLanguage(int id)
        {
            try
            {
                if (BrowserAccount)
                {
                    var clock = HttpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
                    var browserResult = await ChangeUnusedPresetAsync(id, async (db, actor, existing) =>
                    {
                        db.Languages.Remove(existing);
                        AccountLifecycle.Audit(db, actor.Id, null, "delete-preset", clock.GetUtcNow());
                        await db.SaveChangesAsync(HttpContext.RequestAborted);
                        return NoContent();
                    });
                    if (browserResult is NoContentResult)
                    {
                        (_languageService as LanguageService)?.InvalidateLanguagesCache();
                    }
                    return browserResult;
                }
                var result = await _languageService.DeleteLanguageAsync(id);
                if (result.Status == DeleteLanguageStatus.NotFound)
                {
                    return NotFound($"Language with ID {id} not found.");
                }
                if (result.Status == DeleteLanguageStatus.BlockedByDependencies)
                {
                    return Conflict(new
                    {
                        Message = $"Cannot delete language {id} because it has historical or user data. Use reset content for per-user cleanup.",
                        Dependencies = result.Dependencies
                    });
                }

                // Return 204 No Content on successful deletion
                return NoContent();
            }
            catch (AccountOperationException) { throw; }
            catch (DbUpdateException ex) // Catch potential constraint violations on delete
            {
                 _logger.LogError(ex, "Error deleting language {LanguageId}", id);
                 // Check if it's a foreign key constraint violation
                 if (ex.InnerException is Npgsql.PostgresException pgEx && pgEx.SqlState == "23503") // 23503 = foreign_key_violation
                 {
                     return Conflict($"Cannot delete language {id} because it is still referenced by other entities (e.g., Books, Texts, Words).");
                 }
                 return StatusCode(500, "An error occurred while deleting the language due to database constraints.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting language {LanguageId}", id);
                return StatusCode(500, "An error occurred while deleting the language.");
            }
        }

        private Task<IActionResult> ChangeUnusedPresetAsync(int id, Func<AppDbContext, User, Language, Task<IActionResult>> update)
        {
            var db = HttpContext.RequestServices.GetRequiredService<AppDbContext>();
            var accounts = HttpContext.RequestServices.GetRequiredService<AccountLifecycle>();
            var ct = HttpContext.RequestAborted;
            return AccountLifecycle.AtomicAsync<IActionResult>(db, async () =>
            {
                var (actor, access) = await accounts.RecheckSessionAsync(HttpContext);
                if (access.Role != AccountAccess.Operator)
                    throw AccountLifecycle.Failure(403, "capability_unavailable", "This action requires the installation operator.");
                var existing = db.Database.IsNpgsql()
                    ? (await db.Languages.FromSqlInterpolated(
                        $"""SELECT * FROM "Languages" WHERE "LanguageId" = {id} FOR UPDATE""").ToListAsync(ct))
                        .SingleOrDefault()
                    : await db.Languages.FindAsync([id], ct);
                if (existing == null) return NotFound();
                if (await db.Books.AnyAsync(x => x.LanguageId == id, ct) ||
                    await db.Texts.AnyAsync(x => x.LanguageId == id, ct) ||
                    await db.Words.AnyAsync(x => x.LanguageId == id, ct) ||
                    await db.LessonStudyEvents.AnyAsync(x => x.LanguageId == id, ct) ||
                    await db.UserActivities.AnyAsync(x => x.LanguageId == id, ct) ||
                    await db.UserLanguageStatistics.AnyAsync(x => x.LanguageId == id, ct) ||
                    await db.UserSettings.AnyAsync(x => x.DefaultLanguageId == id, ct) ||
                    await db.UserGoals.AnyAsync(x => x.LanguageId == id, ct) ||
                    await db.Folders.AnyAsync(x => x.LanguageId == id, ct) ||
                    await db.NewsFeeds.AnyAsync(x => x.LanguageId == id, ct) ||
                    await db.SrsDeckSettings.AnyAsync(x => x.LanguageId == id, ct) ||
                    await db.SrsNamedDecks.AnyAsync(x => x.LanguageId == id, ct) ||
                    await db.SrsSavedSearches.AnyAsync(x => x.LanguageId == id, ct) ||
                    await db.SrsDeckStudyEntries.AnyAsync(x => x.LanguageId == id, ct) ||
                    await db.SrsBulkOperations.AnyAsync(x => x.LanguageId == id, ct))
                    return Conflict(new { code = "preset_in_use" });
                return await update(db, actor, existing);
            });
        }

        internal static Language ToPreset(Language source) => new()
        {
            LanguageId = source.LanguageId,
            Name = source.Name,
            Code = source.Code,
            ShowRomanization = source.ShowRomanization,
            RightToLeft = source.RightToLeft,
            ParserType = source.ParserType,
            CharacterSubstitutions = source.CharacterSubstitutions,
            SplitSentences = source.SplitSentences,
            WordCharacters = source.WordCharacters,
            SentenceSplitExceptions = source.SentenceSplitExceptions?.Select(x => new LanguageSentenceSplitException
            {
                ExceptionString = x.ExceptionString
            }).ToList() ?? []
        };

        // POST: api/languages/{id}/reset-content
        /// <summary>
        /// Deletes all of the current user's content for the given language (texts, books, words,
        /// activity, statistics) while preserving the language configuration itself.
        /// </summary>
        [HttpPost("{id}/reset-content")]
        public async Task<IActionResult> ResetLanguageContent(int id)
        {
            Guid userId;
            try
            {
                userId = GetUserId();
            }
            catch (UnauthorizedAccessException)
            {
                return Unauthorized();
            }

            try
            {
                var success = await _languageService.ResetLanguageContentAsync(id, userId);
                if (!success)
                {
                    return NotFound($"Language with ID {id} not found.");
                }
                _logger.LogInformation("Reset content for language {LanguageId} and user {UserId}", id, userId);
                return NoContent();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error resetting content for language {LanguageId}", id);
                return StatusCode(500, "An error occurred while resetting the language content.");
            }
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
    }
}
