using System.Text;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Services;

public sealed record SharedDeepLPolicy(bool Enabled, int LearnerLimit, int TotalLimit);
public sealed record SharedDeepLStatus(bool Enabled, int LearnerLimit, int Used, bool Exhausted, int? TotalLimit);
internal sealed class SharedDeepLUnavailableException() : Exception(
    "Shared DeepL could not complete this lookup. Your allowance was restored. Try again later.");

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
        var owner = await OperatorIds.SingleOrDefaultAsync();
        if (owner == Guid.Empty) return new(false, 0, 0, false, null);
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

    internal Task<bool> ConfigureAsync(HttpContext context, AccountLifecycle accounts, SharedDeepLPolicy policy) =>
        AccountLifecycle.AtomicAsync(db, async () =>
        {
            var (actor, access) = await accounts.RecheckSessionAsync(context);
            if (access.Role != AccountAccess.Operator) return false;
            var id = actor.Id;
            if (runtime.Mode != AccountMode.Online || !await OperatorIds.ContainsAsync(id) ||
                policy.LearnerLimit < 1 || policy.TotalLimit < policy.LearnerLimit ||
                (policy.Enabled && !HasKey(await KeyAsync(id)))) return false;
            var pool = await CurrentAsync(id, Month);
            pool.Enabled = policy.Enabled;
            pool.LearnerLimit = policy.LearnerLimit;
            pool.TotalLimit = policy.TotalLimit;
            AccountLifecycle.Audit(db, id, null, policy.Enabled ? "enable-shared-deepl" : "disable-shared-deepl", clock.GetUtcNow());
            await db.SaveChangesAsync();
            return true;
        });

    // Serialize with account controls and other reservations across API instances.
    // Commit before HTTP. The local allowance counts successful lookups, even
    // when the provider might bill for a timed-out request.
    private sealed record Reservation(Guid Owner, int Month, int Count, string Key);

    private Task<Reservation> ReserveAsync(Guid id, int count) =>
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
            if (owner == Guid.Empty) throw Unavailable();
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
            return new Reservation(owner, month, count, key!);
        });

    private Task RefundAsync(Guid id, Reservation reservation) =>
        AccountLifecycle.AtomicAsync(db, async () =>
        {
            // Read fresh counters under the same lock. Do not recreate deleted
            // accounts or subtract a late failure from a new month's usage.
            var rows = await db.AccountDeepLQuotas
                .Where(x => (x.UserId == id || x.UserId == reservation.Owner) && x.Month == reservation.Month)
                .ToListAsync();
            foreach (var row in rows) row.Used = Math.Max(0, row.Used - reservation.Count);
            return await db.SaveChangesAsync();
        });

    private static TranslationProviderNotConfiguredException Unavailable() =>
        new("DeepL", "Add your DeepL API key in Settings or choose Wiktionary for key-free word lookup.");

    internal sealed class Lookup(SharedDeepLQuota quota, Guid id, DeepLTranslationService provider) : ITranslationService
    {
        // Use the interface's context-free fallback. Only send the selected term.
        public async Task<string> TranslateTextAsync(string text, string? sourceLang, string targetLang)
        {
            var count = text is { Length: > 0 and <= 200 } ? text.EnumerateRunes().Count() : 0;
            if (count is < 1 or > 100 || string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl))
                throw new TranslationProviderNotConfiguredException("DeepL",
                    "Shared DeepL supports single terms up to 100 characters.");
            var reservation = await quota.ReserveAsync(id, count);
            var success = false;
            try
            {
                var result = await provider.TranslateSharedAsync(reservation.Key, text, sourceLang, targetLang);
                if (string.IsNullOrWhiteSpace(result)) throw new SharedDeepLUnavailableException();
                success = true;
                return result;
            }
            finally
            {
                if (!success) await quota.RefundAsync(id, reservation);
            }
        }

        public Task<Dictionary<string, string>> TranslateBatchAsync(List<string> words, string targetLang, string? sourceLang = null) =>
            throw new TranslationProviderNotConfiguredException("DeepL", "Bulk translation requires a personal key.");
    }
}
