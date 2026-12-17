using VLamp.Core;

namespace VLamp.Core.Tests;

/// <summary>The real CTRL keyboard export must load cleanly and convert to the expected HID values.</summary>
public class CtrlLayoutTests
{
    internal static string CtrlPath => Path.Combine(AppContext.BaseDirectory, "layouts", "ctrl-keyboard.json");

    private static (LayoutLoadResult Result, LampLayout Layout) Load()
    {
        var result = LayoutJson.LoadFile(CtrlPath);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return (result, result.Layout!);
    }

    [Fact]
    public void Loads_without_errors_or_warnings()
    {
        var (result, _) = Load();
        Assert.Empty(result.Diagnostics);
        Assert.Equal("CTRL Keyboard", result.DeviceName);
    }

    [Fact]
    public void Array_attributes_are_in_hid_units()
    {
        var (_, layout) = Load();
        Assert.Equal(LampArrayKind.Keyboard, layout.Kind);
        Assert.Equal(119, layout.Lamps.Count);
        Assert.Equal(368_300u, layout.BoundingBoxWidthUm);
        Assert.Equal(139_700u, layout.BoundingBoxHeightUm);
        Assert.Equal(35_560u, layout.BoundingBoxDepthUm);
        Assert.Equal(16_000u, layout.MinUpdateIntervalUs);
    }

    [Fact]
    public void First_lamp_is_escape()
    {
        var (_, layout) = Load();
        var esc = layout.Lamps[0];
        Assert.Equal(new LampInfo(0, 10_541, 255, 16_000, LampPurposes.Control, 255, 255, 255, 1, true, 0x29), esc);
    }

    [Fact]
    public void Purposes_match_source_counts()
    {
        var (_, layout) = Load();
        Assert.Equal(85, layout.Lamps.Count(l => l.Purposes == LampPurposes.Control));
        Assert.Equal(32, layout.Lamps.Count(l => l.Purposes == LampPurposes.Accent));
        Assert.Equal(2, layout.Lamps.Count(l => l.Purposes == LampPurposes.Undefined));
    }

    [Theory]
    [InlineData(63, 0xE1)] // Shift + LeftShift   -> Left Shift
    [InlineData(74, 0xE5)] // Shift + RightShift  -> Right Shift
    [InlineData(76, 0xE0)] // Control + LeftControl
    [InlineData(78, 0xE2)] // Menu + LeftMenu     -> Left Alt
    [InlineData(80, 0xE6)] // Menu + RightMenu    -> Right Alt
    [InlineData(83, 0xE4)] // Control + RightControl
    [InlineData(77, 0xE3)] // LeftWindows
    [InlineData(34, 0x14)] // Q
    [InlineData(17, 0x1E)] // Number1
    [InlineData(26, 0x27)] // Number0
    [InlineData(13, 0x46)] // Snapshot -> Print Screen
    [InlineData(82, 0x65)] // Application
    [InlineData(75, 0x52)] // Up
    public void Key_bindings_map_to_hid_usages(int lamp, int usage)
    {
        var (_, layout) = Load();
        Assert.Equal((byte)usage, layout.Lamps[lamp].InputBinding);
    }

    [Theory]
    [InlineData(16)] // OEM keys have no VirtualKey in the export (` - = [ ] ; ' , . /)
    [InlineData(27)]
    [InlineData(81)] // Fn: VirtualKey.None
    [InlineData(100)] // underglow accent
    public void Unmapped_lamps_have_no_binding(int lamp)
    {
        var (_, layout) = Load();
        Assert.Equal(0, layout.Lamps[lamp].InputBinding);
    }

    [Fact]
    public void Bindings_are_unique()
    {
        var (_, layout) = Load();
        var bound = layout.Lamps.Where(l => l.InputBinding != 0).Select(l => l.InputBinding).ToList();
        Assert.Equal(bound.Count, bound.Distinct().Count());
        Assert.Equal(119 - 11 - 1 - 32, bound.Count);
    }

    [Fact]
    public void Blob_round_trips()
    {
        var (_, layout) = Load();
        byte[] blob = LayoutBlob.Serialize(layout);
        Assert.Equal(LayoutBlob.HeaderSize + 119 * LayoutBlob.LampRecordSize, blob.Length);

        Assert.True(LayoutBlob.TryDeserialize(blob, out var back, out string? error), error);
        Assert.Equal(layout with { Lamps = [] }, back! with { Lamps = [] });
        Assert.Equal(layout.Lamps, back!.Lamps);
    }

    [Fact]
    public void Blob_is_deterministic()
    {
        var (_, layout) = Load();
        Assert.Equal(LayoutBlob.Serialize(layout), LayoutBlob.Serialize(Load().Layout));
    }
}
