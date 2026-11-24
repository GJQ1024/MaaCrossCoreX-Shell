using System.Collections.Generic;
using System.Linq;
using MFAAvalonia.Helper;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>
/// 分组拖拽（拖动组标题换组顺序）的回归测试：
/// 组区间、落点换算、以及整块搬移后的下标排列；被拒绝的几种情形也要有明确返回值。
/// </summary>
public class TaskGroupDragLogicTests
{
    // 队列：[A, A, B, B, C]
    private static readonly string?[] Groups = ["A", "A", "B", "B", "C"];

    private static List<TaskGroupSpan> Spans(params string?[] groups)
        => TaskGroupDragLogic.EnumerateSpans(groups).ToList();

    [Fact]
    public void EnumerateSpans_UsesFirstOccurrenceOrder()
    {
        var spans = Spans("A", "A", "B", "B", "C");

        Assert.Equal(["A", "B", "C"], spans.Select(s => s.Name));
        Assert.Equal([0, 2, 4], spans.Select(s => s.FirstIndex));
        Assert.Equal([1, 3, 4], spans.Select(s => s.LastIndex));
    }

    [Fact]
    public void EnumerateSpans_HandlesNonContiguousGroups()
    {
        // 跨组拖放后同一组会散开：A 的区间要覆盖到最后一处，B 夹在中间
        var spans = Spans("A", "B", "A", "B");

        Assert.Equal(2, spans.Count);
        Assert.Equal(new TaskGroupSpan("A", 0, 2), spans[0]);
        Assert.Equal(new TaskGroupSpan("B", 1, 3), spans[1]);
    }

    [Fact]
    public void EnumerateSpans_SkipsUngroupedRows()
    {
        var spans = Spans(null, "A", "  ", "A");

        Assert.Equal([new TaskGroupSpan("A", 1, 3)], spans);
        Assert.Empty(TaskGroupDragLogic.EnumerateSpans(null));
        Assert.Empty(TaskGroupDragLogic.EnumerateSpans([]));
    }

    [Fact]
    public void ResolveDropTarget_GapOnGroupFirstItem_InsertsBeforeThatGroup()
    {
        var spans = Spans("A", "A", "B", "B", "C");

        Assert.Equal(("A", false), TaskGroupDragLogic.ResolveDropTarget(spans, 0, 5));
        Assert.Equal(("B", false), TaskGroupDragLogic.ResolveDropTarget(spans, 2, 5));
    }

    [Fact]
    public void ResolveDropTarget_GapInsideGroup_InsertsAfterThatGroup()
    {
        var spans = Spans("A", "A", "B", "B", "C");

        // 缝隙 1 = A 的第二项之前，落在 A 区间内部 => 视为“放到 A 后面”
        Assert.Equal(("A", true), TaskGroupDragLogic.ResolveDropTarget(spans, 1, 5));
        Assert.Equal(("B", true), TaskGroupDragLogic.ResolveDropTarget(spans, 3, 5));
        Assert.Equal(("C", false), TaskGroupDragLogic.ResolveDropTarget(spans, 4, 5));
    }

    [Fact]
    public void ResolveDropTarget_GapAtOrPastEnd_GoesAfterLastGroup()
    {
        var spans = Spans("A", "A", "B", "B", "C");

        Assert.Equal(("C", true), TaskGroupDragLogic.ResolveDropTarget(spans, 5, 5));
        Assert.Equal(("C", true), TaskGroupDragLogic.ResolveDropTarget(spans, 9, 5));
    }

    [Fact]
    public void ResolveDropTarget_EmptySpans_ReturnsNull()
    {
        Assert.Null(TaskGroupDragLogic.ResolveDropTarget([], 0, 5));
    }

    [Fact]
    public void PlanGroupMove_MoveCBeforeA_ReordersWholeBlock()
    {
        var plan = TaskGroupDragLogic.PlanGroupMove(Groups, "C", "A", insertAfter: false);

        Assert.NotNull(plan);
        Assert.Equal([4, 0, 1, 2, 3], plan!.Value.Order);
        Assert.Equal(0, plan.Value.InsertIndex);
        Assert.Equal(1, plan.Value.Count);
    }

    [Fact]
    public void PlanGroupMove_MoveAAfterB_ReordersWholeBlock()
    {
        var plan = TaskGroupDragLogic.PlanGroupMove(Groups, "A", "B", insertAfter: true);

        Assert.NotNull(plan);
        // 去掉 A 后是 [B, B, C]，嵌到 B 的末尾（下标 2）
        Assert.Equal([2, 3, 0, 1, 4], plan!.Value.Order);
        Assert.Equal(2, plan.Value.InsertIndex);
        Assert.Equal(2, plan.Value.Count);
    }

    [Fact]
    public void PlanGroupMove_MoveANonContiguousBlock_KeepsItsOrder()
    {
        // [A, B, A, B] 把 A 搬到 B 后面 => [B, B, A, A]
        var plan = TaskGroupDragLogic.PlanGroupMove(["A", "B", "A", "B"], "A", "B", insertAfter: true);

        Assert.NotNull(plan);
        Assert.Equal([1, 3, 0, 2], plan!.Value.Order);
        Assert.Equal(2, plan.Value.InsertIndex);
        Assert.Equal(2, plan.Value.Count);
    }

    [Fact]
    public void PlanGroupMove_MoveBToTop_InsertsAtZero()
    {
        var plan = TaskGroupDragLogic.PlanGroupMove(Groups, "B", "A", insertAfter: false);

        Assert.NotNull(plan);
        Assert.Equal([2, 3, 0, 1, 4], plan!.Value.Order);
        Assert.Equal(0, plan.Value.InsertIndex);
    }

    [Fact]
    public void PlanGroupMove_SameOrUnknownGroup_ReturnsNull()
    {
        Assert.Null(TaskGroupDragLogic.PlanGroupMove(Groups, "A", "A", insertAfter: false));
        Assert.Null(TaskGroupDragLogic.PlanGroupMove(Groups, "A", "Z", insertAfter: false));
        Assert.Null(TaskGroupDragLogic.PlanGroupMove(Groups, "Z", "A", insertAfter: false));
        Assert.Null(TaskGroupDragLogic.PlanGroupMove(Groups, null, "A", insertAfter: false));
        Assert.Null(TaskGroupDragLogic.PlanGroupMove(Groups, "  ", "A", insertAfter: false));
    }

    [Fact]
    public void PlanGroupMove_NoActualChange_ReturnsNull()
    {
        // A 落到 A 后面（缝隙 1 换算出来就是原地）= 无效，不许产生“动了但其实没动”的落盘
        Assert.Null(TaskGroupDragLogic.PlanGroupMove(Groups, "A", "A", insertAfter: true));

        var single = new string?[] { "A", "A" };
        Assert.Null(TaskGroupDragLogic.PlanGroupMove(single, "A", "A", insertAfter: false));
    }

    [Fact]
    public void PlanGroupMove_LockedRowInsideGroup_Rejects()
    {
        // 资源预设项（IsResourceOptionItem）不许被整组带走
        var locked = new[] { false, true, false, false, false };

        Assert.Null(TaskGroupDragLogic.PlanGroupMove(Groups, "A", "B", insertAfter: true, locked));
        // 但搬别的组不受影响
        Assert.NotNull(TaskGroupDragLogic.PlanGroupMove(Groups, "C", "A", insertAfter: false, locked));
    }
}
