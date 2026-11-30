using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Google.Protobuf;
using MADTOM.Plugins.NoxAI.Proto.V1;
using MadTOM.Services;

namespace MADTOM.Plugins.NoxAI.Services;

public readonly record struct ApiChunkKey(string Node, ulong ChunkId);
public readonly record struct NodeCallKey(string Node, string CallId);

/// <summary>
/// High-efficiency client-side in-memory cache for NoxChat Raw LLM API Calls.
/// Modeled after MADTOM Telemetry's <see cref="LogChunkCache"/>:
/// - Consolidates API calls into large merged Zstd blocks (16 MiB window + LDM) to maximize
///   cross-call prompt and conversation history deduplication.
/// - Relocates upgraded full-payload records out of summary-only chunks into dense full-payload blocks.
/// - Separates and content-hash deduplicates binary image attachments (and inline base64 data URIs)
///   so incompressible JPEG/PNG bytes never pollute Zstd plaintext frames.
/// - Never eagerly retains decoded chunks on write; decompresses on demand into a small bounded LRU.
/// </summary>
public sealed class NoxApiCallChunkCache
{
    public const int TargetChunkRecords = 32;
    public const int MaxChunkRawBytes = 12 * 1024 * 1024; // 12 MiB raw cap per Zstd block (within 16 MiB window)
    private const string InlineBlobMarker = ";madtom-zstd-blob,";

    private static readonly Regex InlineBase64ImageRegex = new(
        @"data:(?<mime>image/[A-Za-z0-9.+-]+);base64,(?<b64>[A-Za-z0-9+/=]{256,})",
        RegexOptions.Compiled);

    private static readonly Regex InlineBlobRestoreRegex = new(
        @"data:(?<mime>image/[A-Za-z0-9.+-]+);madtom-zstd-blob,(?<hash>[0-9A-F]{64})",
        RegexOptions.Compiled);

    private readonly object _lock = new();
    private readonly int _targetChunkRecords;

    // Compressed chunks cache (LRU: head = newest/most recently used, tail = oldest)
    private readonly Dictionary<ApiChunkKey, LinkedListNode<CompressedEntry>> _compressedMap = new();
    private readonly LinkedList<CompressedEntry> _compressedLru = new();

    // Decoded chunks cache (LRU) for on-the-fly viewing only (never populated on write)
    private readonly Dictionary<ApiChunkKey, LinkedListNode<DecodedEntry>> _decodedMap = new();
    private readonly LinkedList<DecodedEntry> _decodedLru = new();

    // CallId -> ChunkId mapping for instantaneous O(1) partial record lookup
    private readonly Dictionary<NodeCallKey, ulong> _callIdToChunkMap = new();

    // Tracks which cached CallIds carry full request/response payloads (not just summary metadata)
    private readonly HashSet<NodeCallKey> _fullPayloadCalls = new();

    // ChunkKey -> list of CallKeys stored in that chunk so eviction cleans up _callIdToChunkMap
    private readonly Dictionary<ApiChunkKey, List<NodeCallKey>> _chunkCallKeys = new();

    // Deduped binary image store (SHA-256 hex -> (Bytes, RefCount across chunks))
    private readonly Dictionary<string, BinaryBlobEntry> _binaryBlobs = new(StringComparer.Ordinal);
    private readonly Dictionary<ApiChunkKey, HashSet<string>> _chunkBlobHashes = new();

    // Tracks open (partial) compressed chunks per node: separate open summary chunk vs open full-payload chunk
    private readonly Dictionary<string, ulong> _openChunkIdPerNode = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ulong> _openFullChunkIdPerNode = new(StringComparer.OrdinalIgnoreCase);

    // Unsealed staging buffer per node before reaching _targetChunkRecords
    private readonly Dictionary<string, List<NoxRawApiCallRecord>> _pendingRecordsPerNode = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ulong> _nextChunkIdPerNode = new(StringComparer.OrdinalIgnoreCase);

    private long _totalCompressedBytes;
    private long _totalRawBytes;
    private long _totalAttachmentBytes;
    private long _totalDecodedBytes;
    private long _totalRecordCount;
    private long _maxCacheBytes;
    private int _maxDecodedChunks;

    private sealed class BinaryBlobEntry
    {
        public required byte[] Bytes { get; init; }
        public int RefCount { get; set; }
    }

    public long TotalCompressedBytes { get { lock (_lock) return _totalCompressedBytes; } }
    public long TotalRawBytes { get { lock (_lock) return _totalRawBytes; } }
    public long TotalAttachmentBytes { get { lock (_lock) return _totalAttachmentBytes; } }
    public long TotalImageBytes => TotalAttachmentBytes;
    public long MaxCacheBytes { get { lock (_lock) return _maxCacheBytes; } }
    public int MaxDecodedChunks { get { lock (_lock) return _maxDecodedChunks; } }

    public long StorageBytes
    {
        get
        {
            lock (_lock)
            {
                long pendingBytes = 0;
                foreach (var list in _pendingRecordsPerNode.Values)
                {
                    foreach (var rec in list) pendingBytes += EstimateRecordMemoryBytes(rec);
                }
                return _totalCompressedBytes
                     + _totalAttachmentBytes
                     + _totalDecodedBytes
                     + (_compressedMap.Count * 96L)
                     + (_callIdToChunkMap.Count * 48L)
                     + pendingBytes;
            }
        }
    }

    public double Ratio
    {
        get
        {
            lock (_lock)
            {
                return _totalCompressedBytes > 0 ? (double)_totalRawBytes / _totalCompressedBytes : 1.0;
            }
        }
    }

    public long TotalRecordCount { get { lock (_lock) return _totalRecordCount; } }
    public int CompressedChunkCount { get { lock (_lock) return _compressedMap.Count; } }
    public int DecodedChunkCount { get { lock (_lock) return _decodedMap.Count; } }

    public NoxApiCallChunkCache(
        long maxCacheBytes = 64L * 1024 * 1024,
        int maxDecodedChunks = 16,
        int targetChunkRecords = TargetChunkRecords)
    {
        _maxCacheBytes = Math.Max(8 * 1024 * 1024, maxCacheBytes);
        _maxDecodedChunks = Math.Max(1, maxDecodedChunks);
        _targetChunkRecords = Math.Clamp(targetChunkRecords, 8, 512);
    }

    public void Configure(long maxCacheBytes, int maxDecodedChunks)
    {
        lock (_lock)
        {
            _maxCacheBytes = Math.Max(8 * 1024 * 1024, maxCacheBytes);
            _maxDecodedChunks = Math.Max(1, maxDecodedChunks);
            EvictCompressedIfNeeded();
            EvictDecodedIfNeeded();
        }
    }

    private static long EstimateRecordMemoryBytes(NoxRawApiCallRecord r)
    {
        long bytes = 192L + ((r.RawRequestJson?.Length ?? 0) * 2L) + ((r.RawResponseJson?.Length ?? 0) * 2L);
        if (r.ImageDataUrls != null)
        {
            foreach (var img in r.ImageDataUrls)
                bytes += 64L + (img.ImageBytes?.Length ?? 0);
        }
        return bytes;
    }

    public IReadOnlyList<NoxRawApiCallRecord> PutChunk(string node, NoxApiCallChunk chunk)
    {
        if (chunk == null || string.IsNullOrEmpty(node)) return Array.Empty<NoxRawApiCallRecord>();

        IReadOnlyList<NoxRawApiCallRecord>? records = null;
        if (chunk.ZstdRecords != null && !chunk.ZstdRecords.IsEmpty)
        {
            try
            {
                var raw = ZstdCodec.Decode(chunk.ZstdRecords.Span, (int)chunk.RawSize);
                var list = new NoxApiCallRecordList();
                list.MergeFrom(raw);
                records = list.Records;
            }
            catch { }
        }

        if (records == null || records.Count == 0)
        {
            return Array.Empty<NoxRawApiCallRecord>();
        }

        PutRecords(node, records);
        return records;
    }

    private static bool HasFullPayload(NoxRawApiCallRecord r) =>
        !string.IsNullOrWhiteSpace(r.RawRequestJson) ||
        !string.IsNullOrWhiteSpace(r.RawResponseJson) ||
        (r.ImageDataUrls != null && r.ImageDataUrls.Any(i => i.ImageBytes != null && !i.ImageBytes.IsEmpty));

    public bool HasFullRecord(string node, string callId)
    {
        if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(callId)) return false;
        lock (_lock)
        {
            return _fullPayloadCalls.Contains(new NodeCallKey(node, callId));
        }
    }

    public void PutFullRecord(string node, NoxRawApiCallRecord fullRec)
    {
        if (string.IsNullOrEmpty(node) || fullRec == null || string.IsNullOrEmpty(fullRec.CallId)) return;
        PutFullRecords(node, new[] { fullRec });
    }

    public void PutFullRecords(string node, IEnumerable<NoxRawApiCallRecord> fullRecords)
    {
        if (string.IsNullOrEmpty(node) || fullRecords == null) return;
        lock (_lock)
        {
            var toCoalesceFull = new List<NoxRawApiCallRecord>();

            foreach (var fullRec in fullRecords)
            {
                if (fullRec == null || string.IsNullOrEmpty(fullRec.CallId)) continue;
                var callKey = new NodeCallKey(node, fullRec.CallId);

                if (_pendingRecordsPerNode.TryGetValue(node, out var pending))
                {
                    int idx = -1;
                    for (int i = 0; i < pending.Count; i++)
                    {
                        if (pending[i].CallId == fullRec.CallId) { idx = i; break; }
                    }
                    if (idx >= 0)
                    {
                        pending.RemoveAt(idx);
                        if (HasFullPayload(fullRec)) _fullPayloadCalls.Add(callKey);
                        toCoalesceFull.Add(fullRec);
                        continue;
                    }
                }

                if (_callIdToChunkMap.TryGetValue(callKey, out ulong existingChunkId))
                {
                    var existingKey = new ApiChunkKey(node, existingChunkId);
                    if (_compressedMap.Count > 1 && IsSummaryOnlyChunkLocked(existingKey))
                    {
                        if (RemoveRecordFromChunkLocked(node, existingChunkId, fullRec.CallId))
                        {
                            if (HasFullPayload(fullRec)) _fullPayloadCalls.Add(callKey);
                            toCoalesceFull.Add(fullRec);
                            continue;
                        }
                    }

                    if (UpgradeRecordInChunkLocked(node, existingChunkId, fullRec))
                    {
                        if (HasFullPayload(fullRec)) _fullPayloadCalls.Add(callKey);
                        continue;
                    }
                }

                if (HasFullPayload(fullRec)) _fullPayloadCalls.Add(callKey);
                toCoalesceFull.Add(fullRec);
            }

            if (toCoalesceFull.Count > 0)
            {
                SealIntoFullBlocksLocked(node, toCoalesceFull);
            }
        }
    }

    private bool IsSummaryOnlyChunkLocked(ApiChunkKey key)
    {
        if (!_chunkCallKeys.TryGetValue(key, out var keys) || keys.Count == 0) return false;
        foreach (var ck in keys)
        {
            if (_fullPayloadCalls.Contains(ck)) return false;
        }
        return true;
    }

    private List<NoxRawApiCallRecord>? ReadChunkRecordsLocked(ApiChunkKey key)
    {
        if (_decodedMap.TryGetValue(key, out var decNode))
        {
            return new List<NoxRawApiCallRecord>(decNode.Value.Records);
        }
        if (_compressedMap.TryGetValue(key, out var compNode) &&
            compNode.Value.Chunk.ZstdRecords != null &&
            !compNode.Value.Chunk.ZstdRecords.IsEmpty)
        {
            try
            {
                var raw = ZstdCodec.Decode(compNode.Value.Chunk.ZstdRecords.Span, (int)compNode.Value.Chunk.RawSize);
                var parsed = new NoxApiCallRecordList();
                parsed.MergeFrom(raw);
                var list = new List<NoxRawApiCallRecord>(parsed.Records.Count);
                foreach (var r in parsed.Records)
                {
                    list.Add(RestoreBinaryAttachmentsLocked(r, compNode.Value.ImageRefs));
                }
                return list;
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    private bool RemoveRecordFromChunkLocked(string node, ulong chunkId, string callId)
    {
        var key = new ApiChunkKey(node, chunkId);
        var records = ReadChunkRecordsLocked(key);
        if (records == null) return false;

        int removed = records.RemoveAll(r => r.CallId == callId);
        if (removed == 0) return false;

        var callKey = new NodeCallKey(node, callId);
        _callIdToChunkMap.Remove(callKey);
        _fullPayloadCalls.Remove(callKey);

        if (records.Count == 0)
        {
            RemoveChunkCompletelyLocked(key);
            return true;
        }

        StoreCompressedChunkLocked(node, chunkId, records);
        return true;
    }

    private void RemoveChunkCompletelyLocked(ApiChunkKey key)
    {
        if (_compressedMap.TryGetValue(key, out var oldNode))
        {
            _totalCompressedBytes -= oldNode.Value.ByteSize;
            _totalRawBytes -= oldNode.Value.Chunk.RawSize;
            _totalRecordCount -= oldNode.Value.Chunk.RecordCount;
            _compressedLru.Remove(oldNode);
            _compressedMap.Remove(key);
        }
        ReleaseChunkBlobsLocked(key);
        _chunkCallKeys.Remove(key);
        if (_openChunkIdPerNode.TryGetValue(key.Node, out ulong openId) && openId == key.ChunkId)
            _openChunkIdPerNode.Remove(key.Node);
        if (_openFullChunkIdPerNode.TryGetValue(key.Node, out ulong openFullId) && openFullId == key.ChunkId)
            _openFullChunkIdPerNode.Remove(key.Node);
        if (_decodedMap.TryGetValue(key, out var decNode))
        {
            _totalDecodedBytes -= decNode.Value.EstimatedBytes;
            _decodedLru.Remove(decNode);
            _decodedMap.Remove(key);
        }
    }

    private bool UpgradeRecordInChunkLocked(string node, ulong chunkId, NoxRawApiCallRecord fullRec)
    {
        var key = new ApiChunkKey(node, chunkId);
        var records = ReadChunkRecordsLocked(key);
        if (records == null) return false;

        bool replaced = false;
        for (int i = 0; i < records.Count; i++)
        {
            if (records[i].CallId == fullRec.CallId)
            {
                records[i] = fullRec;
                replaced = true;
                break;
            }
        }
        if (!replaced) return false;

        StoreCompressedChunkLocked(node, chunkId, records);
        return true;
    }

    public void PutRecords(string node, IEnumerable<NoxRawApiCallRecord> records)
    {
        if (string.IsNullOrEmpty(node) || records == null) return;

        lock (_lock)
        {
            if (!_pendingRecordsPerNode.TryGetValue(node, out var pending))
            {
                pending = new List<NoxRawApiCallRecord>(_targetChunkRecords);
                _pendingRecordsPerNode[node] = pending;
            }

            var relocatedFull = new List<NoxRawApiCallRecord>();

            foreach (var rec in records)
            {
                if (string.IsNullOrEmpty(rec.CallId)) continue;
                var callKey = new NodeCallKey(node, rec.CallId);
                bool incomingHasFull = HasFullPayload(rec);

                int pendingIdx = -1;
                for (int i = 0; i < pending.Count; i++)
                {
                    if (pending[i].CallId == rec.CallId)
                    {
                        pendingIdx = i;
                        break;
                    }
                }
                if (pendingIdx >= 0)
                {
                    if (incomingHasFull)
                    {
                        pending[pendingIdx] = rec;
                        _fullPayloadCalls.Add(callKey);
                    }
                    continue;
                }

                if (_callIdToChunkMap.TryGetValue(callKey, out ulong existingChunkId))
                {
                    if (incomingHasFull && !_fullPayloadCalls.Contains(callKey))
                    {
                        var existingKey = new ApiChunkKey(node, existingChunkId);
                        if (_compressedMap.Count > 1 && IsSummaryOnlyChunkLocked(existingKey) &&
                            RemoveRecordFromChunkLocked(node, existingChunkId, rec.CallId))
                        {
                            _fullPayloadCalls.Add(callKey);
                            relocatedFull.Add(rec);
                        }
                        else if (UpgradeRecordInChunkLocked(node, existingChunkId, rec))
                        {
                            _fullPayloadCalls.Add(callKey);
                        }
                    }
                    continue;
                }

                if (incomingHasFull)
                {
                    _fullPayloadCalls.Add(callKey);
                }
                pending.Add(rec);

                if (pending.Count >= _targetChunkRecords || SumPlaintextBytes(pending) >= MaxChunkRawBytes)
                {
                    SealChunkLocked(node, pending, useFullOpenSlot: pending.All(HasFullPayload));
                    pending.Clear();
                }
            }

            if (relocatedFull.Count > 0)
            {
                SealIntoFullBlocksLocked(node, relocatedFull);
            }
        }
    }

    public void FlushPending(string? node = null)
    {
        lock (_lock)
        {
            if (!string.IsNullOrEmpty(node))
            {
                if (_pendingRecordsPerNode.TryGetValue(node, out var pending) && pending.Count > 0)
                {
                    SealChunkLocked(node, pending, useFullOpenSlot: pending.All(HasFullPayload));
                    pending.Clear();
                }
                return;
            }

            foreach (var kvp in _pendingRecordsPerNode)
            {
                if (kvp.Value.Count > 0)
                {
                    SealChunkLocked(kvp.Key, kvp.Value, useFullOpenSlot: kvp.Value.All(HasFullPayload));
                    kvp.Value.Clear();
                }
            }
        }
    }

    private void SealIntoFullBlocksLocked(string node, List<NoxRawApiCallRecord> fullRecords)
    {
        if (fullRecords.Count == 0) return;
        SealChunkLocked(node, fullRecords, useFullOpenSlot: true);
    }

    private static long SumPlaintextBytes(IReadOnlyList<NoxRawApiCallRecord> records)
    {
        long sum = 0;
        for (int i = 0; i < records.Count; i++)
        {
            sum += 96L + (records[i].RawRequestJson?.Length ?? 0) + (records[i].RawResponseJson?.Length ?? 0);
        }
        return sum;
    }

    private void SealChunkLocked(string node, List<NoxRawApiCallRecord> records, bool useFullOpenSlot = false)
    {
        if (records.Count == 0) return;
        int offset = 0;
        var openSlotDict = useFullOpenSlot ? _openFullChunkIdPerNode : _openChunkIdPerNode;

        if (openSlotDict.TryGetValue(node, out ulong openChunkId))
        {
            var openKey = new ApiChunkKey(node, openChunkId);
            var openRecords = ReadChunkRecordsLocked(openKey);
            if (openRecords != null && openRecords.Count < _targetChunkRecords)
            {
                long currentBytes = SumPlaintextBytes(openRecords);
                while (offset < records.Count && openRecords.Count < _targetChunkRecords)
                {
                    long recBytes = 96L + (records[offset].RawRequestJson?.Length ?? 0) + (records[offset].RawResponseJson?.Length ?? 0);
                    if (openRecords.Count > 0 && currentBytes + recBytes > MaxChunkRawBytes)
                        break;
                    openRecords.Add(records[offset]);
                    currentBytes += recBytes;
                    offset++;
                }

                StoreCompressedChunkLocked(node, openChunkId, openRecords);
                if (openRecords.Count >= _targetChunkRecords || currentBytes >= MaxChunkRawBytes)
                {
                    openSlotDict.Remove(node);
                }
            }
            else
            {
                openSlotDict.Remove(node);
            }
        }

        while (offset < records.Count)
        {
            var batch = new List<NoxRawApiCallRecord>(Math.Min(_targetChunkRecords, records.Count - offset));
            long batchBytes = 0;
            while (offset < records.Count && batch.Count < _targetChunkRecords)
            {
                long recBytes = 96L + (records[offset].RawRequestJson?.Length ?? 0) + (records[offset].RawResponseJson?.Length ?? 0);
                if (batch.Count > 0 && batchBytes + recBytes > MaxChunkRawBytes)
                    break;
                batch.Add(records[offset]);
                batchBytes += recBytes;
                offset++;
            }

            if (!_nextChunkIdPerNode.TryGetValue(node, out ulong chunkId))
            {
                chunkId = 0;
            }
            _nextChunkIdPerNode[node] = chunkId + 1;

            StoreCompressedChunkLocked(node, chunkId, batch);
            if (batch.Count < _targetChunkRecords && batchBytes < MaxChunkRawBytes)
            {
                openSlotDict[node] = chunkId;
            }
        }
    }

    private string RegisterBlobLocked(byte[] bytes, HashSet<string> chunkHashes)
    {
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        if (chunkHashes.Add(hash))
        {
            if (_binaryBlobs.TryGetValue(hash, out var entry))
            {
                entry.RefCount++;
            }
            else
            {
                _binaryBlobs[hash] = new BinaryBlobEntry { Bytes = bytes, RefCount = 1 };
                _totalAttachmentBytes += bytes.Length;
            }
        }
        return hash;
    }

    private void ReleaseChunkBlobsLocked(ApiChunkKey key)
    {
        if (!_chunkBlobHashes.Remove(key, out var hashes)) return;
        foreach (var hash in hashes)
        {
            if (_binaryBlobs.TryGetValue(hash, out var entry))
            {
                entry.RefCount--;
                if (entry.RefCount <= 0)
                {
                    _totalAttachmentBytes -= entry.Bytes.Length;
                    _binaryBlobs.Remove(hash);
                }
            }
        }
    }

    private NoxRawApiCallRecord StripBinaryAttachmentsForZstdLocked(
        NoxRawApiCallRecord rec,
        HashSet<string> chunkHashes,
        Dictionary<(string CallId, int Index), string> imageRefs)
    {
        bool hasImgBytes = rec.ImageDataUrls != null && rec.ImageDataUrls.Any(i => i.ImageBytes != null && !i.ImageBytes.IsEmpty);
        bool hasInlineB64 = !string.IsNullOrEmpty(rec.RawRequestJson) &&
                            rec.RawRequestJson.Contains("data:image/", StringComparison.OrdinalIgnoreCase) &&
                            rec.RawRequestJson.Contains(";base64,", StringComparison.OrdinalIgnoreCase);

        if (!hasImgBytes && !hasInlineB64)
            return rec;

        var stripped = rec.Clone();

        if (hasImgBytes)
        {
            for (int i = 0; i < stripped.ImageDataUrls.Count; i++)
            {
                var img = stripped.ImageDataUrls[i];
                if (img.ImageBytes != null && !img.ImageBytes.IsEmpty)
                {
                    byte[] bytes = img.ImageBytes.ToByteArray();
                    string hash = RegisterBlobLocked(bytes, chunkHashes);
                    imageRefs[(stripped.CallId, i)] = hash;
                    img.ImageBytes = ByteString.Empty;
                }
            }
        }

        if (hasInlineB64)
        {
            stripped.RawRequestJson = InlineBase64ImageRegex.Replace(stripped.RawRequestJson, match =>
            {
                string b64 = match.Groups["b64"].Value;
                try
                {
                    byte[] decoded = Convert.FromBase64String(b64);
                    if (decoded.Length > 0 && string.Equals(Convert.ToBase64String(decoded), b64, StringComparison.Ordinal))
                    {
                        string hash = RegisterBlobLocked(decoded, chunkHashes);
                        string mime = match.Groups["mime"].Value;
                        return $"data:{mime}{InlineBlobMarker}{hash}";
                    }
                }
                catch { }
                return match.Value;
            });
        }

        return stripped;
    }

    private NoxRawApiCallRecord RestoreBinaryAttachmentsLocked(
        NoxRawApiCallRecord rec,
        IReadOnlyDictionary<(string CallId, int Index), string>? imageRefs)
    {
        bool needsImgRestore = imageRefs != null && imageRefs.Count > 0 && rec.ImageDataUrls.Count > 0;
        bool needsInlineRestore = !string.IsNullOrEmpty(rec.RawRequestJson) &&
                                  rec.RawRequestJson.Contains(InlineBlobMarker, StringComparison.Ordinal);

        if (!needsImgRestore && !needsInlineRestore)
            return rec;

        var restored = rec.Clone();
        if (needsImgRestore && imageRefs != null)
        {
            for (int i = 0; i < restored.ImageDataUrls.Count; i++)
            {
                if (imageRefs.TryGetValue((restored.CallId, i), out string? hash) &&
                    _binaryBlobs.TryGetValue(hash, out var blob))
                {
                    restored.ImageDataUrls[i].ImageBytes = ByteString.CopyFrom(blob.Bytes);
                }
            }
        }

        if (needsInlineRestore)
        {
            restored.RawRequestJson = InlineBlobRestoreRegex.Replace(restored.RawRequestJson, match =>
            {
                string hash = match.Groups["hash"].Value;
                if (_binaryBlobs.TryGetValue(hash, out var blob))
                {
                    string mime = match.Groups["mime"].Value;
                    return $"data:{mime};base64,{Convert.ToBase64String(blob.Bytes)}";
                }
                return match.Value;
            });
        }

        return restored;
    }

    private void StoreCompressedChunkLocked(string node, ulong chunkId, List<NoxRawApiCallRecord> records)
    {
        var key = new ApiChunkKey(node, chunkId);

        if (_compressedMap.TryGetValue(key, out var oldNode))
        {
            _totalCompressedBytes -= oldNode.Value.ByteSize;
            _totalRawBytes -= oldNode.Value.Chunk.RawSize;
            _totalRecordCount -= oldNode.Value.Chunk.RecordCount;
            _compressedLru.Remove(oldNode);
            _compressedMap.Remove(key);
        }
        ReleaseChunkBlobsLocked(key);

        var ordered = records.Count > 1
            ? records.OrderBy(r => r.TimestampUnixNano).ThenBy(r => r.CallId, StringComparer.Ordinal).ToList()
            : records;

        var chunkHashes = new HashSet<string>(StringComparer.Ordinal);
        var imageRefs = new Dictionary<(string CallId, int Index), string>();
        var list = new NoxApiCallRecordList();
        foreach (var r in ordered)
        {
            list.Records.Add(StripBinaryAttachmentsForZstdLocked(r, chunkHashes, imageRefs));
        }
        if (chunkHashes.Count > 0)
        {
            _chunkBlobHashes[key] = chunkHashes;
        }

        byte[] raw = list.ToByteArray();
        byte[] compressed = ZstdCodec.EncodeBlock(raw);

        var chunk = new NoxApiCallChunk
        {
            NodeId = node,
            ChunkId = chunkId,
            FirstSeq = chunkId * (ulong)_targetChunkRecords,
            LastSeq = (chunkId * (ulong)_targetChunkRecords) + (ulong)ordered.Count - 1,
            RecordCount = (uint)ordered.Count,
            RawSize = (uint)raw.Length,
            ZstdRecords = ByteString.CopyFrom(compressed),
            Sealed = ordered.Count >= _targetChunkRecords
        };

        var entry = new CompressedEntry(key, chunk, compressed.Length, imageRefs.Count > 0 ? imageRefs : null);
        var nodeRef = _compressedLru.AddFirst(entry);
        _compressedMap[key] = nodeRef;

        _totalCompressedBytes += compressed.Length;
        _totalRawBytes += raw.Length;
        _totalRecordCount += ordered.Count;

        var callKeys = new List<NodeCallKey>(ordered.Count);
        foreach (var r in ordered)
        {
            if (!string.IsNullOrEmpty(r.CallId))
            {
                var ck = new NodeCallKey(node, r.CallId);
                _callIdToChunkMap[ck] = chunkId;
                if (HasFullPayload(r)) _fullPayloadCalls.Add(ck);
                callKeys.Add(ck);
            }
        }
        _chunkCallKeys[key] = callKeys;

        if (_decodedMap.TryGetValue(key, out var existingDec))
        {
            _totalDecodedBytes -= existingDec.Value.EstimatedBytes;
            _decodedLru.Remove(existingDec);
            _decodedMap.Remove(key);
        }

        EvictCompressedIfNeeded();
        EvictDecodedIfNeeded();
    }

    public NoxRawApiCallRecord? GetRecord(string node, string callId)
    {
        if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(callId)) return null;

        ulong chunkId;
        lock (_lock)
        {
            var callKey = new NodeCallKey(node, callId);

            if (_pendingRecordsPerNode.TryGetValue(node, out var pending))
            {
                for (int i = pending.Count - 1; i >= 0; i--)
                {
                    if (pending[i].CallId == callId) return pending[i];
                }
            }

            if (!_callIdToChunkMap.TryGetValue(callKey, out chunkId))
            {
                return null;
            }

            var chunkKey = new ApiChunkKey(node, chunkId);
            if (_decodedMap.TryGetValue(chunkKey, out var decNode))
            {
                _decodedLru.Remove(decNode);
                _decodedLru.AddFirst(decNode);
                foreach (var r in decNode.Value.Records)
                {
                    if (r.CallId == callId) return r;
                }
            }
        }

        var decoded = GetDecodedChunk(node, chunkId);
        if (decoded != null)
        {
            foreach (var r in decoded)
            {
                if (r.CallId == callId) return r;
            }
        }

        return null;
    }

    public IReadOnlyList<NoxRawApiCallRecord>? GetDecodedChunk(string node, ulong chunkId)
    {
        if (string.IsNullOrEmpty(node)) return null;
        var key = new ApiChunkKey(node, chunkId);
        NoxApiCallChunk? chunkToDecode = null;

        lock (_lock)
        {
            if (_decodedMap.TryGetValue(key, out var decNode))
            {
                _decodedLru.Remove(decNode);
                _decodedLru.AddFirst(decNode);
                return decNode.Value.Records;
            }

            if (_compressedMap.TryGetValue(key, out var compNode))
            {
                _compressedLru.Remove(compNode);
                _compressedLru.AddFirst(compNode);
                chunkToDecode = compNode.Value.Chunk;
            }
        }

        if (chunkToDecode == null || chunkToDecode.ZstdRecords == null || chunkToDecode.ZstdRecords.IsEmpty)
        {
            return null;
        }

        try
        {
            var raw = ZstdCodec.Decode(chunkToDecode.ZstdRecords.Span, (int)chunkToDecode.RawSize);
            var list = new NoxApiCallRecordList();
            list.MergeFrom(raw);

            lock (_lock)
            {
                if (!_compressedMap.TryGetValue(key, out var currentCompNode) ||
                    !ReferenceEquals(currentCompNode.Value.Chunk, chunkToDecode))
                {
                    return list.Records;
                }

                var restoredRecords = new List<NoxRawApiCallRecord>(list.Records.Count);
                long estBytes = 0;
                foreach (var r in list.Records)
                {
                    var full = RestoreBinaryAttachmentsLocked(r, currentCompNode.Value.ImageRefs);
                    restoredRecords.Add(full);
                    estBytes += EstimateRecordMemoryBytes(full);
                }

                if (_decodedMap.TryGetValue(key, out var existing))
                {
                    _totalDecodedBytes -= existing.Value.EstimatedBytes;
                    _decodedLru.Remove(existing);
                    _decodedMap.Remove(key);
                }

                var entry = new DecodedEntry(key, restoredRecords, estBytes);
                var newNode = _decodedLru.AddFirst(entry);
                _decodedMap[key] = newNode;
                _totalDecodedBytes += estBytes;
                EvictDecodedIfNeeded();

                return restoredRecords;
            }
        }
        catch
        {
            return null;
        }
    }

    public void Clear(string? node = null)
    {
        lock (_lock)
        {
            if (string.IsNullOrEmpty(node))
            {
                _compressedMap.Clear();
                _compressedLru.Clear();
                _decodedMap.Clear();
                _decodedLru.Clear();
                _callIdToChunkMap.Clear();
                _fullPayloadCalls.Clear();
                _chunkCallKeys.Clear();
                _binaryBlobs.Clear();
                _chunkBlobHashes.Clear();
                _openChunkIdPerNode.Clear();
                _openFullChunkIdPerNode.Clear();
                _pendingRecordsPerNode.Clear();
                _nextChunkIdPerNode.Clear();
                _totalCompressedBytes = 0;
                _totalRawBytes = 0;
                _totalAttachmentBytes = 0;
                _totalDecodedBytes = 0;
                _totalRecordCount = 0;
                return;
            }

            _pendingRecordsPerNode.Remove(node);
            _nextChunkIdPerNode.Remove(node);
            _openChunkIdPerNode.Remove(node);
            _openFullChunkIdPerNode.Remove(node);

            var toRemoveComp = _compressedMap.Keys.Where(k => string.Equals(k.Node, node, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var k in toRemoveComp)
            {
                RemoveChunkCompletelyLocked(k);
            }

            var toRemoveDec = _decodedMap.Keys.Where(k => string.Equals(k.Node, node, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var k in toRemoveDec)
            {
                if (_decodedMap.TryGetValue(k, out var decEntry))
                {
                    _totalDecodedBytes -= decEntry.Value.EstimatedBytes;
                    _decodedLru.Remove(decEntry);
                    _decodedMap.Remove(k);
                }
            }

            var toRemoveCalls = _callIdToChunkMap.Keys.Where(k => string.Equals(k.Node, node, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var k in toRemoveCalls)
            {
                _callIdToChunkMap.Remove(k);
                _fullPayloadCalls.Remove(k);
            }
        }
    }

    private void EvictCompressedIfNeeded()
    {
        while ((_totalCompressedBytes + _totalAttachmentBytes) > _maxCacheBytes && _compressedLru.Count > 1)
        {
            var last = _compressedLru.Last;
            if (last == null) break;

            var evictedKey = last.Value.Key;
            if (_chunkCallKeys.TryGetValue(evictedKey, out var callKeys))
            {
                foreach (var ck in callKeys)
                {
                    if (_callIdToChunkMap.TryGetValue(ck, out ulong mappedChunk) && mappedChunk == evictedKey.ChunkId)
                    {
                        _callIdToChunkMap.Remove(ck);
                        _fullPayloadCalls.Remove(ck);
                    }
                }
            }

            RemoveChunkCompletelyLocked(evictedKey);
        }
    }

    private void EvictDecodedIfNeeded()
    {
        while (_decodedLru.Count > _maxDecodedChunks)
        {
            var last = _decodedLru.Last;
            if (last == null) break;

            _totalDecodedBytes -= last.Value.EstimatedBytes;
            _decodedMap.Remove(last.Value.Key);
            _decodedLru.RemoveLast();
        }
    }

    private sealed record CompressedEntry(
        ApiChunkKey Key,
        NoxApiCallChunk Chunk,
        int ByteSize,
        IReadOnlyDictionary<(string CallId, int Index), string>? ImageRefs);

    private sealed record DecodedEntry(
        ApiChunkKey Key,
        IReadOnlyList<NoxRawApiCallRecord> Records,
        long EstimatedBytes);
}
