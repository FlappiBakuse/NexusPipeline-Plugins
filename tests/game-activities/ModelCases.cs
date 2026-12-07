using NexusPipeline.Extensions.GameActivities;

internal static class ModelCases
{
    internal static async Task SourceFieldsAsync(Func<string, Func<Task>, Task> run, string fixtures)
    {
        using var expected = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "expected-time-values.json")));
        foreach (var source in ActivitySources.All)
            await run("source-fields/" + source.File, () => Check.Sync(() =>
            {
                var parsed = SraFeed.Parse(source, File.ReadAllBytes(Path.Combine(fixtures, source.File + ".json")));
                Check.That(parsed.Content.FeedId == source.Id);
                var points = new[] { parsed.Content.Overview.Start, parsed.Content.Overview.End }
                    .Concat(parsed.Content.Events.SelectMany(item => new[] { item.Start, item.PlayEnd })).Where(item => item is not null).ToArray();
                var values = expected.RootElement.GetProperty(source.File).EnumerateArray().ToArray();
                Check.That(points.Length == values.Length);
                for (var index = 0; index < points.Length; index++)
                {
                    Check.That(points[index]!.RawValue == values[index].GetProperty("raw").GetString());
                    Check.That(points[index]!.InstantUtc == DateTimeOffset.Parse(values[index].GetProperty("utc").GetString()!, System.Globalization.CultureInfo.InvariantCulture));
                }
                Check.That(source.Endpoint.AbsolutePath.EndsWith(source.File + ".json", StringComparison.Ordinal));
                if (source.File == "nte-en-US") Check.That(source.Locale == "en-US" && source.ProgressionId == "global");
                if (source.File == "end") Check.That(parsed.Content.Events.Any(item => item.Kind is not null));
            }));
    }

}
