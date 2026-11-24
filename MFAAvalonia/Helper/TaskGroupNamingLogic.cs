using System;
using System.Collections.Generic;

namespace MFAAvalonia.Helper;

/// <summary>
/// P-164：任务分组「重命名 / 新建 / 取消」的纯逻辑。
/// 不引用任何 Avalonia 类型，便于在 MFAAvalonia.Core.Tests 里直接覆盖。
/// </summary>
public static class TaskGroupNamingLogic
{
    /// <summary>
    /// 分组名长度上限（按 <see cref="string.Length"/> 计，即 UTF-16 单元）。
    /// 超长一律**拒绝**而不是静默截断：截断会让「A(33字符)」和「A(32字符)」悄悄并成一组，用户看不出原因。
    /// 交互层用 TextBox.MaxLength 先挡一道，这里再兜一次底。
    /// </summary>
    public const int MaxGroupNameLength = 32;

    /// <summary>
    /// 规范化分组名：去掉首尾空白、把内部连续空白折叠成一个半角空格；全空白返回空串。
    /// 全角空格（U+3000）属于 <see cref="char.IsWhiteSpace(char)"/>，一并处理。
    /// </summary>
    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var parts = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", parts);
    }

    /// <summary>
    /// 从队列的分组名序列里取出「当前实际存在的分组」：去空白、去重、保持首次出现顺序。
    /// </summary>
    public static IReadOnlyList<string> Collect(IEnumerable<string?>? groupNames)
    {
        var result = new List<string>();
        if (groupNames == null) return result;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in groupNames)
        {
            var name = Normalize(raw);
            if (name.Length == 0) continue;
            if (!seen.Add(name)) continue;
            result.Add(name);
        }

        return result;
    }

    /// <summary>
    /// 把 <paramref name="oldName"/> 整组改名成 <paramref name="newName"/> 的规划：
    /// 返回与入参同长的名字序列，只替换命中 <paramref name="oldName"/> 的项，null / 空白项保持原样。
    /// 新名已属于另一个组时，效果等于「两组合并」，按首次出现的位置排序，这里不做额外处理。
    /// </summary>
    public static IReadOnlyList<string?> PlanRename(
        IReadOnlyList<string?>? groupNames,
        string? oldName,
        string? newName)
    {
        if (groupNames == null) return Array.Empty<string?>();

        var origin = Normalize(oldName);
        var target = Normalize(newName);

        var plan = new List<string?>(groupNames.Count);
        foreach (var name in groupNames)
        {
            if (origin.Length == 0 || target.Length == 0)
            {
                plan.Add(name);
                continue;
            }

            plan.Add(SameGroup(name, origin) ? target : name);
        }

        return plan;
    }

    /// <summary>
    /// 新建 / 重命名时的新名是否可用：规范化后非空、不超过 <see cref="MaxGroupNameLength"/>、
    /// 且不等于当前名（等于当前名意味着「什么都没改」，不算有效请求）。
    /// </summary>
    public static bool IsValidNewName(string? candidate, string? currentName)
    {
        var name = Normalize(candidate);
        if (name.Length == 0) return false;
        if (name.Length > MaxGroupNameLength) return false;
        return !SameGroup(name, currentName);
    }

    /// <summary>
    /// 两个分组名在规范化后是否是同一个组（null 与空白都视为「无分组」）。
    /// </summary>
    public static bool SameGroup(string? left, string? right) =>
        string.Equals(Normalize(left), Normalize(right), StringComparison.Ordinal);
}
