namespace LinguaReadApi.Utilities;

internal static class AudioAssetStorage
{
    internal static FileInfo? FindOwnedFile(string root, string? storedPath, string folder, string ownerFolder)
    {
        var segments = storedPath?.TrimStart('/').Split('/');
        if (segments is not [var media, var owner, var fileName] || media != folder || owner != ownerFolder ||
            fileName is "" or "." or ".." || fileName.Contains('\\') || fileName.Contains(':') ||
            fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !UploadedContentTypes.For($"/{folder}").TryGetContentType(fileName, out _))
            return null;

        var file = new FileInfo(Path.Combine(root, folder, ownerFolder, fileName));
        if (!file.Exists || IsLinked(file) || IsLinked(file.Directory!) || IsLinked(file.Directory!.Parent!))
            return null;
        return file;
    }

    private static bool IsLinked(FileSystemInfo entry) => (entry.Attributes & FileAttributes.ReparsePoint) != 0;
}
