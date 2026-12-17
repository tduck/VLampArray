namespace VLamp.Core;

/// <summary>HID LampArrayKind (Lighting and Illumination page 0x59, usage 0x07).</summary>
public enum LampArrayKind : uint
{
    Undefined = 0,
    Keyboard = 1,
    Mouse = 2,
    GameController = 3,
    Peripheral = 4,
    Scene = 5,
    Notification = 6,
    Chassis = 7,
    Wearable = 8,
    Furniture = 9,
    Art = 10,
}

/// <summary>HID LampPurposes flags (page 0x59, usage 0x26). Same values as Windows.Devices.Lights.LampPurposes.</summary>
[Flags]
public enum LampPurposes : uint
{
    Undefined = 0,
    Control = 0x01,
    Accent = 0x02,
    Branding = 0x04,
    Status = 0x08,
    Illumination = 0x10,
    Presentation = 0x20,
}

/// <summary>One lamp, already in HID units (micrometers / microseconds). Its LampId is its list index.</summary>
public sealed record LampInfo(
    uint XUm,
    uint YUm,
    uint ZUm,
    uint UpdateLatencyUs,
    LampPurposes Purposes,
    byte RedLevelCount,
    byte GreenLevelCount,
    byte BlueLevelCount,
    byte IntensityLevelCount,
    bool IsProgrammable,
    byte InputBinding);

/// <summary>A complete LampArray layout in HID units, as served by the driver.</summary>
public sealed record LampLayout(
    LampArrayKind Kind,
    uint BoundingBoxWidthUm,
    uint BoundingBoxHeightUm,
    uint BoundingBoxDepthUm,
    uint MinUpdateIntervalUs,
    IReadOnlyList<LampInfo> Lamps)
{
    /// <summary>
    /// Upper bound on lamps accepted by the tool and the driver. HID allows 65535; the cap bounds
    /// the registry blob, the shared-memory section and the time Windows spends reading attributes.
    /// </summary>
    public const int MaxLamps = 1024;

    /// <summary>Largest coordinate that fits the descriptor's 31-bit logical maximum (~2147 m).</summary>
    public const uint MaxMicrometers = int.MaxValue;
}
