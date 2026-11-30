using System;
using System.IO;
using ZstdSharp;
using ZstdSharp.Unsafe;

namespace MadTOM.Services;

/// <summary>One process-owned codec pair. Serialized access bounds retained workspaces.</summary>
public static class ZstdCodec
{
    public const int MaxDecodedBytes = 128 * 1024 * 1024;
    private static readonly object Gate = new();
    private static readonly object BlockGate = new();
    private static readonly Compressor Encoder = new(1);
    private static readonly Compressor BlockEncoder = CreateBlockEncoder();
    private static readonly Decompressor Decoder = new();

    static ZstdCodec()
    {
        Encoder.SetParameter(ZSTD_cParameter.ZSTD_c_windowLog, 20);
        Decoder.SetParameter(ZSTD_dParameter.ZSTD_d_windowLogMax, 27);
    }

    private static Compressor CreateBlockEncoder()
    {
        // Level 4 (dfast) + 16 MiB window (2^24) + Long-Distance Matching maximizes
        // deduplication across multi-megabyte merged LLM prompts and chat histories.
        var encoder = new Compressor(4);
        encoder.SetParameter(ZSTD_cParameter.ZSTD_c_windowLog, 24);
        encoder.SetParameter(ZSTD_cParameter.ZSTD_c_enableLongDistanceMatching, 1);
        return encoder;
    }

    public static byte[] Encode(byte[] raw)
    {
        if (raw == null || raw.Length == 0) return Array.Empty<byte>();
        lock (Gate)
        {
            return Encoder.Wrap(raw).ToArray();
        }
    }

    /// <summary>
    /// Encodes merged plaintext/JSON/log blocks with a 16 MiB window and long-distance matching
    /// for high compression ratios across repetitive multi-turn prompts and payloads.
    /// </summary>
    public static byte[] EncodeBlock(ReadOnlySpan<byte> raw)
    {
        if (raw.IsEmpty) return Array.Empty<byte>();
        lock (BlockGate)
        {
            return BlockEncoder.Wrap(raw).ToArray();
        }
    }

    public static byte[]? CompressIfUseful(byte[] raw)
    {
        if (raw.Length < 1024 || raw.Length > MaxDecodedBytes) return null;
        lock (Gate)
        {
            var encoded = Encoder.Wrap(raw).ToArray();
            return encoded.Length + 16 <= raw.Length * 9L / 10 ? encoded : null;
        }
    }

    public static byte[] Decode(ReadOnlySpan<byte> encoded, int decodedSize)
    {
        if (decodedSize <= 0 || decodedSize > MaxDecodedBytes || encoded.Length > MaxDecodedBytes)
            throw new InvalidDataException("Invalid zstd payload size.");
        var raw = new byte[decodedSize];
        lock (Gate)
        {
            if (Decoder.Unwrap(encoded, raw) != decodedSize)
                throw new InvalidDataException("Zstd decoded length does not match envelope.");
        }
        return raw;
    }
}
