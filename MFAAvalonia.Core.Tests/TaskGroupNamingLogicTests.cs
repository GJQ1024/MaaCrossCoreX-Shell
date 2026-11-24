using System.Linq;
using MFAAvalonia.Helper;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>
/// P-164 分组命名（重命名 / 新建 / 取消）的纯逻辑回归测试：
/// 名字规范化、当前分组清单、整组改名的规划、以及新名校验的边界（空 / 同旧名 / 超长）。
/// </summary>
public class TaskGroupNamingLogicTests
{
    // ---------- Normalize ----------

    [Fact]
    public void Normalize_TrimsAndCollapsesWhitespace()
    {
        Assert.Equal("A B", TaskGroupNamingLogic.Normalize("  A   B  "));
        Assert.Equal("A B", TaskGroupNamingLogic.Normalize("A\t\tB"));
    }

    [Fact]
    public void Normalize_TreatsFullWidthSpaceAsWhitespace()
    {
        // 全角空格（U+3000）也要被折叠，否则「主线\u3000A」与「主线 A」会变成两个组
        Assert.Equal("主线 A", TaskGroupNamingLogic.Normalize("\u3000主线\u3000\u3000A\u3000"));
    }

    [Fact]
    public void Normalize_ReturnsEmptyForBlankInput()
    {
        Assert.Equal(string.Empty, TaskGroupNamingLogic.Normalize(null));
        Assert.Equal(string.Empty, TaskGroupNamingLogic.Normalize(string.Empty));
        Assert.Equal(string.Empty, TaskGroupNamingLogic.Normalize("   "));
        Assert.Equal(string.Empty, TaskGroupNamingLogic.Normalize("\u3000 \u3000"));
    }

    [Fact]
    public void Normalize_KeepsCjkNameIntact()
    {
        Assert.Equal("日常任务", TaskGroupNamingLogic.Normalize(" 日常任务 "));
    }

    // ---------- Collect ----------

    [Fact]
    public void Collect_DeduplicatesAndKeepsFirstOccurrenceOrder()
    {
        var groups = TaskGroupNamingLogic.Collect(["B", "A", "B", null, " A ", "A"]);

        Assert.Equal(["B", "A"], groups);
    }

    [Fact]
    public void Collect_SkipsBlankEntries()
    {
        var groups = TaskGroupNamingLogic.Collect([null, "", "   ", "\u3000"]);

        Assert.Empty(groups);
    }

    [Fact]
    public void Collect_NullInput_ReturnsEmpty()
    {
        Assert.Empty(TaskGroupNamingLogic.Collect(null));
    }

    [Fact]
    public void Collect_TreatsWhitespaceVariantsAsSameGroup()
    {
        // 回归：同一组的名字经过拖放 / 旧配置可能带不同空白，不能重复出现在「移动到分组」里
        var groups = TaskGroupNamingLogic.Collect(["A", "  A", "A  "]);

        Assert.Equal(["A"], groups);
    }

    // ---------- PlanRename ----------

    [Fact]
    public void PlanRename_RenamesEveryItemOfOldGroup()
    {
        var plan = TaskGroupNamingLogic.PlanRename(["A", "B", "A", null], "A", "C");

        Assert.Equal(["C", "B", "C", null], plan);
    }

    [Fact]
    public void PlanRename_MergesWhenNewNameAlreadyExists()
    {
        // A 改名成已存在的 B ⇒ 等于两组并成一组，顺序就是 B 首次出现的位置
        var plan = TaskGroupNamingLogic.PlanRename(["A", "B", "A"], "A", "B");

        Assert.Equal(["B", "B", "B"], plan);
    }

    [Fact]
    public void PlanRename_LeavesQueueUntouchedWhenOldGroupIsMissing()
    {
        var plan = TaskGroupNamingLogic.PlanRename(["A", "B", null], "X", "Y");

        Assert.Equal(["A", "B", null], plan);
    }

    [Fact]
    public void PlanRename_KeepsNullEntriesWhenQueueHasNoGroups()
    {
        var plan = TaskGroupNamingLogic.PlanRename([null, null, null], "A", "B");

        Assert.Equal([null, null, null], plan);
    }

    [Fact]
    public void PlanRename_EmptyTargetKeepsEverything()
    {
        // 交互层已挡住空名；纯逻辑再兜一次底，不能把组名改成空串（那等于取消分组）
        var plan = TaskGroupNamingLogic.PlanRename(["A", "B"], "A", "   ");

        Assert.Equal(["A", "B"], plan);
    }

    [Fact]
    public void PlanRename_EmptySourceKeepsEverything()
    {
        var plan = TaskGroupNamingLogic.PlanRename(["A", null], null, "B");

        Assert.Equal(["A", null], plan);
    }

    [Fact]
    public void PlanRename_MatchesNamesIgnoringSurroundingWhitespace()
    {
        var plan = TaskGroupNamingLogic.PlanRename(["  A  ", "A"], "A", "B");

        Assert.Equal(["B", "B"], plan);
    }

    [Fact]
    public void PlanRename_NullInput_ReturnsEmpty()
    {
        Assert.Empty(TaskGroupNamingLogic.PlanRename(null, "A", "B"));
    }

    [Fact]
    public void PlanRename_PreservesLengthAndOrder()
    {
        var groups = new string?[] { "A", "B", null, "C", "A" };
        var plan = TaskGroupNamingLogic.PlanRename(groups, "A", "D");

        Assert.Equal(groups.Length, plan.Count);
        Assert.Equal(["D", "B", null, "C", "D"], plan);
    }

    // ---------- IsValidNewName ----------

    [Fact]
    public void IsValidNewName_RejectsEmptyOrWhitespace()
    {
        Assert.False(TaskGroupNamingLogic.IsValidNewName(null, null));
        Assert.False(TaskGroupNamingLogic.IsValidNewName("", "A"));
        Assert.False(TaskGroupNamingLogic.IsValidNewName("   ", "A"));
        Assert.False(TaskGroupNamingLogic.IsValidNewName("\u3000", null));
    }

    [Fact]
    public void IsValidNewName_RejectsNameEqualToCurrentGroup()
    {
        Assert.False(TaskGroupNamingLogic.IsValidNewName("A", "A"));
        // 规范化后相同也算没改
        Assert.False(TaskGroupNamingLogic.IsValidNewName("  A ", "A"));
    }

    [Fact]
    public void IsValidNewName_RejectsTooLongName()
    {
        var tooLong = new string('组', TaskGroupNamingLogic.MaxGroupNameLength + 1);

        Assert.False(TaskGroupNamingLogic.IsValidNewName(tooLong, null));
    }

    [Fact]
    public void IsValidNewName_AcceptsNameAtLengthLimit()
    {
        var atLimit = new string('组', TaskGroupNamingLogic.MaxGroupNameLength);

        Assert.True(TaskGroupNamingLogic.IsValidNewName(atLimit, null));
    }

    [Fact]
    public void IsValidNewName_AcceptsNormalNewName()
    {
        Assert.True(TaskGroupNamingLogic.IsValidNewName(" 主线 ", null));
        Assert.True(TaskGroupNamingLogic.IsValidNewName("B", "A"));
    }

    // ---------- SameGroup ----------

    [Fact]
    public void SameGroup_TreatsNullAndBlankAsSameUngrouped()
    {
        Assert.True(TaskGroupNamingLogic.SameGroup(null, null));
        Assert.True(TaskGroupNamingLogic.SameGroup(null, "   "));
        Assert.False(TaskGroupNamingLogic.SameGroup(null, "A"));
    }

    [Fact]
    public void SameGroup_ComparesNormalizedNames()
    {
        Assert.True(TaskGroupNamingLogic.SameGroup(" A  B ", "A B"));
        Assert.False(TaskGroupNamingLogic.SameGroup("A B", "AB"));
    }
}
