using System.Globalization;
using System.Text.Json.Serialization;

namespace NexusPipeline.Extensions.GameCheckIn;

internal sealed record CheckInSchedule
{
    [JsonRequired] public string Id { get; init; } = "";
    [JsonRequired] public int[] Days { get; init; } = [];
    [JsonRequired] public bool Enabled { get; init; }
    [JsonRequired] public string Time { get; init; } = "";
    internal int LocalMinute => TimeOnly.ParseExact(Time, "HH:mm", CultureInfo.InvariantCulture).Hour * 60 +
        TimeOnly.ParseExact(Time, "HH:mm", CultureInfo.InvariantCulture).Minute;
    internal CheckInSchedule Validate()
    {
        if (!Guid.TryParse(Id, out var id) || id == Guid.Empty || Days is null || Days.Length is < 1 or > 7 ||
            Days.Distinct().Count() != Days.Length || Days.Any(day => day is < 0 or > 6) ||
            Time is null || Time.Length != 5 || !TimeOnly.TryParseExact(Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new CheckInFailure("checkin_schedule_invalid");
        return this with { Id = id.ToString("D"), Days = Days.Order().ToArray() };
    }
}
internal sealed record CheckInNotification
{
    [JsonRequired] public bool Enabled { get; init; }
    [JsonRequired] public string[] NotificationTaskIds { get; init; } = [];
    internal CheckInNotification Validate()
    {
        if (NotificationTaskIds is null || NotificationTaskIds.Length > 99 || NotificationTaskIds.Any(id => !Guid.TryParseExact(id, "D", out var parsed) || parsed == Guid.Empty || parsed.ToString("D") != id) ||
            NotificationTaskIds.Distinct(StringComparer.Ordinal).Count() != NotificationTaskIds.Length)
            throw new CheckInFailure("checkin_notification_invalid");
        return this with { NotificationTaskIds = NotificationTaskIds.ToArray() };
    }
}
internal sealed record CheckInTask
{
    [JsonRequired] public Guid Id { get; init; }
    [JsonRequired] public long Revision { get; init; }
    [JsonRequired] public string Name { get; init; } = "";
    [JsonRequired] public string Remark { get; init; } = "";
    [JsonRequired] public bool Enabled { get; init; }
    [JsonRequired] public Dictionary<string, string[]> Games { get; init; } = new(StringComparer.Ordinal);
    [JsonRequired] public CheckInSchedule[] Schedules { get; init; } = [];
    [JsonRequired] public CheckInNotification Notification { get; init; } = new();
    [JsonRequired] public CheckInProtocolIdentity Protocol { get; init; } = CheckInProtocolIdentity.Create();
    internal CheckInTask Validate()
    {
        if (Id == Guid.Empty || Revision is < 1 or > 9007199254740991 || string.IsNullOrWhiteSpace(Name) || Name.Trim().Length > 100 || Name.Any(char.IsControl) ||
            Remark is null || System.Text.Encoding.UTF8.GetByteCount(Remark) > 512 || Games is null || Games.Count > 6 || Enabled && Games.Count == 0 || Schedules is null || Schedules.Length > 30 ||
            Schedules.Any(schedule => schedule is null) || Schedules.Select(schedule => schedule.Id).Distinct(StringComparer.Ordinal).Count() != Schedules.Length || Notification is null)
            throw new CheckInFailure("checkin_task_invalid");
        if (Protocol is null) throw new CheckInFailure("checkin_protocol_identity_invalid");
        Protocol.Validate();
        var schedules = Schedules.Select(schedule => schedule.Validate()).ToArray();
        if (schedules.Select(schedule => schedule.Id).Distinct(StringComparer.Ordinal).Count() != schedules.Length)
            throw new CheckInFailure("checkin_schedule_duplicate");
        var games = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var (platform, selected) in Games)
        {
            var known = CheckInCatalog.Platform(platform);
            if (selected is null || selected.Length == 0 || selected.Length > known.Games.Length ||
                selected.Distinct(StringComparer.Ordinal).Count() != selected.Length) throw new CheckInFailure("checkin_games_invalid");
            foreach (var game in selected) CheckInCatalog.Game(platform, game);
            games.Add(platform, known.Games.Where(game => selected.Contains(game.Code, StringComparer.Ordinal)).Select(game => game.Code).ToArray());
        }
        return this with { Name = Name.Trim(), Games = games, Schedules = schedules,
            Notification = Notification.Validate() };
    }
}

internal sealed record CheckInTaskStore
{
    [JsonRequired] public int FormatVersion { get; init; } = 1;
    [JsonRequired] public CheckInTask[] Tasks { get; init; } = [];
    internal CheckInTaskStore Validate()
    {
        if (FormatVersion != 1 || Tasks is null || Tasks.Length > 4096 || Tasks.Any(task => task is null) || Tasks.Select(task => task.Id).Distinct().Count() != Tasks.Length)
            throw new CheckInFailure("checkin_store_unsupported");
        var validated = Tasks.Select(task => task.Validate()).ToArray();
        if (validated.Sum(task => task.Schedules.Length) > 4096) throw new CheckInFailure("checkin_plan_limit");
        if (validated.Select(task => task.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != validated.Length)
            throw new CheckInFailure("checkin_task_name_duplicate");
        return this with { Tasks = validated };
    }
}
internal sealed record CheckInProtocolIdentity
{
    [JsonRequired] public Guid CnDeviceId { get; init; }
    [JsonRequired] public Guid KuroDeviceId { get; init; }
    [JsonRequired] public Guid KuroDistinctId { get; init; }
    internal static CheckInProtocolIdentity Create() => new() { CnDeviceId = Guid.NewGuid(), KuroDeviceId = Guid.NewGuid(), KuroDistinctId = Guid.NewGuid() };
    internal void Validate()
    {
        if (CnDeviceId == Guid.Empty || KuroDeviceId == Guid.Empty || KuroDistinctId == Guid.Empty)
            throw new CheckInFailure("checkin_protocol_identity_invalid");
    }
}

internal sealed record CheckInGame(string Code, string Name, string? ExternalGameId);
internal sealed record CheckInPlatform(string Id, string Name, CheckInGame[] Games);
internal static class CheckInCatalog
{
    internal static readonly CheckInPlatform[] Platforms = [
        new("cn", "米游社", [new("gi", "原神", "hk4e_cn"), new("hsr", "崩坏：星穹铁道", "hkrpg_cn"),
            new("zzz", "绝区零", "nap_cn"), new("bh3", "崩坏3", "bh3_cn")]),
        new("os", "HoYoLAB", [new("gi", "Genshin Impact", "hk4e_global"), new("hsr", "Honkai: Star Rail", "hkrpg_global"),
            new("zzz", "Zenless Zone Zero", "nap_global"), new("bh3", "Honkai Impact 3rd", "bh3_global")]),
        new("skland", "森空岛", [new("ak", "明日方舟", "1"), new("endfield", "明日方舟：终末地", "3")]),
        new("skport", "SKPORT", [new("endfield", "Arknights: Endfield", "3")]),
        new("kuro", "库街区", [new("ww", "鸣潮", "3"), new("pgr", "战双帕弥什", "2")]),
        new("tajiduo", "塔吉多", [new("nte", "异环", "1289")])
    ];
    internal static CheckInPlatform Platform(string id) => Platforms.SingleOrDefault(platform => platform.Id == id)
        ?? throw new CheckInFailure("checkin_platform_unknown");
    internal static CheckInGame Game(string platform, string code) => Platform(platform).Games.SingleOrDefault(game => game.Code == code)
        ?? throw new CheckInFailure("checkin_game_unknown");
}

internal sealed class CheckInFailure(string code) : Exception(code)
{
    internal string Code { get; } = code;
}
