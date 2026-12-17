using System.Buffers.Binary;

namespace VLamp.Core;

/// <summary>
/// Compact binary form of a <see cref="LampLayout"/>. This is what the companion tool stores in the
/// device's hardware registry key (REG_BINARY value "Layout") and what the built-in default layout
/// header contains. The driver validates it with the same rules as <see cref="TryDeserialize"/>.
/// </summary>
/// <remarks>
/// All fields little-endian. Version 1:
/// <code>
/// Header (40 bytes)
///   0  u32 magic            'VLMP' = 0x504D4C56
///   4  u16 version          1
///   6  u16 headerSize       40
///   8  u16 lampCount        1..1024
///  10  u16 lampRecordSize   28
///  12  u32 boundingBoxWidthUm
///  16  u32 boundingBoxHeightUm
///  20  u32 boundingBoxDepthUm
///  24  u32 lampArrayKind
///  28  u32 minUpdateIntervalUs
///  32  u32 crc32            CRC-32 (IEEE) of the whole blob with this field set to 0
///  36  u32 reserved         0
/// Lamp record (28 bytes) x lampCount, LampId = record index
///   0  u32 xUm   4 u32 yUm   8 u32 zUm
///  12  u32 updateLatencyUs
///  16  u32 lampPurposes
///  20  u8  redLevelCount  21 u8 greenLevelCount  22 u8 blueLevelCount  23 u8 intensityLevelCount
///  24  u8  isProgrammable (0/1)
///  25  u8  inputBinding   (HID Keyboard page usage, 0 = none)
///  26  u16 reserved       0
/// </code>
/// Readers accept larger headerSize / lampRecordSize values (forward compatibility) and ignore the extra bytes.
/// </remarks>
public static class LayoutBlob
{
    public const uint Magic = 0x504D4C56; // "VLMP"
    public const ushort Version = 1;
    public const int HeaderSize = 40;
    public const int LampRecordSize = 28;
    public const int CrcOffset = 32;
    public const int MaxBlobSize = HeaderSize + LampLayout.MaxLamps * LampRecordSize;

    public static byte[] Serialize(LampLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (Validate(layout) is string problem)
            throw new ArgumentException(problem, nameof(layout));

        var blob = new byte[HeaderSize + layout.Lamps.Count * LampRecordSize];
        var s = blob.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(s[0..], Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(s[4..], Version);
        BinaryPrimitives.WriteUInt16LittleEndian(s[6..], HeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(s[8..], (ushort)layout.Lamps.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(s[10..], LampRecordSize);
        BinaryPrimitives.WriteUInt32LittleEndian(s[12..], layout.BoundingBoxWidthUm);
        BinaryPrimitives.WriteUInt32LittleEndian(s[16..], layout.BoundingBoxHeightUm);
        BinaryPrimitives.WriteUInt32LittleEndian(s[20..], layout.BoundingBoxDepthUm);
        BinaryPrimitives.WriteUInt32LittleEndian(s[24..], (uint)layout.Kind);
        BinaryPrimitives.WriteUInt32LittleEndian(s[28..], layout.MinUpdateIntervalUs);

        for (int i = 0; i < layout.Lamps.Count; i++)
        {
            var l = layout.Lamps[i];
            var r = s.Slice(HeaderSize + i * LampRecordSize, LampRecordSize);
            BinaryPrimitives.WriteUInt32LittleEndian(r[0..], l.XUm);
            BinaryPrimitives.WriteUInt32LittleEndian(r[4..], l.YUm);
            BinaryPrimitives.WriteUInt32LittleEndian(r[8..], l.ZUm);
            BinaryPrimitives.WriteUInt32LittleEndian(r[12..], l.UpdateLatencyUs);
            BinaryPrimitives.WriteUInt32LittleEndian(r[16..], (uint)l.Purposes);
            r[20] = l.RedLevelCount;
            r[21] = l.GreenLevelCount;
            r[22] = l.BlueLevelCount;
            r[23] = l.IntensityLevelCount;
            r[24] = l.IsProgrammable ? (byte)1 : (byte)0;
            r[25] = l.InputBinding;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(s[CrcOffset..], ComputeCrc(blob));
        return blob;
    }

    public static bool TryDeserialize(ReadOnlySpan<byte> blob, out LampLayout? layout, out string? error)
    {
        layout = null;
        error = Check(blob, out int headerSize, out int count, out int recordSize);
        if (error is not null)
            return false;

        var lamps = new LampInfo[count];
        for (int i = 0; i < count; i++)
        {
            var r = blob.Slice(headerSize + i * recordSize, LampRecordSize);
            lamps[i] = new LampInfo(
                BinaryPrimitives.ReadUInt32LittleEndian(r[0..]),
                BinaryPrimitives.ReadUInt32LittleEndian(r[4..]),
                BinaryPrimitives.ReadUInt32LittleEndian(r[8..]),
                BinaryPrimitives.ReadUInt32LittleEndian(r[12..]),
                (LampPurposes)BinaryPrimitives.ReadUInt32LittleEndian(r[16..]),
                r[20], r[21], r[22], r[23],
                r[24] != 0,
                r[25]);
        }

        var candidate = new LampLayout(
            (LampArrayKind)BinaryPrimitives.ReadUInt32LittleEndian(blob[24..]),
            BinaryPrimitives.ReadUInt32LittleEndian(blob[12..]),
            BinaryPrimitives.ReadUInt32LittleEndian(blob[16..]),
            BinaryPrimitives.ReadUInt32LittleEndian(blob[20..]),
            BinaryPrimitives.ReadUInt32LittleEndian(blob[28..]),
            lamps);

        error = Validate(candidate);
        if (error is not null)
            return false;

        layout = candidate;
        return true;
    }

    /// <summary>Structural checks: size, magic, version, CRC. Mirrored by the driver.</summary>
    private static string? Check(ReadOnlySpan<byte> blob, out int headerSize, out int count, out int recordSize)
    {
        headerSize = count = recordSize = 0;
        if (blob.Length < HeaderSize)
            return $"Blob is {blob.Length} bytes; the header alone is {HeaderSize}.";
        if (BinaryPrimitives.ReadUInt32LittleEndian(blob) != Magic)
            return "Bad magic (not a VLampArray layout).";
        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(blob[4..]);
        if (version != Version)
            return $"Unsupported layout version {version} (expected {Version}).";

        headerSize = BinaryPrimitives.ReadUInt16LittleEndian(blob[6..]);
        count = BinaryPrimitives.ReadUInt16LittleEndian(blob[8..]);
        recordSize = BinaryPrimitives.ReadUInt16LittleEndian(blob[10..]);
        if (headerSize < HeaderSize || recordSize < LampRecordSize)
            return "Header or lamp record size is smaller than version 1 requires.";
        if (count is < 1 or > LampLayout.MaxLamps)
            return $"Lamp count {count} is out of range 1..{LampLayout.MaxLamps}.";

        long expected = headerSize + (long)count * recordSize;
        if (blob.Length != expected)
            return $"Blob is {blob.Length} bytes; header says {expected}.";

        uint stored = BinaryPrimitives.ReadUInt32LittleEndian(blob[CrcOffset..]);
        if (stored != ComputeCrc(blob))
            return "CRC mismatch (blob is corrupt).";

        return null;
    }

    /// <summary>Semantic checks shared by serialization and deserialization.</summary>
    public static string? Validate(LampLayout layout)
    {
        if (layout.Lamps.Count is < 1 or > LampLayout.MaxLamps)
            return $"Lamp count {layout.Lamps.Count} is out of range 1..{LampLayout.MaxLamps}.";
        if (!Enum.IsDefined(layout.Kind))
            return $"Unknown LampArrayKind {(uint)layout.Kind}.";
        foreach (uint v in new[] { layout.BoundingBoxWidthUm, layout.BoundingBoxHeightUm, layout.BoundingBoxDepthUm })
        {
            if (v == 0 || v > LampLayout.MaxMicrometers)
                return "Bounding box dimensions must be 1..2147483647 micrometers.";
        }
        if (layout.MinUpdateIntervalUs > int.MaxValue)
            return "MinUpdateInterval is out of range.";

        for (int i = 0; i < layout.Lamps.Count; i++)
        {
            var l = layout.Lamps[i];
            if (l.XUm > layout.BoundingBoxWidthUm || l.YUm > layout.BoundingBoxHeightUm || l.ZUm > layout.BoundingBoxDepthUm)
                return $"Lamp {i} is outside the bounding box.";
            if (l.UpdateLatencyUs > int.MaxValue)
                return $"Lamp {i} update latency is out of range.";
            if (((uint)l.Purposes & ~0x3Fu) != 0)
                return $"Lamp {i} has unknown purpose flags.";
            if (l.IntensityLevelCount == 0)
                return $"Lamp {i} intensity level count must be at least 1.";
            if (l.RedLevelCount == 0 && l.GreenLevelCount == 0 && l.BlueLevelCount == 0)
                return $"Lamp {i} has no color channels.";
        }
        return null;
    }

    /// <summary>CRC-32 (IEEE 802.3, reflected, poly 0xEDB88320) of the blob with the CRC field read as zero.</summary>
    public static uint ComputeCrc(ReadOnlySpan<byte> blob)
    {
        uint crc = 0xFFFFFFFF;
        for (int i = 0; i < blob.Length; i++)
        {
            byte b = i is >= CrcOffset and < CrcOffset + 4 ? (byte)0 : blob[i];
            crc ^= b;
            for (int k = 0; k < 8; k++)
                crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
        }
        return ~crc;
    }
}
