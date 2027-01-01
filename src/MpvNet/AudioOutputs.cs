using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace MpvNet;

public record AudioRoute(string Id, string Name, bool Bitstream, int Rate)
{
    public static readonly int[] Rates = [0, 32000, 44100, 48000, 88200, 96000, 176400, 192000];

    public static bool ValidId(string? id) => id != null && id.StartsWith("wasapi/", StringComparison.Ordinal)
        && Guid.TryParseExact(id[7..], "B", out Guid guid);

    public static bool SupportsBitstream(string codec) => codec is "ac3" or "eac3" or "dts" or "truehd";

    public bool Accepts(string format, int channels, int rate) =>
        Bitstream ? format.StartsWith("spdif-", StringComparison.Ordinal) :
        format.Length > 0 && !format.StartsWith("spdif-", StringComparison.Ordinal) &&
        channels == 2 && (Rate == 0 || Rate == rate);

    public static Dictionary<string,string> Devices(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var result = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var device in doc.RootElement.EnumerateArray())
        {
            string id = device.GetProperty("name").GetString()!;
            if (ValidId(id)) result[id] = device.GetProperty("description").GetString() ?? id;
        }
        return result;
    }
}

public record AudioOutputs(bool Enabled, AudioRoute[] Routes)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => Routes != null && (!Enabled || Routes.Length >= 2)
        && Routes.All(r => r != null && AudioRoute.ValidId(r.Id) && AudioRoute.Rates.Contains(r.Rate))
        && Routes.Select(r => r.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == Routes.Length;
}
