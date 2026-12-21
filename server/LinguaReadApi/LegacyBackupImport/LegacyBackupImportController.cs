using LinguaReadApi.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace LinguaReadApi.LegacyBackupImport;

// Runs BEFORE MVC multipart model binding so disabled/legacy-mode requests never buffer
// a 30 MiB upload body to disk, and throttles preview/commit before reading multipart data.
internal sealed class LegacyBackupImportGateFilter(
    AccountRuntime runtime,
    IOptions<LegacyBackupImportOptions> options,
    AccountThrottles throttles) : IAsyncResourceFilter
{
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        if (!options.Value.Enabled || !runtime.IsNewMode)
        {
            context.Result = new NotFoundResult();
            return;
        }

        var session = VerifiedAccountSession.Get(context.HttpContext);
        if (session == null)
        {
            context.Result = new UnauthorizedResult();
            return;
        }

        var method = context.HttpContext.Request.Method;
        if (HttpMethods.IsPost(method))
        {
            var path = context.HttpContext.Request.Path.Value ?? "";
            var op = path.EndsWith("/commit", StringComparison.OrdinalIgnoreCase)
                ? "legacy-backup-commit"
                : "legacy-backup-preview";
            if (!throttles.Admit(context.HttpContext, op, session.User.Id.ToString("N"), perSource: 10, perTarget: 5))
            {
                context.Result = new ObjectResult(new
                {
                    code = "rate_limited",
                    message = "Too many backup import attempts. Wait a few minutes and try again."
                })
                {
                    StatusCode = StatusCodes.Status429TooManyRequests
                };
                return;
            }
        }

        await next();
    }
}

[ApiController]
[Route("api/legacy-backup-import")]
[Authorize]
[ServiceFilter(typeof(LegacyBackupImportGateFilter))]
public sealed class LegacyBackupImportController(
    LegacyBackupImportService service) : ControllerBase
{
    [HttpPost("preview")]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> Preview(IFormFile? backupFile, CancellationToken ct)
    {
        var session = VerifiedAccountSession.Get(HttpContext);
        if (session == null) return Unauthorized();
        if (backupFile == null || backupFile.Length == 0)
            return BadRequest(new { code = "empty_file", message = "Choose a .backup file to preview." });

        try
        {
            await using var stream = backupFile.OpenReadStream();
            var preview = await service.PreviewAsync(session.User.Id, stream, backupFile.Length, ct);
            return Ok(preview);
        }
        catch (LegacyBackupImportException ex)
        {
            return StatusCode(ex.StatusCode, new { code = ex.Code, message = ex.Message });
        }
    }

    [HttpPost("commit")]
    public IActionResult Commit([FromBody] LegacyBackupCommitRequest? request)
    {
        var session = VerifiedAccountSession.Get(HttpContext);
        if (session == null) return Unauthorized();
        if (request == null || request.PreviewId == Guid.Empty || string.IsNullOrWhiteSpace(request.Sha256))
            return BadRequest(new { code = "invalid_request", message = "Preview the backup before starting the import." });

        try
        {
            var job = service.EnqueueCommit(session.User.Id, request.PreviewId, request.Sha256);
            return Accepted(job);
        }
        catch (LegacyBackupImportException ex)
        {
            return StatusCode(ex.StatusCode, new { code = ex.Code, message = ex.Message });
        }
    }

    [HttpGet("jobs/{jobId:guid}")]
    public IActionResult GetJob(Guid jobId)
    {
        var session = VerifiedAccountSession.Get(HttpContext);
        if (session == null) return Unauthorized();

        var job = service.GetJob(session.User.Id, jobId);
        return job == null ? NotFound(new { code = "job_not_found", message = "Import job not found." }) : Ok(job);
    }
}

public static class LegacyBackupImportExtensions
{
    public static IServiceCollection AddLegacyBackupImport(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<LegacyBackupImportOptions>(
            configuration.GetSection(LegacyBackupImportOptions.SectionName));
        services.AddScoped<LegacyBackupImportGateFilter>();
        services.AddSingleton<LegacyBackupImportService>();
        services.AddHostedService<LegacyBackupImportWorker>();
        return services;
    }
}
