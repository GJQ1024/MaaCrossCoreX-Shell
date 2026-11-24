using System;
using System.Collections.Generic;

namespace MFAAvalonia.Helper;

/// <summary>
/// 队列里一个分组的索引区间。<see cref="FirstIndex"/> 是该组第一次出现的位置（也是组标题所在的行），
/// <see cref="LastIndex"/> 是它最后一次出现的位置。跨组拖放后同一组可能不连续（A,B,A,B），
/// 所以两个下标不一定相邻。
/// </summary>
public readonly record struct TaskGroupSpan(string Name, int FirstIndex, int LastIndex);

/// <summary>
/// 一次“拖动组标题换顺序”的落位规划。
/// <see cref="Order"/> 是新的队列下标排列（长度与队列项数相同），
/// <see cref="InsertIndex"/> 是把源组整块移除后应插入的下标，<see cref="Count"/> 是这一组的项数。
/// </summary>
public readonly record struct TaskGroupMovePlan(int[] Order, int InsertIndex, int Count);

/// <summary>
/// 分组拖拽的纯逻辑：组区间、落点组、整块搬移后的下标排列。
/// 不引用任何 Avalonia 类型，便于在 MFAAvalonia.Core.Tests 里直接覆盖。
/// </summary>
public static class TaskGroupDragLogic
{
    /// <summary>
    /// 按“首次出现”的顺序列出分组区间；未分组（null / 空白）不计入，也不接受拖拽。
    /// </summary>
    public static IReadOnlyList<TaskGroupSpan> EnumerateSpans(IReadOnlyList<string?>? groupNames)
    {
        var spans = new List<TaskGroupSpan>();
        if (groupNames == null || groupNames.Count == 0) return spans;

        var lastByName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < groupNames.Count; i++)
        {
            var name = groupNames[i];
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (!lastByName.ContainsKey(name))
                spans.Add(new TaskGroupSpan(name, i, i));
            lastByName[name] = i;
        }

        for (var i = 0; i < spans.Count; i++)
            spans[i] = spans[i] with { LastIndex = lastByName[spans[i].Name] };

        return spans;
    }

    /// <summary>
    /// 把落点缝隙 gapIndex（0..itemCount，k 表示落在第 k 项之前）换算成目标组：
    /// 先看“缝隙是否在某组第一项之及之前”→ 插到该组之前；否则看落在哪组区间内部 → 插到该组之后；
    /// 都落不到（拖到所有组之后）→ 放到最后一组后面。
    /// 边界处（缝隙 == 后一组第一项）取“插到后一组之前”，与用户拖到那个组标题上的直觉一致。
    /// </summary>
    public static (string Group, bool InsertAfter)? ResolveDropTarget(
        IReadOnlyList<TaskGroupSpan> spans,
        int gapIndex,
        int itemCount)
    {
        if (spans == null || spans.Count == 0) return null;

        foreach (var span in spans)
        {
            if (gapIndex <= span.FirstIndex) return (span.Name, false);
        }

        foreach (var span in spans)
        {
            if (gapIndex > span.FirstIndex && gapIndex <= span.LastIndex) return (span.Name, true);
        }

        // 落在最后一组的尾部之后（含拖到列表末尾）：放到最后一组后面。
        return (spans[spans.Count - 1].Name, true);
    }

    /// <summary>
    /// 把 sourceGroup 整块搬到 targetGroup 之前/之后，返回新的下标排列；null 表示这次拖拽无效
    /// （同组、目标组不存在、组里有锁定的资源预设项、或者搬完顺序没变）。
    /// </summary>
    public static TaskGroupMovePlan? PlanGroupMove(
        IReadOnlyList<string?>? groupNames,
        string? sourceGroup,
        string? targetGroup,
        bool insertAfter,
        IReadOnlyList<bool>? locked = null)
    {
        if (groupNames == null || groupNames.Count == 0) return null;
        if (string.IsNullOrWhiteSpace(sourceGroup) || string.IsNullOrWhiteSpace(targetGroup)) return null;
        if (string.Equals(sourceGroup, targetGroup, StringComparison.Ordinal)) return null;

        var sourceIndices = new List<int>();
        var reduced = new List<int>(groupNames.Count);
        for (var i = 0; i < groupNames.Count; i++)
        {
            if (string.Equals(groupNames[i], sourceGroup, StringComparison.Ordinal))
            {
                // 资源预设项不许被整组带着走，否则会把设备/资源配置挤到别的组里。
                if (locked != null && i < locked.Count && locked[i]) return null;
                sourceIndices.Add(i);
            }
            else
            {
                reduced.Add(i);
            }
        }

        if (sourceIndices.Count == 0) return null;

        var targetFirst = -1;
        var targetLast = -1;
        for (var k = 0; k < reduced.Count; k++)
        {
            if (!string.Equals(groupNames[reduced[k]], targetGroup, StringComparison.Ordinal)) continue;
            if (targetFirst < 0) targetFirst = k;
            targetLast = k;
        }

        if (targetFirst < 0) return null;

        var insertAt = insertAfter ? targetLast + 1 : targetFirst;
        if (insertAt < 0) insertAt = 0;
        if (insertAt > reduced.Count) insertAt = reduced.Count;

        var order = new int[groupNames.Count];
        var write = 0;
        for (var k = 0; k < insertAt; k++) order[write++] = reduced[k];
        foreach (var index in sourceIndices) order[write++] = index;
        for (var k = insertAt; k < reduced.Count; k++) order[write++] = reduced[k];

        var changed = false;
        for (var i = 0; i < order.Length; i++)
        {
            if (order[i] == i) continue;
            changed = true;
            break;
        }

        return changed ? new TaskGroupMovePlan(order, insertAt, sourceIndices.Count) : null;
    }
}
