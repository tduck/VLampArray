using System.Globalization;
using System.Text.Json;

namespace VLamp.Core;

public enum DiagnosticSeverity { Warning, Error }

/// <summary>One validation finding. <see cref="Path"/> is a JSON path such as <c>$[0].lamps[12].x</c>.</summary>
public sealed record LayoutDiagnostic(DiagnosticSeverity Severity, string Path, string Message)
{
    public override string ToString() =>
        $"{(Severity == DiagnosticSeverity.Error ? "error" : "warning")}: {Path}: {Message}";
}

public sealed class LayoutLoadResult
{
    internal LayoutLoadResult(LampLayout? layout, string? deviceName, List<LayoutDiagnostic> diagnostics)
    {
        Layout = layout;
        DeviceName = deviceName;
        Diagnostics = diagnostics;
    }

    /// <summary>The layout, or null when there is at least one error.</summary>
    public LampLayout? Layout { get; }
    public string? DeviceName { get; }
    public IReadOnlyList<LayoutDiagnostic> Diagnostics { get; }
    public bool Success => Layout is not null;
    public IEnumerable<LayoutDiagnostic> Errors => Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error);
    public IEnumerable<LayoutDiagnostic> Warnings => Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning);
}

/// <summary>
/// Reads and validates the Synaesthesia LampArray JSON format (e.g. LampArrayData/ctrl-keyboard.json)
/// and converts it to HID units.
/// </summary>
/// <remarks>
/// Schema (one device object, or an array of them):
/// <code>
/// { "name": str?, "kind": "Keyboard"|0..10, "units": "meters"?, "boundingBox": {x,y,z} (meters, &gt; 0),
///   "lampCount": int?, "minUpdateIntervalMs": number,
///   "lamps": [ { "index": int, "x","y","z": meters, "purposes": "Control, Accent"|int,
///                "redLevels","greenLevels","blueLevels": 0..255, "gainLevels": 1..255,
///                "updateLatencyMs": number, "keys": [ {"code": VK, "name": str?} ]?,
///                "hidUsage": 0..255?  (overrides keys; VLampArray extension),
///                "isProgrammable": bool? (default true) } ] }
/// </code>
/// vendorId / productId / version / supportsVirtualKeys are accepted and ignored: the virtual
/// device always reports its own IDs.
/// </remarks>
public static class LayoutJson
{
    /// <summary>Files larger than this are rejected before parsing.</summary>
    public const long MaxFileBytes = 4 * 1024 * 1024;

    private static readonly JsonDocumentOptions DocOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = false,
        MaxDepth = 16,
    };

    public static LayoutLoadResult LoadFile(string path, int? deviceIndex = null)
    {
        var diags = new List<LayoutDiagnostic>();
        FileInfo info;
        try
        {
            info = new FileInfo(path);
            if (!info.Exists)
            {
                diags.Add(Error("$", $"File not found: {path}"));
                return new LayoutLoadResult(null, null, diags);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            diags.Add(Error("$", $"Invalid path '{path}': {ex.Message}"));
            return new LayoutLoadResult(null, null, diags);
        }

        if (info.Length > MaxFileBytes)
        {
            diags.Add(Error("$", $"File is {info.Length} bytes; the limit is {MaxFileBytes}."));
            return new LayoutLoadResult(null, null, diags);
        }

        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            diags.Add(Error("$", $"Could not read file: {ex.Message}"));
            return new LayoutLoadResult(null, null, diags);
        }

        return Parse(text, deviceIndex);
    }

    public static LayoutLoadResult Parse(string json, int? deviceIndex = null)
    {
        var diags = new List<LayoutDiagnostic>();
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, DocOptions);
        }
        catch (JsonException ex)
        {
            diags.Add(Error("$", $"Malformed JSON (line {ex.LineNumber + 1}, byte {ex.BytePositionInLine + 1}): {ex.Message}"));
            return new LayoutLoadResult(null, null, diags);
        }

        using (doc)
        {
            var root = doc.RootElement;
            JsonElement device;
            string devPath;

            switch (root.ValueKind)
            {
                case JsonValueKind.Array:
                {
                    int count = root.GetArrayLength();
                    if (count == 0)
                    {
                        diags.Add(Error("$", "The array contains no devices."));
                        return new LayoutLoadResult(null, null, diags);
                    }

                    int index = deviceIndex ?? 0;
                    if (index < 0 || index >= count)
                    {
                        diags.Add(Error("$", $"Device index {index} is out of range (the file has {count})."));
                        return new LayoutLoadResult(null, null, diags);
                    }

                    if (count > 1 && deviceIndex is null)
                        diags.Add(Warning("$", $"The file has {count} devices; using index 0."));

                    device = root[index];
                    devPath = $"$[{index}]";
                    break;
                }
                case JsonValueKind.Object:
                    if (deviceIndex is > 0)
                    {
                        diags.Add(Error("$", $"Device index {deviceIndex} requested but the file holds a single device object."));
                        return new LayoutLoadResult(null, null, diags);
                    }
                    device = root;
                    devPath = "$";
                    break;
                default:
                    diags.Add(Error("$", "Expected a device object or an array of device objects."));
                    return new LayoutLoadResult(null, null, diags);
            }

            if (device.ValueKind != JsonValueKind.Object)
            {
                diags.Add(Error(devPath, "Expected a device object."));
                return new LayoutLoadResult(null, null, diags);
            }

            var parser = new DeviceParser(diags);
            var layout = parser.Parse(device, devPath, out string? name);
            bool hasErrors = diags.Any(d => d.Severity == DiagnosticSeverity.Error);
            return new LayoutLoadResult(hasErrors ? null : layout, name, diags);
        }
    }

    internal static LayoutDiagnostic Error(string path, string message) => new(DiagnosticSeverity.Error, path, message);
    internal static LayoutDiagnostic Warning(string path, string message) => new(DiagnosticSeverity.Warning, path, message);

    private sealed class DeviceParser(List<LayoutDiagnostic> diags)
    {
        public LampLayout? Parse(JsonElement dev, string path, out string? name)
        {
            name = dev.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;

            if (dev.TryGetProperty("units", out var units))
            {
                if (units.ValueKind != JsonValueKind.String ||
                    !string.Equals(units.GetString(), "meters", StringComparison.OrdinalIgnoreCase))
                {
                    diags.Add(Error($"{path}.units", "Only \"meters\" is supported."));
                }
            }
            else
            {
                diags.Add(Warning($"{path}.units", "Missing; assuming meters."));
            }

            var kind = ParseKind(dev, path);

            uint bw = 0, bh = 0, bd = 0;
            if (!dev.TryGetProperty("boundingBox", out var box) || box.ValueKind != JsonValueKind.Object)
            {
                diags.Add(Error($"{path}.boundingBox", "Required object {x, y, z} in meters."));
            }
            else
            {
                bw = MetersToMicrometers(box, "x", $"{path}.boundingBox", positive: true) ?? 0;
                bh = MetersToMicrometers(box, "y", $"{path}.boundingBox", positive: true) ?? 0;
                bd = MetersToMicrometers(box, "z", $"{path}.boundingBox", positive: true) ?? 0;
            }

            uint minIntervalUs = MillisToMicros(dev, "minUpdateIntervalMs", path) ?? 0;

            if (!dev.TryGetProperty("lamps", out var lamps) || lamps.ValueKind != JsonValueKind.Array)
            {
                diags.Add(Error($"{path}.lamps", "Required array."));
                return null;
            }

            int lampCount = lamps.GetArrayLength();
            if (lampCount == 0)
            {
                diags.Add(Error($"{path}.lamps", "A layout needs at least one lamp."));
                return null;
            }
            if (lampCount > LampLayout.MaxLamps)
            {
                diags.Add(Error($"{path}.lamps", $"{lampCount} lamps; the limit is {LampLayout.MaxLamps}."));
                return null;
            }

            if (dev.TryGetProperty("lampCount", out var declared))
            {
                if (declared.ValueKind != JsonValueKind.Number || !declared.TryGetInt32(out int dc))
                    diags.Add(Error($"{path}.lampCount", "Must be an integer."));
                else if (dc != lampCount)
                    diags.Add(Error($"{path}.lampCount", $"Says {dc} but the lamps array has {lampCount}."));
            }

            var slots = new LampInfo?[lampCount];
            var bindings = new Dictionary<byte, int>();
            int i = 0;
            foreach (var lamp in lamps.EnumerateArray())
            {
                string lp = $"{path}.lamps[{i}]";
                i++;
                if (lamp.ValueKind != JsonValueKind.Object)
                {
                    diags.Add(Error(lp, "Expected a lamp object."));
                    continue;
                }

                int? index = ParseInt(lamp, "index", lp, 0, lampCount - 1, required: true);
                var info = ParseLamp(lamp, lp, bw, bh, bd, minIntervalUs);
                if (index is not int idx || info is null)
                    continue;

                if (slots[idx] is not null)
                {
                    diags.Add(Error($"{lp}.index", $"Duplicate lamp index {idx}."));
                    continue;
                }
                slots[idx] = info;

                if (info.InputBinding != 0)
                {
                    if (bindings.TryGetValue(info.InputBinding, out int other))
                        diags.Add(Warning(lp, $"HID usage 0x{info.InputBinding:X2} is also bound to lamp {other}."));
                    else
                        bindings[info.InputBinding] = idx;
                }
            }

            if (diags.Any(d => d.Severity == DiagnosticSeverity.Error))
                return null;

            var missing = Enumerable.Range(0, lampCount).Where(k => slots[k] is null).ToList();
            if (missing.Count > 0)
            {
                diags.Add(Error($"{path}.lamps", $"Lamp indices must be 0..{lampCount - 1} with none missing; missing {string.Join(", ", missing.Take(10))}."));
                return null;
            }

            return new LampLayout(kind, bw, bh, bd, minIntervalUs, slots.Select(s => s!).ToArray());
        }

        private LampArrayKind ParseKind(JsonElement dev, string path)
        {
            if (!dev.TryGetProperty("kind", out var k))
            {
                diags.Add(Error($"{path}.kind", "Required (e.g. \"Keyboard\")."));
                return LampArrayKind.Undefined;
            }

            if (k.ValueKind == JsonValueKind.String &&
                Enum.TryParse<LampArrayKind>(k.GetString(), ignoreCase: true, out var named) &&
                Enum.IsDefined(named) && !int.TryParse(k.GetString(), out _))
            {
                return named;
            }

            if (k.ValueKind == JsonValueKind.Number && k.TryGetUInt32(out uint v) && Enum.IsDefined((LampArrayKind)v))
                return (LampArrayKind)v;

            diags.Add(Error($"{path}.kind", $"Unknown kind {k.GetRawText()}. Use one of: {string.Join(", ", Enum.GetNames<LampArrayKind>())}."));
            return LampArrayKind.Undefined;
        }

        private LampInfo? ParseLamp(JsonElement lamp, string lp, uint bw, uint bh, uint bd, uint minIntervalUs)
        {
            int before = diags.Count(d => d.Severity == DiagnosticSeverity.Error);

            uint x = MetersToMicrometers(lamp, "x", lp, positive: false) ?? 0;
            uint y = MetersToMicrometers(lamp, "y", lp, positive: false) ?? 0;
            uint z = MetersToMicrometers(lamp, "z", lp, positive: false) ?? 0;
            CheckInside(x, bw, $"{lp}.x", "width");
            CheckInside(y, bh, $"{lp}.y", "height");
            CheckInside(z, bd, $"{lp}.z", "depth");

            var purposes = ParsePurposes(lamp, lp);
            int r = ParseInt(lamp, "redLevels", lp, 0, 255, required: true) ?? 0;
            int g = ParseInt(lamp, "greenLevels", lp, 0, 255, required: true) ?? 0;
            int b = ParseInt(lamp, "blueLevels", lp, 0, 255, required: true) ?? 0;
            int gain = ParseInt(lamp, "gainLevels", lp, 1, 255, required: true) ?? 1;
            if (r == 0 && g == 0 && b == 0 && lamp.TryGetProperty("redLevels", out _))
                diags.Add(Error(lp, "At least one of redLevels/greenLevels/blueLevels must be greater than 0."));

            uint latency = MillisToMicros(lamp, "updateLatencyMs", lp) ?? 0;
            if (minIntervalUs > 0 && latency > 0 && latency < minIntervalUs)
            {
                // Not an error: HID allows it. Mentioned because it is unusual.
                diags.Add(Warning($"{lp}.updateLatencyMs", "Lower than the array's minUpdateIntervalMs."));
            }

            bool programmable = true;
            if (lamp.TryGetProperty("isProgrammable", out var prog))
            {
                if (prog.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    programmable = prog.GetBoolean();
                else
                    diags.Add(Error($"{lp}.isProgrammable", "Must be true or false."));
            }

            byte binding = ParseBinding(lamp, lp);

            if (diags.Count(d => d.Severity == DiagnosticSeverity.Error) > before)
                return null;

            return new LampInfo(x, y, z, latency, purposes, (byte)r, (byte)g, (byte)b, (byte)gain, programmable, binding);
        }

        private void CheckInside(uint value, uint limit, string path, string dimension)
        {
            if (limit > 0 && value > limit)
                diags.Add(Error(path, $"{value / 1e6:0.######} m is outside the bounding box {dimension} ({limit / 1e6:0.######} m)."));
        }

        private LampPurposes ParsePurposes(JsonElement lamp, string lp)
        {
            if (!lamp.TryGetProperty("purposes", out var p))
            {
                diags.Add(Error($"{lp}.purposes", "Required (e.g. \"Control\" or \"Control, Accent\")."));
                return LampPurposes.Undefined;
            }

            const uint all = 0x3F;
            if (p.ValueKind == JsonValueKind.Number)
            {
                if (p.TryGetUInt32(out uint v) && (v & ~all) == 0)
                    return (LampPurposes)v;
                diags.Add(Error($"{lp}.purposes", $"Numeric purposes must be a combination of 0x01..0x20 flags, got {p.GetRawText()}."));
                return LampPurposes.Undefined;
            }

            if (p.ValueKind != JsonValueKind.String)
            {
                diags.Add(Error($"{lp}.purposes", "Must be a string or a number."));
                return LampPurposes.Undefined;
            }

            var result = LampPurposes.Undefined;
            foreach (var part in p.GetString()!.Split([',', '|'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (Enum.TryParse<LampPurposes>(part, ignoreCase: true, out var flag) && !int.TryParse(part, out _) &&
                    Enum.IsDefined(flag))
                {
                    result |= flag;
                }
                else
                {
                    diags.Add(Error($"{lp}.purposes", $"Unknown purpose \"{part}\". Use: {string.Join(", ", Enum.GetNames<LampPurposes>())}."));
                }
            }
            return result;
        }

        private byte ParseBinding(JsonElement lamp, string lp)
        {
            if (lamp.TryGetProperty("hidUsage", out var hu))
            {
                if (hu.ValueKind == JsonValueKind.Number && hu.TryGetInt32(out int usage) && usage is >= 0 and <= 255)
                    return (byte)usage;
                diags.Add(Error($"{lp}.hidUsage", "Must be an integer 0..255 (HID Keyboard page usage; 0 = none)."));
                return 0;
            }

            if (!lamp.TryGetProperty("keys", out var keys) || keys.ValueKind == JsonValueKind.Null)
                return 0;

            if (keys.ValueKind != JsonValueKind.Array)
            {
                diags.Add(Error($"{lp}.keys", "Must be an array."));
                return 0;
            }

            byte? specific = null, generic = null;
            int k = 0;
            foreach (var key in keys.EnumerateArray())
            {
                string kp = $"{lp}.keys[{k++}]";
                if (key.ValueKind != JsonValueKind.Object || !key.TryGetProperty("code", out var codeEl) ||
                    codeEl.ValueKind != JsonValueKind.Number || !codeEl.TryGetInt32(out int code) || code is < 0 or > 255)
                {
                    diags.Add(Error(kp, "Expected {\"code\": <virtual-key 0..255>}."));
                    continue;
                }

                if (code == 0)
                    continue; // VirtualKey.None

                if (VirtualKeyToHid.TryGetUsage(code, out byte u))
                {
                    if (specific is null)
                        specific = u;
                    else if (specific != u)
                        diags.Add(Warning(kp, $"Lamp maps to several keys; keeping HID usage 0x{specific:X2}, ignoring VK 0x{code:X2}."));
                }
                else if (VirtualKeyToHid.TryGetGenericModifierUsage(code, out byte gu))
                {
                    generic ??= gu;
                }
                else
                {
                    diags.Add(Warning(kp, $"Virtual key 0x{code:X2} has no HID Keyboard page usage; no key binding for it."));
                }
            }

            return specific ?? generic ?? 0;
        }

        private int? ParseInt(JsonElement obj, string prop, string path, int min, int max, bool required)
        {
            if (!obj.TryGetProperty(prop, out var el))
            {
                if (required)
                    diags.Add(Error($"{path}.{prop}", "Required."));
                return null;
            }

            if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out int v))
            {
                diags.Add(Error($"{path}.{prop}", $"Must be an integer, got {el.GetRawText()}."));
                return null;
            }

            if (v < min || v > max)
            {
                diags.Add(Error($"{path}.{prop}", $"{v} is out of range {min}..{max}."));
                return null;
            }

            return v;
        }

        private double? ParseNumber(JsonElement obj, string prop, string path)
        {
            if (!obj.TryGetProperty(prop, out var el))
            {
                diags.Add(Error($"{path}.{prop}", "Required."));
                return null;
            }

            if (el.ValueKind != JsonValueKind.Number || !el.TryGetDouble(out double v) || !double.IsFinite(v))
            {
                diags.Add(Error($"{path}.{prop}", $"Must be a number, got {el.GetRawText()}."));
                return null;
            }

            return v;
        }

        private uint? MetersToMicrometers(JsonElement obj, string prop, string path, bool positive)
        {
            if (ParseNumber(obj, prop, path) is not double m)
                return null;

            double um = Math.Round(m * 1_000_000.0, MidpointRounding.AwayFromZero);
            if (um < 0 || (positive && um <= 0))
            {
                diags.Add(Error($"{path}.{prop}", $"{m.ToString(CultureInfo.InvariantCulture)} m must be {(positive ? "greater than 0" : "0 or more")}."));
                return null;
            }

            if (um > LampLayout.MaxMicrometers)
            {
                diags.Add(Error($"{path}.{prop}", $"{m.ToString(CultureInfo.InvariantCulture)} m is too large."));
                return null;
            }

            return (uint)um;
        }

        private uint? MillisToMicros(JsonElement obj, string prop, string path)
        {
            if (ParseNumber(obj, prop, path) is not double ms)
                return null;

            double us = Math.Round(ms * 1000.0, MidpointRounding.AwayFromZero);
            if (us < 0 || us > int.MaxValue)
            {
                diags.Add(Error($"{path}.{prop}", $"{ms.ToString(CultureInfo.InvariantCulture)} ms is out of range."));
                return null;
            }

            return (uint)us;
        }
    }
}
