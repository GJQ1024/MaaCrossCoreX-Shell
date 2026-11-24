using System;
using MFAAvalonia.Extensions.MaaFW;
using MFAAvalonia.Helper;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace MFAAvalonia.OptionDefaults.Tests;

/// <summary>P-181：任务选项校验必须「逐任务收集、逐项列全」，不许命中第一个失败就放弃整队。</summary>
public class TaskOptionValidationTests
{
    private static MaaInterface.MaaInterfaceOption InputOption(string name, params (string Field, string Verify)[] inputs) => new()
    {
        Name = name,
        Type = "input",
        Inputs = inputs
            .Select(input => new MaaInterface.MaaInterfaceOptionInput { Name = input.Field, Verify = input.Verify })
            .ToList()
    };

    private static MaaInterface.MaaInterfaceSelectOption Select(string name, Dictionary<string, string?>? data = null,
        int? index = null, List<MaaInterface.MaaInterfaceSelectOption>? subOptions = null) => new()
    {
        Name = name,
        Data = data,
        Index = index,
        SubOptions = subOptions
    };

    private static Func<string, MaaInterface.MaaInterfaceOption?> Resolver(
        params MaaInterface.MaaInterfaceOption[] definitions)
    {
        var map = definitions.ToDictionary(definition => definition.Name!, definition => definition);
        return name => map.TryGetValue(name, out var definition) ? definition : null;
    }

    [Fact]
    public void CollectsEveryInvalidInputInOneTaskInsteadOfStoppingAtTheFirst()
    {
        var definition = InputOption("订单好友", ("好友ID", "^\\d{4,20}$"), ("好友备注", "^\\d+$"));
        var task = new TaskOptionCandidate("订单", [Select("订单好友", new Dictionary<string, string?>
        {
            ["好友ID"] = "abc",
            ["好友备注"] = "xyz"
        })]);

        var failures = TaskOptionValidator.CollectFailures([task], Resolver(definition));

        var failure = Assert.Single(failures);
        Assert.Equal("订单", failure.TaskName);
        Assert.Equal(2, failure.Issues.Count);
        Assert.All(failure.Issues, issue => Assert.StartsWith("订单好友", issue.OptionPath));
    }

    [Fact]
    public void CollectsEveryInvalidOptionInOneTask()
    {
        var first = InputOption("好友ID项", ("好友ID", "^\\d+$"));
        var second = InputOption("房间号项", ("房间号", "^[A-Z]+$"));

        var task = new TaskOptionCandidate("基建", [
            Select("好友ID项", new Dictionary<string, string?> { ["好友ID"] = "abc" }),
            Select("房间号项", new Dictionary<string, string?> { ["房间号"] = "123" })
        ]);

        var failures = TaskOptionValidator.CollectFailures([task], Resolver(first, second));

        var failure = Assert.Single(failures);
        Assert.Equal(2, failure.Issues.Count);
        Assert.Contains(failure.Issues, issue => issue.OptionPath.StartsWith("好友ID项"));
        Assert.Contains(failure.Issues, issue => issue.OptionPath.StartsWith("房间号项"));
    }

    [Fact]
    public void CollectsFailuresFromEveryTaskAndLeavesValidTasksOut()
    {
        var definition = InputOption("好友ID项", ("好友ID", "^\\d+$"));
        var valid = new TaskOptionCandidate("合法任务", [
            Select("好友ID项", new Dictionary<string, string?> { ["好友ID"] = "12345" })
        ]);
        var invalid = new TaskOptionCandidate("非法任务", [
            Select("好友ID项", new Dictionary<string, string?> { ["好友ID"] = "abc" })
        ]);

        var failures = TaskOptionValidator.CollectFailures([valid, invalid], Resolver(definition));

        var failure = Assert.Single(failures);
        Assert.Equal("非法任务", failure.TaskName);
        Assert.DoesNotContain(failures, item => item.TaskName == "合法任务");
    }

    [Fact]
    public void CollectsFailuresFromEveryInvalidTaskInsteadOfStoppingAtTheFirst()
    {
        var definition = InputOption("好友ID项", ("好友ID", "^\\d+$"));
        var first = new TaskOptionCandidate("非法任务甲", [
            Select("好友ID项", new Dictionary<string, string?> { ["好友ID"] = "abc" })
        ]);
        var second = new TaskOptionCandidate("非法任务乙", [
            Select("好友ID项", new Dictionary<string, string?> { ["好友ID"] = "def" })
        ]);

        var failures = TaskOptionValidator.CollectFailures([first, second], Resolver(definition));

        Assert.Equal(2, failures.Count);
        Assert.Equal(new[] { "非法任务甲", "非法任务乙" }, failures.Select(item => item.TaskName).ToArray());
        Assert.All(failures, item => Assert.Single(item.Issues));
    }

    [Fact]
    public void OnlyWalksSubOptionsOfTheSelectedCase()
    {
        var parent = new MaaInterface.MaaInterfaceOption
        {
            Name = "模式",
            Type = "select",
            Cases =
            [
                new MaaInterface.MaaInterfaceOptionCase { Name = "甲", Option = ["子项甲"] },
                new MaaInterface.MaaInterfaceOptionCase { Name = "乙", Option = ["子项乙"] }
            ]
        };
        var childA = InputOption("子项甲", ("字段", "^\\d+$"));
        var childB = InputOption("子项乙", ("字段", "^\\d+$"));

        var task = new TaskOptionCandidate("任务", [
            Select("模式", index: 0, subOptions: [
                Select("子项甲", new Dictionary<string, string?> { ["字段"] = "abc" }),
                Select("子项乙", new Dictionary<string, string?> { ["字段"] = "abc" })
            ])
        ]);

        var failures = TaskOptionValidator.CollectFailures([task], Resolver(parent, childA, childB));

        var failure = Assert.Single(failures);
        var issue = Assert.Single(failure.Issues);
        Assert.Contains("模式", issue.OptionPath);
        Assert.Contains("子项甲", issue.OptionPath);
        Assert.DoesNotContain("子项乙", issue.OptionPath);
    }

    [Fact]
    public void IgnoresOptionsWithoutDefinition()
    {
        var task = new TaskOptionCandidate("任务", [
            Select("未知选项", new Dictionary<string, string?> { ["x"] = "y" })
        ]);

        Assert.Empty(TaskOptionValidator.CollectFailures([task], Resolver()));
    }

    [Fact]
    public void PassesWhenEveryInputIsValid()
    {
        var definition = InputOption("好友ID项", ("好友ID", "^\\d{4,20}$"));
        var task = new TaskOptionCandidate("订单", [
            Select("好友ID项", new Dictionary<string, string?> { ["好友ID"] = "12345678" })
        ]);

        Assert.Empty(TaskOptionValidator.CollectFailures([task], Resolver(definition)));
    }
}
