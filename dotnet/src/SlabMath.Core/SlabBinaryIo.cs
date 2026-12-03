using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SlabMath.Core;

public static class SlabBinaryIo
{
    public const int HeaderSize = 64;
    public const uint FormatVersion = 1;
    private static readonly byte[] MagicBytes = "SLAB0001"u8.ToArray();

    private static readonly JsonSerializerOptions MetaJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public static byte[] PackInt4(ReadOnlySpan<sbyte> values)
    {
        int len = values.Length;
        int outLen = (len + 1) / 2;
        var packed = new byte[outLen];
        for (int i = 0; i < outLen; i++)
        {
            int idx0 = i * 2;
            int idx1 = idx0 + 1;
            int v0 = values[idx0];
            int v1 = idx1 < len ? values[idx1] : 0;
            if (v0 is < -8 or > 7)
            {
                throw new ArgumentOutOfRangeException(nameof(values), $"INT4 value {v0} at index {idx0} outside [-8, +7].");
            }
            if (v1 is < -8 or > 7)
            {
                throw new ArgumentOutOfRangeException(nameof(values), $"INT4 value {v1} at index {idx1} outside [-8, +7].");
            }
            byte lo = (byte)(v0 & 0x0F);
            byte hi = (byte)(v1 & 0x0F);
            packed[i] = (byte)(lo | (hi << 4));
        }
        return packed;
    }

    public static sbyte[] UnpackInt4(ReadOnlySpan<byte> packed, int elementCount)
    {
        int expectedBytes = (elementCount + 1) / 2;
        if (packed.Length < expectedBytes)
        {
            throw new InvalidDataException($"Packed INT4 buffer too small: need {expectedBytes} bytes for {elementCount} elements, got {packed.Length}.");
        }

        var result = new sbyte[elementCount];
        for (int i = 0; i < elementCount; i++)
        {
            byte b = packed[i >> 1];
            int u = (i & 1) == 0 ? (b & 0x0F) : ((b >> 4) & 0x0F);
            result[i] = (sbyte)(u >= 8 ? u - 16 : u);
        }
        return result;
    }

    public static void PopulateMetadataDigestAndSize(SlabPack pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        var (aBytes, bBytes) = EncodeMatrices(pack);
        pack.Metadata.Sha256Payload = ComputePayloadSha256(pack.ScaleA, pack.ScaleB, pack.Bias, aBytes, bBytes);
        byte[] metaBytes = JsonSerializer.SerializeToUtf8Bytes(pack.Metadata, MetaJsonOptions);
        pack.TotalBinaryBytes = HeaderSize
            + ((long)pack.K + 2L * pack.M) * 8L
            + aBytes.LongLength
            + bBytes.LongLength
            + metaBytes.LongLength;
    }

    public static byte[] Serialize(SlabPack pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        var (aBytes, bBytes) = EncodeMatrices(pack);
        pack.Metadata.Sha256Payload = ComputePayloadSha256(pack.ScaleA, pack.ScaleB, pack.Bias, aBytes, bBytes);
        byte[] metaBytes = JsonSerializer.SerializeToUtf8Bytes(pack.Metadata, MetaJsonOptions);

        int scaleBytesLen = (pack.K + 2 * pack.M) * 8;
        int totalLen = checked(HeaderSize + scaleBytesLen + aBytes.Length + bBytes.Length + metaBytes.Length);
        pack.TotalBinaryBytes = totalLen;

        var buffer = new byte[totalLen];
        var span = buffer.AsSpan();

        // 64-byte Little-Endian SLAB0001 header
        MagicBytes.CopyTo(span[..8]);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(8, 4), FormatVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(12, 4), (uint)pack.Precision);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(16, 4), checked((uint)pack.N));
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(20, 4), checked((uint)pack.K));
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(24, 4), checked((uint)pack.M));
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(28, 4), checked((uint)metaBytes.Length));
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(32, 8), (ulong)aBytes.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(40, 8), (ulong)bBytes.Length);
        // Bytes 48..63 remain 0x00 (reserved)

        int offset = HeaderSize;
        offset = WriteDoublesLittleEndian(span, offset, pack.ScaleA);
        offset = WriteDoublesLittleEndian(span, offset, pack.ScaleB);
        offset = WriteDoublesLittleEndian(span, offset, pack.Bias);

        aBytes.CopyTo(span.Slice(offset, aBytes.Length));
        offset += aBytes.Length;

        bBytes.CopyTo(span.Slice(offset, bBytes.Length));
        offset += bBytes.Length;

        metaBytes.CopyTo(span.Slice(offset, metaBytes.Length));
        return buffer;
    }

    public static void Write(string path, SlabPack pack)
    {
        StampSpec.EnsureParentDirectory(path);
        File.WriteAllBytes(path, Serialize(pack));
    }

    public static SlabPack Deserialize(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize)
        {
            throw new InvalidDataException($"Invalid .slab file: expected at least {HeaderSize} header bytes, got {data.Length}.");
        }

        if (!data[..8].SequenceEqual(MagicBytes))
        {
            string found = Encoding.ASCII.GetString(data[..8]);
            throw new InvalidDataException($"Invalid .slab magic header '{found}'. Expected 'SLAB0001'.");
        }

        uint version = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(8, 4));
        if (version != FormatVersion)
        {
            throw new InvalidDataException($"Unsupported .slab format version {version}. Expected {FormatVersion}.");
        }

        var precision = SlabPrecisionExtensions.FromCode(BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(12, 4)));
        int n = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(16, 4)));
        int k = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(20, 4)));
        int m = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(24, 4)));
        int metaLen = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(28, 4)));
        long aByteLen = checked((long)BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(32, 8)));
        long bByteLen = checked((long)BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(40, 8)));

        long expectedABytes = ExpectedMatrixBytes(precision, (long)n * k);
        long expectedBBytes = ExpectedMatrixBytes(precision, (long)k * m);
        if (aByteLen != expectedABytes)
        {
            throw new InvalidDataException($"Corrupt .slab header: a_byte_len={aByteLen} does not match expected {expectedABytes} for {precision} [{n}x{k}].");
        }
        if (bByteLen != expectedBBytes)
        {
            throw new InvalidDataException($"Corrupt .slab header: b_byte_len={bByteLen} does not match expected {expectedBBytes} for {precision} [{k}x{m}].");
        }

        long expectedTotal = HeaderSize + ((long)k + 2L * m) * 8L + aByteLen + bByteLen + metaLen;
        if (data.Length < expectedTotal)
        {
            throw new InvalidDataException($"Truncated .slab file: expected {expectedTotal} bytes, got {data.Length}.");
        }

        int offset = HeaderSize;
        var scaleA = ReadDoublesLittleEndian(data, ref offset, k);
        var scaleB = ReadDoublesLittleEndian(data, ref offset, m);
        var bias = ReadDoublesLittleEndian(data, ref offset, m);

        var aSpan = data.Slice(offset, checked((int)aByteLen));
        offset += checked((int)aByteLen);

        var bSpan = data.Slice(offset, checked((int)bByteLen));
        offset += checked((int)bByteLen);

        var metaSpan = data.Slice(offset, metaLen);
        var meta = metaLen > 0
            ? (JsonSerializer.Deserialize<SlabMetadata>(metaSpan, MetaJsonOptions)
                ?? throw new InvalidDataException("Invalid .slab meta_json payload."))
            : new SlabMetadata();

        sbyte[]? aQuant = null;
        sbyte[]? bQuant = null;
        double[]? aFp64 = null;
        double[]? bFp64 = null;

        switch (precision)
        {
            case SlabPrecision.Int8:
                aQuant = new sbyte[checked(n * k)];
                for (int i = 0; i < aQuant.Length; i++) aQuant[i] = unchecked((sbyte)aSpan[i]);
                bQuant = new sbyte[checked(k * m)];
                for (int i = 0; i < bQuant.Length; i++) bQuant[i] = unchecked((sbyte)bSpan[i]);
                break;

            case SlabPrecision.Int4:
                aQuant = UnpackInt4(aSpan, checked(n * k));
                bQuant = UnpackInt4(bSpan, checked(k * m));
                break;

            case SlabPrecision.Fp64:
                int aOff = 0;
                aFp64 = ReadDoublesLittleEndian(aSpan, ref aOff, checked(n * k));
                int bOff = 0;
                bFp64 = ReadDoublesLittleEndian(bSpan, ref bOff, checked(k * m));
                break;
        }

        return new SlabPack
        {
            Version = version,
            Precision = precision,
            N = n,
            K = k,
            M = m,
            ScaleA = scaleA,
            ScaleB = scaleB,
            Bias = bias,
            AQuantized = aQuant,
            BQuantized = bQuant,
            AFp64 = aFp64,
            BFp64 = bFp64,
            Metadata = meta,
            TotalBinaryBytes = data.Length
        };
    }

    public static SlabPack Read(string path) => Deserialize(File.ReadAllBytes(path));

    public static bool VerifyPayloadSha256(SlabPack pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        if (string.IsNullOrWhiteSpace(pack.Metadata.Sha256Payload))
        {
            return false;
        }
        var (aBytes, bBytes) = EncodeMatrices(pack);
        string computed = ComputePayloadSha256(pack.ScaleA, pack.ScaleB, pack.Bias, aBytes, bBytes);
        return string.Equals(computed, pack.Metadata.Sha256Payload, StringComparison.OrdinalIgnoreCase);
    }

    public static string ComputePayloadSha256(
        double[] scaleA,
        double[] scaleB,
        double[] bias,
        ReadOnlySpan<byte> aBytes,
        ReadOnlySpan<byte> bBytes)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendDoubles(hasher, scaleA);
        AppendDoubles(hasher, scaleB);
        AppendDoubles(hasher, bias);
        hasher.AppendData(aBytes);
        hasher.AppendData(bBytes);
        return Convert.ToHexStringLower(hasher.GetHashAndReset());
    }

    private static (byte[] ABytes, byte[] BBytes) EncodeMatrices(SlabPack pack)
    {
        switch (pack.Precision)
        {
            case SlabPrecision.Int8:
            {
                var aq = pack.AQuantized ?? throw new InvalidDataException("INT8 SlabPack missing AQuantized.");
                var bq = pack.BQuantized ?? throw new InvalidDataException("INT8 SlabPack missing BQuantized.");
                var aBytes = new byte[aq.Length];
                for (int i = 0; i < aq.Length; i++) aBytes[i] = unchecked((byte)aq[i]);
                var bBytes = new byte[bq.Length];
                for (int i = 0; i < bq.Length; i++) bBytes[i] = unchecked((byte)bq[i]);
                return (aBytes, bBytes);
            }
            case SlabPrecision.Int4:
            {
                var aq = pack.AQuantized ?? throw new InvalidDataException("INT4 SlabPack missing AQuantized.");
                var bq = pack.BQuantized ?? throw new InvalidDataException("INT4 SlabPack missing BQuantized.");
                return (PackInt4(aq), PackInt4(bq));
            }
            case SlabPrecision.Fp64:
            {
                var af = pack.AFp64 ?? throw new InvalidDataException("FP64 SlabPack missing AFp64.");
                var bf = pack.BFp64 ?? throw new InvalidDataException("FP64 SlabPack missing BFp64.");
                var aBytes = new byte[af.Length * 8];
                WriteDoublesLittleEndian(aBytes, 0, af);
                var bBytes = new byte[bf.Length * 8];
                WriteDoublesLittleEndian(bBytes, 0, bf);
                return (aBytes, bBytes);
            }
            default:
                throw new InvalidDataException($"Unsupported precision {pack.Precision}.");
        }
    }

    private static long ExpectedMatrixBytes(SlabPrecision precision, long elementCount) => precision switch
    {
        SlabPrecision.Int4 => (elementCount + 1) / 2,
        SlabPrecision.Int8 => elementCount,
        SlabPrecision.Fp64 => elementCount * 8L,
        _ => throw new InvalidDataException($"Unsupported precision {precision}.")
    };

    private static int WriteDoublesLittleEndian(Span<byte> dest, int offset, double[] values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(dest.Slice(offset, 8), values[i]);
            offset += 8;
        }
        return offset;
    }

    private static double[] ReadDoublesLittleEndian(ReadOnlySpan<byte> src, ref int offset, int count)
    {
        var result = new double[count];
        for (int i = 0; i < count; i++)
        {
            result[i] = BinaryPrimitives.ReadDoubleLittleEndian(src.Slice(offset, 8));
            offset += 8;
        }
        return result;
    }

    private static void AppendDoubles(IncrementalHash hasher, double[] values)
    {
        Span<byte> tmp = stackalloc byte[8];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(tmp, values[i]);
            hasher.AppendData(tmp);
        }
    }
}
