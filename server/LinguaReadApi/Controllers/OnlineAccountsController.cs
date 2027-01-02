using LinguaReadApi.Authorization;
using LinguaReadApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LinguaReadApi.Controllers;

[ApiController, Route("api/auth/online"), RequestSizeLimit(8192)]
public sealed class OnlineAccountsController(AccountRuntime runtime, OnlineAccounts accounts) : ControllerBase
{
    [HttpPost("bootstrap"), AllowAnonymous]
    public Task<IActionResult> Bootstrap(AccountBootstrapRequest request) =>
        CompleteAsync(() => accounts.BootstrapAsync(HttpContext, request));

    [HttpPost("enroll"), AllowAnonymous]
    public Task<IActionResult> Enroll(AccountGrantRequest request) =>
        CompleteAsync(() => accounts.BeginInvitationAsync(HttpContext, request.Token));

    [HttpPost("resend"), AllowAnonymous]
    public Task<IActionResult> Resend(AccountGrantRequest request) =>
        CompleteAsync(() => accounts.ResendAsync(HttpContext, request.Token));

    [HttpPost("verify"), AllowAnonymous]
    public Task<IActionResult> Verify(AccountGrantPasswordRequest request) =>
        CompleteAsync(() => accounts.ConfirmEnrollmentAsync(HttpContext, request));

    [HttpPost("preview"), AllowAnonymous]
    public async Task<ActionResult<AccountGrantPreview>> Preview(AccountGrantPreviewRequest request)
    {
        if (runtime.Mode != AccountMode.Online) return NotFound();
        return Ok(await accounts.PreviewAsync(HttpContext, request));
    }

    [HttpPost("forgot-password"), AllowAnonymous]
    public async Task<IActionResult> ForgotPassword(AccountEmailRequest request)
    {
        if (runtime.Mode != AccountMode.Online) return NotFound();
        await accounts.RequestPasswordResetAsync(HttpContext, request.Email);
        return Accepted();
    }

    [HttpPost("reset-password"), AllowAnonymous]
    public Task<IActionResult> ResetPassword(AccountGrantPasswordRequest request) =>
        CompleteAsync(() => accounts.ResetPasswordAsync(HttpContext, request));

    [HttpPost("change-email"), Authorize]
    public Task<IActionResult> ChangeEmail(AccountChangeEmailRequest request) =>
        CompleteAsync(() => accounts.StartEmailChangeAsync(HttpContext, request));

    [HttpPost("verify-email"), AllowAnonymous]
    public Task<IActionResult> VerifyEmail(AccountGrantRequest request) =>
        CompleteAsync(() => accounts.ConfirmEmailChangeAsync(HttpContext, request.Token));

    private async Task<IActionResult> CompleteAsync(Func<Task> operation)
    {
        if (runtime.Mode != AccountMode.Online) return NotFound();
        await operation();
        return NoContent();
    }
}

[ApiController, Authorize, Route("api/accounts"), RequestSizeLimit(8192)]
public sealed class OperatorAccountsController(AccountRuntime runtime, OnlineAccounts accounts) : ControllerBase
{
    [HttpGet("shared-deepl")]
    public async Task<IActionResult> SharedDeepL([FromServices] SharedDeepLQuota quota)
    {
        if (runtime.Mode != AccountMode.Online) return NotFound();
        if (VerifiedAccountSession.Get(HttpContext) is not { } session) return Unauthorized();
        return Ok(await quota.StatusAsync(session.Access));
    }

    [HttpPut("shared-deepl")]
    public async Task<IActionResult> SharedDeepL(SharedDeepLPolicy policy, [FromServices] SharedDeepLQuota quota,
        [FromServices] AccountLifecycle lifecycle)
    {
        if (runtime.Mode != AccountMode.Online) return NotFound();
        if (VerifiedAccountSession.Get(HttpContext) is not { IsOperator: true } session) return Forbid();
        if (!await quota.ConfigureAsync(HttpContext, lifecycle, policy))
            return BadRequest(new { message = "Check your limits and save your DeepL key before enabling sharing." });
        return Ok(await quota.StatusAsync(session.Access));
    }

    [HttpGet("learners")]
    public async Task<ActionResult<IReadOnlyList<LearnerAccount>>> Learners()
    {
        if (runtime.Mode != AccountMode.Online) return NotFound();
        return Ok(await accounts.LearnersAsync(HttpContext));
    }

    [HttpGet("invites")]
    public async Task<ActionResult<IReadOnlyList<LearnerInvitation>>> Invitations()
    {
        if (runtime.Mode != AccountMode.Online) return NotFound();
        return Ok(await accounts.InvitationsAsync(HttpContext));
    }

    [HttpPost("invites")]
    public async Task<ActionResult<LearnerInvitation>> Invite(AccountEmailRequest request)
    {
        if (runtime.Mode != AccountMode.Online) return NotFound();
        return Ok(await accounts.InviteAsync(HttpContext, request.Email, null));
    }

    [HttpPost("invites/{id:guid}/reissue")]
    public async Task<ActionResult<LearnerInvitation>> Reissue(Guid id)
    {
        if (runtime.Mode != AccountMode.Online) return NotFound();
        return Ok(await accounts.InviteAsync(HttpContext, null, id));
    }

    [HttpPost("invites/{id:guid}/cancel")]
    public Task<IActionResult> Cancel(Guid id) =>
        CompleteAsync(() => accounts.CancelInvitationAsync(HttpContext, id));

    [HttpPost("learners/{id:guid}/suspend")]
    public Task<IActionResult> Suspend(Guid id) =>
        CompleteAsync(() => accounts.SetLearnerEnabledAsync(HttpContext, id, false));

    [HttpPost("learners/{id:guid}/reinstate")]
    public Task<IActionResult> Reinstate(Guid id) =>
        CompleteAsync(() => accounts.SetLearnerEnabledAsync(HttpContext, id, true));

    [HttpGet("controls")]
    public async Task<ActionResult<AccountControls>> Controls()
    {
        if (runtime.Mode != AccountMode.Online) return NotFound();
        return Ok(await accounts.GetControlsAsync(HttpContext));
    }

    [HttpPut("controls")]
    public async Task<ActionResult<AccountControls>> Controls(AccountControls request)
    {
        if (runtime.Mode != AccountMode.Online) return NotFound();
        return Ok(await accounts.SetControlsAsync(HttpContext, request));
    }

    private async Task<IActionResult> CompleteAsync(Func<Task<bool>> operation)
    {
        if (runtime.Mode != AccountMode.Online) return NotFound();
        await operation();
        return NoContent();
    }
}
