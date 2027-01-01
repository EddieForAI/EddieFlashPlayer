using System;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MpvNet;

public record PlayerRelease(string Tag, Version Version, string Notes, long Size, string Digest)
{
    public const string Repo = "EddieForAI/EddieFlashPlayer";
    public string Url => $"https://github.com/{Repo}/releases/download/{Tag}/EddieFlashPlayer-{Tag}-win-x64.zip";

    public static PlayerRelease? Parse(string json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
        string tag = root.GetProperty("tag_name").GetString()!;
        var m = Regex.Match(tag, @"\Av([0-9]+\.[0-9]+\.[0-9]+)(?:-R([0-9]+))?\z");
        if (!m.Success) throw new FormatException(tag);
        var version = Version.Parse(m.Groups[1].Value + "." + (m.Groups[2].Success ? m.Groups[2].Value : "0"));
        if (version <= current) return null;
        var asset = root.GetProperty("assets").EnumerateArray().Single(a =>
            a.GetProperty("name").GetString() == $"EddieFlashPlayer-{tag}-win-x64.zip");
        string hash = asset.GetProperty("digest").GetString() ?? "";
        long size = asset.GetProperty("size").GetInt64();
        if (!Regex.IsMatch(hash, @"\Asha256:[0-9a-fA-F]{64}\z") || size is <= 0 or > 268435456)
            throw new FormatException("GitHub ZIP / SHA-256");
        string body = root.GetProperty("body").GetString() ?? "";
        string notes = Regex.Replace(body, @"(?m)^#+ +|\*\*|\x60", "").Replace("\r", "");
        notes = Regex.Replace(notes, @"\[([^\]\n]+)\]\([^)\n]+\)", "$1");
        return new(tag, version, notes.Trim(), size, hash[7..].ToUpperInvariant());
    }
}
