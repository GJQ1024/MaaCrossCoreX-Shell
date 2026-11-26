using MFAAvalonia.Helper;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>
/// P-048 回归锁：壳层把 pretask 失败误报成「任务已全部完成」。
/// 真实触发链（当前源码可达）：
///   RootView.LoadUI → 入队「连接检测」→ Processor.Start(onlyStart:true)
///   → ExecuteTasks 跑「连接检测」→ TestConnecting → GetTaskerAsync → InitializeMaaTasker
///   → RunPreTasksAsync 抛异常 → catch 返回 (null, true, false) → TestConnecting 吞掉 → 该 MFATask SUCCEEDED
///   → ExecuteTasks 把 Status 收敛成 SUCCEEDED → DisplayTaskCompletionMessage 落 else 分支
///   → 日志「任务已全部完成！(用时 …)」，而 pretask 已失败、任务一条都没提交给 MaaFW。
/// 播报分类必须由纯函数决定，且 pretask 失败时绝不许播「全部完成」。
/// </summary>
public class TaskCompletionAnnouncementTests
{
    [Fact]
    public void PretaskFailed_And_StatusSucceeded_MustAnnounceFailure()
    {
        var announcement = TaskCompletionAnnouncementResolver.Resolve(TaskRunStatus.Succeeded, pretaskFailedThisRun: true);

        Assert.Equal(TaskCompletionAnnouncement.Failed, announcement);
    }

    [Fact]
    public void PretaskFailed_And_StatusFailed_MustAnnounceFailure()
    {
        var announcement = TaskCompletionAnnouncementResolver.Resolve(TaskRunStatus.Failed, pretaskFailedThisRun: true);

        Assert.Equal(TaskCompletionAnnouncement.Failed, announcement);
    }

    [Fact]
    public void PretaskSucceeded_And_StatusSucceeded_MustAnnounceCompleted()
    {
        var announcement = TaskCompletionAnnouncementResolver.Resolve(TaskRunStatus.Succeeded, pretaskFailedThisRun: false);

        Assert.Equal(TaskCompletionAnnouncement.Completed, announcement);
    }

    [Fact]
    public void PretaskSucceeded_And_StatusFailed_MustAnnounceFailure()
    {
        var announcement = TaskCompletionAnnouncementResolver.Resolve(TaskRunStatus.Failed, pretaskFailedThisRun: false);

        Assert.Equal(TaskCompletionAnnouncement.Failed, announcement);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StatusStopped_MustAnnounceStopped(bool pretaskFailedThisRun)
    {
        var announcement = TaskCompletionAnnouncementResolver.Resolve(TaskRunStatus.Stopped, pretaskFailedThisRun);

        Assert.Equal(TaskCompletionAnnouncement.Stopped, announcement);
    }

    [Theory]
    [InlineData(TaskRunStatus.NotStarted, true)]
    [InlineData(TaskRunStatus.NotStarted, false)]
    [InlineData(TaskRunStatus.Stopping, true)]
    [InlineData(TaskRunStatus.Stopping, false)]
    public void NonTerminalStatus_MustNeverAnnounceCompleted(TaskRunStatus status, bool pretaskFailedThisRun)
    {
        var announcement = TaskCompletionAnnouncementResolver.Resolve(status, pretaskFailedThisRun);

        // 非终态（未开始 / 正在停止）不许播「全部完成」；按「已停止」收口。
        Assert.Equal(TaskCompletionAnnouncement.Stopped, announcement);
    }

    [Theory]
    [InlineData(TaskRunStatus.Succeeded)]
    [InlineData(TaskRunStatus.Failed)]
    [InlineData(TaskRunStatus.Stopped)]
    [InlineData(TaskRunStatus.NotStarted)]
    [InlineData(TaskRunStatus.Stopping)]
    public void PretaskFailed_RunIsNeverAnnouncedAsCompleted(TaskRunStatus status)
    {
        var announcement = TaskCompletionAnnouncementResolver.Resolve(status, pretaskFailedThisRun: true);

        Assert.NotEqual(TaskCompletionAnnouncement.Completed, announcement);
    }
}
