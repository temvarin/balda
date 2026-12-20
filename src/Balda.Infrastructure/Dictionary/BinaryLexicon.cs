using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Balda.Domain.Model;
using Balda.Domain.Rules;
using Microsoft.Win32.SafeHandles;

namespace Balda.Infrastructure.Dictionary;

public sealed record BinaryLexiconHeader(
    string SourceName,
    DateTimeOffset BuiltAtUtc,
    int WordCount,
    int BlockSize);

internal sealed record BlockEntry(long Offset, int CompressedLength);

internal readonly record struct LexiconIndexEntry(int BlockIndex, ushort EntryIndex);

/// <summary>
/// Pure-.NET writer for the compact BLX1 binary lexicon format:
/// fixed header + block offset table + sorted word index + GZip-compressed 256-entry JSON blocks.
/// </summary>
public static class BinaryLexiconWriter
{
    public const int DefaultBlockSize = 256;
    internal const ushort FormatVersion = 1;
    internal static ReadOnlySpan<byte> Magic => "BLX1"u8;

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public static void Write(
        string outputPath,
        string sourceName,
        IEnumerable<WordDefinition> definitions,
        int blockSize = DefaultBlockSize)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        ArgumentOutOfRangeException.ThrowIfLessThan(blockSize, 1);

        var sorted = definitions
            .OrderBy(d => d.NormalizedWord, StringComparer.Ordinal)
            .ToArray();

        var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        // Compress blocks into memory buffers first so we know exact offsets upfront.
        var blocks = new List<byte[]>();
        var indexEntries = new List<(string Key, int BlockIndex, ushort EntryIndex)>(sorted.Length);

        for (var i = 0; i < sorted.Length; i += blockSize)
        {
            var count = Math.Min(blockSize, sorted.Length - i);
            var slice = new WordDefinition[count];
            var blockIndex = blocks.Count;
            for (var j = 0; j < count; j++)
            {
                slice[j] = sorted[i + j];
                indexEntries.Add((slice[j].NormalizedWord, blockIndex, (ushort)j));
            }

            var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(slice, JsonOptions);
            using var ms = new MemoryStream();
            using (var gzip = new GZipStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
            {
                gzip.Write(jsonBytes);
            }

            blocks.Add(ms.ToArray());
        }

        var header = new BinaryLexiconHeader(
            sourceName,
            DateTimeOffset.UtcNow,
            sorted.Length,
            blockSize);
        var headerBytes = JsonSerializer.SerializeToUtf8Bytes(header, JsonOptions);

        // Compute start offset of block data section.
        var indexSizeBytes = 4; // entryCount
        foreach (var entry in indexEntries)
        {
            var keyByteCount = Encoding.UTF8.GetByteCount(entry.Key);
            indexSizeBytes += 2 + keyByteCount + 4 + 2; // ushort len + utf8 + int blockIdx + ushort entryIdx
        }

        long dataStartOffset =
            Magic.Length
            + sizeof(ushort) // formatVersion
            + sizeof(int) + headerBytes.Length
            + sizeof(int) + (blocks.Count * (sizeof(long) + sizeof(int)))
            + indexSizeBytes;

        using var fs = File.Create(outputPath);
        using var writer = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: false);

        writer.Write(Magic);
        writer.Write(FormatVersion);
        writer.Write(headerBytes.Length);
        writer.Write(headerBytes);

        writer.Write(blocks.Count);
        var currentOffset = dataStartOffset;
        foreach (var block in blocks)
        {
            writer.Write(currentOffset);
            writer.Write(block.Length);
            currentOffset += block.Length;
        }

        writer.Write(indexEntries.Count);
        foreach (var (key, blockIndex, entryIndex) in indexEntries)
        {
            var keyBytes = Encoding.UTF8.GetBytes(key);
            if (keyBytes.Length > ushort.MaxValue)
            {
                throw new InvalidOperationException($"Lexicon key too long: '{key}'.");
            }

            writer.Write((ushort)keyBytes.Length);
            writer.Write(keyBytes);
            writer.Write(blockIndex);
            writer.Write(entryIndex);
        }

        foreach (var block in blocks)
        {
            writer.Write(block);
        }
    }
}

/// <summary>
/// Thread-safe, low-RAM reader for BLX1 binary lexicons.
/// Keeps only the O(1) FrozenDictionary word index in memory and decompresses 256-entry blocks on demand.
/// </summary>
public sealed class BinaryLexiconReader : IDisposable
{
    private const int MaxCacheEntries = 256;

    private readonly SafeFileHandle _fileHandle;
    private readonly BlockEntry[] _blocks;
    private readonly FrozenDictionary<string, LexiconIndexEntry> _index;
    private readonly ConcurrentDictionary<string, WordDefinition> _cache = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _cacheOrder = new();
    private bool _disposed;

    private BinaryLexiconReader(
        BinaryLexiconHeader header,
        SafeFileHandle fileHandle,
        BlockEntry[] blocks,
        FrozenDictionary<string, LexiconIndexEntry> index)
    {
        Header = header;
        _fileHandle = fileHandle;
        _blocks = blocks;
        _index = index;
    }

    public BinaryLexiconHeader Header { get; }
    public string SourceName => Header.SourceName;
    public int WordCount => _index.Count;

    public static BinaryLexiconReader Open(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        SafeFileHandle? handle = null;
        try
        {
            using var fs = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 64 * 1024);

            using var reader = new BinaryReader(fs, Encoding.UTF8, leaveOpen: false);

            Span<byte> magic = stackalloc byte[4];
            if (reader.Read(magic) != 4 || !magic.SequenceEqual(BinaryLexiconWriter.Magic))
            {
                throw new InvalidDataException($"File '{filePath}' is not a valid BLX1 lexicon.");
            }

            var version = reader.ReadUInt16();
            if (version != BinaryLexiconWriter.FormatVersion)
            {
                throw new InvalidDataException($"Unsupported BLX format version {version}.");
            }

            var headerLen = reader.ReadInt32();
            if (headerLen is <= 0 or > 1_000_000)
            {
                throw new InvalidDataException("Invalid BLX header length.");
            }

            var headerBytes = reader.ReadBytes(headerLen);
            var header = JsonSerializer.Deserialize<BinaryLexiconHeader>(headerBytes, BinaryLexiconWriter.JsonOptions)
                ?? throw new InvalidDataException("Failed to deserialize BLX header.");

            var blockCount = reader.ReadInt32();
            if (blockCount < 0)
            {
                throw new InvalidDataException("Invalid BLX block count.");
            }

            var blocks = new BlockEntry[blockCount];
            for (var i = 0; i < blockCount; i++)
            {
                var offset = reader.ReadInt64();
                var length = reader.ReadInt32();
                blocks[i] = new BlockEntry(offset, length);
            }

            var entryCount = reader.ReadInt32();
            if (entryCount < 0)
            {
                throw new InvalidDataException("Invalid BLX entry count.");
            }

            var dict = new Dictionary<string, LexiconIndexEntry>(entryCount, StringComparer.Ordinal);
            var keyBuf = new byte[256];
            for (var i = 0; i < entryCount; i++)
            {
                var keyLen = reader.ReadUInt16();
                if (keyLen > keyBuf.Length)
                {
                    keyBuf = new byte[keyLen];
                }

                var read = reader.Read(keyBuf, 0, keyLen);
                if (read != keyLen)
                {
                    throw new EndOfStreamException("Unexpected end of BLX index.");
                }

                var key = Encoding.UTF8.GetString(keyBuf, 0, keyLen);
                var blockIndex = reader.ReadInt32();
                var entryIndex = reader.ReadUInt16();
                if ((uint)blockIndex >= (uint)blocks.Length)
                {
                    throw new InvalidDataException($"BLX entry '{key}' references out-of-range block {blockIndex}.");
                }

                dict[key] = new LexiconIndexEntry(blockIndex, entryIndex);
            }

            handle = File.OpenHandle(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
            return new BinaryLexiconReader(header, handle, blocks, dict.ToFrozenDictionary(StringComparer.Ordinal));
        }
        catch
        {
            handle?.Dispose();
            throw;
        }
    }

    public bool Contains(string normalizedWord) =>
        RussianAlphabet.TryNormalizeWord(normalizedWord, out var canonical)
        && _index.ContainsKey(canonical);

    public ValueTask<WordDefinition?> GetDefinitionAsync(
        string normalizedWord,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!RussianAlphabet.TryNormalizeWord(normalizedWord, out var canonical))
        {
            return ValueTask.FromResult<WordDefinition?>(null);
        }

        if (_cache.TryGetValue(canonical, out var cached))
        {
            return ValueTask.FromResult<WordDefinition?>(cached);
        }

        if (!_index.TryGetValue(canonical, out var location))
        {
            return ValueTask.FromResult<WordDefinition?>(null);
        }

        var blockMeta = _blocks[location.BlockIndex];
        var compressed = new byte[blockMeta.CompressedLength];
        var totalRead = 0;
        while (totalRead < compressed.Length)
        {
            var n = RandomAccess.Read(_fileHandle, compressed.AsSpan(totalRead), blockMeta.Offset + totalRead);
            if (n == 0)
            {
                throw new EndOfStreamException($"Unexpected EOF reading BLX block {location.BlockIndex}.");
            }

            totalRead += n;
        }

        using var ms = new MemoryStream(compressed, writable: false);
        using var gzip = new GZipStream(ms, CompressionMode.Decompress);
        var entries = JsonSerializer.Deserialize<WordDefinition[]>(gzip, BinaryLexiconWriter.JsonOptions);
        if (entries is null || location.EntryIndex >= entries.Length)
        {
            return ValueTask.FromResult<WordDefinition?>(null);
        }

        var definition = entries[location.EntryIndex];
        CacheDefinition(canonical, definition);
        return ValueTask.FromResult<WordDefinition?>(definition);
    }

    private void CacheDefinition(string key, WordDefinition definition)
    {
        if (_cache.TryAdd(key, definition))
        {
            _cacheOrder.Enqueue(key);
            while (_cache.Count > MaxCacheEntries && _cacheOrder.TryDequeue(out var evicted))
            {
                _cache.TryRemove(evicted, out _);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _fileHandle.Dispose();
    }
}
