using System;
using System.Collections.Generic;
using System.Linq;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.Helper;
using Newtonsoft.Json;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>
/// 任务执行优先级（执行顺序与面板顺序解绑）的纯逻辑回归测试。
/// </summary>
public class TaskExecutionPriorityTests
{
    // ---------- 有效优先级 ----------

    [Fact]
    public void EffectivePriority_Unset_UsesPanelIndexTimesStep()
    {
        Assert.Equal(0, TaskExecutionPriorityLogic.EffectivePriority(null, 0));
        Assert.Equal(3000, TaskExecutionPriorityLogic.EffectivePriority(null, 3));
    }

    [Fact]
    public void EffectivePriority_Explicit_Wins()
    {
        Assert.Equal(-5, TaskExecutionPriorityLogic.EffectivePriority(-5, 7));
        Assert.Equal(42, TaskExecutionPriorityLogic.EffectivePriority(42, 7));
    }

    // ---------- 排序 ----------

    private sealed record TaskRow(string Name, int? Priority, int PanelIndex);

    private static List<TaskRow> Sort(IEnumerable<TaskRow> rows) =>
        TaskExecutionPriorityLogic.SortForExecution(
            rows.ToList(),
            row => row.Priority,
            row => row.PanelIndex);

    [Fact]
    public void Sort_NoPriorities_KeepsPanelOrder()
    {
        var rows = new[]
        {
            new TaskRow("C", null, 2),
            new TaskRow("A", null, 0),
            new TaskRow("B", null, 1)
        };

        Assert.Equal(["A", "B", "C"], Sort(rows).Select(r => r.Name));
    }

    [Fact]
    public void Sort_Mixed_ExplicitComesFirstInValueOrder_ThenUnsetByPanel()
    {
        // effective: A=0, B=1000, C=5, D=3000, E=-1
        var rows = new[]
        {
            new TaskRow("A", null, 0),
            new TaskRow("B", null, 1),
            new TaskRow("C", 5, 2),
            new TaskRow("D", null, 3),
            new TaskRow("E", -1, 4)
        };

        Assert.Equal(["E", "A", "C", "B", "D"], Sort(rows).Select(r => r.Name));
    }

    [Fact]
    public void Sort_ExplicitValueBetweenPanelSlots_LandsBetweenThem()
    {
        // 面板 [A(0), B(1), C(2)]；B 设为 500 应排在 A(0) 之后、C(2000) 之前
        var rows = new[]
        {
            new TaskRow("A", null, 0),
            new TaskRow("B", 500, 1),
            new TaskRow("C", null, 2)
        };

        Assert.Equal(["A", "B", "C"], Sort(rows).Select(r => r.Name));
    }

    [Fact]
    public void Sort_EqualEffectiveValues_StableByPanelThenInput()
    {
        var rows = new[]
        {
            new TaskRow("A", 10, 0),
            new TaskRow("B", 10, 1),
            new TaskRow("C", 10, 2)
        };

        Assert.Equal(["A", "B", "C"], Sort(rows).Select(r => r.Name));
        // 输入顺序颠倒，panelIndex 仍决定顺序
        Assert.Equal(["A", "B", "C"], Sort(rows.Reverse()).Select(r => r.Name));
    }

    [Fact]
    public void Sort_Empty_ReturnsEmpty()
    {
        Assert.Empty(TaskExecutionPriorityLogic.SortForExecution(Array.Empty<TaskRow>(), r => r.Priority, r => r.PanelIndex));
    }

    [Fact]
    public void ComputeExecutionOrder_ReturnsIndexPermutation()
    {
        int?[] priorities = [null, null, -3, null];
        // effective: [0, 1000, -3, 3000] → order [2,0,1,3]
        Assert.Equal([2, 0, 1, 3], TaskExecutionPriorityLogic.ComputeExecutionOrder(priorities));
    }

    // ---------- 操作 ----------

    [Fact]
    public void PinTop_SetsMinEffectiveMinusOne()
    {
        int?[] priorities = [null, null, null];
        // effective [0,1000,2000]; target 2 → -1
        var result = TaskExecutionPriorityLogic.ApplyOperation(priorities, 2, TaskExecutionPriorityLogic.Operation.PinTop);
        Assert.Equal([null, null, -1], result);
    }

    [Fact]
    public void PinTop_WithExplicitMin_UsesMinOfAllEffective()
    {
        int?[] priorities = [10, null, null];
        // effective [10,1000,2000]; target 2 → 9
        var result = TaskExecutionPriorityLogic.ApplyOperation(priorities, 2, TaskExecutionPriorityLogic.Operation.PinTop);
        Assert.Equal([10, null, 9], result);
        Assert.Equal(["C", "A", "B"], Sort([
            new TaskRow("A", result[0], 0),
            new TaskRow("B", result[1], 1),
            new TaskRow("C", result[2], 2)]).Select(r => r.Name));
    }

    [Fact]
    public void PinBottom_SetsMaxEffectivePlusOne()
    {
        int?[] priorities = [null, null, null];
        var result = TaskExecutionPriorityLogic.ApplyOperation(priorities, 0, TaskExecutionPriorityLogic.Operation.PinBottom);
        Assert.Equal([2001, null, null], result);
    }

    [Fact]
    public void MoveUp_SwapsWithPredecessorInExecutionOrder()
    {
        // 面板 A,B,C，C 设 -1 → 执行顺序 C,A,B。把 B(执行序第3)上移 → 与 A 交换有效值
        int?[] priorities = [null, null, -1];
        // effective [0,1000,-1]; order [2,0,1]; target 1(B) 前项是 A(0): B←0, A←1000
        var result = TaskExecutionPriorityLogic.ApplyOperation(priorities, 1, TaskExecutionPriorityLogic.Operation.MoveUp);
        Assert.Equal([1000, 0, -1], result);
        Assert.Equal(["C", "B", "A"], Sort([
            new TaskRow("A", result[0], 0),
            new TaskRow("B", result[1], 1),
            new TaskRow("C", result[2], 2)]).Select(r => r.Name));
    }

    [Fact]
    public void MoveUp_WithUnsetNeighbor_AssignsExplicitValueToNeighbor()
    {
        int?[] priorities = [null, null];
        // order [0,1]; target 1 up → predecessor 0 effective 0: result[1]=0, result[0]=1000
        var result = TaskExecutionPriorityLogic.ApplyOperation(priorities, 1, TaskExecutionPriorityLogic.Operation.MoveUp);
        Assert.Equal([1000, 0], result);
    }

    [Fact]
    public void MoveUp_FirstInExecutionOrder_NoChange()
    {
        int?[] priorities = [null, null];
        var result = TaskExecutionPriorityLogic.ApplyOperation(priorities, 0, TaskExecutionPriorityLogic.Operation.MoveUp);
        Assert.Equal([null, null], result);
    }

    [Fact]
    public void MoveUp_EqualEffectiveValues_UsesPredecessorMinusOne()
    {
        int?[] priorities = [5, 5];
        // order [0,1] (tie by panel); target 1 up → predecessor eff 5 == target eff 5 → 4
        var result = TaskExecutionPriorityLogic.ApplyOperation(priorities, 1, TaskExecutionPriorityLogic.Operation.MoveUp);
        Assert.Equal([5, 4], result);
    }

    [Fact]
    public void MoveDown_SwapsWithSuccessorInExecutionOrder()
    {
        // 面板 A,B,C，A 设 -1 → 执行顺序 A,B,C。把 A 下移 → 与 B 交换
        int?[] priorities = [-1, null, null];
        // effective [-1,1000,2000]; order [0,1,2]; target 0 down → A←1000, B←-1
        var result = TaskExecutionPriorityLogic.ApplyOperation(priorities, 0, TaskExecutionPriorityLogic.Operation.MoveDown);
        Assert.Equal([1000, -1, null], result);
        Assert.Equal(["B", "A", "C"], Sort([
            new TaskRow("A", result[0], 0),
            new TaskRow("B", result[1], 1),
            new TaskRow("C", result[2], 2)]).Select(r => r.Name));
    }

    [Fact]
    public void MoveDown_LastInExecutionOrder_NoChange()
    {
        int?[] priorities = [null, null];
        var result = TaskExecutionPriorityLogic.ApplyOperation(priorities, 1, TaskExecutionPriorityLogic.Operation.MoveDown);
        Assert.Equal([null, null], result);
    }

    [Fact]
    public void MoveDown_EqualEffectiveValues_UsesSuccessorPlusOne()
    {
        int?[] priorities = [5, 5];
        // order [0,1]; target 0 down → successor eff 5 == target eff 5 → 6
        var result = TaskExecutionPriorityLogic.ApplyOperation(priorities, 0, TaskExecutionPriorityLogic.Operation.MoveDown);
        Assert.Equal([6, 5], result);
    }

    [Fact]
    public void Clear_SetsNull()
    {
        int?[] priorities = [-7, null];
        var result = TaskExecutionPriorityLogic.ApplyOperation(priorities, 0, TaskExecutionPriorityLogic.Operation.Clear);
        Assert.Equal([null, null], result);
    }

    [Fact]
    public void ApplyOperation_OutOfRange_NoChange()
    {
        int?[] priorities = [null, null];
        Assert.Equal([null, null], TaskExecutionPriorityLogic.ApplyOperation(priorities, -1, TaskExecutionPriorityLogic.Operation.PinTop));
        Assert.Equal([null, null], TaskExecutionPriorityLogic.ApplyOperation(priorities, 2, TaskExecutionPriorityLogic.Operation.PinTop));
    }

    [Fact]
    public void CanMoveUpDown_ReflectsExecutionRanks()
    {
        int?[] priorities = [null, -1, null];
        // order [1,0,2]
        Assert.False(TaskExecutionPriorityLogic.CanMoveUp(priorities, 1));
        Assert.True(TaskExecutionPriorityLogic.CanMoveDown(priorities, 1));
        Assert.True(TaskExecutionPriorityLogic.CanMoveUp(priorities, 2));
        Assert.False(TaskExecutionPriorityLogic.CanMoveDown(priorities, 2));
    }

    // ---------- 执行序号 ----------

    [Fact]
    public void ComputeExecutionRanks_ReturnsOneBasedRanksByPanelIndex()
    {
        int?[] priorities = [null, null, -1, null];
        // order [2,0,1,3] → ranks: idx0=2, idx1=3, idx2=1, idx3=4
        Assert.Equal([2, 3, 1, 4], TaskExecutionPriorityLogic.ComputeExecutionRanks(priorities));
    }

    [Fact]
    public void ComputeExecutionRanks_Empty_ReturnsEmpty()
    {
        Assert.Empty(TaskExecutionPriorityLogic.ComputeExecutionRanks(Array.Empty<int?>()));
    }

    [Fact]
    public void ComputeExecutionRanks_AllUnset_IsPanelOrder()
    {
        int?[] priorities = [null, null, null];
        Assert.Equal([1, 2, 3], TaskExecutionPriorityLogic.ComputeExecutionRanks(priorities));
    }

    // ---------- 固定全部 / 清除全部 ----------

    [Fact]
    public void PinAllToCurrentOrder_AssignsOneToNAndPreservesOrder()
    {
        int?[] priorities = [null, null, -1];
        var result = TaskExecutionPriorityLogic.PinAllToCurrentOrder(priorities);
        // order C(-1),A,B → C=1,A=2,B=3
        Assert.Equal([2, 3, 1], result);
        Assert.Equal([2, 3, 1], TaskExecutionPriorityLogic.ComputeExecutionRanks(result));
        Assert.Equal(TaskExecutionPriorityLogic.ComputeExecutionOrder(priorities),
            TaskExecutionPriorityLogic.ComputeExecutionOrder(result));
    }

    [Fact]
    public void ClearAll_AllNull()
    {
        var result = TaskExecutionPriorityLogic.ClearAll(3);
        Assert.Equal(new int?[] { null, null, null }, result);
        Assert.Empty(TaskExecutionPriorityLogic.ClearAll(0));
    }

    // ---------- JSON 往返 ----------

    [Fact]
    public void MaaInterfaceTask_Priority_SurvivesJsonRoundTrip()
    {
        var task = new MaaInterface.MaaInterfaceTask
        {
            Name = "TaskA",
            Entry = "EntryA",
            Priority = -3
        };

        var json = JsonConvert.SerializeObject(task);
        Assert.Contains("\"priority\":-3", json);

        var restored = JsonConvert.DeserializeObject<MaaInterface.MaaInterfaceTask>(json);
        Assert.NotNull(restored);
        Assert.Equal(-3, restored!.Priority);

        // Clone() 是 JSON 往返，也应保留
        var cloned = task.Clone();
        Assert.Equal(-3, cloned.Priority);

        // 未设置时保持 null（与 Remark 等 config-only 字段一致，null 也照常写出）
        var unset = new MaaInterface.MaaInterfaceTask { Name = "TaskB", Entry = "EntryB" };
        var unsetJson = JsonConvert.SerializeObject(unset);
        Assert.Contains("\"priority\":null", unsetJson);
        var restoredUnset = JsonConvert.DeserializeObject<MaaInterface.MaaInterfaceTask>(unsetJson);
        Assert.NotNull(restoredUnset);
        Assert.Null(restoredUnset!.Priority);
        Assert.Null(unset.Clone().Priority);
    }
}
