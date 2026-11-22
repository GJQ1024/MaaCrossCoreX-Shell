using System;

namespace MFAAvalonia.Helper;

/// <summary>P-149：保存的 ADB 目标读成了什么。</summary>
public enum AdbTargetState
{
    /// <summary>没有保存目标（配置里没这个键）—— 允许走 P-132 的「扫描恰好 1 台」自动选中。</summary>
    None,

    /// <summary>本次运行内已经确定的目标（手动选择 / 刚被扫描确认过）。</summary>
    InMemory,

    /// <summary>配置里的保存目标读出来了。</summary>
    Saved,

    /// <summary>配置里有这个键，但读不出来 —— 硬失败，绝不允许自动选中。</summary>
    Corrupt,
}

public readonly record struct AdbTargetOutcome(AdbTargetState State, DeviceGateTarget? Saved, string? Warning)
{
    public bool IsCorrupt => State == AdbTargetState.Corrupt;

    /// <summary>是否拿到了可以拿去比对扫描结果的目标。</summary>
    public bool HasTarget => State is AdbTargetState.InMemory or AdbTargetState.Saved;
}

/// <summary>
/// P-149：把「保存目标读成什么」翻译成门禁策略。
/// 关键不变式：Corrupt ≠ None —— 读坏时必须硬失败，不能退化成「没配置目标」再自动选中。
/// </summary>
public static class AdbTargetPolicy
{
    /// <summary>读坏时必须出现的告警前缀（中文，供日志判读与回归 grep）。</summary>
    public const string CorruptWarningPrefix = "设备配置存在但无法解析（键=AdbDevice），为防连错目标已拒绝启动";

    public static AdbTargetOutcome Resolve(bool hasInMemoryTarget, bool rememberAdb, ConfigReadStatus savedStatus,
        DeviceGateTarget? saved, string? exceptionSummary = null)
    {
        // 本次运行内已经确认过的目标优先级最高，也和旧实现一致。
        if (hasInMemoryTarget)
            return new AdbTargetOutcome(AdbTargetState.InMemory, null, null);

        // 用户没开「记住 ADB 目标」时，配置里就算有坏值也与本次选择无关（旧行为：不读它）。
        if (!rememberAdb)
            return new AdbTargetOutcome(AdbTargetState.None, null, null);

        switch (savedStatus)
        {
            case ConfigReadStatus.Corrupt:
                return new AdbTargetOutcome(AdbTargetState.Corrupt, null, BuildCorruptWarning(exceptionSummary));
            case ConfigReadStatus.Ok when saved is { } target && target.HasSerial:
                return new AdbTargetOutcome(AdbTargetState.Saved, target, null);
            default:
                // Missing，或 ok 但保存目标没有序列号（旧实现也当没有目标）。
                return new AdbTargetOutcome(AdbTargetState.None, null, null);
        }
    }

    public static string BuildCorruptWarning(string? exceptionSummary) =>
        string.IsNullOrWhiteSpace(exceptionSummary)
            ? CorruptWarningPrefix
            : $"{CorruptWarningPrefix}（异常摘要：{exceptionSummary}）";

    /// <summary>异常摘要：单行、限长，避免把整段 JSON 打进日志。</summary>
    public static string SummarizeException(Exception? error)
    {
        if (error == null)
            return string.Empty;

        var message = (error.Message ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
        var text = string.IsNullOrEmpty(message) ? error.GetType().Name : $"{error.GetType().Name}: {message}";
        const int max = 200;
        return text.Length <= max ? text : text[..max] + "…";
    }
}
