using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using LinguaReadApi.Authorization;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Srs;
using LinguaReadApi.Services.Tokenization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Controllers;

public sealed record ImportTerm(string Term, string? Translation, int? Status, string? Language);
public sealed record TermsImportRequest(Guid OperationId, int LanguageId, List<ImportTerm> Rows,
    bool UpdateDefinitions = false, bool UpdateLevels = false, string? Preview = null);
public sealed record TermsImportSummary(string Preview, int Added, int Updated, int Skipped,
    int Definitions, int Levels, int NewCards, int ChangedCards);

public partial class WordsController
{
    [HttpPost("import/preview")]
    [ProducesResponseType(typeof(TermsImportSummary), 200)]
    public Task<IActionResult> PreviewTerms(TermsImportRequest request) => ImportTerms(request, false);

    [HttpPost("import/commit")]
    [ProducesResponseType(typeof(TermsImportSummary), 200)]
    public Task<IActionResult> CommitTerms(TermsImportRequest request) => ImportTerms(request, true);

    private static string Digest(object value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private async Task<IActionResult> ImportTerms(TermsImportRequest request, bool commit)
    {
        if (request.OperationId == Guid.Empty || request.Rows is not { Count: > 0 and <= 2000 })
            return BadRequest(new { message = "Choose a file containing 1 to 2,000 terms." });
        var owner = GetUserId();
        var session = VerifiedAccountSession.Get(HttpContext)?.Session.Context;
        if (session == null) return Forbid();
        var input = Digest(new { owner, session, request.OperationId, request.LanguageId, request.Rows,
            request.UpdateDefinitions, request.UpdateLevels });
        try
        {
            return await LessonStudyActivity.AtomicAsync<IActionResult>(_context, owner, async () =>
            {
                var receipts = _context.Set<TermsImportReceipt>();
                var receipt = await receipts.AsNoTracking().SingleOrDefaultAsync(r =>
                    r.Id == request.OperationId && r.UserId == owner);
                if (receipt != null)
                    return commit && receipt.InputHash == input
                        ? Ok(JsonSerializer.Deserialize<TermsImportSummary>(receipt.ResultJson))
                        : Conflict(new { message = "Import already processed. Choose the file again." });
                var language = await _context.Languages.FindAsync(request.LanguageId);
                if (language == null) return NotFound();
                var terms = new Dictionary<string, ImportTerm>(StringComparer.Ordinal);
                int rowNumber = 1;
                foreach (var row in request.Rows)
                {
                    rowNumber++;
                    if (row == null || string.IsNullOrWhiteSpace(row.Term) || row.Term.Length > 100 ||
                        row.Status is < 0 or > 6 || row.Translation?.Length > 4096 ||
                        (!string.IsNullOrWhiteSpace(row.Language) &&
                         !string.Equals(row.Language.Trim(), language.Name, StringComparison.OrdinalIgnoreCase)))
                        return BadRequest(new { message = $"Check term, translation, status and language in row {rowNumber}." });
                    if (row.Status == 0) continue;
                    var key = Tokenizer.NormalizeKey(row.Term, language);
                    if (string.IsNullOrWhiteSpace(key) || key.Length > 100)
                        return BadRequest(new { message = $"Invalid term in row {rowNumber}." });
                    var normalized = new ImportTerm(key, row.Translation?.Trim() ?? "", row.Status, null);
                    if (!terms.TryAdd(key, normalized) && terms[key] != normalized)
                        return BadRequest(new { message = $"Conflicting duplicate in row {rowNumber}." });
                }

                var words = await LoadMatchingWordsAsync(owner, language, terms.Keys.ToList());
                var existing = words.GroupBy(w => Tokenizer.NormalizeKey(w.Term, language))
                    .ToDictionary(g => g.Key, g => g.OrderByDescending(w => w.Status > 0).ThenBy(w => w.WordId).First());
                var settings = await GetSettingsAsync(owner);
                var snapshot = Digest(new { input, language.Name, language.Code, settings?.SrsAutoCreateCards,
                    settings?.SrsKnownCardAction, Rows = words.Select(w => new { w.WordId, w.Status, w.LastEditedAt,
                        Definition = w.Translation?.Translation }) });
                int added = 0, updated = 0, definitions = 0, levels = 0;
                var changed = new List<Word>();
                foreach (var (term, row) in terms)
                {
                    var isNew = !existing.TryGetValue(term, out var word);
                    if (word == null)
                    {
                        word = new Word { UserId = owner, LanguageId = language.LanguageId, Term = term, Status = 0 };
                        _context.Words.Add(word);
                    }
                    var track = word.Status == 0;
                    var level = track ? row.Status ?? 5 : request.UpdateLevels ? row.Status ?? word.Status : word.Status;
                    var definition = !string.IsNullOrWhiteSpace(row.Translation) &&
                        (request.UpdateDefinitions || (track && string.IsNullOrEmpty(word.Translation?.Translation))) &&
                        row.Translation != word.Translation?.Translation;
                    var levelChanged = word.Status != level;
                    if (!levelChanged && !definition) continue;
                    if (isNew) added++;
                    else updated++;
                    var now = AdvanceRevision(LatestWordEdit(word), WordEditTime(null));
                    ApplyWordEdit(word, level, new(now, levelChanged ? now : null, definition ? now : null));
                    if (definition) { definitions++; SetWordTranslation(word, row.Translation); }
                    if (!levelChanged) continue;
                    levels++;
                    if (isNew) await SrsCardLifecycle.ApplyStatusRulesAsync(_context, word, false, settings);
                    else changed.Add(word);
                }
                await SrsCardLifecycle.ApplyStatusRulesAsync(_context, owner, changed, settings);
                var cards = _context.ChangeTracker.Entries<SrsCardReview>()
                    .Where(e => e.State == EntityState.Added || e.State == EntityState.Modified).ToList();
                var created = cards.Count(e => e.State == EntityState.Added);
                var fingerprint = Digest(new { snapshot, created, Effects = cards.Select(e => new {
                    e.Entity.WordId, e.Entity.IsSuspended, e.Entity.SuspendReason, e.Entity.SchedulingRevision
                }).OrderBy(c => c.WordId) });
                var summary = new TermsImportSummary(fingerprint, added, updated, request.Rows.Count - added - updated,
                    definitions, levels, created, cards.Count - created);
                // Simulate with the real lifecycle rules. No preview changes are persisted.
                if (!commit || request.Preview != fingerprint)
                {
                    _context.ChangeTracker.Clear();
                    return commit ? Conflict(new { message = "The import changed. Preview the file again." }) : Ok(summary);
                }
                receipts.Add(new TermsImportReceipt { Id = request.OperationId, UserId = owner, InputHash = input,
                    ResultJson = JsonSerializer.Serialize(summary), CreatedAt = DateTimeOffset.UtcNow });
                await _context.SaveChangesAsync();
                return Ok(summary);
            }, IsolationLevel.Serializable);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new { message = "Terms changed. Preview the file again." });
        }
    }
}
