using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Authorization;

internal static class AccountWorkEligibility
{
    internal static IQueryable<Guid> ActiveOwners(AppDbContext db, AccountRuntime runtime) =>
        from access in db.AccountAccess.AsNoTracking()
        join user in db.Users.AsNoTracking() on access.UserId equals user.Id
        from installation in db.AccountInstallations.AsNoTracking()
        where installation.Slot == AccountInstallation.Singleton && installation.Id == runtime.InstallationId &&
            installation.Ready && installation.Mode == runtime.Mode && access.Mode == runtime.Mode && access.Enabled &&
            (access.Role != AccountAccess.Learner || installation.LearnerAccessEnabled)
        select user.Id;

    internal static Task<bool> IsActiveAsync(AppDbContext db, AccountRuntime? runtime, Guid owner, CancellationToken cancellationToken) =>
        runtime?.IsNewMode == true
            ? ActiveOwners(db, runtime).AnyAsync(id => id == owner, cancellationToken)
            : Task.FromResult(true);
}
