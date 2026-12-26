using LinguaReadApi.Authorization;
using LinguaReadApi.LegacyBackupImport;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Npgsql;

namespace LinguaReadApi.PersonalBackup;

public sealed class PersonalBackupOptions
{
    public const long MaxArchiveBytes = 8L * 1024 * 1024 * 1024;
    public long MaxBytes { get; set; } = MaxArchiveBytes;
    public string? StagingPath { get; set; }
}

[ApiController]
[Authorize]
[Route("api/personal-backup")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PersonalBackupController(
    AccountRuntime runtime,
    PersonalBackupService service,
    AccountThrottles throttles,
    IOptions<PersonalBackupOptions> options) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Download(CancellationToken ct)
    {
        if (GetAccount("personal-backup-download", out var account) is { } reject) return reject;
        return await RunAsync(async () =>
        {
            var file = await service.ExportAsync(account!, ct);
            HttpContext.Response.RegisterForDispose(file.Lease);
            return File(file.Stream, "application/zip", $"linguaread-personal-backup-{DateTime.UtcNow:yyyy-MM-dd}.zip");
        });
    }

    [HttpPost("preview")]
    [Consumes("application/zip")]
    [RequestSizeLimit(PersonalBackupOptions.MaxArchiveBytes)]
    public async Task<IActionResult> Preview(CancellationToken ct)
    {
        if (GetAccount("personal-backup-preview", out var account) is { } reject) return reject;
        if (Request.ContentLength > options.Value.MaxBytes)
            return StatusCode(413, new { message = "This backup exceeds the server's upload limit." });
        return await RunAsync(async () => Ok(await service.PreviewAsync(account!, Request.Body, ct)));
    }

    [HttpPost("restore")]
    [RequestSizeLimit(4 * 1024)]
    public async Task<IActionResult> Restore([FromBody] PersonalBackupRestoreRequest request, CancellationToken ct)
    {
        if (GetAccount("personal-backup-restore", out var account) is { } reject) return reject;
        if (request.PreviewId == Guid.Empty || !request.ConfirmRestore)
            return BadRequest(new { message = "Preview the backup and confirm restoration into this account." });
        return await RunAsync(async () => Ok(await service.RestoreAsync(account!, request.PreviewId, ct)));
    }

    private IActionResult? GetAccount(string operation, out VerifiedAccountSession? account)
    {
        account = null;
        if (!runtime.IsNewMode) return NotFound();
        account = VerifiedAccountSession.Get(HttpContext);
        if (account == null) return Unauthorized();
        if (!throttles.Admit(HttpContext, operation, account.User.Id.ToString("N"), perSource: 12, perTarget: 6))
            return StatusCode(429, new { message = "Too many backup attempts. Wait a few minutes and try again." });
        return null;
    }

    private async Task<IActionResult> RunAsync(Func<Task<IActionResult>> action)
    {
        try { return await action(); }
        catch (PersonalBackupConflict ex) { return StatusCode(ex.Status, new { message = ex.Message }); }
        catch (LegacyBackupImportException ex) { return StatusCode(ex.StatusCode, new { message = ex.Message }); }
        catch (InvalidDataException ex) { return BadRequest(new { message = ex.Message }); }
        catch (System.Text.Json.JsonException) { return BadRequest(new { message = "The personal backup contains malformed study data." }); }
        catch (EndOfStreamException) { return BadRequest(new { message = "The personal backup is incomplete." }); }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected)
        {
            return Conflict(new { message = "Study data is being updated. Try again in a moment." });
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateException ex) when (ex.InnerException is PostgresException pg && pg.SqlState.StartsWith("23", StringComparison.Ordinal))
        {
            return BadRequest(new { message = "The personal backup contains conflicting or invalid study records." });
        }
    }
}

public sealed record PersonalBackupRestoreRequest(Guid PreviewId, bool ConfirmRestore);

public static class PersonalBackupExtensions
{
    public static IServiceCollection AddPersonalBackup(this IServiceCollection services)
    {
        services.AddOptions<PersonalBackupOptions>().BindConfiguration("PersonalBackup")
            .Validate(options => options.MaxBytes is > 0 and <= PersonalBackupOptions.MaxArchiveBytes);
        services.AddSingleton<PersonalBackupStorage>();
        services.AddScoped<PersonalBackupService>();
        services.AddHostedService<PersonalBackupCleanup>();
        return services;
    }
}
