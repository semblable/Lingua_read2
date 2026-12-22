using System.Globalization;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Utilities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Controllers;

[ApiController]
[Authorize]
[Route("api/media")]
public sealed class AudioMediaController(AppDbContext db, IWebHostEnvironment host) : ControllerBase
{
    [HttpGet("audio-lessons/{textId:int}")]
    [HttpHead("audio-lessons/{textId:int}")]
    public async Task<IActionResult> Lesson(int textId, CancellationToken cancellationToken)
    {
        if (VerifiedAccountSession.Get(HttpContext) is not { } account) return NotFound();
        var path = await db.Texts.AsNoTracking()
            .Where(text => text.TextId == textId && text.UserId == account.User.Id && text.IsAudioLesson)
            .Select(text => text.AudioFilePath)
            .SingleOrDefaultAsync(cancellationToken);
        return AudioFile(path, "audio_lessons", account.User.Id.ToString("D"));
    }

    [HttpGet("audiobooks/{bookId:int}/{trackId:int}")]
    [HttpHead("audiobooks/{bookId:int}/{trackId:int}")]
    public async Task<IActionResult> Track(int bookId, int trackId, CancellationToken cancellationToken)
    {
        if (VerifiedAccountSession.Get(HttpContext) is not { } account) return NotFound();
        var path = await db.AudiobookTracks.AsNoTracking()
            .Where(track => track.Id == trackId && track.BookId == bookId && track.Book.UserId == account.User.Id)
            .Select(track => track.FilePath)
            .SingleOrDefaultAsync(cancellationToken);
        return AudioFile(path, "audiobooks", bookId.ToString(CultureInfo.InvariantCulture));
    }

    private IActionResult AudioFile(string? path, string folder, string ownerFolder)
    {
        var root = BookAssetStorage.ResolveWebRoot(environment: host);
        var file = AudioAssetStorage.FindOwnedFile(root, path, folder, ownerFolder);
        if (file == null || !UploadedContentTypes.For($"/{folder}").TryGetContentType(file.Name, out var contentType))
            return NotFound();

        return PhysicalFile(file.FullName, contentType, enableRangeProcessing: true);
    }
}
