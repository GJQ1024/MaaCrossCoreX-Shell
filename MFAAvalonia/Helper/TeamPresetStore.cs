using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace MFAAvalonia.Helper;

public sealed class TeamPresetSlotSummary
{
    public required string SlotKey { get; init; }
    public required string SlotTitle { get; init; }
    public bool IsSaved { get; init; }
    public int MemberCount { get; init; }
    public required string MembersText { get; init; }
    public string? UpdatedAtText { get; init; }
    public string? SourceText { get; init; }
}

public sealed class TeamPresetSnapshot
{
    public string? FilePath { get; init; }
    public required IReadOnlyList<TeamPresetSlotSummary> Slots { get; init; }
}

/// <summary>
/// 编队预设只读数据层：读取 config/team_presets.json（兼容旧路径 config/ability_team_presets.json）。
/// 只读展示，不写回任何配置。
/// </summary>
public static class TeamPresetStore
{
    private static readonly (string Key, string Title)[] DefaultSlots =
    {
        ("preset_1", "预设方案1"),
        ("preset_2", "预设方案2"),
        ("preset_3", "预设方案3"),
    };

    public static string PrimaryFilePath => Path.Combine(AppPaths.ConfigDirectory, "team_presets.json");
    public static string LegacyFilePath => Path.Combine(AppPaths.ConfigDirectory, "ability_team_presets.json");

    public static TeamPresetSnapshot Load()
    {
        var path = ResolveExistingPath();
        if (path == null)
        {
            return new TeamPresetSnapshot
            {
                FilePath = null,
                Slots = DefaultSlots
                    .Select(s => new TeamPresetSlotSummary
                    {
                        SlotKey = s.Key,
                        SlotTitle = s.Title,
                        IsSaved = false,
                        MemberCount = 0,
                        MembersText = "暂无记录",
                    })
                    .ToList()
            };
        }

        try
        {
            var json = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            JsonElement presetsElement = default;
            var hasPresets = root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("presets", out presetsElement)
                && presetsElement.ValueKind == JsonValueKind.Object;

            var slots = new List<TeamPresetSlotSummary>(DefaultSlots.Length);
            foreach (var (key, title) in DefaultSlots)
            {
                if (!hasPresets || !presetsElement.TryGetProperty(key, out var slotObj) || slotObj.ValueKind != JsonValueKind.Object)
                {
                    slots.Add(new TeamPresetSlotSummary
                    {
                        SlotKey = key,
                        SlotTitle = title,
                        IsSaved = false,
                        MemberCount = 0,
                        MembersText = "暂无记录",
                    });
                    continue;
                }

                var members = ExtractOrderedMembers(slotObj);
                var updatedAt = FormatUpdatedAt(TryGetString(slotObj, "updated_at"));
                var source = TryGetString(slotObj, "source");

                slots.Add(new TeamPresetSlotSummary
                {
                    SlotKey = key,
                    SlotTitle = title,
                    IsSaved = members.Count > 0,
                    MemberCount = members.Count,
                    MembersText = members.Count > 0 ? string.Join(" / ", members) : "暂无记录",
                    UpdatedAtText = updatedAt,
                    SourceText = source,
                });
            }

            return new TeamPresetSnapshot
            {
                FilePath = path,
                Slots = slots
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            LoggerHelper.Warning($"[编队预设] 读取 {path} 失败：{ex.Message}");
            return new TeamPresetSnapshot
            {
                FilePath = path,
                Slots = DefaultSlots
                    .Select(s => new TeamPresetSlotSummary
                    {
                        SlotKey = s.Key,
                        SlotTitle = s.Title,
                        IsSaved = false,
                        MemberCount = 0,
                        MembersText = "读取失败",
                    })
                    .ToList()
            };
        }
    }

    private static string? ResolveExistingPath()
    {
        if (File.Exists(PrimaryFilePath))
            return PrimaryFilePath;
        if (File.Exists(LegacyFilePath))
            return LegacyFilePath;

        var dataConfigPrimary = Path.Combine(AppPaths.DataRoot, "config", "team_presets.json");
        if (File.Exists(dataConfigPrimary))
            return dataConfigPrimary;
        var dataConfigLegacy = Path.Combine(AppPaths.DataRoot, "config", "ability_team_presets.json");
        if (File.Exists(dataConfigLegacy))
            return dataConfigLegacy;

        return null;
    }

    private static List<string> ExtractOrderedMembers(JsonElement slotObj)
    {
        var result = new List<(int Order, string RawKey, string Name)>();
        if (!slotObj.TryGetProperty("cells", out var cellsObj) || cellsObj.ValueKind != JsonValueKind.Object)
            return new List<string>();

        foreach (var prop in cellsObj.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.String)
                continue;
            var memberName = prop.Value.GetString()?.Trim();
            if (string.IsNullOrEmpty(memberName))
                continue;
            var order = int.TryParse(prop.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : int.MaxValue;
            result.Add((order, prop.Name, memberName));
        }

        return result
            .OrderBy(item => item.Order)
            .ThenBy(item => item.RawKey, StringComparer.Ordinal)
            .Select(item => item.Name)
            .ToList();
    }

    private static string? TryGetString(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
            return prop.GetString();
        return null;
    }

    private static string? FormatUpdatedAt(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dto))
            return dto.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
            return dt.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
        return raw.Trim();
    }
}
