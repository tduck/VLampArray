using System.Buffers.Binary;
using System.Text;
using VLamp.Core;

namespace VLamp.Core.Tests;

/// <summary>The driver trusts nothing in the registry: every corrupt blob must be rejected.</summary>
public class LayoutBlobTests
{
    private static LampLayout Sample(int lamps = 3) => new(
        LampArrayKind.Keyboard, 400_000, 200_000, 50_000, 16_000,
        Enumerable.Range(0, lamps)
            .Select(i => new LampInfo((uint)(i % 400 * 1000), 2000, 0, 16_000, LampPurposes.Control, 255, 255, 255, 1, true, (byte)(4 + i)))
            .ToArray());

    private static byte[] Blob(int lamps = 3) => LayoutBlob.Serialize(Sample(lamps));

    private static void AssertRejected(byte[] blob, string messageFragment)
    {
        Assert.False(LayoutBlob.TryDeserialize(blob, out var layout, out string? error));
        Assert.Null(layout);
        Assert.Contains(messageFragment, error, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Re-stamps the CRC so a test reaches the semantic checks after editing a field.</summary>
    private static byte[] Restamp(byte[] blob)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(LayoutBlob.CrcOffset), LayoutBlob.ComputeCrc(blob));
        return blob;
    }

    [Fact]
    public void Crc_matches_standard_check_value() =>
        Assert.Equal(0xCBF43926u, LayoutBlob.ComputeCrc(Encoding.ASCII.GetBytes("123456789")));

    [Fact]
    public void Header_fields_are_little_endian_at_documented_offsets()
    {
        byte[] b = Blob();
        Assert.Equal("VLMP", Encoding.ASCII.GetString(b, 0, 4));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(4)));
        Assert.Equal(40, BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(6)));
        Assert.Equal(3, BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(8)));
        Assert.Equal(28, BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(10)));
        Assert.Equal(400_000u, BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(12)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(24)));
        Assert.Equal(16_000u, BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(28)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(36)));

        var lamp1 = b.AsSpan(40 + 28);
        Assert.Equal(1000u, BinaryPrimitives.ReadUInt32LittleEndian(lamp1));
        Assert.Equal(1, lamp1[24]);
        Assert.Equal(5, lamp1[25]);
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(lamp1[26..]));
    }

    [Fact]
    public void Max_size_layout_round_trips()
    {
        byte[] b = Blob(LampLayout.MaxLamps);
        Assert.Equal(LayoutBlob.MaxBlobSize, b.Length);
        Assert.True(LayoutBlob.TryDeserialize(b, out var layout, out _));
        Assert.Equal(LampLayout.MaxLamps, layout!.Lamps.Count);
    }

    [Fact]
    public void Empty_blob_is_rejected() => AssertRejected([], "header");

    [Fact]
    public void Truncated_blob_is_rejected() => AssertRejected(Blob()[..^1], "header says");

    [Fact]
    public void Extra_trailing_bytes_are_rejected() => AssertRejected([.. Blob(), 0], "header says");

    [Fact]
    public void Bad_magic_is_rejected()
    {
        byte[] b = Blob();
        b[0] ^= 0xFF;
        AssertRejected(b, "magic");
    }

    [Fact]
    public void Unknown_version_is_rejected()
    {
        byte[] b = Blob();
        b[4] = 2;
        AssertRejected(Restamp(b), "version");
    }

    [Fact]
    public void Any_flipped_bit_is_caught_by_crc()
    {
        byte[] original = Blob();
        for (int i = 0; i < original.Length; i++)
        {
            if (i is >= LayoutBlob.CrcOffset and < LayoutBlob.CrcOffset + 4)
                continue;
            byte[] b = (byte[])original.Clone();
            b[i] ^= 0x10;
            Assert.False(LayoutBlob.TryDeserialize(b, out _, out _), $"byte {i}");
        }
    }

    [Fact]
    public void Zero_lamp_count_is_rejected()
    {
        byte[] b = Blob()[..40];
        b[8] = 0;
        AssertRejected(Restamp(b), "out of range");
    }

    [Fact]
    public void Lamp_count_over_limit_is_rejected()
    {
        byte[] b = Blob();
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(8), LampLayout.MaxLamps + 1);
        AssertRejected(Restamp(b), "out of range");
    }

    [Fact]
    public void Small_record_size_is_rejected()
    {
        byte[] b = Blob();
        b[10] = 20;
        AssertRejected(Restamp(b), "smaller");
    }

    [Fact]
    public void Larger_header_and_records_are_accepted_for_forward_compatibility()
    {
        var src = Sample();
        byte[] v1 = LayoutBlob.Serialize(src);
        const int hdr = 48, rec = 32;
        byte[] b = new byte[hdr + src.Lamps.Count * rec];
        v1.AsSpan(0, 40).CopyTo(b);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(6), hdr);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(10), rec);
        for (int i = 0; i < src.Lamps.Count; i++)
            v1.AsSpan(40 + i * 28, 28).CopyTo(b.AsSpan(hdr + i * rec));

        Assert.True(LayoutBlob.TryDeserialize(Restamp(b), out var layout, out string? error), error);
        Assert.Equal(src.Lamps, layout!.Lamps);
    }

    [Fact]
    public void Lamp_outside_box_is_rejected_even_with_valid_crc()
    {
        byte[] b = Blob();
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(40), 400_001);
        AssertRejected(Restamp(b), "outside");
    }

    [Fact]
    public void Unknown_kind_is_rejected()
    {
        byte[] b = Blob();
        b[24] = 99;
        AssertRejected(Restamp(b), "kind");
    }

    [Fact]
    public void Unknown_purpose_flags_are_rejected()
    {
        byte[] b = Blob();
        b[40 + 16] = 0x40;
        AssertRejected(Restamp(b), "purpose");
    }

    [Fact]
    public void Zero_intensity_levels_are_rejected()
    {
        byte[] b = Blob();
        b[40 + 23] = 0;
        AssertRejected(Restamp(b), "intensity");
    }

    [Fact]
    public void Serialize_refuses_invalid_layouts()
    {
        Assert.Throws<ArgumentException>(() => LayoutBlob.Serialize(Sample(0)));
        Assert.Throws<ArgumentException>(() => LayoutBlob.Serialize(Sample() with { BoundingBoxWidthUm = 0 }));
        Assert.Throws<ArgumentException>(() => LayoutBlob.Serialize(Sample(LampLayout.MaxLamps + 1)));
    }
}
