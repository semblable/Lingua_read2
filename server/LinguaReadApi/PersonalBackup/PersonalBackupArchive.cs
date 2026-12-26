using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using static LinguaReadApi.PersonalBackup.PersonalBackupSchema;

namespace LinguaReadApi.PersonalBackup;

internal sealed class PersonalBackupArchive : IAsyncDisposable
{
    private const string Manifest = "manifest.json";
    internal const int ManifestLimit = 64 * 1024 * 1024;
    internal const int EntryLimit = 25_001;
    private readonly ZipArchive _zip;
    private readonly Dictionary<string, ZipArchiveEntry> _media;
    private readonly FileStream _stream;

    private PersonalBackupArchive(FileStream stream, ZipArchive zip, Rows rows, Dictionary<string, ZipArchiveEntry> media,
        long epubBytes, long audioBytes)
    {
        _stream = stream;
        _zip = zip;
        _media = media;
        Rows = rows;
        EpubBytes = epubBytes;
        AudioBytes = audioBytes;
    }

    internal Rows Rows { get; }
    internal int MediaCount => _media.Count;
    internal long MediaBytes => _media.Values.Sum(entry => entry.Length);
    internal long EpubBytes { get; }
    internal long AudioBytes { get; }

    internal static async Task<PersonalBackupArchive> OpenAsync(
        AppDbContext db, string path, Guid userId, long limit, CancellationToken ct)
    {
        var stream = File.OpenRead(path);
        ZipArchive? zip = null;
        try
        {
            Check(stream.Length <= limit, "The backup exceeds the size limit.");
            // Bound directory allocation before ZipArchive reads the central directory.
            var entryCount = await ReadDirectoryCountAsync(stream, ct);
            zip = await ZipArchive.CreateAsync(stream, ZipArchiveMode.Read, leaveOpen: true, entryNameEncoding: null, cancellationToken: ct);
            Check(zip.Entries.Count == entryCount, "The ZIP entry count is inconsistent.");
            long total = 0;
            var all = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            var seenIgnoreCase = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries)
            {
                Check(entry.Length >= 0 && entry.Length <= limit - total &&
                    entry.CompressedLength >= 0 && entry.CompressedLength <= stream.Length,
                    "The expanded backup exceeds the size limit.");
                total += entry.Length;
                Check(entry.FullName.Length <= 80 && all.TryAdd(entry.FullName, entry) && seenIgnoreCase.Add(entry.FullName),
                    "The backup has an invalid or duplicate ZIP entry.");
            }
            Check(all.Remove(Manifest, out var manifest) && manifest.Length is > 0 and <= ManifestLimit,
                "The backup manifest is missing or exceeds 64 MiB.");
            Rows rows;
            using (var jsonStream = new MemoryStream((int)manifest!.Length))
            {
                await ReadEntryAsync(manifest, jsonStream, ct);
                jsonStream.Position = 0;
                var backup = await JsonSerializer.DeserializeAsync<PortableBackup>(jsonStream, Json, ct);
                Check(backup != null, "The backup manifest is invalid.");
                rows = Decode(backup!, userId);
            }
            ValidateReferences(db, rows);

            var entryDestinations = new Dictionary<string, (string Root, int? NewsTextId)>(StringComparer.Ordinal);
            var exclusiveAudioEntries = new HashSet<string>(StringComparer.Ordinal);
            long epubBytes = 0;
            long audioBytes = 0;
            PersonalBackupMedia.Transform(rows, userId, (entryName, use) =>
            {
                PersonalBackupMedia.ValidateEntryName(entryName, use.Folder);
                Check(all.TryGetValue(entryName, out var entry) && entry.Length > 0,
                    "An attached media entry is missing or empty.");
                if (use.Folder is "audio_lessons" or "audiobooks")
                    Check(exclusiveAudioEntries.Add(entryName), "A backup audio entry is referenced by multiple items.");
                var destination = (use.DestinationRoot, use.NewsTextId);
                if (entryDestinations.TryGetValue(entryName, out var existing))
                    Check(existing == destination, "A backup media entry is referenced by multiple incompatible items.");
                else
                {
                    entryDestinations.Add(entryName, destination);
                    if (use.Folder == "epub_assets") epubBytes += entry!.Length;
                    else if (use.Folder is "audio_lessons" or "audiobooks") audioBytes += entry!.Length;
                }
                return entryName;
            });
            Check(all.Count == entryDestinations.Count, "The backup contains unreferenced files.");
            return new PersonalBackupArchive(stream, zip, rows, all, epubBytes, audioBytes);
        }
        catch
        {
            if (zip != null) await zip.DisposeAsync();
            await stream.DisposeAsync();
            throw;
        }
    }

    internal async Task VerifyMediaAsync(CancellationToken ct)
    {
        foreach (var entry in _media.Values)
            await ReadEntryAsync(entry, Stream.Null, ct);
    }

    internal async Task ExtractMediaAsync(string staging, CancellationToken ct)
    {
        Directory.CreateDirectory(staging);
        foreach (var (name, entry) in _media)
        {
            await using var target = new FileStream(Path.Combine(staging, Path.GetFileName(name)),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous);
            await ReadEntryAsync(entry, target, ct);
        }
    }

    internal static async Task ExportAsync(string path, Rows rows, string webRoot, Guid userId, long limit, CancellationToken ct)
    {
        var files = new Dictionary<string, (string Entry, FileInfo File, long Bytes, DateTime Modified)>(StringComparer.Ordinal);
        long expanded = 0;
        PersonalBackupMedia.Transform(rows, userId, (filePath, use) =>
        {
            var file = PersonalBackupMedia.OwnedSource(webRoot, filePath, use);
            if (files.TryGetValue(file.FullName, out var existing)) return existing.Entry;
            Check(files.Count < EntryLimit - 1, "This account exceeds the backup file-count limit.");
            Check(file.Length > 0 && file.Length <= limit - expanded, "This account exceeds the backup size limit or contains empty media.");
            expanded += file.Length;
            var name = $"files/{Guid.NewGuid():N}{file.Extension.ToLowerInvariant()}";
            files.Add(file.FullName, (name, file, file.Length, file.LastWriteTimeUtc));
            return name;
        });

        var manifestBudget = Math.Min(ManifestLimit, limit - expanded);
        Check(manifestBudget > 0, "This account exceeds the backup data limit.");

        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            128 * 1024, FileOptions.Asynchronous);
        await using (var zip = await ZipArchive.CreateAsync(output, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, cancellationToken: ct))
        {
            await using (var manifestStream = await zip.CreateEntry(Manifest, CompressionLevel.Fastest).OpenAsync(ct))
            await using (var bounded = new BoundedWriteStream(manifestStream, manifestBudget))
            await using (var writer = new Utf8JsonWriter(bounded))
            {
                writer.WriteStartObject();
                writer.WriteNumber("version", rows.Manifest.Version);
                writer.WritePropertyName("languages");
                JsonSerializer.Serialize(writer, rows.Manifest.Languages, Json);
                writer.WritePropertyName("study");
                writer.WriteStartObject();
                foreach (var table in Tables)
                {
                    writer.WritePropertyName(table.Name);
                    writer.WriteStartArray();
                    foreach (var row in rows.Data[table.Type])
                    {
                        table.WriteEncoded(writer, row);
                        if (writer.BytesPending >= 64 * 1024)
                            await writer.FlushAsync(ct);
                    }
                    writer.WriteEndArray();
                }
                writer.WriteEndObject();
                writer.WritePropertyName("studyRevisions");
                JsonSerializer.Serialize(writer, rows.Manifest.StudyRevisions, Json);
                writer.WriteEndObject();
                await writer.FlushAsync(ct);
            }

            foreach (var (name, file, size, modified) in files.Values)
            {
                file.Refresh();
                Check(file.Exists && file.Length == size && file.LastWriteTimeUtc == modified,
                    "An attached file changed during export. Try backing up again.");
                await PersonalBackupMedia.CopyAttachedFileAsync(file, zip.CreateEntry(name, CompressionLevel.NoCompression), ct);
            }
        }

        foreach (var (_, file, size, modified) in files.Values)
        {
            file.Refresh();
            Check(file.Exists && file.Length == size && file.LastWriteTimeUtc == modified,
                "An attached file changed during export. Try backing up again.");
        }
        Check(output.Length <= limit, "This account exceeds the backup size limit.");
    }

    internal static async Task<int> ReadDirectoryCountAsync(FileStream file, CancellationToken ct)
    {
        const int eocdLength = 22;
        const uint eocdSignature = 0x06054b50;
        const uint zip64Locator = 0x07064b50;
        const uint zip64Record = 0x06064b50;
        var tail = new byte[(int)Math.Min(file.Length, eocdLength + ushort.MaxValue)];
        file.Position = file.Length - tail.Length;
        await file.ReadExactlyAsync(tail, ct);
        for (var index = tail.Length - eocdLength; index >= 0; index--)
        {
            var eocd = tail.AsSpan(index, eocdLength);
            if (BinaryPrimitives.ReadUInt32LittleEndian(eocd) != eocdSignature ||
                BinaryPrimitives.ReadUInt16LittleEndian(eocd[20..]) != tail.Length - index - eocdLength)
                continue;

            Check(BinaryPrimitives.ReadUInt32LittleEndian(eocd[4..]) == 0, "Split ZIP archives are unsupported.");
            long count = BinaryPrimitives.ReadUInt16LittleEndian(eocd[10..]);
            Check(BinaryPrimitives.ReadUInt16LittleEndian(eocd[8..]) == count, "Split ZIP archives are unsupported.");
            long directorySize = BinaryPrimitives.ReadUInt32LittleEndian(eocd[12..]);
            long directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(eocd[16..]);
            var footer = file.Length - tail.Length + index;
            if (count == ushort.MaxValue || directorySize == uint.MaxValue || directoryOffset == uint.MaxValue)
            {
                var locator = new byte[20];
                Check(footer >= locator.Length, "The ZIP64 header is missing.");
                file.Position = footer - locator.Length;
                await file.ReadExactlyAsync(locator, ct);
                Check(BinaryPrimitives.ReadUInt32LittleEndian(locator) == zip64Locator &&
                    BinaryPrimitives.ReadUInt32LittleEndian(locator.AsSpan(4)) == 0 &&
                    BinaryPrimitives.ReadUInt32LittleEndian(locator.AsSpan(16)) == 1, "The ZIP64 header is invalid.");
                var record = new byte[56];
                var recordPosition = BinaryPrimitives.ReadInt64LittleEndian(locator.AsSpan(8));
                Check(recordPosition >= 0 && recordPosition <= footer - locator.Length - record.Length, "The ZIP64 header is invalid.");
                file.Position = recordPosition;
                await file.ReadExactlyAsync(record, ct);
                Check(BinaryPrimitives.ReadUInt32LittleEndian(record) == zip64Record &&
                    BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(4)) == footer - locator.Length - recordPosition - 12 &&
                    BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(16)) == 0, "The ZIP64 header is invalid.");
                count = BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(32));
                Check(BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(24)) == count, "Split ZIP archives are unsupported.");
                directorySize = BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(40));
                directoryOffset = BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(48));
                footer = recordPosition;
            }

            Check(count is > 0 and <= EntryLimit && directorySize > 0 && directorySize <= 8 * 1024 * 1024 &&
                directoryOffset >= 0 && directoryOffset <= footer && directorySize == footer - directoryOffset,
                "The ZIP directory is invalid or exceeds the file limit.");
            return (int)count;
        }
        throw new InvalidDataException("This is not a complete LinguaRead personal backup ZIP.");
    }

    private static async Task ReadEntryAsync(ZipArchiveEntry entry, Stream target, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            await using var source = await entry.OpenAsync(ct);
            var crc = uint.MaxValue;
            long remaining = entry.Length;
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) != 0)
            {
                Check(read <= remaining, "A ZIP file expands beyond its declared length.");
                remaining -= read;
                for (var index = 0; index < read; index++)
                    crc = (crc >> 8) ^ CrcTable[(crc ^ buffer[index]) & 255];
                await target.WriteAsync(buffer.AsMemory(0, read), ct);
            }
            Check(remaining == 0 && ~crc == entry.Crc32, "A ZIP file is truncated or corrupt.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(index =>
    {
        var crc = (uint)index;
        for (var bit = 0; bit < 8; bit++)
            crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320u);
        return crc;
    }).ToArray();

    public async ValueTask DisposeAsync()
    {
        await _zip.DisposeAsync();
        await _stream.DisposeAsync();
    }

    private sealed class BoundedWriteStream(Stream inner, long limit) : Stream
    {
        private long _written;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _written;
        public override long Position { get => _written; set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            Check(count <= limit - _written, "This account exceeds the backup data limit.");
            _written += count;
            inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Check(buffer.Length <= limit - _written, "This account exceeds the backup data limit.");
            _written += buffer.Length;
            inner.Write(buffer);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Check(buffer.Length <= limit - _written, "This account exceeds the backup data limit.");
            _written += buffer.Length;
            return inner.WriteAsync(buffer, cancellationToken);
        }
    }
}
