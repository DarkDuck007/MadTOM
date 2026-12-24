using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;
using MADTOM.Plugins.NoxAI.ViewModels;
using MadTOM.Services;

namespace MADTOM.Plugins.NoxAI.Services;

public readonly record struct ChatExplorerCacheKey(string Node, string ChatKey);
public readonly record struct ChatBlockKey(string Node, string ChatKey, ulong BlockId);

/// <summary>
/// Full Zstd-backed client cache for NoxAI's Chat Explorer ("Chats" workspace).
/// Replaces the legacy uncompressed per-chat view cache with Telemetry <see cref="LogChunkCache"/>-style
/// Zstd block storage:
/// - Merges up to 128 calls (up to 12 MiB raw plaintext) of the SAME chat chronologically into
///   unified Zstd blocks (16 MiB window + Long-Distance Matching), achieving 20x-80x+ plaintext ratios
///   across repetitive system prompts, recalled memories, and rolling chat histories.
/// - Compresses pre-parsed turns and chat trace events inside Zstd frames so inactive chats retain
///   zero uncompressed strings, zero ParsedTurnItemModels, and zero decoded Bitmaps on the heap.
/// - Separates and SHA-256 deduplicates binary image attachments &amp; inline base64 data URIs.
/// - Enforces both configurable limits from Settings -> Performance &amp; Caches:
///   1) Memory budget (<see cref="MaxCacheBytes"/>)
///   2) Top X chats (<see cref="MaxChats"/>, default 10), evicting oldest entries first.
/// </summary>
public sealed class NoxChatExplorerCache
{
    public const int DefaultMaxChats = 10;
    public const int DefaultLimitMiB = 64;
    public const int TargetCallsPerBlock = 128;
    public const int MaxBlockRawBytes = 12 * 1024 * 1024;
    public const int DefaultDecodedBlockWindow = 2;

    private const string InlineBlobMarker = ";madtom-zstd-blob,";

    private static readonly Regex InlineBase64ImageRegex = new(
        @"data:(?<mime>image/[A-Za-z0-9.+-]+);base64,(?<b64>[A-Za-z0-9+/=]{256,})",
        RegexOptions.Compiled);

    private static readonly Regex InlineBlobRestoreRegex = new(
        @"data:(?<mime>image/[A-Za-z0-9.+-]+);madtom-zstd-blob,(?<hash>[0-9A-F]{64})",
        RegexOptions.Compiled);

    private readonly object _lock = new();

    private readonly Dictionary<ChatExplorerCacheKey, LinkedListNode<CachedChatState>> _chatMap = new();
    private readonly LinkedList<CachedChatState> _chatLru = new();

    private readonly Dictionary<ChatBlockKey, LinkedListNode<DecodedBlockEntry>> _decodedBlockMap = new();
    private readonly LinkedList<DecodedBlockEntry> _decodedBlockLru = new();

    private readonly Dictionary<string, BinaryBlobEntry> _binaryBlobs = new(StringComparer.Ordinal);

    private ChatExplorerCacheKey? _activeChatKey;
    private long _maxCacheBytes;
    private int _maxChats;
    private int _maxDecodedBlocks;

    private long _totalCompressedBytes;
    private long _totalRawBytes;
    private long _totalAttachmentBytes;
    private long _totalDecodedBytes;
    private long _totalCallCount;
    private long _totalTraceCount;
    private int _compressedBlockCount;
    private long _evictedChatCount;

    public event Action<string, string>? ChatEvicted;

    public NoxChatExplorerCache(
        long maxCacheBytes = (long)DefaultLimitMiB * 1024 * 1024,
        int maxChats = DefaultMaxChats,
        int maxDecodedBlocks = DefaultDecodedBlockWindow)
    {
        _maxCacheBytes = Math.Max(64 * 1024L, maxCacheBytes);
        _maxChats = Math.Clamp(maxChats, 1, 256);
        _maxDecodedBlocks = Math.Clamp(maxDecodedBlocks, 1, 16);
    }

    public long MaxCacheBytes { get { lock (_lock) return _maxCacheBytes; } }
    public int MaxChats { get { lock (_lock) return _maxChats; } }
    public int CachedChatCount { get { lock (_lock) return _chatMap.Count; } }
    public int CompressedBlockCount { get { lock (_lock) return _compressedBlockCount; } }
    public int DecodedBlockCount { get { lock (_lock) return _decodedBlockMap.Count; } }
    public long TotalCompressedBytes { get { lock (_lock) return _totalCompressedBytes; } }
    public long TotalRawBytes { get { lock (_lock) return _totalRawBytes; } }
    public long TotalAttachmentBytes { get { lock (_lock) return _totalAttachmentBytes; } }
    public long TotalImageBytes => TotalAttachmentBytes;
    public long TotalCallCount { get { lock (_lock) return _totalCallCount; } }
    public long TotalTraceCount { get { lock (_lock) return _totalTraceCount; } }
    public long TotalTraceEventCount => TotalTraceCount;
    public long EvictedChatCount { get { lock (_lock) return _evictedChatCount; } }
    public long EvictedChatsCount => EvictedChatCount;

    public long StorageBytes
    {
        get
        {
            lock (_lock)
            {
                return _totalCompressedBytes
                     + _totalAttachmentBytes
                     + _totalDecodedBytes
                     + (_chatMap.Count * 160L)
                     + (_compressedBlockCount * 96L);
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

    public void Configure(long maxCacheBytes, int maxChats, int maxDecodedBlocks = DefaultDecodedBlockWindow)
    {
        List<ChatExplorerCacheKey>? evicted = null;
        lock (_lock)
        {
            _maxCacheBytes = Math.Max(64 * 1024L, maxCacheBytes);
            _maxChats = Math.Clamp(maxChats, 1, 256);
            _maxDecodedBlocks = Math.Clamp(maxDecodedBlocks, 1, 16);
            evicted = EvictOldestIfNeededLocked();
            EvictDecodedBlocksLocked();
        }
        NotifyEvicted(evicted);
    }

    public void SetActiveChat(string? node, string? chatKey)
    {
        List<ChatExplorerCacheKey>? evicted = null;
        lock (_lock)
        {
            var prevActive = _activeChatKey;
            if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(chatKey))
            {
                _activeChatKey = null;
            }
            else
            {
                var nextKey = new ChatExplorerCacheKey(node, chatKey);
                _activeChatKey = nextKey;
                if (_chatMap.TryGetValue(nextKey, out var existingNode))
                {
                    _chatLru.Remove(existingNode);
                    _chatLru.AddFirst(existingNode);
                }
            }

            if (prevActive.HasValue && prevActive != _activeChatKey)
            {
                DropDecodedBlocksForChatLocked(prevActive.Value);
            }

            evicted = EvictOldestIfNeededLocked();
        }
        NotifyEvicted(evicted);
    }

    public bool HasChat(string node, string chatKey)
    {
        if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(chatKey)) return false;
        lock (_lock)
        {
            return _chatMap.ContainsKey(new ChatExplorerCacheKey(node, chatKey));
        }
    }

    public bool HasCall(string node, string chatKey, string callId)
    {
        if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(chatKey) || string.IsNullOrEmpty(callId))
            return false;
        lock (_lock)
        {
            return _chatMap.TryGetValue(new ChatExplorerCacheKey(node, chatKey), out var chatNode) &&
                   chatNode.Value.CallToBlockId.ContainsKey(callId);
        }
    }

    public bool IsTraceLoaded(string node, string chatKey)
    {
        if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(chatKey)) return false;
        lock (_lock)
        {
            return _chatMap.TryGetValue(new ChatExplorerCacheKey(node, chatKey), out var chatNode) &&
                   chatNode.Value.TraceLoaded;
        }
    }

    public void PutChatCalls(
        string node,
        string chatKey,
        IReadOnlyList<RawApiCallItemModel> calls,
        IReadOnlyList<ChatTraceRowModel>? traceRows = null,
        bool? traceLoaded = null)
    {
        if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(chatKey)) return;
        if ((calls == null || calls.Count == 0) && traceRows == null && traceLoaded == null) return;

        List<ChatExplorerCacheKey>? evicted = null;
        lock (_lock)
        {
            var key = new ChatExplorerCacheKey(node, chatKey);
            var chat = GetOrCreateChatLocked(key);

            if (calls != null && calls.Count > 0)
            {
                MergeCallsIntoChatBlocksLocked(chat, calls);
            }

            if (traceRows != null)
            {
                StoreTraceBlockLocked(chat, traceRows);
            }

            if (traceLoaded.HasValue)
            {
                chat.TraceLoaded = traceLoaded.Value;
            }

            if (_activeChatKey != key)
            {
                DropDecodedBlocksForChatLocked(key);
            }

            evicted = EvictOldestIfNeededLocked();
        }
        NotifyEvicted(evicted);
    }

    public void PutTraceRows(string node, string chatKey, IReadOnlyList<ChatTraceRowModel> traceRows, bool traceLoaded)
    {
        PutChatCalls(node, chatKey, Array.Empty<RawApiCallItemModel>(), traceRows, traceLoaded);
    }

    public bool TryGetTraceRows(string node, string chatKey, out List<ChatTraceRowModel> rows, out bool traceLoaded)
    {
        rows = new List<ChatTraceRowModel>();
        traceLoaded = false;
        if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(chatKey)) return false;

        CompressedTraceBlock? traceBlock;
        lock (_lock)
        {
            var key = new ChatExplorerCacheKey(node, chatKey);
            if (!_chatMap.TryGetValue(key, out var chatNode))
                return false;

            TouchChatLocked(chatNode);
            traceLoaded = chatNode.Value.TraceLoaded;
            traceBlock = chatNode.Value.TraceBlock;
        }

        if (traceBlock != null && traceBlock.ZstdBytes.Length > 0 && traceBlock.RawSize > 0)
        {
            try
            {
                byte[] raw = ZstdCodec.Decode(traceBlock.ZstdBytes, traceBlock.RawSize);
                var dtos = JsonSerializer.Deserialize(raw, NoxJsonContext.Default.TraceRows);
                if (dtos != null)
                {
                    rows = new List<ChatTraceRowModel>(dtos.Count);
                    foreach (var d in dtos)
                    {
                        rows.Add(new ChatTraceRowModel
                        {
                            Key = d.Key ?? string.Empty,
                            TimestampUnixNano = d.Ts,
                            TimestampText = d.TsText ?? string.Empty,
                            Kind = d.Kind ?? string.Empty,
                            Content = d.Content ?? string.Empty
                        });
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        return traceLoaded || rows.Count > 0;
    }

    public int RestoreCalls(string node, string chatKey, IReadOnlyList<RawApiCallItemModel> targets)
    {
        if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(chatKey) || targets == null || targets.Count == 0)
            return 0;

        var key = new ChatExplorerCacheKey(node, chatKey);
        int restored = 0;

        lock (_lock)
        {
            if (!_chatMap.TryGetValue(key, out var chatNode))
                return 0;

            TouchChatLocked(chatNode);
            var chat = chatNode.Value;

            Dictionary<ulong, List<RawApiCallItemModel>>? byBlock = null;
            foreach (var call in targets)
            {
                if (call.IsDetailsLoaded || string.IsNullOrEmpty(call.CallId)) continue;
                if (chat.CallToBlockId.TryGetValue(call.CallId, out ulong blockId))
                {
                    byBlock ??= new Dictionary<ulong, List<RawApiCallItemModel>>();
                    if (!byBlock.TryGetValue(blockId, out var list))
                    {
                        list = new List<RawApiCallItemModel>();
                        byBlock[blockId] = list;
                    }
                    list.Add(call);
                }
            }

            if (byBlock == null) return 0;

            foreach (var (blockId, blockTargets) in byBlock)
            {
                var decoded = GetOrDecodeBlockLocked(chat, blockId);
                if (decoded == null) continue;

                foreach (var target in blockTargets)
                {
                    if (decoded.CallsById.TryGetValue(target.CallId, out var dto))
                    {
                        ApplyCallDtoLocked(target, dto);
                        restored++;
                    }
                }
            }
        }

        return restored;
    }

    public bool TryRestoreSingleCall(string node, string chatKey, RawApiCallItemModel target)
    {
        if (target == null) return false;
        return RestoreCalls(node, chatKey, new[] { target }) > 0;
    }

    public bool TryRestoreCallDetails(string node, string chatKey, RawApiCallItemModel target) =>
        TryRestoreSingleCall(node, chatKey, target);

    public bool TryGetCallPlaintext(
        string node,
        string chatKey,
        string callId,
        out string requestJson,
        out string responseJson)
    {
        requestJson = string.Empty;
        responseJson = string.Empty;
        if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(chatKey) || string.IsNullOrEmpty(callId))
            return false;

        lock (_lock)
        {
            var key = new ChatExplorerCacheKey(node, chatKey);
            if (!_chatMap.TryGetValue(key, out var chatNode))
                return false;

            var chat = chatNode.Value;
            if (!chat.CallToBlockId.TryGetValue(callId, out ulong blockId))
                return false;

            var decoded = GetOrDecodeBlockLocked(chat, blockId);
            if (decoded == null || !decoded.CallsById.TryGetValue(callId, out var dto))
                return false;

            requestJson = RestoreInlineBlobsLocked(dto.Req ?? string.Empty);
            responseJson = dto.Resp ?? string.Empty;
            return !string.IsNullOrEmpty(requestJson) || !string.IsNullOrEmpty(responseJson);
        }
    }

    /// <summary>
    /// Decodes each Zstd block of the specified chat once into a transient CallId -> (RequestJson, ResponseJson)
    /// dictionary for fast local content search without retaining decoded blocks in memory.
    /// </summary>
    public IReadOnlyDictionary<string, (string RequestJson, string ResponseJson)>? ReadCachedCallPayloads(
        string node,
        string chatKey)
    {
        if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(chatKey))
            return null;

        lock (_lock)
        {
            var key = new ChatExplorerCacheKey(node, chatKey);
            if (!_chatMap.TryGetValue(key, out var chatNode))
                return null;

            var chat = chatNode.Value;
            if (chat.Blocks.Count == 0)
                return null;

            var result = new Dictionary<string, (string RequestJson, string ResponseJson)>(
                chat.CallToBlockId.Count,
                StringComparer.Ordinal);

            foreach (var block in chat.Blocks)
            {
                var list = DecodeBlockRawLocked(block);
                if (list == null) continue;
                foreach (var dto in list)
                {
                    if (string.IsNullOrEmpty(dto.Id)) continue;
                    string req = RestoreInlineBlobsLocked(dto.Req ?? string.Empty);
                    string resp = dto.Resp ?? string.Empty;
                    result[dto.Id] = (req, resp);
                }
            }

            return result;
        }
    }

    public void FlushDecodedBlocks(string? node = null, string? chatKey = null)
    {
        lock (_lock)
        {
            if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(chatKey))
            {
                _decodedBlockMap.Clear();
                _decodedBlockLru.Clear();
                _totalDecodedBytes = 0;
                return;
            }
            DropDecodedBlocksForChatLocked(new ChatExplorerCacheKey(node, chatKey));
        }
    }

    public void Clear(string? node = null)
    {
        List<ChatExplorerCacheKey>? removedKeys = null;
        lock (_lock)
        {
            if (string.IsNullOrEmpty(node))
            {
                removedKeys = _chatMap.Keys.ToList();
                _chatMap.Clear();
                _chatLru.Clear();
                _decodedBlockMap.Clear();
                _decodedBlockLru.Clear();
                _binaryBlobs.Clear();
                _activeChatKey = null;
                _totalCompressedBytes = 0;
                _totalRawBytes = 0;
                _totalAttachmentBytes = 0;
                _totalDecodedBytes = 0;
                _totalCallCount = 0;
                _totalTraceCount = 0;
                _compressedBlockCount = 0;
            }
            else
            {
                removedKeys = _chatMap.Keys
                    .Where(k => string.Equals(k.Node, node, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                foreach (var k in removedKeys)
                {
                    RemoveChatCompletelyLocked(k);
                }
            }
        }
        NotifyEvicted(removedKeys);
    }

    private CachedChatState GetOrCreateChatLocked(ChatExplorerCacheKey key)
    {
        if (_chatMap.TryGetValue(key, out var existing))
        {
            TouchChatLocked(existing);
            return existing.Value;
        }

        var state = new CachedChatState(key);
        var node = _chatLru.AddFirst(state);
        _chatMap[key] = node;
        return state;
    }

    private void TouchChatLocked(LinkedListNode<CachedChatState> chatNode)
    {
        if (!ReferenceEquals(_chatLru.First, chatNode))
        {
            _chatLru.Remove(chatNode);
            _chatLru.AddFirst(chatNode);
        }
    }

    private void MergeCallsIntoChatBlocksLocked(CachedChatState chat, IReadOnlyList<RawApiCallItemModel> incomingCalls)
    {
        var incomingDtos = new Dictionary<string, CallSnapshotDto>(incomingCalls.Count, StringComparer.Ordinal);
        var candidateHashes = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        foreach (var call in incomingCalls)
        {
            if (call == null || string.IsNullOrEmpty(call.CallId)) continue;
            if (!call.IsDetailsLoaded && string.IsNullOrEmpty(call.RequestJson) && string.IsNullOrEmpty(call.ResponseJson) && call.ParsedTurns.Count == 0)
                continue;

            var dto = BuildCallDto(call, candidateHashes);
            incomingDtos[dto.Id] = dto;
        }

        if (incomingDtos.Count == 0) return;

        var blocksToRebuild = new HashSet<ulong>();
        foreach (var callId in incomingDtos.Keys)
        {
            if (chat.CallToBlockId.TryGetValue(callId, out ulong existingBlockId))
            {
                blocksToRebuild.Add(existingBlockId);
            }
        }

        foreach (var blk in chat.Blocks)
        {
            if (!blk.Sealed)
            {
                blocksToRebuild.Add(blk.BlockId);
            }
        }

        var mergedPool = new Dictionary<string, CallSnapshotDto>(StringComparer.Ordinal);

        if (blocksToRebuild.Count > 0)
        {
            for (int i = chat.Blocks.Count - 1; i >= 0; i--)
            {
                var blk = chat.Blocks[i];
                if (!blocksToRebuild.Contains(blk.BlockId)) continue;

                var decoded = DecodeBlockRawLocked(blk);
                if (decoded != null)
                {
                    foreach (var existingDto in decoded)
                    {
                        if (!string.IsNullOrEmpty(existingDto.Id))
                            mergedPool[existingDto.Id] = existingDto;
                    }
                }

                foreach (var hash in blk.BlobHashes)
                {
                    if (!candidateHashes.ContainsKey(hash) && _binaryBlobs.TryGetValue(hash, out var blobEntry))
                    {
                        candidateHashes[hash] = blobEntry.Bytes;
                    }
                }

                RemoveBlockFromChatLocked(chat, i);
            }
        }

        foreach (var kvp in incomingDtos)
        {
            mergedPool[kvp.Key] = kvp.Value;
        }

        var orderedCalls = mergedPool.Values
            .OrderBy(c => c.Ts)
            .ThenBy(c => c.Id, StringComparer.Ordinal)
            .ToList();

        int offset = 0;
        while (offset < orderedCalls.Count)
        {
            var chunkCalls = new List<CallSnapshotDto>(Math.Min(TargetCallsPerBlock, orderedCalls.Count - offset));
            long estBytes = 0;

            while (offset < orderedCalls.Count && chunkCalls.Count < TargetCallsPerBlock)
            {
                long itemEst = EstimateDtoPlaintextBytes(orderedCalls[offset]);
                if (chunkCalls.Count > 0 && estBytes + itemEst > MaxBlockRawBytes)
                    break;
                chunkCalls.Add(orderedCalls[offset]);
                estBytes += itemEst;
                offset++;
            }

            StoreNewBlockInChatLocked(chat, chunkCalls, candidateHashes);
        }

        chat.Blocks.Sort((a, b) => a.FirstTs.CompareTo(b.FirstTs));
    }

    private void StoreNewBlockInChatLocked(
        CachedChatState chat,
        List<CallSnapshotDto> chunkCalls,
        Dictionary<string, byte[]> candidateBlobs)
    {
        ulong blockId = chat.NextBlockId++;
        byte[] raw = JsonSerializer.SerializeToUtf8Bytes(chunkCalls, NoxJsonContext.Default.Calls);
        byte[] zstd = ZstdCodec.EncodeBlock(raw);

        var blockHashes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in chunkCalls)
        {
            CollectDtoBlobHashes(c, blockHashes);
        }

        foreach (var hash in blockHashes)
        {
            if (_binaryBlobs.TryGetValue(hash, out var existing))
            {
                existing.RefCount++;
            }
            else if (candidateBlobs.TryGetValue(hash, out var bytes))
            {
                _binaryBlobs[hash] = new BinaryBlobEntry { Bytes = bytes, RefCount = 1 };
                _totalAttachmentBytes += bytes.Length;
            }
        }

        bool isSealed = chunkCalls.Count >= TargetCallsPerBlock || raw.Length >= (MaxBlockRawBytes * 3 / 4);
        var block = new CompressedChatBlock
        {
            BlockId = blockId,
            FirstTs = chunkCalls[0].Ts,
            LastTs = chunkCalls[^1].Ts,
            CallCount = chunkCalls.Count,
            RawSize = raw.Length,
            ZstdBytes = zstd,
            Sealed = isSealed,
            CallIds = chunkCalls.Select(c => c.Id).ToArray(),
            BlobHashes = blockHashes
        };

        chat.Blocks.Add(block);
        foreach (var c in chunkCalls)
        {
            chat.CallToBlockId[c.Id] = blockId;
        }

        _totalCompressedBytes += zstd.Length;
        _totalRawBytes += raw.Length;
        _totalCallCount += chunkCalls.Count;
        _compressedBlockCount++;
    }

    private void RemoveBlockFromChatLocked(CachedChatState chat, int blockIndex)
    {
        var blk = chat.Blocks[blockIndex];
        chat.Blocks.RemoveAt(blockIndex);

        _totalCompressedBytes -= blk.ZstdBytes.Length;
        _totalRawBytes -= blk.RawSize;
        _totalCallCount -= blk.CallCount;
        _compressedBlockCount--;

        foreach (var callId in blk.CallIds)
        {
            if (chat.CallToBlockId.TryGetValue(callId, out ulong mapped) && mapped == blk.BlockId)
                chat.CallToBlockId.Remove(callId);
        }

        foreach (var hash in blk.BlobHashes)
        {
            ReleaseBlobRefLocked(hash);
        }

        var decKey = new ChatBlockKey(chat.Key.Node, chat.Key.ChatKey, blk.BlockId);
        if (_decodedBlockMap.TryGetValue(decKey, out var decNode))
        {
            _totalDecodedBytes -= decNode.Value.EstimatedBytes;
            _decodedBlockLru.Remove(decNode);
            _decodedBlockMap.Remove(decKey);
        }
    }

    private void StoreTraceBlockLocked(CachedChatState chat, IReadOnlyList<ChatTraceRowModel> traceRows)
    {
        if (chat.TraceBlock != null)
        {
            _totalCompressedBytes -= chat.TraceBlock.ZstdBytes.Length;
            _totalRawBytes -= chat.TraceBlock.RawSize;
            _totalTraceCount -= chat.TraceBlock.Count;
            _compressedBlockCount--;
            chat.TraceBlock = null;
        }

        if (traceRows.Count == 0) return;

        var dtos = new List<TraceRowDto>(traceRows.Count);
        foreach (var r in traceRows)
        {
            dtos.Add(new TraceRowDto
            {
                Key = r.Key,
                Ts = r.TimestampUnixNano,
                TsText = r.TimestampText,
                Kind = r.Kind,
                Content = r.Content
            });
        }

        byte[] raw = JsonSerializer.SerializeToUtf8Bytes(dtos, NoxJsonContext.Default.TraceRows);
        byte[] zstd = ZstdCodec.EncodeBlock(raw);
        chat.TraceBlock = new CompressedTraceBlock
        {
            Count = dtos.Count,
            RawSize = raw.Length,
            ZstdBytes = zstd
        };

        _totalCompressedBytes += zstd.Length;
        _totalRawBytes += raw.Length;
        _totalTraceCount += dtos.Count;
        _compressedBlockCount++;
    }

    private void ReleaseBlobRefLocked(string hash)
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

    private void RemoveChatCompletelyLocked(ChatExplorerCacheKey key)
    {
        if (!_chatMap.TryGetValue(key, out var chatNode)) return;
        var chat = chatNode.Value;

        for (int i = chat.Blocks.Count - 1; i >= 0; i--)
        {
            RemoveBlockFromChatLocked(chat, i);
        }

        if (chat.TraceBlock != null)
        {
            _totalCompressedBytes -= chat.TraceBlock.ZstdBytes.Length;
            _totalRawBytes -= chat.TraceBlock.RawSize;
            _totalTraceCount -= chat.TraceBlock.Count;
            _compressedBlockCount--;
            chat.TraceBlock = null;
        }

        DropDecodedBlocksForChatLocked(key);
        _chatLru.Remove(chatNode);
        _chatMap.Remove(key);
        if (_activeChatKey == key) _activeChatKey = null;
    }

    private void DropDecodedBlocksForChatLocked(ChatExplorerCacheKey key)
    {
        var toRemove = _decodedBlockMap.Keys
            .Where(k => k.Node == key.Node && k.ChatKey == key.ChatKey)
            .ToList();
        foreach (var k in toRemove)
        {
            if (_decodedBlockMap.TryGetValue(k, out var decNode))
            {
                _totalDecodedBytes -= decNode.Value.EstimatedBytes;
                _decodedBlockLru.Remove(decNode);
                _decodedBlockMap.Remove(k);
            }
        }
    }

    private List<ChatExplorerCacheKey>? EvictOldestIfNeededLocked()
    {
        List<ChatExplorerCacheKey>? evicted = null;

        while (_chatLru.Count > _maxChats)
        {
            var victimNode = PickOldestEvictionCandidateLocked();
            if (victimNode == null) break;

            var victimKey = victimNode.Value.Key;
            RemoveChatCompletelyLocked(victimKey);
            _evictedChatCount++;
            (evicted ??= new List<ChatExplorerCacheKey>()).Add(victimKey);
        }

        long RetainedCoreBytes() => _totalCompressedBytes + _totalAttachmentBytes + (_chatMap.Count * 160L) + (_compressedBlockCount * 96L);

        while (RetainedCoreBytes() > _maxCacheBytes && _chatLru.Count > 0)
        {
            if (_chatLru.Count > 1)
            {
                var victimNode = PickOldestEvictionCandidateLocked();
                if (victimNode != null)
                {
                    var victimKey = victimNode.Value.Key;
                    RemoveChatCompletelyLocked(victimKey);
                    _evictedChatCount++;
                    (evicted ??= new List<ChatExplorerCacheKey>()).Add(victimKey);
                    continue;
                }
            }

            var soleChat = _chatLru.Last!.Value;
            if (soleChat.Blocks.Count > 1)
            {
                RemoveBlockFromChatLocked(soleChat, 0);
                continue;
            }

            var soleKey = soleChat.Key;
            RemoveChatCompletelyLocked(soleKey);
            _evictedChatCount++;
            (evicted ??= new List<ChatExplorerCacheKey>()).Add(soleKey);
            break;
        }

        return evicted;
    }

    private LinkedListNode<CachedChatState>? PickOldestEvictionCandidateLocked()
    {
        var cursor = _chatLru.Last;
        if (cursor == null) return null;
        if (_chatLru.Count > 1 && _activeChatKey.HasValue && cursor.Value.Key == _activeChatKey.Value)
        {
            return cursor.Previous ?? cursor;
        }
        return cursor;
    }

    private void EvictDecodedBlocksLocked()
    {
        while (_decodedBlockLru.Count > _maxDecodedBlocks)
        {
            var last = _decodedBlockLru.Last;
            if (last == null) break;
            _totalDecodedBytes -= last.Value.EstimatedBytes;
            _decodedBlockMap.Remove(last.Value.Key);
            _decodedBlockLru.RemoveLast();
        }
    }

    private void NotifyEvicted(List<ChatExplorerCacheKey>? evicted)
    {
        if (evicted == null || evicted.Count == 0 || ChatEvicted == null) return;
        foreach (var k in evicted)
        {
            try { ChatEvicted.Invoke(k.Node, k.ChatKey); } catch { }
        }
    }

    private DecodedBlockEntry? GetOrDecodeBlockLocked(CachedChatState chat, ulong blockId)
    {
        var blockKey = new ChatBlockKey(chat.Key.Node, chat.Key.ChatKey, blockId);
        if (_decodedBlockMap.TryGetValue(blockKey, out var existing))
        {
            _decodedBlockLru.Remove(existing);
            _decodedBlockLru.AddFirst(existing);
            return existing.Value;
        }

        var compBlock = chat.Blocks.FirstOrDefault(b => b.BlockId == blockId);
        if (compBlock == null) return null;

        var list = DecodeBlockRawLocked(compBlock);
        if (list == null) return null;

        var map = new Dictionary<string, CallSnapshotDto>(list.Count, StringComparer.Ordinal);
        foreach (var dto in list)
        {
            if (!string.IsNullOrEmpty(dto.Id))
                map[dto.Id] = dto;
        }

        long estBytes = compBlock.RawSize * 2L;
        var entry = new DecodedBlockEntry(blockKey, map, estBytes);
        var node = _decodedBlockLru.AddFirst(entry);
        _decodedBlockMap[blockKey] = node;
        _totalDecodedBytes += estBytes;
        EvictDecodedBlocksLocked();
        return entry;
    }

    private static List<CallSnapshotDto>? DecodeBlockRawLocked(CompressedChatBlock block)
    {
        if (block.ZstdBytes.Length == 0 || block.RawSize <= 0) return null;
        try
        {
            byte[] raw = ZstdCodec.Decode(block.ZstdBytes, block.RawSize);
            return JsonSerializer.Deserialize(raw, NoxJsonContext.Default.Calls);
        }
        catch
        {
            return null;
        }
    }

    private static CallSnapshotDto BuildCallDto(RawApiCallItemModel call, Dictionary<string, byte[]> candidateHashes)
    {
        string strippedReq = StripInlineBlobs(call.RequestJson ?? string.Empty, candidateHashes);

        List<ImageRefDto>? imgDtos = null;
        if (call.Images.Count > 0)
        {
            imgDtos = new List<ImageRefDto>(call.Images.Count);
            foreach (var img in call.Images)
            {
                string hash = img.ContentHash;
                if (img.EncodedBytes is { Length: > 0 } bytes)
                {
                    if (string.IsNullOrEmpty(hash))
                        hash = Convert.ToHexString(SHA256.HashData(bytes));
                    candidateHashes[hash] = bytes;
                }
                imgDtos.Add(new ImageRefDto
                {
                    Label = img.Label,
                    Hash = hash,
                    Mime = img.MimeType
                });
            }
        }

        List<ParsedTurnDto>? turnDtos = null;
        if (call.ParsedTurns.Count > 0)
        {
            turnDtos = new List<ParsedTurnDto>(call.ParsedTurns.Count);
            foreach (var t in call.ParsedTurns)
            {
                var td = new ParsedTurnDto
                {
                    Role = t.Role,
                    Title = t.HeaderTitle,
                    TsText = t.TimestampText,
                    BadgeBg = t.HeaderBadgeBackground,
                    BadgeFg = t.HeaderBadgeForeground,
                    Border = t.BorderBrushHex,
                    Text = t.Text,
                    Thought = t.ThoughtText
                };

                if (t.SystemSections.Count > 0)
                {
                    td.Sections = t.SystemSections.Select(s => new SystemSectionDto
                    {
                        Header = s.Header,
                        Content = s.Content,
                        Badge = s.BadgeColor,
                        Icon = s.SectionIcon
                    }).ToList();
                }

                if (t.ChatEntries.Count > 0)
                {
                    td.Entries = t.ChatEntries.Select(e => new ChatEntryDto
                    {
                        Header = e.Header,
                        Body = e.Body,
                        MessageId = e.MessageId,
                        TargetMessageId = e.TargetMessageId,
                        ActionKind = string.IsNullOrEmpty(e.ActionKind) ? null : e.ActionKind,
                        Warning = string.IsNullOrEmpty(e.WarningBadge) ? null : e.WarningBadge,
                        IsFailed = e.IsFailed,
                        Error = string.IsNullOrEmpty(e.ErrorText) ? null : e.ErrorText,
                        Reactions = string.IsNullOrEmpty(e.ReactionsText) ? null : e.ReactionsText,
                        Sender = e.Sender,
                        IsBot = e.IsBot,
                        IsMember = e.IsMember,
                        IsEvent = e.IsEvent,
                        IsBanned = e.IsBanned
                    }).ToList();
                }

                if (t.ToolCalls.Count > 0)
                {
                    td.Tools = t.ToolCalls.Select(tc => new ToolCallDto
                    {
                        Name = tc.Name,
                        Args = tc.Arguments
                    }).ToList();
                }

                if (t.MediaAttachments.Count > 0)
                {
                    td.Media = new List<ImageRefDto>(t.MediaAttachments.Count);
                    foreach (var m in t.MediaAttachments)
                    {
                        string hash = m.ContentHash;
                        if (m.EncodedBytes is { Length: > 0 } bytes)
                        {
                            if (string.IsNullOrEmpty(hash))
                                hash = Convert.ToHexString(SHA256.HashData(bytes));
                            candidateHashes[hash] = bytes;
                        }
                        td.Media.Add(new ImageRefDto
                        {
                            Label = m.Label,
                            Hash = hash,
                            Mime = m.MimeType
                        });
                    }
                }

                turnDtos.Add(td);
            }
        }

        return new CallSnapshotDto
        {
            Id = call.CallId,
            Ts = call.TimestampUnixNano,
            ChatName = call.ChatName,
            IsAgentMode = call.IsAgentMode,
            Req = strippedReq,
            Resp = call.ResponseJson ?? string.Empty,
            Images = imgDtos,
            Turns = turnDtos
        };
    }

    private void ApplyCallDtoLocked(RawApiCallItemModel target, CallSnapshotDto dto)
    {
        target.RequestJson = RestoreInlineBlobsLocked(dto.Req ?? string.Empty);
        target.ResponseJson = dto.Resp ?? string.Empty;
        target.IsAgentMode = dto.IsAgentMode;
        if (string.IsNullOrEmpty(target.ChatName) && !string.IsNullOrEmpty(dto.ChatName))
        {
            target.ChatName = dto.ChatName;
        }

        Dictionary<string, RawApiCallImageItem>? byHash = null;
        var callImages = new List<RawApiCallImageItem>();
        if (dto.Images is { Count: > 0 })
        {
            byHash = new Dictionary<string, RawApiCallImageItem>(StringComparer.Ordinal);
            foreach (var imgDto in dto.Images)
            {
                var built = BuildImageItemLocked(imgDto, byHash);
                callImages.Add(built);
            }
        }
        target.ReplaceImages(callImages);

        if (dto.Turns is { Count: > 0 })
        {
            var turns = new List<ParsedTurnItemModel>(dto.Turns.Count);
            foreach (var td in dto.Turns)
            {
                var turn = new ParsedTurnItemModel
                {
                    Role = td.Role ?? "user",
                    HeaderTitle = td.Title ?? string.Empty,
                    TimestampText = td.TsText ?? string.Empty,
                    HeaderBadgeBackground = td.BadgeBg ?? "#1E293B",
                    HeaderBadgeForeground = td.BadgeFg ?? "#38BDF8",
                    BorderBrushHex = td.Border ?? "#334155",
                    Text = td.Text ?? string.Empty,
                    ThoughtText = td.Thought
                };

                if (td.Sections != null)
                {
                    foreach (var s in td.Sections)
                    {
                        turn.SystemSections.Add(new ParsedSystemSectionModel
                        {
                            Header = s.Header ?? string.Empty,
                            Content = s.Content ?? string.Empty,
                            BadgeColor = s.Badge ?? "#A855F7",
                            SectionIcon = s.Icon ?? "⚙"
                        });
                    }
                }

                if (td.Entries != null)
                {
                    foreach (var e in td.Entries)
                    {
                        var entry = new ParsedChatEntryModel
                        {
                            Header = e.Header ?? string.Empty,
                            Body = e.Body ?? string.Empty,
                            MessageId = e.MessageId,
                            TargetMessageId = e.TargetMessageId,
                            ActionKind = e.ActionKind ?? string.Empty,
                            WarningBadge = e.Warning ?? string.Empty,
                            Sender = e.Sender ?? string.Empty,
                            IsBot = e.IsBot,
                            IsMember = e.IsMember,
                            IsEvent = e.IsEvent,
                            IsBanned = e.IsBanned
                        };
                        if (e.IsFailed)
                        {
                            entry.SetFailed(e.Error);
                        }
                        if (!string.IsNullOrEmpty(e.Reactions))
                        {
                            entry.SetReactions(e.Reactions);
                        }
                        turn.ChatEntries.Add(entry);
                    }
                }

                if (td.Tools != null)
                {
                    foreach (var tc in td.Tools)
                    {
                        turn.ToolCalls.Add(new ParsedToolCallModel
                        {
                            Name = tc.Name ?? string.Empty,
                            Arguments = tc.Args ?? string.Empty
                        });
                    }
                }

                if (td.Media != null)
                {
                    byHash ??= new Dictionary<string, RawApiCallImageItem>(StringComparer.Ordinal);
                    foreach (var m in td.Media)
                    {
                        turn.MediaAttachments.Add(BuildImageItemLocked(m, byHash));
                    }
                }

                turns.Add(turn);
            }
            target.ReplaceParsedTurns(turns);
        }
        else if (!string.IsNullOrWhiteSpace(target.RequestJson) || !string.IsNullOrWhiteSpace(target.ResponseJson))
        {
            try
            {
                target.ReplaceParsedTurns(NoxChatSessionParser.Parse(target));
            }
            catch { }
        }
        else
        {
            target.ReplaceParsedTurns(Array.Empty<ParsedTurnItemModel>());
        }

        target.IsDetailsLoaded = true;
    }

    private RawApiCallImageItem BuildImageItemLocked(
        ImageRefDto dto,
        Dictionary<string, RawApiCallImageItem> cacheByHash)
    {
        string hash = dto.Hash ?? string.Empty;
        if (!string.IsNullOrEmpty(hash) && cacheByHash.TryGetValue(hash, out var shared))
        {
            if (!string.IsNullOrEmpty(dto.Label) && shared.Label != dto.Label)
            {
                return new RawApiCallImageItem
                {
                    Label = dto.Label,
                    ContentHash = shared.ContentHash,
                    MimeType = shared.MimeType,
                    EncodedBytes = shared.EncodedBytes,
                    Preview = shared.Preview
                };
            }
            return shared;
        }

        Bitmap? bmp = null;
        byte[]? encoded = null;
        if (!string.IsNullOrEmpty(hash) && _binaryBlobs.TryGetValue(hash, out var blob))
        {
            encoded = blob.Bytes;
            try
            {
                using var ms = new MemoryStream(blob.Bytes);
                bmp = new Bitmap(ms);
            }
            catch { }
        }

        var item = new RawApiCallImageItem
        {
            Label = dto.Label ?? string.Empty,
            ContentHash = hash,
            MimeType = dto.Mime ?? "image/jpeg",
            EncodedBytes = encoded,
            Preview = bmp
        };

        if (!string.IsNullOrEmpty(hash))
        {
            cacheByHash[hash] = item;
        }
        return item;
    }

    private static string StripInlineBlobs(string text, Dictionary<string, byte[]> candidateHashes)
    {
        if (string.IsNullOrEmpty(text) ||
            !text.Contains("data:image/", StringComparison.OrdinalIgnoreCase) ||
            !text.Contains(";base64,", StringComparison.OrdinalIgnoreCase))
        {
            return text;
        }

        return InlineBase64ImageRegex.Replace(text, match =>
        {
            string b64 = match.Groups["b64"].Value;
            try
            {
                byte[] decoded = Convert.FromBase64String(b64);
                if (decoded.Length > 0 && string.Equals(Convert.ToBase64String(decoded), b64, StringComparison.Ordinal))
                {
                    string hash = Convert.ToHexString(SHA256.HashData(decoded));
                    candidateHashes[hash] = decoded;
                    string mime = match.Groups["mime"].Value;
                    return $"data:{mime}{InlineBlobMarker}{hash}";
                }
            }
            catch { }
            return match.Value;
        });
    }

    private string RestoreInlineBlobsLocked(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains(InlineBlobMarker, StringComparison.Ordinal))
            return text;

        return InlineBlobRestoreRegex.Replace(text, match =>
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

    private static void CollectDtoBlobHashes(CallSnapshotDto c, HashSet<string> target)
    {
        if (!string.IsNullOrEmpty(c.Req) && c.Req.Contains(InlineBlobMarker, StringComparison.Ordinal))
        {
            foreach (Match m in InlineBlobRestoreRegex.Matches(c.Req))
            {
                target.Add(m.Groups["hash"].Value);
            }
        }

        if (c.Images != null)
        {
            foreach (var img in c.Images)
                if (!string.IsNullOrEmpty(img.Hash)) target.Add(img.Hash);
        }

        if (c.Turns != null)
        {
            foreach (var t in c.Turns)
            {
                if (t.Media == null) continue;
                foreach (var m in t.Media)
                    if (!string.IsNullOrEmpty(m.Hash)) target.Add(m.Hash);
            }
        }
    }

    private static long EstimateDtoPlaintextBytes(CallSnapshotDto dto)
    {
        long bytes = 128L + (dto.Req?.Length ?? 0) + (dto.Resp?.Length ?? 0);
        if (dto.Turns != null)
        {
            foreach (var t in dto.Turns)
            {
                bytes += 64L + (t.Text?.Length ?? 0) + (t.Thought?.Length ?? 0);
            }
        }
        return bytes;
    }

    private sealed class CachedChatState
    {
        public ChatExplorerCacheKey Key { get; }
        public List<CompressedChatBlock> Blocks { get; } = new();
        public Dictionary<string, ulong> CallToBlockId { get; } = new(StringComparer.Ordinal);
        public CompressedTraceBlock? TraceBlock { get; set; }
        public bool TraceLoaded { get; set; }
        public ulong NextBlockId { get; set; }

        public CachedChatState(ChatExplorerCacheKey key) => Key = key;
    }

    private sealed class CompressedChatBlock
    {
        public required ulong BlockId { get; init; }
        public required long FirstTs { get; init; }
        public required long LastTs { get; init; }
        public required int CallCount { get; init; }
        public required int RawSize { get; init; }
        public required byte[] ZstdBytes { get; init; }
        public required bool Sealed { get; init; }
        public required string[] CallIds { get; init; }
        public required HashSet<string> BlobHashes { get; init; }
    }

    private sealed class CompressedTraceBlock
    {
        public required int Count { get; init; }
        public required int RawSize { get; init; }
        public required byte[] ZstdBytes { get; init; }
    }

    private sealed class BinaryBlobEntry
    {
        public required byte[] Bytes { get; init; }
        public int RefCount { get; set; }
    }

    private sealed record DecodedBlockEntry(
        ChatBlockKey Key,
        Dictionary<string, CallSnapshotDto> CallsById,
        long EstimatedBytes);

    internal sealed class CallSnapshotDto
    {
        public string Id { get; set; } = string.Empty;
        public long Ts { get; set; }
        public string? ChatName { get; set; }
        public bool IsAgentMode { get; set; }
        public string? Req { get; set; }
        public string? Resp { get; set; }
        public List<ImageRefDto>? Images { get; set; }
        public List<ParsedTurnDto>? Turns { get; set; }
    }

    internal sealed class ImageRefDto
    {
        public string? Label { get; set; }
        public string? Hash { get; set; }
        public string? Mime { get; set; }
    }

    internal sealed class ParsedTurnDto
    {
        public string? Role { get; set; }
        public string? Title { get; set; }
        public string? TsText { get; set; }
        public string? BadgeBg { get; set; }
        public string? BadgeFg { get; set; }
        public string? Border { get; set; }
        public string? Text { get; set; }
        public string? Thought { get; set; }
        public List<SystemSectionDto>? Sections { get; set; }
        public List<ChatEntryDto>? Entries { get; set; }
        public List<ToolCallDto>? Tools { get; set; }
        public List<ImageRefDto>? Media { get; set; }
    }

    internal sealed class SystemSectionDto
    {
        public string? Header { get; set; }
        public string? Content { get; set; }
        public string? Badge { get; set; }
        public string? Icon { get; set; }
    }

    internal sealed class ChatEntryDto
    {
        public string? Header { get; set; }
        public string? Body { get; set; }
        public long? MessageId { get; set; }
        public long? TargetMessageId { get; set; }
        public string? ActionKind { get; set; }
        public string? Warning { get; set; }
        public bool IsFailed { get; set; }
        public string? Error { get; set; }
        public string? Reactions { get; set; }
        public string? Sender { get; set; }
        public bool IsBot { get; set; }
        public bool IsMember { get; set; }
        public bool IsEvent { get; set; }
        public bool IsBanned { get; set; }
    }

    internal sealed class ToolCallDto
    {
        public string? Name { get; set; }
        public string? Args { get; set; }
    }

    internal sealed class TraceRowDto
    {
        public string? Key { get; set; }
        public long Ts { get; set; }
        public string? TsText { get; set; }
        public string? Kind { get; set; }
        public string? Content { get; set; }
    }
}
