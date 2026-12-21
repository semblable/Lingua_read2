using LinguaReadApi.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace LinguaReadApi.LegacyBackupImport;

// Disables ASP.NET Core multipart form buffering so Preview streams directly into a single temp file
// only AFTER gate, eligibility, emptiness, staging-slot, and throttle checks succeed.
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
internal sealed class DisableFormValueModelBindingAttribute : Attribute, IResourceFilter
{
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        context.ValueProviderFactories.RemoveType<FormValueProviderFactory>();
        context.ValueProviderFactories.RemoveType<FormFileValueProviderFactory>();
        context.ValueProviderFactories.RemoveType<JQueryFormValueProviderFactory>();
    }

    public void OnResourceExecuted(ResourceExecutedContext context) { }
}

// Runs BEFORE MVC model binding so disabled/legacy-mode requests return 404 without reading
// request bodies, and throttles commit requests before JSON binding. Preview throttling is charged
// inside LegacyBackupImportService only after confirming no slot/active-job contention.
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

        if (HttpMethods.IsPost(context.HttpContext.Request.Method))
        {
            var actionName = (context.ActionDescriptor as ControllerActionDescriptor)?.ActionName;
            var trimmedPath = (context.HttpContext.Request.Path.Value ?? "").TrimEnd('/');
            var isCommit = string.Equals(actionName, nameof(LegacyBackupImportController.Commit), StringComparison.OrdinalIgnoreCase) ||
                           trimmedPath.EndsWith("/commit", StringComparison.OrdinalIgnoreCase);
            if (isCommit &&
                !throttles.Admit(context.HttpContext, "legacy-backup-commit", session.User.Id.ToString("N"), perSource: 10, perTarget: 5))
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
    LegacyBackupImportService service,
    IOptions<LegacyBackupImportOptions> options,
    AccountThrottles throttles) : ControllerBase
{
    private const int MaxMultipartBoundaryLength = 128;

    [HttpPost("preview")]
    [Consumes("multipart/form-data")]
    [DisableFormValueModelBinding]
    public async Task<IActionResult> Preview(CancellationToken ct)
    {
        var session = VerifiedAccountSession.Get(HttpContext);
        if (session == null) return Unauthorized();

        var maxUploadBytes = options.Value.MaxUploadBytes;
        var maxRequestBodyBytes = maxUploadBytes + LegacyBackupImportService.MultipartFramingOverheadBytes;
        var maxBodyFeature = HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (maxBodyFeature is { IsReadOnly: false })
            maxBodyFeature.MaxRequestBodySize = maxRequestBodyBytes;

        if (!MediaTypeHeaderValue.TryParse(Request.ContentType, out var mediaType) ||
            !mediaType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { code = "invalid_request", message = "Upload must use multipart/form-data." });
        }

        var boundary = HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value;
        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > MaxMultipartBoundaryLength)
        {
            return BadRequest(new { code = "invalid_request", message = "Missing or invalid multipart upload boundary." });
        }

        if (Request.ContentLength is { } contentLength && contentLength > maxRequestBodyBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new
            {
                code = "backup_too_large",
                message = $"Backup file exceeds the {Math.Max(1, maxUploadBytes / (1024 * 1024))} MiB upload limit."
            });
        }

        try
        {
            var preview = await service.PreviewMultipartAsync(
                session.User.Id,
                boundary,
                Request.Body,
                Request.ContentLength,
                () => throttles.Admit(HttpContext, "legacy-backup-preview", session.User.Id.ToString("N"), perSource: 10, perTarget: 5),
                ct);
            return Ok(preview);
        }
        catch (LegacyBackupImportException ex)
        {
            return StatusCode(ex.StatusCode, new { code = ex.Code, message = ex.Message });
        }
    }

    [HttpPost("commit")]
    public async Task<IActionResult> Commit([FromBody] LegacyBackupCommitRequest? request, CancellationToken ct)
    {
        var session = VerifiedAccountSession.Get(HttpContext);
        if (session == null) return Unauthorized();
        if (request == null || request.PreviewId == Guid.Empty || string.IsNullOrWhiteSpace(request.Sha256))
            return BadRequest(new { code = "invalid_request", message = "Preview the backup before starting the import." });

        try
        {
            var job = await service.EnqueueCommitAsync(session.User.Id, request.PreviewId, request.Sha256, ct);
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
