using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NexusPipeline.Extensions.GameActivities;

internal static class DebugFixtureCases
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        foreach (var (mode, count) in new[] { ("light", 3), ("heavy", 8) })
            await run("debug-fixtures/" + mode, () => Check.Sync(() => Validate(mode, count)));
    }

    private static void Validate(string mode, int count)
    {
        const string folder = "plugins/managed/game-activities/debug-fixtures";
        using var fixture = JsonDocument.Parse(File.ReadAllBytes($"{folder}/{mode}.json"));
        var entries = fixture.RootElement.GetProperty("documents").EnumerateArray().ToDictionary(
            item => item.GetProperty("name").GetString()!, item => item.GetProperty("content"));
        var settings = Read<ActivitySettings>(entries["settings"]).Validate();
        var selected = ActivitySources.Selected(settings);
        Check.That(selected.Length == count && entries.Count == count + 2);
        var coverIds = new HashSet<string>();
        foreach (var source in selected)
        {
            var cache = Read<ActivityCache>(entries[source.DocumentName]).Validate(source);
            var content = cache.Content!;
            var upstream = new
            {
                versionName = content.Overview.Title, version = content.Overview.Number,
                startTime = content.Overview.Start?.RawValue, endTime = content.Overview.End?.RawValue,
                cover = content.Overview.CoverUrl, activities = content.Events.Select(item => new
                {
                    name = item.Title, description = item.Summary, kind = item.Kind, cover = item.CoverUrl,
                    startTime = item.Start?.RawValue, endTime = item.PlayEnd?.RawValue
                })
            };
            var parsed = SraFeed.Parse(source, ActivityJson.Bytes(upstream));
            Check.That(parsed.Diagnostics.Length == 0 && parsed.Content.SnapshotId == content.SnapshotId);
            foreach (var url in content.Events.Select(item => item.CoverUrl).Prepend(content.Overview.CoverUrl))
                coverIds.Add(ActivityCovers.Identity(url)!);
        }
        var assets = fixture.RootElement.GetProperty("images").EnumerateArray().ToDictionary(
            image => image.GetProperty("assetId").GetString()!, image => LoadImage(folder, image));
        var covers = entries["cover-cache"].GetProperty("entries").EnumerateArray().ToArray();
        Check.That(covers.Length == assets.Count && coverIds.SetEquals(covers.Select(cover => cover.GetProperty("coverId").GetString()!)));
        foreach (var cover in covers)
            Check.That(assets[cover.GetProperty("imageId").GetString()!] == cover.GetProperty("sizeBytes").GetInt32());
    }

    private static T Read<T>(JsonElement content) => ActivityJson.Read<T>(Encoding.UTF8.GetBytes(content.GetRawText()));

    private static int LoadImage(string folder, JsonElement image)
    {
        var bytes = File.ReadAllBytes(Path.Combine(folder, image.GetProperty("file").GetString()!));
        Check.That(ActivityCovers.MediaType(bytes, image.GetProperty("contentType").GetString()!) == "image/png");
        Check.That(Convert.ToHexStringLower(SHA256.HashData(bytes)) == image.GetProperty("assetId").GetString());
        Check.That(bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8) && bytes.AsSpan(37, 4).SequenceEqual("IDAT"u8));
        var width = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4));
        var length = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(33, 4));
        using var stream = new ZLibStream(new MemoryStream(bytes, 41, length), CompressionMode.Decompress);
        using var pixels = new MemoryStream();
        stream.CopyTo(pixels);
        Check.That(width == 24 && height == 12 && pixels.Length == height * (width * 3 + 1));
        return bytes.Length;
    }
}
