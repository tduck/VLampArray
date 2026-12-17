using System.Text.Json.Nodes;
using VLamp.Core;

namespace VLamp.Core.Tests;

/// <summary>Malformed and out-of-range inputs must be rejected with a diagnostic at the right path.</summary>
public class LayoutValidationTests
{
    private static JsonObject Lamp(int index, double x = 0.01, double y = 0.01, double z = 0.001) => new()
    {
        ["index"] = index, ["x"] = x, ["y"] = y, ["z"] = z,
        ["purposes"] = "Control",
        ["redLevels"] = 255, ["greenLevels"] = 255, ["blueLevels"] = 255, ["gainLevels"] = 1,
        ["updateLatencyMs"] = 16,
        ["keys"] = new JsonArray(new JsonObject { ["code"] = 0x41, ["name"] = "A" }),
    };

    private static JsonObject Device(int lamps = 2)
    {
        var arr = new JsonArray();
        for (int i = 0; i < lamps; i++)
        {
            var lamp = Lamp(i, x: 0.01 * (i % 30));
            lamp.Remove("keys");
            arr.Add(lamp);
        }
        return new JsonObject
        {
            ["name"] = "Test",
            ["kind"] = "Keyboard",
            ["units"] = "meters",
            ["boundingBox"] = new JsonObject { ["x"] = 0.4, ["y"] = 0.2, ["z"] = 0.05 },
            ["lampCount"] = lamps,
            ["minUpdateIntervalMs"] = 16,
            ["lamps"] = arr,
        };
    }

    private static LayoutLoadResult Parse(JsonNode node) => LayoutJson.Parse(node.ToJsonString());

    private static void AssertError(LayoutLoadResult result, string pathFragment, string? messageFragment = null)
    {
        Assert.False(result.Success);
        Assert.Null(result.Layout);
        Assert.Contains(result.Errors, d =>
            d.Path.Contains(pathFragment, StringComparison.Ordinal) &&
            (messageFragment is null || d.Message.Contains(messageFragment, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void Minimal_device_is_valid()
    {
        var r = Parse(Device());
        Assert.True(r.Success, string.Join("\n", r.Diagnostics));
        Assert.Empty(r.Diagnostics);
    }

    [Fact]
    public void Single_object_root_is_accepted()
    {
        Assert.True(Parse(Device()).Success);
        Assert.True(Parse(new JsonArray(Device())).Success);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[{\"kind\": \"Keyboard\",}]")]
    [InlineData("not json")]
    public void Malformed_json_is_an_error(string json)
    {
        var r = LayoutJson.Parse(json);
        Assert.False(r.Success);
        Assert.Contains(r.Errors, d => d.Message.StartsWith("Malformed JSON", StringComparison.Ordinal));
    }

    [Fact]
    public void Comments_are_allowed()
    {
        string json = "// hand-edited\n" + Device().ToJsonString();
        Assert.True(LayoutJson.Parse(json).Success);
    }

    [Theory]
    [InlineData("[]", "no devices")]
    [InlineData("42", "Expected a device object")]
    [InlineData("[1]", "Expected a device object")]
    public void Wrong_root_shape_is_an_error(string json, string message)
    {
        var r = LayoutJson.Parse(json);
        Assert.Contains(r.Errors, d => d.Message.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void Multiple_devices_warn_and_use_first()
    {
        var second = Device(3);
        var r = Parse(new JsonArray(Device(2), second));
        Assert.True(r.Success);
        Assert.Equal(2, r.Layout!.Lamps.Count);
        Assert.Contains(r.Warnings, d => d.Message.Contains("2 devices", StringComparison.Ordinal));

        var r2 = LayoutJson.Parse(new JsonArray(Device(2), Device(3)).ToJsonString(), deviceIndex: 1);
        Assert.Equal(3, r2.Layout!.Lamps.Count);
        Assert.Empty(r2.Warnings);

        AssertError(LayoutJson.Parse(new JsonArray(Device()).ToJsonString(), deviceIndex: 5), "$", "out of range");
    }

    [Fact]
    public void Missing_lamps_is_an_error() =>
        AssertError(Parse(Without(Device(), "lamps")), ".lamps", "Required");

    [Fact]
    public void Missing_kind_is_an_error() =>
        AssertError(Parse(Without(Device(), "kind")), ".kind", "Required");

    [Fact]
    public void Missing_bounding_box_is_an_error() =>
        AssertError(Parse(Without(Device(), "boundingBox")), ".boundingBox");

    [Fact]
    public void Missing_units_warns_and_assumes_meters()
    {
        var r = Parse(Without(Device(), "units"));
        Assert.True(r.Success);
        Assert.Contains(r.Warnings, d => d.Path.EndsWith(".units", StringComparison.Ordinal));
    }

    [Fact]
    public void Non_meter_units_are_an_error()
    {
        var d = Device();
        d["units"] = "inches";
        AssertError(Parse(d), ".units");
    }

    [Theory]
    [InlineData("\"Toaster\"")]
    [InlineData("\"5x\"")]
    [InlineData("\"3\"")]
    [InlineData("11")]
    [InlineData("-1")]
    [InlineData("true")]
    public void Unknown_kind_is_an_error(string kindJson)
    {
        var d = Device();
        d["kind"] = JsonNode.Parse(kindJson);
        AssertError(Parse(d), ".kind", "Unknown kind");
    }

    [Theory]
    [InlineData("Mouse", LampArrayKind.Mouse)]
    [InlineData("keyboard", LampArrayKind.Keyboard)]
    [InlineData("10", LampArrayKind.Art)]
    public void Kind_accepts_names_and_numbers(string kind, LampArrayKind expected)
    {
        var d = Device();
        d["kind"] = int.TryParse(kind, out int n) ? JsonValue.Create(n) : JsonValue.Create(kind);
        Assert.Equal(expected, Parse(d).Layout!.Kind);
    }

    [Theory]
    [InlineData("x", 0.0)]
    [InlineData("y", -0.1)]
    [InlineData("z", 0.0)]
    public void Bounding_box_must_be_positive(string axis, double value)
    {
        var d = Device();
        d["boundingBox"]![axis] = value;
        AssertError(Parse(d), $".boundingBox.{axis}", "greater than 0");
    }

    [Fact]
    public void Huge_bounding_box_is_an_error()
    {
        var d = Device();
        d["boundingBox"]!["x"] = 5000.0;
        AssertError(Parse(d), ".boundingBox.x", "too large");
    }

    [Fact]
    public void Zero_lamps_is_an_error()
    {
        var d = Device();
        d["lamps"] = new JsonArray();
        d["lampCount"] = 0;
        AssertError(Parse(d), ".lamps", "at least one");
    }

    [Fact]
    public void Max_lamps_is_accepted_and_one_more_is_rejected()
    {
        var ok = Parse(Device(LampLayout.MaxLamps));
        Assert.True(ok.Success, string.Join("\n", ok.Diagnostics.Take(5)));
        Assert.Equal(LampLayout.MaxLamps, ok.Layout!.Lamps.Count);

        AssertError(Parse(Device(LampLayout.MaxLamps + 1)), ".lamps", "limit");
    }

    [Fact]
    public void Lamp_count_mismatch_is_an_error()
    {
        var d = Device(3);
        d["lampCount"] = 4;
        AssertError(Parse(d), ".lampCount", "lamps array has 3");
    }

    [Fact]
    public void Lamp_count_is_optional() => Assert.True(Parse(Without(Device(), "lampCount")).Success);

    [Theory]
    [InlineData("x", 0.41, "width")]
    [InlineData("y", 0.2001, "height")]
    [InlineData("z", 0.06, "depth")]
    public void Lamp_outside_bounding_box_is_an_error(string axis, double value, string dimension)
    {
        var d = Device();
        d["lamps"]![1]![axis] = value;
        AssertError(Parse(d), $"lamps[1].{axis}", dimension);
    }

    [Fact]
    public void Lamp_on_bounding_box_edge_is_inside()
    {
        var d = Device();
        d["lamps"]![1]!["x"] = 0.4;
        d["lamps"]![1]!["y"] = 0.2;
        d["lamps"]![1]!["z"] = 0.05;
        Assert.True(Parse(d).Success);
    }

    [Fact]
    public void Negative_position_is_an_error()
    {
        var d = Device();
        d["lamps"]![0]!["x"] = -0.001;
        AssertError(Parse(d), "lamps[0].x", "0 or more");
    }

    [Fact]
    public void Non_numeric_position_is_an_error()
    {
        var d = Device();
        d["lamps"]![0]!["y"] = "0.1";
        AssertError(Parse(d), "lamps[0].y", "must be a number");
    }

    [Fact]
    public void Duplicate_index_is_an_error()
    {
        var d = Device(3);
        d["lamps"]![2]!["index"] = 1;
        AssertError(Parse(d), "lamps[2].index", "Duplicate");
    }

    [Fact]
    public void Index_out_of_range_is_an_error()
    {
        var d = Device(3);
        d["lamps"]![2]!["index"] = 3;
        AssertError(Parse(d), "lamps[2].index", "out of range");
    }

    [Fact]
    public void Lamps_are_ordered_by_index_not_array_position()
    {
        var d = Device(2);
        d["lamps"]![0]!["index"] = 1;
        d["lamps"]![0]!["x"] = 0.3;
        d["lamps"]![1]!["index"] = 0;
        d["lamps"]![1]!["x"] = 0.1;
        var lamps = Parse(d).Layout!.Lamps;
        Assert.Equal(100_000u, lamps[0].XUm);
        Assert.Equal(300_000u, lamps[1].XUm);
    }

    [Theory]
    [InlineData("redLevels", 256)]
    [InlineData("greenLevels", -1)]
    [InlineData("gainLevels", 0)]
    [InlineData("gainLevels", 300)]
    public void Levels_out_of_range_are_errors(string field, int value)
    {
        var d = Device();
        d["lamps"]![0]![field] = value;
        AssertError(Parse(d), $"lamps[0].{field}", "out of range");
    }

    [Fact]
    public void Lamp_without_color_channels_is_an_error()
    {
        var d = Device();
        d["lamps"]![0]!["redLevels"] = 0;
        d["lamps"]![0]!["greenLevels"] = 0;
        d["lamps"]![0]!["blueLevels"] = 0;
        AssertError(Parse(d), "lamps[0]", "greater than 0");
    }

    [Theory]
    [InlineData("index")]
    [InlineData("x")]
    [InlineData("purposes")]
    [InlineData("redLevels")]
    [InlineData("gainLevels")]
    [InlineData("updateLatencyMs")]
    public void Required_lamp_fields(string field)
    {
        var d = Device();
        ((JsonObject)d["lamps"]![0]!).Remove(field);
        AssertError(Parse(d), $"lamps[0].{field}", "Required");
    }

    [Theory]
    [InlineData("Control, Accent", LampPurposes.Control | LampPurposes.Accent)]
    [InlineData("Status|Branding", LampPurposes.Status | LampPurposes.Branding)]
    [InlineData("undefined", LampPurposes.Undefined)]
    [InlineData("Illumination", LampPurposes.Illumination)]
    public void Purposes_parse(string purposes, LampPurposes expected)
    {
        var d = Device();
        d["lamps"]![0]!["purposes"] = purposes;
        Assert.Equal(expected, Parse(d).Layout!.Lamps[0].Purposes);
    }

    [Fact]
    public void Numeric_purposes_parse()
    {
        var d = Device();
        d["lamps"]![0]!["purposes"] = 0x21;
        Assert.Equal(LampPurposes.Control | LampPurposes.Presentation, Parse(d).Layout!.Lamps[0].Purposes);
    }

    [Theory]
    [InlineData("\"Glow\"")]
    [InlineData("\"Control, 7\"")]
    [InlineData("64")]
    [InlineData("[]")]
    public void Unknown_purposes_are_errors(string json)
    {
        var d = Device();
        d["lamps"]![0]!["purposes"] = JsonNode.Parse(json);
        AssertError(Parse(d), "lamps[0].purposes");
    }

    [Fact]
    public void Generic_modifier_used_alone_maps_to_left_side()
    {
        var d = Device();
        d["lamps"]![0]!["keys"] = new JsonArray(new JsonObject { ["code"] = 0x10 });
        Assert.Equal(0xE1, Parse(d).Layout!.Lamps[0].InputBinding);
    }

    [Fact]
    public void Specific_key_wins_over_generic_regardless_of_order()
    {
        var d = Device();
        d["lamps"]![0]!["keys"] = new JsonArray(new JsonObject { ["code"] = 0xA1 }, new JsonObject { ["code"] = 0x10 });
        Assert.Equal(0xE5, Parse(d).Layout!.Lamps[0].InputBinding);
    }

    [Fact]
    public void Oem_keys_map_when_present()
    {
        var d = Device();
        d["lamps"]![0]!["keys"] = new JsonArray(new JsonObject { ["code"] = 0xC0 }); // ` ~
        Assert.Equal(0x35, Parse(d).Layout!.Lamps[0].InputBinding);
    }

    [Fact]
    public void Unknown_virtual_key_warns_and_leaves_lamp_unbound()
    {
        var d = Device();
        d["lamps"]![0]!["keys"] = new JsonArray(new JsonObject { ["code"] = 0xAD }); // VK_VOLUME_MUTE (consumer page)
        var r = Parse(d);
        Assert.True(r.Success);
        Assert.Equal(0, r.Layout!.Lamps[0].InputBinding);
        Assert.Contains(r.Warnings, w => w.Path.Contains("keys[0]", StringComparison.Ordinal));
    }

    [Fact]
    public void Several_distinct_keys_warn_and_keep_the_first()
    {
        var d = Device();
        d["lamps"]![0]!["keys"] = new JsonArray(new JsonObject { ["code"] = 0x41 }, new JsonObject { ["code"] = 0x42 });
        var r = Parse(d);
        Assert.Equal(0x04, r.Layout!.Lamps[0].InputBinding);
        Assert.Contains(r.Warnings, w => w.Path.Contains("keys[1]", StringComparison.Ordinal));
    }

    [Fact]
    public void Duplicate_binding_across_lamps_warns()
    {
        var d = Device();
        d["lamps"]![0]!["keys"] = new JsonArray(new JsonObject { ["code"] = 0x41 });
        d["lamps"]![1]!["keys"] = new JsonArray(new JsonObject { ["code"] = 0x41 });
        var r = Parse(d);
        Assert.True(r.Success);
        Assert.Contains(r.Warnings, w => w.Message.Contains("also bound to lamp 0", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("{\"name\": \"A\"}")]
    [InlineData("{\"code\": 300}")]
    [InlineData("{\"code\": \"A\"}")]
    [InlineData("65")]
    public void Malformed_key_entries_are_errors(string keyJson)
    {
        var d = Device();
        d["lamps"]![0]!["keys"] = new JsonArray(JsonNode.Parse(keyJson));
        AssertError(Parse(d), "lamps[0].keys[0]");
    }

    [Fact]
    public void Hid_usage_overrides_keys()
    {
        var d = Device();
        d["lamps"]![0]!["keys"] = new JsonArray(new JsonObject { ["code"] = 0x41 });
        d["lamps"]![0]!["hidUsage"] = 0x2D;
        Assert.Equal(0x2D, Parse(d).Layout!.Lamps[0].InputBinding);
    }

    [Theory]
    [InlineData(256)]
    [InlineData(-1)]
    public void Hid_usage_out_of_range_is_an_error(int usage)
    {
        var d = Device();
        d["lamps"]![0]!["hidUsage"] = usage;
        AssertError(Parse(d), "lamps[0].hidUsage");
    }

    [Fact]
    public void Is_programmable_defaults_true_and_can_be_cleared()
    {
        var d = Device();
        d["lamps"]![1]!["isProgrammable"] = false;
        var lamps = Parse(d).Layout!.Lamps;
        Assert.True(lamps[0].IsProgrammable);
        Assert.False(lamps[1].IsProgrammable);
    }

    [Fact]
    public void Diagnostics_report_every_problem_not_just_the_first()
    {
        var d = Device(3);
        d["lamps"]![0]!["x"] = 9.0;
        d["lamps"]![2]!["redLevels"] = 999;
        var r = Parse(d);
        Assert.True(r.Errors.Count() >= 2);
    }

    [Fact]
    public void Missing_file_is_an_error()
    {
        var r = LayoutJson.LoadFile(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"));
        Assert.Contains(r.Errors, e => e.Message.StartsWith("File not found", StringComparison.Ordinal));
    }

    [Fact]
    public void Oversized_file_is_rejected_before_parsing()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            using (var f = File.Create(path))
                f.SetLength(LayoutJson.MaxFileBytes + 1);
            var r = LayoutJson.LoadFile(path);
            Assert.Contains(r.Errors, e => e.Message.Contains("limit", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static JsonObject Without(JsonObject obj, string property)
    {
        obj.Remove(property);
        return obj;
    }
}
