using System;
using System.Collections.Generic;

namespace MFAAvalonia.Helper;

/// <summary>
/// 任务队列“布局”相关的纯逻辑：容器可见性、分组表头。不引用 Avalonia 类型。
/// </summary>
public static class TaskQueueLayoutLogic
{
    /// <summary>
    /// P-163：容器是否可见。任务不被当前资源支持时必须隐藏（不论是否表头 / 是否收起）；
    /// 否则收起分组后会留下一个空但可见的容器（实测每项约 21px 的空白）。
    /// </summary>
    public static bool IsQueueContainerVisible(bool isTaskSupported, bool isGroupHeader, bool isGroupCollapsed)
    {
        if (!isTaskSupported) return false;
        return isGroupHeader || !isGroupCollapsed;
    }

    /// <summary>
    /// P-164（方案 C）：「未分组」表头只是分区标签，没有分组名就不该提供折叠；
    /// 否则一点就把一堆本来就没归类的任务一起藏起来，而且收起状态没有名字可存。
    /// </summary>
    public static bool IsGroupCollapsible(bool isGroupHeader, string? groupName) =>
        isGroupHeader && !string.IsNullOrWhiteSpace(groupName);

    /// <summary>
    /// P-162：允许跨组拖放后组的顺序可能非连续（A,B,A,B），每组只出一次表头。
    /// P-164（方案 C）：每段连续的「未分组」项也出一个「未分组」表头，避免这些任务看起来
    /// 悬在上一个分组下面（「取消分组」之后尤其容易误读）。列表最顶上那一段不标：它既是
    /// 默认位置（启动游戏这类任务），也让「全表都没有分组」时仍旧是一条平铺列表。
    /// </summary>
    public static bool[] ComputeGroupHeaders(IReadOnlyList<string?>? groupNames)
    {
        if (groupNames == null || groupNames.Count == 0) return [];

        var headers = new bool[groupNames.Count];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var inUngroupedRun = false;
        for (var i = 0; i < groupNames.Count; i++)
        {
            var name = groupNames[i];
            if (string.IsNullOrWhiteSpace(name))
            {
                // 未分组段的第一个项承担表头；贴着列表顶部的那一段（i == 0）例外。
                if (!inUngroupedRun && i > 0) headers[i] = true;
                inUngroupedRun = true;
                continue;
            }

            inUngroupedRun = false;
            headers[i] = seen.Add(name);
        }

        return headers;
    }
}
