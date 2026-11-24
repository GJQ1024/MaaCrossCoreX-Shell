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
    /// P-162：允许跨组拖放后组的顺序可能非连续（A,B,A,B），每组只出一次表头。
    /// 未分组（null / 空白）的项不出表头。
    /// </summary>
    public static bool[] ComputeGroupHeaders(IReadOnlyList<string?>? groupNames)
    {
        if (groupNames == null || groupNames.Count == 0) return [];

        var headers = new bool[groupNames.Count];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < groupNames.Count; i++)
        {
            var name = groupNames[i];
            if (string.IsNullOrWhiteSpace(name)) continue;
            headers[i] = seen.Add(name);
        }

        return headers;
    }
}
