using MFAAvalonia.Helper;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>
/// P-163 分组收起的回归测试：容器可见性必须同时考虑“任务是否被当前资源支持”，
/// 否则被收起的分组会留下空但可见的容器（大片空白）。
/// </summary>
public class TaskQueueLayoutLogicTests
{
    [Fact]
    public void ContainerVisible_SupportedExpandedRow_Visible()
    {
        Assert.True(TaskQueueLayoutLogic.IsQueueContainerVisible(isTaskSupported: true, isGroupHeader: false, isGroupCollapsed: false));
    }

    [Fact]
    public void ContainerVisible_SupportedCollapsedRow_Hidden()
    {
        Assert.False(TaskQueueLayoutLogic.IsQueueContainerVisible(isTaskSupported: true, isGroupHeader: false, isGroupCollapsed: true));
    }

    [Fact]
    public void ContainerVisible_SupportedCollapsedHeader_Visible()
    {
        Assert.True(TaskQueueLayoutLogic.IsQueueContainerVisible(isTaskSupported: true, isGroupHeader: true, isGroupCollapsed: true));
    }

    [Fact]
    public void ContainerVisible_UnsupportedCollapsedHeader_StillHidden()
    {
        // P-163 本体：code-behind 的局部值覆盖让这一行永远可见，收起后留下空容器。
        Assert.False(TaskQueueLayoutLogic.IsQueueContainerVisible(isTaskSupported: false, isGroupHeader: true, isGroupCollapsed: true));
    }

    [Fact]
    public void ContainerVisible_UnsupportedExpandedRow_Hidden()
    {
        Assert.False(TaskQueueLayoutLogic.IsQueueContainerVisible(isTaskSupported: false, isGroupHeader: false, isGroupCollapsed: false));
    }

    [Fact]
    public void GroupHeaders_Contiguous_OneHeaderPerRun()
    {
        var headers = TaskQueueLayoutLogic.ComputeGroupHeaders(["A", "A", "A", "B", "B"]);

        Assert.Equal([true, false, false, true, false], headers);
    }

    [Fact]
    public void GroupHeaders_NonContiguous_MarksOnlyFirstOccurrence()
    {
        // P-162：允许跨组拖放后组序可能非连续（A,B,A,B），每组只出一次表头。
        var headers = TaskQueueLayoutLogic.ComputeGroupHeaders(["A", "B", "A", "B"]);

        Assert.Equal([true, true, false, false], headers);
    }

    [Fact]
    public void GroupHeaders_WithoutGroups_StaysFlat()
    {
        var headers = TaskQueueLayoutLogic.ComputeGroupHeaders([null, null]);

        Assert.Equal([false, false], headers);
    }

    [Fact]
    public void GroupHeaders_UngroupedDoesNotSwallowNextGroupHeader()
    {
        var headers = TaskQueueLayoutLogic.ComputeGroupHeaders([null, "A", "A"]);

        Assert.Equal([false, true, false], headers);
    }
}
