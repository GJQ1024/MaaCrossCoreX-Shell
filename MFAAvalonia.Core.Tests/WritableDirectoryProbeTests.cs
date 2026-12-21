using MFAAvalonia.Helper;
using System;
using System.IO;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>
/// P0 回归：安装目录不可写时必须在启动阶段抛出带路径和处理建议的异常，
/// 不能静默继续到任务侧只报「读不到壳当前连接的设备」。
/// </summary>
public class WritableDirectoryProbeTests
{
    [Fact]
    public void EnsureWritable_CreatesMissingDirectoryAndLeavesNoProbeFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "mccx-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            var target = Path.Combine(root, "config");
            WritableDirectoryProbe.EnsureWritable(target, "配置");

            Assert.True(Directory.Exists(target));
            Assert.Empty(Directory.GetFiles(target));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void EnsureWritable_ExplainsPathPurposeAndSuggestion_WhenPathIsBlockedByFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "mccx-probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var blocker = Path.Combine(root, "blocked");
        File.WriteAllText(blocker, "x");
        var target = Path.Combine(blocker, "config");
        try
        {
            var ex = Assert.Throws<IOException>(() => WritableDirectoryProbe.EnsureWritable(target, "配置"));

            Assert.Contains("无法写入配置目录", ex.Message);
            Assert.Contains(target, ex.Message);
            Assert.Contains("当前用户可写", ex.Message);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
