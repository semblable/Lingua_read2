using System.Text;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Services;

public sealed record SharedDeepLPolicy(bool Enabled, int LearnerLimit, int TotalLimit);
public sealed record SharedDeepLStatus(bool Enabled, int LearnerLimit, int Used, bool Exhausted, int? TotalLimit);

public sealed class SharedDeepLQuota(AppDbContext db, AccountRuntime runtime, TimeProvider clock)
{
    private int Month
    {
        get
        {
            var now = clock.GetUtcNow();
            return now.Year * 100 + now.Month;
        }
    }

    private IQueryable<Guid> OperatorIds => db.AccountAccess
        .Where(x => x.Mode == AccountMode.Online && x.Role == AccountAccess.Operator && x.Enabled)
        .Select(x => x.UserId);

    private Task<string?> KeyAsync(Guid id) =>
        db.UserSettings.Where(s => s.UserId == id).Select(s => s.DeepLApiKey).SingleOrDefaultAsync();

    private static bool HasKey(string? key) => !string.IsNullOrWhiteSpace(key) && key.Trim() != "SET_IN_DOTENV";

    private async Task<AccountDeepLQuota> CurrentAsync(Guid id, int month)
    {
        var row = await db.AccountDeepLQuotas.FindAsync(id);
        if (row == null) row = db.AccountDeepLQuotas.Add(new() { UserId = id }).Entity;
        if (row.Month != month)
        {
            row.Month = month;
            row.Used = 0;
        }
        return row;
    }

    internal async Task<SharedDeepLStatus> StatusAsync(AccountAccess access)
    {
        var owner = await OperatorIds.SingleAsync();
        var month = Month;
        var rows = await db.AccountDeepLQuotas.AsNoTracking()
            .Where(x => x.UserId == owner || x.UserId == access.UserId).ToDictionaryAsync(x => x.UserId);
        var pool = rows.GetValueOrDefault(owner) ?? new AccountDeepLQuota();
        var total = pool.Month == month ? pool.Used : 0;
        if (access.UserId == owner)
            return new(pool.Enabled, pool.LearnerLimit, total, total >= pool.TotalLimit, pool.TotalLimit);

        var own = rows.GetValueOrDefault(access.UserId);
        var used = own?.Month == month ? own.Used : 0;
        return new(pool.Enabled && HasKey(await KeyAsync(owner)), pool.LearnerLimit, used,
            used >= pool.LearnerLimit || total >= pool.TotalLimit, null);
    }

    internal Task<bool> ConfigureAsync(Guid id, SharedDeepLPolicy policy) =>
        AccountLifecycle.AtomicAsync(db, async () =>
        {
            if (runtime.Mode != AccountMode.Online || !await OperatorIds.ContainsAsync(id) ||
                policy.LearnerLimit < 1 || policy.TotalLimit < policy.LearnerLimit ||
                (policy.Enabled && !HasKey(await KeyAsync(id)))) return false;
            var pool = await CurrentAsync(id, Month);
            pool.Enabled = policy.Enabled;
            pool.LearnerLimit = policy.LearnerLimit;
            pool.TotalLimit = policy.TotalLimit;
            await db.SaveChangesAsync();
            return true;
        });

    // Serialize with account controls and other reservations across API instances.
    // Commit before HTTP. A timeout may already have incurred a provider charge.
    private Task<string> ReserveAsync(Guid id, int count) =>
        AccountLifecycle.AtomicAsync(db, async () =>
        {
            if (runtime.Mode != AccountMode.Online ||
                !await db.AccountInstallations.AnyAsync(i => i.Id == runtime.InstallationId && i.Ready &&
                    i.Mode == AccountMode.Online && i.LearnerAccessEnabled) ||
                !await db.AccountAccess.AnyAsync(x => x.UserId == id && x.Enabled &&
                    x.Mode == AccountMode.Online && x.Role == AccountAccess.Learner) ||
                // Check storage for NULL before decryption. An unreadable personal
                // credential must never trigger use of the shared key.
                !await db.UserSettings.AnyAsync(s => s.UserId == id && s.DeepLApiKey == null)) throw Unavailable();

            var owner = await OperatorIds.SingleOrDefaultAsync();
            var month = Month;
            var pool = await CurrentAsync(owner, month);
            if (!pool.Enabled) throw Unavailable();
            var own = await CurrentAsync(id, month);
            if (count > pool.TotalLimit - pool.Used || count > pool.LearnerLimit - own.Used)
                throw new TranslationProviderNotConfiguredException("DeepL",
                    "Shared DeepL limit reached. Use your own key, choose Wiktionary or wait until next month.");
            var key = await KeyAsync(owner);
            if (!HasKey(key)) throw Unavailable();
            own.Used += count;
            pool.Used += count;
            await db.SaveChangesAsync();
            return key!;
        });

    private static TranslationProviderNotConfiguredException Unavailable() =>
        new("DeepL", "Add your DeepL API key in Settings or choose Wiktionary for key-free word lookup.");

    internal sealed class Lookup(SharedDeepLQuota quota, Guid id, DeepLTranslationService provider) : ITranslationService
    {
        // Use the interface's context-free fallback. Only send the selected term.
        public async Task<string> TranslateTextAsync(string text, string? sourceLang, string targetLang)
        {
            var count = text.EnumerateRunes().Count();
            if (count is < 1 or > 100 || string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl))
                throw new TranslationProviderNotConfiguredException("DeepL",
                    "Shared DeepL supports single terms up to 100 characters.");
            var key = await quota.ReserveAsync(id, count);
            return await provider.TranslateSharedAsync(key, text, sourceLang, targetLang);
        }

        public Task<Dictionary<string, string>> TranslateBatchAsync(List<string> words, string targetLang, string? sourceLang = null) =>
            throw new TranslationProviderNotConfiguredException("DeepL", "Bulk translation requires a personal key.");
    }
}
