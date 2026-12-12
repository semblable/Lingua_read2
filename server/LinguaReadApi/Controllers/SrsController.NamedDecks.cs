using System.ComponentModel.DataAnnotations;
using LinguaReadApi.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Controllers;

public partial class SrsController
{
    [HttpGet("decks/{languageId}/named")]
    public async Task<ActionResult<List<SrsNamedDeckDto>>> GetNamedDecks(int languageId,
        CancellationToken cancellationToken = default)
    {
        if (!await _context.Languages.AnyAsync(lang => lang.LanguageId == languageId, cancellationToken))
            return NotFound();

        var userId = GetUserId();
        var totals = await DeckCardQuery(userId, languageId)
            .GroupBy(card => card.NamedDeckId ?? 0)
            .Select(group => new { DeckId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.DeckId, group => group.Count, cancellationToken);
        var named = await _context.SrsNamedDecks.AsNoTracking()
            .Where(deck => deck.UserId == userId && deck.LanguageId == languageId)
            .OrderBy(deck => deck.NormalizedName).ThenBy(deck => deck.SrsNamedDeckId)
            .ToListAsync(cancellationToken);

        var result = new List<SrsNamedDeckDto> { new(0, "Default", totals.GetValueOrDefault(0)) };
        result.AddRange(named.Select(deck => new SrsNamedDeckDto(deck.SrsNamedDeckId, deck.Name,
            totals.GetValueOrDefault(deck.SrsNamedDeckId))));
        return result;
    }

    [HttpPost("decks/{languageId}/named")]
    public Task<ActionResult<SrsNamedDeckDto>> CreateNamedDeck(int languageId, SrsNamedDeckNameDto request,
        CancellationToken cancellationToken = default) =>
        SaveNamedDeckAsync(languageId, null, request.Name, cancellationToken);

    [HttpPut("decks/{languageId}/named/{deckId}")]
    public Task<ActionResult<SrsNamedDeckDto>> RenameNamedDeck(int languageId, int deckId, SrsNamedDeckNameDto request,
        CancellationToken cancellationToken = default) =>
        SaveNamedDeckAsync(languageId, deckId, request.Name, cancellationToken);

    private async Task<ActionResult<SrsNamedDeckDto>> SaveNamedDeckAsync(int languageId, int? deckId, string name,
        CancellationToken cancellationToken)
    {
        name = name.Trim();
        var normalized = name.ToLowerInvariant();
        if (name.Length is 0 or > 80 || normalized == "default")
            return BadRequest(new { Message = "Enter a unique deck name of 1–80 characters. Default is reserved." });
        if (!await _context.Languages.AnyAsync(lang => lang.LanguageId == languageId, cancellationToken))
            return NotFound();

        var userId = GetUserId();
        return await RunWithPostgresUserLockAsync<ActionResult<SrsNamedDeckDto>>(userId, async () =>
        {
            var decks = _context.SrsNamedDecks.Where(deck => deck.UserId == userId && deck.LanguageId == languageId);
            if (await decks.AnyAsync(deck => deck.NormalizedName == normalized && deck.SrsNamedDeckId != deckId, cancellationToken))
                return Conflict(new { Message = "A deck with that name already exists in this language." });

            SrsNamedDeck? deck;
            if (deckId.HasValue)
            {
                deck = await decks.FirstOrDefaultAsync(row => row.SrsNamedDeckId == deckId, cancellationToken);
                if (deck == null) return NotFound();
            }
            else
            {
                deck = new SrsNamedDeck { UserId = userId, LanguageId = languageId };
                _context.SrsNamedDecks.Add(deck);
            }

            deck.Name = name;
            deck.NormalizedName = normalized;
            await _context.SaveChangesAsync(cancellationToken);
            var count = await DeckCardQuery(userId, languageId).CountAsync(card => card.NamedDeckId == deck.SrsNamedDeckId,
                cancellationToken);
            return Ok(new SrsNamedDeckDto(deck.SrsNamedDeckId, deck.Name, count));
        });
    }

    [HttpDelete("decks/{languageId}/named/{deckId}")]
    public async Task<IActionResult> DeleteNamedDeck(int languageId, int deckId, CancellationToken cancellationToken = default)
    {
        var userId = GetUserId();
        try
        {
            return await RunWithPostgresUserLockAsync<IActionResult>(userId, async () =>
            {
                var deck = await _context.SrsNamedDecks.FirstOrDefaultAsync(row => row.SrsNamedDeckId == deckId &&
                    row.UserId == userId && row.LanguageId == languageId, cancellationToken);
                if (deck == null) return NotFound();

                var cards = await _context.SrsCardReviews.Where(card => card.NamedDeckId == deckId &&
                    card.UserId == userId && card.Word.UserId == userId && card.Word.LanguageId == languageId)
                    .ToListAsync(cancellationToken);
                foreach (var card in cards)
                {
                    card.NamedDeckId = null;
                    card.MetadataRevision++;
                }

                var searches = await _context.SrsSavedSearches.Where(search => search.UserId == userId &&
                    search.LanguageId == languageId && search.DeckId == deckId).ToListAsync(cancellationToken);
                _context.SrsSavedSearches.RemoveRange(searches);
                _context.SrsNamedDecks.Remove(deck);
                await _context.SaveChangesAsync(cancellationToken);
                return NoContent();
            });
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new { Message = "The deck changed while it was being removed. Try again." });
        }
    }

    private IQueryable<SrsCardReview> DeckCardQuery(Guid userId, int languageId, bool removed = false) => _context.SrsCardReviews
        .AsNoTracking().Where(card => card.UserId == userId && card.Word.UserId == userId &&
            card.Word.LanguageId == languageId && card.IsRemoved == removed);

    private Task<bool> IsValidNamedDeckScopeAsync(Guid userId, int languageId, int? deckId, CancellationToken cancellationToken) =>
        deckId is null or 0 ? Task.FromResult(true) : _context.SrsNamedDecks.AsNoTracking()
            .AnyAsync(deck => deck.SrsNamedDeckId == deckId && deck.UserId == userId && deck.LanguageId == languageId, cancellationToken);

    private static IQueryable<SrsCardReview> ScopeToNamedDeck(IQueryable<SrsCardReview> query, int? deckId) => deckId switch
    {
        null => query,
        0 => query.Where(card => card.NamedDeckId == null),
        _ => query.Where(card => card.NamedDeckId == deckId),
    };
}

public record SrsNamedDeckDto(int DeckId, string Name, int TotalCards);

public class SrsNamedDeckNameDto
{
    [Required, StringLength(80)]
    public string Name { get; set; } = string.Empty;
}
