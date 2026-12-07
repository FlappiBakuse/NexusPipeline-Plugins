using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Text.Json;
using System.Text;

namespace NexusPipeline.Extensions.GameCheckIn;

internal sealed record CheckInSchedule
{
    [JsonRequired] public string Id { get; init; } = "";
    [JsonRequired] public int[] Days { get; init; } = [];
    [JsonRequired] public bool Enabled { get; init; }
    [JsonRequired] public string Time { get; init; } = "";
    internal int LocalMinute => (int)TimeOnly.ParseExact(Time, "HH:mm", CultureInfo.InvariantCulture).ToTimeSpan().TotalMinutes;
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
        if (Protocol is null) throw new CheckInFailure("checkin_task_invalid");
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

internal sealed record CheckInProjectedPlan(Guid PlanId, Guid BusinessTaskId, string ScheduleId, long TaskRevision, bool IsEnabled,
    string TimeZoneId, int[] Weekdays, int LocalMinute, int TimeoutSeconds, string[] NotificationTaskIds);
internal static class CheckInPlans
{
    internal static CheckInProjectedPlan[] Project(CheckInTaskStore store, string timeZoneId)
    {
        _ = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        return store.Tasks.SelectMany(task => task.Schedules.Select(schedule => new CheckInProjectedPlan(
            Identity(task.Id, schedule.Id), task.Id, schedule.Id, task.Revision, task.Enabled && schedule.Enabled, timeZoneId,
            schedule.Days.ToArray(), schedule.LocalMinute, 1800, task.Notification.Enabled ? task.Notification.NotificationTaskIds.ToArray() : []))).ToArray();
    }
    internal static Guid Identity(Guid taskId, string scheduleId)
    {
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes("nexus.game-checkin.plan/1\n" + taskId.ToString("D") + "\n" + Guid.Parse(scheduleId).ToString("D")), digest);
        digest[6] = (byte)((digest[6] & 15) | 128); digest[8] = (byte)((digest[8] & 63) | 128);
        return new Guid(digest[..16], bigEndian: true);
    }
    internal static CheckInTask Resolve(CheckInTaskStore store, Guid planId, long expectedTaskRevision)
    {
        var matches = store.Tasks.Where(task => task.Schedules.Any(schedule => Identity(task.Id, schedule.Id) == planId)).ToArray();
        if (matches.Length != 1 || matches[0].Revision != expectedTaskRevision) throw new CheckInFailure("checkin_plan_stale");
        return matches[0];
    }
}
internal static class CheckInEdits
{
    internal static CheckInTaskStore Save(CheckInTaskStore current, CheckInTask proposed)
    {
        var existing = current.Tasks.SingleOrDefault(task => task.Id == proposed.Id);
        var saved = proposed with { Revision = checked((existing?.Revision ?? 0) + 1), Protocol = existing?.Protocol ?? proposed.Protocol };
        var validated = saved.Validate();
        var others = current.Tasks.Where(task => task.Id != saved.Id).ToArray();
        if (others.Length >= 4096 || others.Sum(task => task.Schedules.Length) + saved.Schedules.Length > 4096)
            throw new CheckInFailure("checkin_plan_limit");
        if (others.Any(task => StringComparer.OrdinalIgnoreCase.Equals(task.Name, validated.Name)))
            throw new CheckInFailure("checkin_task_name_duplicate");
        return current with { Tasks = existing is null ? [.. current.Tasks, validated]
            : current.Tasks.Select(task => task.Id == validated.Id ? validated : task).ToArray() };
    }
    internal static CheckInTaskStore Delete(CheckInTaskStore current, Guid taskId)
    {
        if (!current.Tasks.Any(task => task.Id == taskId)) throw new CheckInFailure("checkin_task_not_found");
        return current with { Tasks = current.Tasks.Where(task => task.Id != taskId).ToArray() };
    }
    internal static CheckInTaskStore Reorder(CheckInTaskStore current, Guid[] taskIds)
    {
        if (taskIds.Length != current.Tasks.Length || taskIds.Distinct().Count() != taskIds.Length || taskIds.Except(current.Tasks.Select(task => task.Id)).Any())
            throw new CheckInFailure("checkin_task_order_invalid");
        var byId = current.Tasks.ToDictionary(task => task.Id);
        return current with { Tasks = taskIds.Select(id => byId[id]).ToArray() };
    }
}

internal sealed record CheckInRole(string RoleId, string ServerId, string UserId);
internal static class CheckInRoles
{
    internal static CheckInRole[] Hoyo(JsonElement root)
    {
        var list = CheckInJson.Property(CheckInJson.Property(root, "data", JsonValueKind.Object), "list", JsonValueKind.Array);
        if (list.GetArrayLength() > 256) throw new CheckInFailure("checkin_roles_too_many");
        var roles = Distinct(list.EnumerateArray().Select(item => new CheckInRole(CheckInJson.Id(item, "game_uid", 32),
            CheckInJson.Id(item, "region", limit: 128), CheckInJson.Id(item, "game_uid", 32))));
        if (roles.Any(role => !role.RoleId.All(char.IsAsciiDigit))) throw new CheckInFailure("checkin_role_identity_invalid");
        return roles;
    }
    internal static CheckInRole[] Kuro(JsonElement root, string gameId)
    {
        var list = CheckInJson.Property(root, "data", JsonValueKind.Array);
        if (list.GetArrayLength() > 256) throw new CheckInFailure("checkin_roles_too_many");
        return Distinct(list.EnumerateArray().Where(item => !item.TryGetProperty("gameId", out _) || CheckInJson.Id(item, "gameId", limit: 128) == gameId)
            .Select(item => new CheckInRole(CheckInJson.Id(item, "roleId", limit: 128), CheckInJson.Id(item, "serverId", limit: 128), CheckInJson.Id(item, "userId", limit: 128))));
    }
    internal static string Tajiduo(JsonElement root, string? selected)
    {
        var list = CheckInJson.Property(CheckInJson.Property(root, "data", JsonValueKind.Object), "roles", JsonValueKind.Array);
        if (list.GetArrayLength() > 256) throw new CheckInFailure("checkin_roles_too_many");
        var ids = list.EnumerateArray().Select(item => CheckInJson.Id(item, "roleId", 40)).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Any(id => !TajiduoCredential.Numeric(id))) throw new CheckInFailure("checkin_role_identity_invalid");
        if (ids.Length == 0 || selected is not null && !ids.Contains(selected)) throw new CheckInFailure("no_role");
        if (selected is null && ids.Length != 1) throw new CheckInFailure("role_selection_required");
        return selected ?? ids[0];
    }
    internal static CheckInRole[] Passport(JsonElement root, bool endfield)
    {
        var list = CheckInJson.Property(CheckInJson.Property(root, "data", JsonValueKind.Object), "list", JsonValueKind.Array);
        if (list.GetArrayLength() > 64) throw new CheckInFailure("checkin_roles_too_many");
        var result = new List<CheckInRole>(); var expected = endfield ? "endfield" : "arknights";
        foreach (var game in list.EnumerateArray())
        {
            var appCode = CheckInJson.Property(game, "appCode", JsonValueKind.String).GetString();
            if (appCode != expected && appCode != (endfield ? "3" : "1")) continue;
            var bindings = CheckInJson.Property(game, "bindingList", JsonValueKind.Array);
            if (bindings.GetArrayLength() > 256) throw new CheckInFailure("checkin_roles_too_many");
            foreach (var binding in bindings.EnumerateArray())
            {
                var uid = CheckInJson.Id(binding, "uid", limit: 128);
                if (!endfield) { result.Add(new(uid, CheckInJson.Id(binding, "channelMasterId", limit: 128), uid)); continue; }
                if (binding.TryGetProperty("roles", out var roles))
                {
                    if (roles.ValueKind != JsonValueKind.Array || roles.GetArrayLength() > 256) throw new CheckInFailure("checkin_response_shape_unknown");
                    foreach (var role in roles.EnumerateArray()) result.Add(new(CheckInJson.Id(role, "roleId", limit: 128), CheckInJson.Id(role, "serverId", limit: 128), uid));
                }
                else if (binding.TryGetProperty("defaultRole", out var role) && role.ValueKind == JsonValueKind.Object)
                    result.Add(new(CheckInJson.Id(role, "roleId", limit: 128), CheckInJson.Id(role, "serverId", limit: 128), uid));
                else throw new CheckInFailure("checkin_response_shape_unknown");
            }
        }
        return Distinct(result);
    }
    private static CheckInRole[] Distinct(IEnumerable<CheckInRole> roles)
    {
        var values = roles.Distinct().ToArray();
        if (values.Length > 256 || values.GroupBy(role => (role.RoleId, role.ServerId)).Any(group => group.Select(role => role.UserId).Distinct().Count() > 1))
            throw new CheckInFailure("checkin_role_identity_ambiguous");
        return values;
    }
}

internal sealed record CheckInGameResult([property: JsonRequired] string Platform, [property: JsonRequired] string GameCode,
    [property: JsonRequired] string Code, [property: JsonRequired] string Message, [property: JsonRequired] bool Success,
    [property: JsonRequired] string EffectState);
internal sealed record CheckInRun([property: JsonRequired] string Id, [property: JsonRequired] string Trigger,
    [property: JsonRequired] string Status, [property: JsonRequired] DateTimeOffset StartedAt, [property: JsonRequired] DateTimeOffset? CompletedAt,
    [property: JsonRequired] CheckInGameResult[] Results, [property: JsonRequired] string AttemptId, [property: JsonRequired] long TaskRevision);
internal static class CheckInResults
{
    internal static CheckInGameResult Result(string platform, string game, string code, bool success, string effectState) =>
        new(platform, game, code, code switch {
            "success" => "签到状态已确认", "already" => "今日已签到", "no_role" => "当前账号没有可签到角色",
            "role_selection_required" => "多个角色需要明确选择", "success_unconfirmed" or "effect_unknown" => "提交结果未知，不能自动重复",
            "captcha_required" or "challenge_incomplete" => "需要在官方页面人工验证", "invalid_cookie" or "credential_expired" => "凭据失效，请重新登录",
            "transport_error" => "官方请求失败", "response_invalid" => "官方响应格式无效",
            "internal_error" => "本地处理失败，请保留错误记录", "credential_changed" => "凭据已变更，已停止后续操作",
            "effect_busy" => "相同凭据和游戏已有受理中的操作，结果尚未确认",
            "tajiduo_sdk_credential_required" => "原生凭据缺少 SDK 登录字段，请重新官方登录或填写完整原生 JSON", _ => "接口状态未通过核验" }, success, effectState);
    internal static CheckInGameResult Aggregate(string platform, string game, IReadOnlyList<CheckInGameResult> results)
    {
        if (results.Count == 0) return Result(platform, game, "no_role", success: false, effectState: "notSubmitted");
        var unknown = results.FirstOrDefault(result => result.EffectState == "unknown");
        if (unknown is not null) return unknown;
        var failed = results.FirstOrDefault(result => !result.Success);
        if (failed is not null) return failed;
        return Result(platform, game, results.Any(result => result.Code == "success") ? "success" : "already", true, "confirmed");
    }
}

internal sealed record CheckInRunDocument
{
    [JsonRequired] public int FormatVersion { get; init; } = 1;
    [JsonRequired] public CheckInRun Run { get; init; } = null!;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public CheckInRun[]? PreviousRuns { get; init; }
    internal CheckInRunDocument Validate()
    {
        if (FormatVersion != 1 || Run?.Results is null)
            throw new CheckInFailure("checkin_run_format_unsupported");
        return this;
    }
}

internal sealed record CheckInHostRunFact(Guid RunId, Guid AttemptId, long TaskRevision, string Status, DateTimeOffset? CompletedAt);
internal static class CheckInRunFacts
{
    internal static CheckInRun Merge(CheckInRun cached, CheckInHostRunFact actual)
    {
        if (cached.Id != actual.RunId.ToString("D") || cached.AttemptId != actual.AttemptId.ToString("D") || cached.TaskRevision != actual.TaskRevision ||
            actual.Status is not ("running" or "success" or "partial" or "failed" or "cancelled" or "interrupted" or "unknown"))
            throw new CheckInFailure("checkin_run_identity_mismatch");
        if (actual.Status == "running") return cached;
        var results = cached.Results.Select(result => result.Code switch {
            "running" => CheckInResults.Result(result.Platform, result.GameCode, "result_unverified", effectState: "unknown", success: false),
            "pending" when actual.CompletedAt is not null => CheckInResults.Result(result.Platform, result.GameCode, "not_executed", success: false, effectState: "notSubmitted"), _ => result }).ToArray();
        var status = actual.Status is "cancelled" or "interrupted" or "unknown" or "failed" or "partial" ? actual.Status : results.Any(result => result.EffectState == "unknown") ? "unknown" :
            results.All(result => result.Success) ? "success" : results.Any(result => result.Success) ? "partial" : "failed";
        return cached with { Status = status, CompletedAt = actual.CompletedAt, Results = results };
    }
}

internal sealed record CheckInSummary(string Title, string Body)
{
    internal static CheckInSummary Create(CheckInTask task, CheckInRun run)
    {
        var title = run.Status switch {
            "success" => "游戏自动签到成功", "partial" => "游戏自动签到部分完成", "unknown" => "游戏自动签到结果未知",
            "cancelled" => "游戏自动签到已取消", "interrupted" => "游戏自动签到已中断", _ => "游戏自动签到有失败" };
        var lines = run.Results.Select(result => {
            var platform = CheckInCatalog.Platform(result.Platform); var game = CheckInCatalog.Game(result.Platform, result.GameCode);
            var state = result.EffectState == "unknown" ? "结果未知" : result.Success ? "已确认" : "未确认";
            var message = CheckInResults.Result(result.Platform, result.GameCode, result.Code, success: false, effectState: "notSubmitted").Message;
            return platform.Name + " / " + game.Name + "：" + message + "（" + state + "）";
        });
        return new(title, task.Name + "\n" + string.Join("\n", lines));
    }
}

internal static class CheckInJson
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
        { MaxDepth = 32, AllowDuplicateProperties = false, PropertyNameCaseInsensitive = false };
    internal static byte[] Bytes<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);
    internal static JsonDocument Parse(ReadOnlyMemory<byte> bytes, int limit)
    {
        if (bytes.Length is < 1 || bytes.Length > limit) throw new CheckInFailure("checkin_json_size_invalid");
        try { return JsonDocument.Parse(bytes, new() { MaxDepth = 32, AllowDuplicateProperties = false }); }
        catch (JsonException) { throw new CheckInFailure("checkin_json_syntax_invalid"); }
    }
    internal static T Read<T>(ReadOnlyMemory<byte> bytes) =>
        JsonSerializer.Deserialize<T>(bytes.Span, Options) ?? throw new CheckInFailure("checkin_response_shape_unknown");
    internal static JsonElement Property(JsonElement parent, string name, JsonValueKind kind)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value) || value.ValueKind != kind)
            throw new CheckInFailure("checkin_response_shape_unknown");
        return value;
    }
    internal static string Id(JsonElement parent, string key, int limit)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(key, out var value)) throw new CheckInFailure("checkin_role_identity_missing");
        var id = value.ValueKind == JsonValueKind.String ? value.GetString() : value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var integer)
            ? integer.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        if (string.IsNullOrEmpty(id) || id.Length > limit || id.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-')))
            throw new CheckInFailure("checkin_role_identity_invalid");
        return id;
    }
}
