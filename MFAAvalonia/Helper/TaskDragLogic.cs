using System;
using System.Collections.Generic;

namespace MFAAvalonia.Helper;

/// <summary>
/// 任务拖动被拒绝的原因。用于给用户可见提示，避免静默失败（P-162）。
/// </summary>
public enum TaskDropRejectReason
{
    None = 0,
    EmptyQueue,
    OutOfRange,
    SamePosition,
    LockedSource,
    LockedFirstSlot,
}

/// <summary>
/// 一次拖放的落点规划结果（纯数据，不依赖 Avalonia）。
/// InsertIndex 是“移除源项之后”的目标下标；NewGroupName 为 null 表示落点是未分组区域。
/// </summary>
public readonly record struct TaskDropPlan(
    bool IsValid,
    int InsertIndex,
    string? NewGroupName,
    TaskDropRejectReason Reason)
{
    public static TaskDropPlan Reject(TaskDropRejectReason reason) => new(false, -1, null, reason);
}

/// <summary>
/// 任务列表拖放的纯逻辑：落点下标、跨组后的新组名、拒绝原因。
/// 不引用任何 Avalonia 类型，便于在 MFAAvalonia.Core.Tests 里直接覆盖。
/// </summary>
public static class TaskDragLogic
{
    /// <summary>
    /// 计算“移除源项之后”的插入下标；-1 表示这次拖放没有位移（同位置 / 越界）。
    /// 目标缝隙 targetGapIndex 是 0..count 之间的位置：k 表示落在第 k 项之前。
    /// </summary>
    public static int ComputeInsertIndex(int sourceIndex, int targetGapIndex, int count)
    {
        if (count <= 0) return -1;
        if (sourceIndex < 0 || sourceIndex >= count) return -1;
        if (targetGapIndex < 0 || targetGapIndex > count) return -1;

        var insertIndex = targetGapIndex > sourceIndex ? targetGapIndex - 1 : targetGapIndex;
        if (insertIndex != sourceIndex) return insertIndex;

        // P-162 ②：拖到紧邻下一位置（第 sourceIndex+1 项之前）时，移除后下标会算回原位，
        // 旧实现就此“零位移”；这里改成真的和下一项交换。
        if (targetGapIndex == sourceIndex + 1 && sourceIndex + 1 < count)
            return sourceIndex + 1;

        return -1;
    }

    /// <summary>
    /// 落点所在组的名字：优先取“插入位置上方的邻居”，其次下方邻居，都没有则为 null（未分组）。
    /// </summary>
    public static string? ResolveLandingGroup(IReadOnlyList<string?>? groupNames, int sourceIndex, int insertIndex)
    {
        if (groupNames == null || groupNames.Count == 0) return null;
        if (sourceIndex < 0 || sourceIndex >= groupNames.Count) return null;

        var reduced = new List<string?>(groupNames.Count - 1);
        for (var i = 0; i < groupNames.Count; i++)
        {
            if (i != sourceIndex) reduced.Add(groupNames[i]);
        }

        if (insertIndex < 0) insertIndex = 0;
        if (insertIndex > reduced.Count) insertIndex = reduced.Count;

        if (insertIndex > 0) return Normalize(reduced[insertIndex - 1]);
        if (insertIndex < reduced.Count) return Normalize(reduced[insertIndex]);
        return null;
    }

    /// <summary>
    /// 规划一次拖放。groupNames 为队列里每一项的分组名（与项一一对应）。
    /// </summary>
    public static TaskDropPlan PlanTaskDrop(
        IReadOnlyList<string?>? groupNames,
        int sourceIndex,
        int targetGapIndex,
        bool sourceLocked = false,
        bool firstSlotLocked = false)
    {
        var count = groupNames?.Count ?? 0;
        if (count == 0) return TaskDropPlan.Reject(TaskDropRejectReason.EmptyQueue);
        if (sourceLocked) return TaskDropPlan.Reject(TaskDropRejectReason.LockedSource);
        if (sourceIndex < 0 || sourceIndex >= count) return TaskDropPlan.Reject(TaskDropRejectReason.OutOfRange);
        if (targetGapIndex < 0 || targetGapIndex > count) return TaskDropPlan.Reject(TaskDropRejectReason.OutOfRange);
        if (firstSlotLocked && targetGapIndex == 0) return TaskDropPlan.Reject(TaskDropRejectReason.LockedFirstSlot);

        var insertIndex = ComputeInsertIndex(sourceIndex, targetGapIndex, count);
        if (insertIndex < 0) return TaskDropPlan.Reject(TaskDropRejectReason.SamePosition);

        return new TaskDropPlan(true, insertIndex, ResolveLandingGroup(groupNames, sourceIndex, insertIndex), TaskDropRejectReason.None);
    }

    private static string? Normalize(string? groupName) =>
        string.IsNullOrWhiteSpace(groupName) ? null : groupName;
}
