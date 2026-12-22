using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Claims;
using System.Threading.Tasks;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Ai;

namespace LinguaReadApi.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class StoryGenerationController : ControllerBase
    {
        private readonly IStoryGenerationServiceFactory _storyGenerationServiceFactory;
        private readonly AppDbContext _context;
        private readonly ILogger<StoryGenerationController> _logger;

        public StoryGenerationController(
            IStoryGenerationServiceFactory storyGenerationServiceFactory,
            AppDbContext context,
            ILogger<StoryGenerationController> logger)
        {
            _storyGenerationServiceFactory = storyGenerationServiceFactory;
            _context = context;
            _logger = logger;
        }

        /// <summary>
        /// Generates a story based on provided parameters using user's configured AI provider
        /// </summary>
        /// <param name="request">The story generation request containing prompt, language, and other parameters</param>
        /// <returns>The generated story</returns>
        [HttpPost]
        public async Task<ActionResult<StoryGenerationResponse>> GenerateStory([FromBody] StoryGenerationRequest request)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            var userId = GetUserId();

            var userSettings = await _context.UserSettings.FirstOrDefaultAsync(s => s.UserId == userId);
            var storyVars = new Dictionary<string, string?>
            {
                ["level"] = request.Level,
                ["language"] = request.Language,
                ["prompt"] = request.Prompt,
                ["maxLength"] = request.MaxLength.ToString(CultureInfo.InvariantCulture)
            };

            string fullPrompt = AiTaskConfig.ResolvePromptOrDefault(
                userSettings?.CustomStoryPrompt,
                AiPromptTemplates.Story,
                storyVars,
                out var unknownStoryPlaceholders);
            if (unknownStoryPlaceholders.Count > 0)
            {
                _logger.LogWarning("Custom story prompt contains unknown placeholders: {Placeholders}. Known: level, language, prompt, maxLength.",
                    string.Join(", ", unknownStoryPlaceholders));
            }

            try
            {
                var storyGenerationService = await _storyGenerationServiceFactory.GetServiceForUserAsync(userId);
                var generatedStory = await storyGenerationService.GenerateStoryAsync(fullPrompt, maxOutputTokens: 20000);
                if (User.Identity?.AuthenticationType == AccountSessions.Scheme &&
                    (string.IsNullOrWhiteSpace(generatedStory) ||
                    generatedStory.StartsWith("Story generation error:", StringComparison.Ordinal) ||
                    generatedStory.StartsWith("Story generation failed:", StringComparison.Ordinal)))
                {
                    if (generatedStory?.Contains("TooManyRequests", StringComparison.Ordinal) == true)
                        return StatusCode(429, new { message = "The AI provider reached its rate limit. Try again in a few seconds." });
                    return StatusCode(502, new { message = "The AI provider could not generate a story." });
                }
                return Ok(new StoryGenerationResponse { GeneratedStory = generatedStory });
            }
            catch (TranslationProviderNotConfiguredException ex)
            {
                return BadRequest(new { message = ex.Message });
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

    public class StoryGenerationRequest
    {
        [Required]
        public string Prompt { get; set; } = string.Empty;

        [Required]
        public string Language { get; set; } = string.Empty;

        [Required]
        public string Level { get; set; } = "intermediate";

        public int MaxLength { get; set; } = 500;
    }

    public class StoryGenerationResponse
    {
        public string GeneratedStory { get; set; } = string.Empty;
    }
}
