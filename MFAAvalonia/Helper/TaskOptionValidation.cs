using System;
using System.Collections.Generic;
using System.Linq;
using MFAAvalonia.Extensions.MaaFW;

namespace MFAAvalonia.Helper;

/// <summary>P-181：单个任务里某一项选项的校验失败（结构化，可直接上面板）。</summary>
public sealed record TaskOptionIssue(string OptionPath, string Message);

/// <summary>P-181：一个任务的全部校验失败项。</summary>
public sealed class TaskValidationFailure
{
    public TaskValidationFailure(string taskName, IReadOnlyList<TaskOptionIssue> issues)
    {
        TaskName = taskName;
        Issues = issues;
    }

    public string TaskName { get; }

    public IReadOnlyList<TaskOptionIssue> Issues { get; }

    /// <summary>面板上一行显示用的短文案：选项路径：原因。</summary>
    public string Describe() =>
        string.Join("；", Issues.Select(issue => issue.OptionPath + "：" + issue.Message));

    /// <summary>面板 ItemsControl 绑定用（Avalonia 不能直接绑方法）。</summary>
    public string Summary => Describe();

    /// <summary>面板一行完整文案：任务名：选项 › 字段：原因。</summary>
    public string Display => TaskName + "：" + Describe();

    public override string ToString() => TaskName + "｜" + Describe();
}

/// <summary>P-181：待校验的一个任务（显示名 + 选项树），只带校验需要的最小信息。</summary>
public readonly record struct TaskOptionCandidate(
    string TaskName,
    IReadOnlyList<MaaInterface.MaaInterfaceSelectOption>? Options);

/// <summary>
/// P-181：启动前的任务选项校验。
/// 规则与旧实现一致（input 的 verify 正则 + 选中 case 的 sub_options 白名单过滤），
/// 区别是按任务收集、跨任务聚合，供面板逐条列出，而不是命中第一个就整队放弃。
/// </summary>
public static class TaskOptionValidator
{
    /// <summary>按任务收集失败项；合法任务不出现在结果里。</summary>
    public static IReadOnlyList<TaskValidationFailure> CollectFailures(
        IEnumerable<TaskOptionCandidate> candidates,
        Func<string, MaaInterface.MaaInterfaceOption?> resolveOption)
    {
        var failures = new List<TaskValidationFailure>();
        foreach (var candidate in candidates)
        {
            var issues = CollectIssues(candidate.Options, resolveOption);
            if (issues.Count > 0)
                failures.Add(new TaskValidationFailure(candidate.TaskName, issues));
        }

        return failures;
    }

    /// <summary>递归收集一个任务选项树里的失败项；解析不到定义的选项直接跳过（与旧实现一致）。</summary>
    public static IReadOnlyList<TaskOptionIssue> CollectIssues(
        IEnumerable<MaaInterface.MaaInterfaceSelectOption>? options,
        Func<string, MaaInterface.MaaInterfaceOption?> resolveOption,
        string? parentPath = null)
    {
        var issues = new List<TaskOptionIssue>();
        if (options == null) return issues;

        foreach (var selectOption in options)
        {
            if (selectOption == null || string.IsNullOrEmpty(selectOption.Name)) continue;
            var optDef = resolveOption(selectOption.Name);
            if (optDef == null) continue;

            var name = DisplayName(optDef, selectOption);
            var path = string.IsNullOrEmpty(parentPath) ? name : parentPath + " › " + name;

            if (optDef.IsInput)
            {
                var inputIssues = CollectInputIssues(optDef, selectOption.Data, path);
                issues.AddRange(inputIssues);
                // 旧实现命中 input 错误后就不再检查该选项的子选项，这里保持一致。
                if (inputIssues.Count > 0) continue;
            }

            issues.AddRange(CollectSubIssues(selectOption, optDef, resolveOption, path));
        }

        return issues;
    }

    private static List<TaskOptionIssue> CollectInputIssues(
        MaaInterface.MaaInterfaceOption optDef,
        Dictionary<string, string?>? data,
        string path)
    {
        var issues = new List<TaskOptionIssue>();
        if (optDef.Inputs == null) return issues;

        foreach (var input in optDef.Inputs)
        {
            if (string.IsNullOrEmpty(input.Name)) continue;
            var value = data != null && data.TryGetValue(input.Name, out var raw) ? raw ?? string.Empty : string.Empty;
            var result = optDef.ValidateInput(input.Name, value);
            if (!result.IsValid)
                issues.Add(new TaskOptionIssue(FieldPath(path, input), result.ErrorMessage ?? string.Empty));
        }

        return issues;
    }

    private static string FieldPath(string path, MaaInterface.MaaInterfaceOptionInput input) =>
        path + "." + (string.IsNullOrEmpty(input.Label) ? input.Name ?? string.Empty : input.Label);

    private static IEnumerable<TaskOptionIssue> CollectSubIssues(
        MaaInterface.MaaInterfaceSelectOption selectOption,
        MaaInterface.MaaInterfaceOption optDef,
        Func<string, MaaInterface.MaaInterfaceOption?> resolveOption,
        string path)
    {
        if (selectOption.SubOptions is not { Count: > 0 } || optDef.Cases == null) yield break;

        var index = selectOption.Index ?? 0;
        if (index < 0 || index >= optDef.Cases.Count) yield break;

        var selectedCase = optDef.Cases[index];
        if (selectedCase.Option is not { Count: > 0 }) yield break;

        var activeNames = new HashSet<string>(selectedCase.Option);
        var activeSubOptions = selectOption.SubOptions.Where(sub => activeNames.Contains(sub.Name ?? string.Empty));
        foreach (var issue in CollectIssues(activeSubOptions, resolveOption, path))
            yield return issue;
    }

    private static string DisplayName(MaaInterface.MaaInterfaceOption optDef, MaaInterface.MaaInterfaceSelectOption selectOption) =>
        string.IsNullOrEmpty(optDef.DisplayName) ? selectOption.Name ?? string.Empty : optDef.DisplayName;
}
