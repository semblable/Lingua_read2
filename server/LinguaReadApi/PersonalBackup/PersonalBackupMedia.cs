using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using LinguaReadApi.Models;
using LinguaReadApi.Utilities;
using static LinguaReadApi.PersonalBackup.PersonalBackupSchema;

namespace LinguaReadApi.PersonalBackup;

internal sealed class PersonalBackupMedia
{
    internal sealed record Use(string Folder, string DestinationRoot, string? OriginRoot = null, int? NewsTextId = null, int? BookId = null);

    internal static void Transform(Rows rows, Guid userId, Func<string, Use, string> replace)
    {
        var owner = userId.ToString("D");
        foreach (var book in rows.Get<Book>())
        {
            if (book.CoverImagePath is not { Length: > 0 } cover) continue;
            var destinationRoot = $"epub_assets/{owner}/{Number(book.BookId)}";
            var origin = cover.TrimStart('/').StartsWith("hardcover-covers/", StringComparison.Ordinal)
                ? $"hardcover-covers/{userId:N}" : null;
            book.CoverImagePath = replace(cover, new Use("epub_assets", destinationRoot, origin, BookId: book.BookId));
        }

        foreach (var track in rows.Get<AudiobookTrack>())
            track.FilePath = replace(track.FilePath, new Use("audiobooks", $"audiobooks/{Number(track.BookId)}"));

        foreach (var text in rows.Get<Text>())
        {
            // MPV transcripts have no uploaded audio. Their tag can be edited or
            // replaced automatically when the lesson is finished.
            if (text.AudioFilePath is { Length: > 0 } audio)
            {
                Check(text.IsAudioLesson, "A lesson has inconsistent audio data.");
                text.AudioFilePath = replace(audio, new Use("audio_lessons", $"audio_lessons/{owner}"));
            }

            var lead = text.ImagePath;
            if (!string.IsNullOrEmpty(lead))
            {
                var location = $"epub_assets/{owner}/{BookAssetStorage.NewsImageFolder}";
                text.ImagePath = replace(lead, new Use("epub_assets", location, NewsTextId: text.TextId));
            }

            if (text.StructuredContent == null) continue;
            var blocks = JsonSerializer.Deserialize<List<ReaderContentBlock>>(text.StructuredContent, Json);
            Check(blocks != null, "A text contains unsupported structured content.");
            foreach (var block in blocks!)
            {
                Check(block != null && block.Type is "title" or "paragraph" or "image", "A text contains an unsupported reader block.");
                if (block!.ImageUrl is not { Length: > 0 } image) continue;
                Check(block.Type == "image", "A reader image appears in an unsupported block.");
                if (lead != null && image.TrimStart('/') == lead.TrimStart('/'))
                {
                    block.ImageUrl = text.ImagePath;
                    continue;
                }
                Check(text.BookId.HasValue, "An image does not belong to an EPUB book or news article.");
                block.ImageUrl = replace(image, new Use("epub_assets", $"epub_assets/{owner}/{Number(text.BookId!.Value)}"));
            }
            text.StructuredContent = JsonSerializer.Serialize(blocks, Json);
        }
    }

    internal static FileInfo OwnedSource(string webRoot, string path, Use use)
    {
        var root = use.OriginRoot ?? use.DestinationRoot;
        var prefix = root + "/";
        path = path.TrimStart('/');
        Check(path.StartsWith(prefix, StringComparison.Ordinal), "A media reference is outside its account or item.");
        var fileName = path[prefix.Length..];
        Check(SafeFileName(fileName, use.Folder), "A media reference uses an unsupported file name or type.");
        if (use.OriginRoot != null && use.BookId is { } bookId)
            Check(Path.GetFileNameWithoutExtension(fileName) == Number(bookId), "A cover belongs to a different book.");
        if (use.NewsTextId is { } textId)
            Check(Path.GetFileNameWithoutExtension(fileName) == Number(textId), "A news image belongs to a different article.");
        var file = FindSafeFile(webRoot, root, fileName);
        if (file == null && use.NewsTextId.HasValue && BookAssetStorage.PreviousNewsWebRoot(webRoot) is { } previousRoot)
            file = FindSafeFile(previousRoot, root, fileName);
        Check(file != null, "An attached media file is missing or unsafe.");
        return file!;
    }

    internal static FileInfo? TryFindOwnedFile(string webRoot, string path, Use use)
    {
        var root = use.OriginRoot ?? use.DestinationRoot;
        var prefix = root + "/";
        path = path.TrimStart('/');
        if (!path.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var fileName = path[prefix.Length..];
        if (!SafeFileName(fileName, use.Folder)) return null;
        if (use.OriginRoot != null && use.BookId is { } bookId && Path.GetFileNameWithoutExtension(fileName) != Number(bookId))
            return null;
        return FindSafeFile(webRoot, root, fileName);
    }

    private static FileInfo? FindSafeFile(string baseRoot, string root, string fileName)
    {
        var directory = baseRoot;
        foreach (var segment in root.Split('/'))
        {
            directory = Path.Combine(directory, segment);
            if (!Directory.Exists(directory) || IsLink(directory)) return null;
        }
        var file = new FileInfo(Path.Combine(directory, fileName));
        return file.Exists && !IsLink(file.FullName) ? file : null;
    }

    internal static void ValidateEntryName(string entryName, string folder)
    {
        Check(entryName.StartsWith("files/", StringComparison.Ordinal) &&
              SafeFileName(entryName["files/".Length..], folder) &&
              Guid.TryParseExact(Path.GetFileNameWithoutExtension(entryName), "N", out _),
            "The backup contains an invalid media reference.");
    }

    internal static string Destination(string entryName, string root, Guid publicationId, int? newsText = null)
    {
        var fileName = Path.GetFileName(entryName);
        var extension = Path.GetExtension(fileName);
        return $"{root}/{(newsText.HasValue ? Number(newsText.Value) : $"personal-backup-{publicationId:N}-{Path.GetFileNameWithoutExtension(fileName)}")}{extension}";
    }

    internal static async Task CopyBoundedAsync(Stream source, Stream destination, long limit, CancellationToken ct,
        long? expectedBytes = null, TimeSpan? readTimeout = null, Action<int>? reserveBytes = null)
    {
        var buffer = new byte[128 * 1024];
        long count = 0;
        while (true)
        {
            int length;
            if (readTimeout is { } timeout)
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(timeout);
                try
                {
                    length = await source.ReadAsync(buffer, readCts.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested && readCts.IsCancellationRequested)
                {
                    throw new PersonalBackupConflict(408, "The backup upload stalled. Try uploading again.");
                }
            }
            else
            {
                length = await source.ReadAsync(buffer, ct);
            }
            if (length == 0) break;
            count += length;
            Check(count <= limit, "The backup or one of its files exceeds the size limit.");
            reserveBytes?.Invoke(length);
            await destination.WriteAsync(buffer.AsMemory(0, length), ct);
        }
        Check(expectedBytes == null || count == expectedBytes, "A backup file changed or is truncated.");
    }

    internal static async Task CopyAttachedFileAsync(FileInfo file, ZipArchiveEntry entry, CancellationToken ct)
    {
        var modified = file.LastWriteTimeUtc;
        var length = file.Length;
        await using var source = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var destination = await entry.OpenAsync(ct);
        await CopyBoundedAsync(source, destination, length, ct, length);
        file.Refresh();
        Check(file.Exists && file.LastWriteTimeUtc == modified && file.Length == length,
            "An attached file changed during export. Try backing up again.");
    }

    private static bool SafeFileName(string name, string folder) =>
        name.Length is > 0 and <= 240 && name is not ("." or "..") &&
        !name.Contains('/') && !name.Contains('\\') && !name.Contains(':') &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        !name.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) &&
        UploadedContentTypes.For($"/{folder}").TryGetContentType(name, out _);

    internal static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    private static string Number(int number) => number.ToString(CultureInfo.InvariantCulture);
}
