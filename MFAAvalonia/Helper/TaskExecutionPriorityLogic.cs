using System;
using System.Collections.Generic;
using System.Linq;

namespace MFAAvalonia.Helper;

/// <summary>
/// 任务「执行优先级」纯逻辑：有效优先级、执行顺序排序、置顶/上移/下移/置底/取消、
/// 执行序号与批量固定/清除。不引用 Avalonia 类型。
///
/// 语义：
/// - 面板顺序（TaskItemViewModels 中按任务项计的下标，跳过资源设置项）不再直接等于执行顺序；
/// - 未设置优先级的任务按面板顺序占位：effective = panelIndex * 1000；
/// - 执行顺序 = 按 (effective, panelIndex) 稳定升序。
/// </summary>
public static class TaskExecutionPriorityLogic
{
    /// <summary>面板顺序相邻任务之间的有效优先级步长。</summary>
    public const int PanelStep = 1000;

    public enum Operation
    {
        PinTop,
        MoveUp,
        MoveDown,
        PinBottom,
        Clear
    }

    /// <summary>
    /// 有效优先级：显式设置的优先级优先；未设置时按面板顺序占位。
    /// </summary>
    public static int EffectivePriority(int? priority, int panelIndex) =>
        priority ?? panelIndex * PanelStep;

    /// <summary>
    /// 按执行顺序稳定排序：先比有效优先级，再比面板下标（相同则保持输入顺序）。
    /// 输入是候选任务子集时，panelIndexSelector 必须返回该任务在「全部任务项」中的面板下标。
    /// </summary>
    public static List<T> SortForExecution<T>(
        IReadOnlyList<T> items,
        Func<T, int?> prioritySelector,
        Func<T, int> panelIndexSelector)
    {
        if (items == null || items.Count == 0)
            return [];

        return items
            .Select((item, inputIndex) => new
            {
                Item = item,
                InputIndex = inputIndex,
                PanelIndex = panelIndexSelector(item),
                Effective = EffectivePriority(prioritySelector(item), panelIndexSelector(item))
            })
            .OrderBy(x => x.Effective)
            .ThenBy(x => x.PanelIndex)
            .ThenBy(x => x.InputIndex)
            .Select(x => x.Item)
            .ToList();
    }

    /// <summary>
    /// 执行顺序下标列表：返回值第 i 项是原输入中第 i 个任务按执行顺序排第几（0 起）。
    /// </summary>
    public static int[] ComputeExecutionOrder(IReadOnlyList<int?> priorities)
    {
        var count = priorities?.Count ?? 0;
        if (count == 0)
            return [];

        return Enumerable.Range(0, count)
            .OrderBy(i => EffectivePriority(priorities![i], i))
            .ThenBy(i => i)
            .ToArray();
    }

    /// <summary>
    /// 执行序号（1 起，按有效顺序），返回数组与输入下标一一对应。未找到/空列表返回 0。
    /// </summary>
    public static int[] ComputeExecutionRanks(IReadOnlyList<int?> priorities)
    {
        var count = priorities?.Count ?? 0;
        var ranks = new int[count];
        if (count == 0)
            return ranks;

        var order = ComputeExecutionOrder(priorities!);
        for (var rank = 0; rank < order.Length; rank++)
            ranks[order[rank]] = rank + 1;
        return ranks;
    }

    /// <summary>
    /// 对单个任务执行优先级操作，返回每项的新优先级（与输入一一对应）。
    /// panelIndex 即输入下标；输入应是「全部任务项」的优先级数组。
    /// </summary>
    public static int?[] ApplyOperation(IReadOnlyList<int?> priorities, int targetIndex, Operation operation)
    {
        var result = priorities?.ToArray() ?? [];
        if (targetIndex < 0 || targetIndex >= result.Length)
            return result;

        var effective = new int[result.Length];
        for (var i = 0; i < result.Length; i++)
            effective[i] = EffectivePriority(result[i], i);

        switch (operation)
        {
            case Operation.PinTop:
                result[targetIndex] = effective.Min() - 1;
                break;

            case Operation.PinBottom:
                result[targetIndex] = effective.Max() + 1;
                break;

            case Operation.Clear:
                result[targetIndex] = null;
                break;

            case Operation.MoveUp:
            {
                var order = ComputeExecutionOrder(result);
                var position = Array.IndexOf(order, targetIndex);
                if (position <= 0)
                    break;

                var predecessor = order[position - 1];
                var targetEffective = effective[targetIndex];
                var predecessorEffective = effective[predecessor];
                if (targetEffective == predecessorEffective)
                {
                    // 两个任务有效值相同：交换没有意义，直接压到前一项之上。
                    result[targetIndex] = predecessorEffective - 1;
                }
                else
                {
                    result[targetIndex] = predecessorEffective;
                    result[predecessor] = targetEffective;
                }

                break;
            }

            case Operation.MoveDown:
            {
                var order = ComputeExecutionOrder(result);
                var position = Array.IndexOf(order, targetIndex);
                if (position < 0 || position >= order.Length - 1)
                    break;

                var successor = order[position + 1];
                var targetEffective = effective[targetIndex];
                var successorEffective = effective[successor];
                if (targetEffective == successorEffective)
                {
                    result[targetIndex] = successorEffective + 1;
                }
                else
                {
                    result[targetIndex] = successorEffective;
                    result[successor] = targetEffective;
                }

                break;
            }
        }

        return result;
    }

    /// <summary>
    /// 按当前执行顺序固定全部任务：优先级写成 1..N，执行顺序保持不变。
    /// </summary>
    public static int?[] PinAllToCurrentOrder(IReadOnlyList<int?> priorities)
    {
        var count = priorities?.Count ?? 0;
        var result = new int?[count];
        if (count == 0)
            return result;

        var order = ComputeExecutionOrder(priorities!);
        for (var i = 0; i < order.Length; i++)
            result[order[i]] = i + 1;
        return result;
    }

    /// <summary>清除全部执行优先级：全部写 null，回到纯面板顺序。</summary>
    public static int?[] ClearAll(int count)
    {
        var result = new int?[Math.Max(0, count)];
        return result;
    }

    /// <summary>按执行顺序看，该任务是否还能上移（不是执行顺序第一名）。</summary>
    public static bool CanMoveUp(IReadOnlyList<int?> priorities, int targetIndex)
    {
        if (targetIndex < 0 || targetIndex >= (priorities?.Count ?? 0))
            return false;
        return ComputeExecutionRanks(priorities!)[targetIndex] > 1;
    }

    /// <summary>按执行顺序看，该任务是否还能下移（不是执行顺序最后一名）。</summary>
    public static bool CanMoveDown(IReadOnlyList<int?> priorities, int targetIndex)
    {
        if (targetIndex < 0 || targetIndex >= (priorities?.Count ?? 0))
            return false;
        var count = priorities!.Count;
        return ComputeExecutionRanks(priorities)[targetIndex] < count;
    }
}
