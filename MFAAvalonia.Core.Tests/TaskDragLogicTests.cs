using System.Collections.Generic;
using System.Linq;
using MFAAvalonia.Helper;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>
/// P-162 任务列表拖放的回归测试：
/// 落点索引（上移 / 下移相邻 / 跨组 / 越界 / 同位置）、跨组后的新组名、以及被拒绝时的原因。
/// </summary>
public class TaskDragLogicTests
{
    // 队列：[A, A, A, B, B]
    private static readonly string?[] Groups = ["A", "A", "A", "B", "B"];

    [Fact]
    public void ComputeInsertIndex_MoveUp_InsertsBeforeTarget()
    {
        // 源 3 拖到缝隙 1（第 1 项之前）：移除后插到 1
        Assert.Equal(1, TaskDragLogic.ComputeInsertIndex(3, 1, 5));
    }

    [Fact]
    public void ComputeInsertIndex_AdjacentMoveDown_ReallySwaps()
    {
        // P-162 ①：源 1 落到紧邻下一缝（2）。旧实现算出 1（插回原位）导致“拉不动”，
        // 修法要求真的与下一项交换 => 移除后插到 2。
        Assert.Equal(2, TaskDragLogic.ComputeInsertIndex(1, 2, 5));
    }

    [Fact]
    public void ComputeInsertIndex_CrossGroupGap_ComputesInsertPosition()
    {
        // 源 1 落到缝隙 4（B 组第二项之前）：移除后插到 3
        Assert.Equal(3, TaskDragLogic.ComputeInsertIndex(1, 4, 5));
    }

    [Fact]
    public void ComputeInsertIndex_OutOfRange_ReturnsMinusOne()
    {
        Assert.Equal(-1, TaskDragLogic.ComputeInsertIndex(1, 6, 5));
        Assert.Equal(-1, TaskDragLogic.ComputeInsertIndex(1, -1, 5));
        Assert.Equal(-1, TaskDragLogic.ComputeInsertIndex(-1, 2, 5));
        Assert.Equal(-1, TaskDragLogic.ComputeInsertIndex(5, 2, 5));
        Assert.Equal(-1, TaskDragLogic.ComputeInsertIndex(0, 0, 0));
    }

    [Fact]
    public void ComputeInsertIndex_SamePosition_ReturnsMinusOne()
    {
        Assert.Equal(-1, TaskDragLogic.ComputeInsertIndex(2, 2, 5));
    }

    [Fact]
    public void ComputeInsertIndex_LastItemDroppedAtEnd_IsNoMove()
    {
        // 最后一项拖到最末缝隙：没有“下一项”可交换，只能是原地
        Assert.Equal(-1, TaskDragLogic.ComputeInsertIndex(4, 5, 5));
    }

    [Fact]
    public void Plan_DropBeforeNextItem_SwapsWithNextItem()
    {
        var plan = TaskDragLogic.PlanTaskDrop(Groups, 1, 2);

        Assert.True(plan.IsValid);
        Assert.Equal(2, plan.InsertIndex);
        Assert.Equal(TaskDropRejectReason.None, plan.Reason);
        Assert.Equal("A", plan.NewGroupName);
    }

    [Fact]
    public void Plan_CrossGroupDrop_AdoptsLandingGroup()
    {
        // A 组第 2 项拖进 B 组中间：落点的跟随项属于 B
        var plan = TaskDragLogic.PlanTaskDrop(Groups, 1, 4);

        Assert.True(plan.IsValid);
        Assert.Equal(3, plan.InsertIndex);
        Assert.Equal("B", plan.NewGroupName);
    }

    [Fact]
    public void Plan_CrossGroupDropToTail_AdoptsLastGroup()
    {
        var plan = TaskDragLogic.PlanTaskDrop(Groups, 0, 5);

        Assert.True(plan.IsValid);
        Assert.Equal(4, plan.InsertIndex);
        Assert.Equal("B", plan.NewGroupName);
    }

    [Fact]
    public void Plan_DropIntoUngroupedArea_ClearsGroup()
    {
        // 落点两侧都是无组任务 => 该项离开原分组
        var plan = TaskDragLogic.PlanTaskDrop(["A", "A", null, null, null], 0, 5);

        Assert.True(plan.IsValid);
        Assert.Equal(4, plan.InsertIndex);
        Assert.Null(plan.NewGroupName);
    }

    [Fact]
    public void Plan_SamePosition_RejectedWithReason()
    {
        var plan = TaskDragLogic.PlanTaskDrop(Groups, 2, 2);

        Assert.False(plan.IsValid);
        Assert.Equal(TaskDropRejectReason.SamePosition, plan.Reason);
    }

    [Fact]
    public void Plan_TargetGapOutOfRange_Rejected()
    {
        var plan = TaskDragLogic.PlanTaskDrop(Groups, 2, 6);

        Assert.False(plan.IsValid);
        Assert.Equal(TaskDropRejectReason.OutOfRange, plan.Reason);
    }

    [Fact]
    public void Plan_EmptyQueue_Rejected()
    {
        var plan = TaskDragLogic.PlanTaskDrop([], 0, 0);

        Assert.False(plan.IsValid);
        Assert.Equal(TaskDropRejectReason.EmptyQueue, plan.Reason);
    }

    [Fact]
    public void Plan_LockedSource_Rejected()
    {
        var plan = TaskDragLogic.PlanTaskDrop(Groups, 0, 3, sourceLocked: true);

        Assert.False(plan.IsValid);
        Assert.Equal(TaskDropRejectReason.LockedSource, plan.Reason);
    }

    [Fact]
    public void Plan_LockedFirstSlot_Rejected()
    {
        var plan = TaskDragLogic.PlanTaskDrop(Groups, 2, 0, firstSlotLocked: true);

        Assert.False(plan.IsValid);
        Assert.Equal(TaskDropRejectReason.LockedFirstSlot, plan.Reason);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 3)]
    [InlineData(1, 0)]
    [InlineData(3, 0)]
    public void Plan_ValidDrop_AppliesToOrder(int sourceIndex, int targetGapIndex)
    {
        var plan = TaskDragLogic.PlanTaskDrop(Groups, sourceIndex, targetGapIndex);
        Assert.True(plan.IsValid);

        var order = new List<int> { 0, 1, 2, 3, 4 };
        order.RemoveAt(sourceIndex);
        order.Insert(plan.InsertIndex, sourceIndex);

        // 每一项只出现一次，且源项确实换了位置
        Assert.Equal(5, order.Distinct().Count());
        Assert.NotEqual(sourceIndex, plan.InsertIndex);

        var expected = new List<int> { 0, 1, 2, 3, 4 };
        expected.RemoveAt(sourceIndex);
        expected.Insert(targetGapIndex > sourceIndex ? targetGapIndex - 1 : targetGapIndex, sourceIndex);
        if (sourceIndex + 1 == targetGapIndex)
            expected = SwapNeighbour(expected, sourceIndex);
        Assert.Equal(expected, order);
    }

    [Fact]
    public void Plan_AdjacentMoveDown_OrderIsSwapped()
    {
        var plan = TaskDragLogic.PlanTaskDrop(Groups, 1, 2);
        Assert.True(plan.IsValid);

        var order = new List<int> { 0, 1, 2, 3, 4 };
        order.RemoveAt(1);
        order.Insert(plan.InsertIndex, 1);

        Assert.Equal(new List<int> { 0, 2, 1, 3, 4 }, order);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    [InlineData(2, 2)]
    [InlineData(4, 5)]
    public void Plan_NeverLeavesSourceIndexUnchanged(int sourceIndex, int targetGapIndex)
    {
        var plan = TaskDragLogic.PlanTaskDrop(Groups, sourceIndex, targetGapIndex);
        if (plan.IsValid)
            Assert.NotEqual(sourceIndex, plan.InsertIndex);
    }

    private static List<int> SwapNeighbour(List<int> order, int sourceIndex)
    {
        var copy = new List<int>(order);
        var index = copy.IndexOf(sourceIndex);
        if (index + 1 < copy.Count)
            (copy[index], copy[index + 1]) = (copy[index + 1], copy[index]);
        return copy;
    }
}
