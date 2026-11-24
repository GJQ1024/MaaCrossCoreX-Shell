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

    // ---- P-164 方案 C：「未分组」分区表头 ----

    [Fact]
    public void GroupHeaders_UngroupedRunAfterGroup_GetsUngroupedHeader()
    {
        // 「周常」组后面跟着 3 个没归类的任务：这里必须给出一个「未分组」表头，
        // 否则它们看起来像是周常组的一部分。
        var headers = TaskQueueLayoutLogic.ComputeGroupHeaders(["周常", "周常", null, null, null]);

        Assert.Equal([true, false, true, false, false], headers);
    }

    [Fact]
    public void GroupHeaders_EachUngroupedRun_GetsItsOwnHeader()
    {
        var headers = TaskQueueLayoutLogic.ComputeGroupHeaders(["A", null, "A", null]);

        Assert.Equal([true, true, false, true], headers);
    }

    [Fact]
    public void GroupHeaders_UngroupedRunAtTop_StaysUnlabelled()
    {
        // 贴着列表顶部的那一段（启动游戏这类默认位置）不加表头，保持原观感。
        var headers = TaskQueueLayoutLogic.ComputeGroupHeaders([null, "A", null]);

        Assert.Equal([false, true, true], headers);
    }

    [Fact]
    public void GroupCollapsible_OnlyNamedGroupHeader()
    {
        Assert.True(TaskQueueLayoutLogic.IsGroupCollapsible(isGroupHeader: true, groupName: "日常"));
        Assert.False(TaskQueueLayoutLogic.IsGroupCollapsible(isGroupHeader: true, groupName: null));
        Assert.False(TaskQueueLayoutLogic.IsGroupCollapsible(isGroupHeader: true, groupName: "   "));
        Assert.False(TaskQueueLayoutLogic.IsGroupCollapsible(isGroupHeader: false, groupName: "日常"));
    }
}
