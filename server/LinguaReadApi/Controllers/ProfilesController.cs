using LinguaReadApi.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LinguaReadApi.Controllers;

[ApiController, Route("api/auth/profiles")]
public sealed class ProfilesController(AccountRuntime runtime, AccountLifecycle accounts) : ControllerBase
{
    [HttpGet, AllowAnonymous]
    public async Task<ActionResult<IReadOnlyList<ProfileSummary>>> List()
    {
        if (runtime.Mode != AccountMode.SharedLocal) return NotFound();
        return Ok(await accounts.ProfilesAsync(HttpContext.RequestAborted));
    }

    [HttpPost, AllowAnonymous, RequestSizeLimit(8192)]
    public async Task<ActionResult<ProfileSummary>> Create(CreateProfileRequest request)
    {
        if (runtime.Mode != AccountMode.SharedLocal) return NotFound();
        return Ok(await accounts.CreateProfileAsync(HttpContext, request));
    }

    [HttpPost("select"), AllowAnonymous, RequestSizeLimit(8192)]
    public async Task<ActionResult<AccountStatus>> Select(SelectProfileRequest request)
    {
        if (runtime.Mode != AccountMode.SharedLocal) return NotFound();
        return Ok(await accounts.SelectAsync(HttpContext, request));
    }

    [HttpPatch("me"), Authorize, RequestSizeLimit(8192)]
    public async Task<ActionResult<ProfileSummary>> Rename(RenameProfileRequest request)
    {
        if (runtime.Mode != AccountMode.SharedLocal) return NotFound();
        return Ok(await accounts.RenameProfileAsync(HttpContext, request.DisplayName));
    }
}
