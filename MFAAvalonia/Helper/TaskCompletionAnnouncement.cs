namespace MFAAvalonia.Helper;

/// <summary>任务结束播报的分类。</summary>
public enum TaskCompletionAnnouncement
{
    /// <summary>本次运行必须播「任务失败」。</summary>
    Failed,

    /// <summary>本次运行必须播「任务已停止」，绝不许播「全部完成」。</summary>
    Stopped,

    /// <summary>本次运行才能播「任务已全部完成」。</summary>
    Completed
}

/// <summary>
/// 与 MFATask.MFATaskStatus 一一对应的纯逻辑镜像。
/// 测试工程链接不了 MFATask.cs（它依赖 Avalonia/Logger），所以这里单独声明一份。
/// </summary>
public enum TaskRunStatus
{
    NotStarted,
    Stopping,
    Stopped,
    Succeeded,
    Failed
}

/// <summary>
/// P-048：把「任务结束状态 + 本次运行 pretask 是否失败」映射成播报分类。
/// 纯函数、无 Avalonia 依赖，供 MFAAvalonia.Core.Tests 回归。
/// </summary>
public static class TaskCompletionAnnouncementResolver
{
    /// <summary>
    /// 判定本次运行该播什么。
    /// 规则：
    /// 1. 非终态（NotStarted / Stopping）一律按「已停止」收口 —— 结束语绝不许是「全部完成」；
    /// 2. Status 为 Failed → 失败；
    /// 3. 本次运行 pretask 失败 → 失败（即使 Status 被上层收敛成 Succeeded；
    ///    这正是 P-048：pretask 失败后任务一条都没提交，却播「任务已全部完成」）；
    /// 4. 其余 Succeeded → 完成。
    /// </summary>
    public static TaskCompletionAnnouncement Resolve(TaskRunStatus status, bool pretaskFailedThisRun)
    {
        switch (status)
        {
            case TaskRunStatus.NotStarted:
            case TaskRunStatus.Stopping:
            case TaskRunStatus.Stopped:
                return TaskCompletionAnnouncement.Stopped;
            case TaskRunStatus.Failed:
                return TaskCompletionAnnouncement.Failed;
            case TaskRunStatus.Succeeded:
                return pretaskFailedThisRun
                    ? TaskCompletionAnnouncement.Failed
                    : TaskCompletionAnnouncement.Completed;
            default:
                // 未知状态按「已停止」处理：宁可少播一句成功，也不许假报完成。
                return TaskCompletionAnnouncement.Stopped;
        }
    }
}
