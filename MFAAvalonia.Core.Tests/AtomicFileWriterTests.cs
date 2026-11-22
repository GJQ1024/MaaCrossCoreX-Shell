using MFAAvalonia.Helper;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>
/// AtomicFileWriter 的行为契约（P-131 回归护栏）：
/// 写入要么完整成功，要么目标文件保持原样；任何分支都不许留下半截文件或 .tmp 残留。
/// 这些用例同时盯住“写失败被静默吞掉”的上游：SaveJson 的 false 只可能来自这里抛异常。
/// </summary>
// 类名不叫 AtomicFileWriterTests：该名字已被 AdbPathResolverTests.cs:145 里的既有测试类占用，
// 同名会触发 CS0101。这里只加用例、不改既有类，避免与并行子代理冲突。
public class AtomicFileWriterHardeningTests
{
    private const string OriginalJson = "{\"version\":1,\"note\":\"original\"}";

    [Fact]
    public void WriteAllText_CreatesFile_WhenMissing()
    {
        using var dir = new TempDirectory();
        // 目录也不存在：验证写入前会自动建目录
        var path = dir.Combine("nested", "config.json");

        AtomicFileWriter.WriteAllText(path, OriginalJson);

        Assert.True(File.Exists(path));
        Assert.Equal(OriginalJson, File.ReadAllText(path));
    }

    [Fact]
    public void WriteAllText_ReplacesExisting_KeepsContentAndNoTmpLeft()
    {
        using var dir = new TempDirectory();
        var path = dir.Combine("config.json");
        File.WriteAllText(path, OriginalJson);
        var updated = "{\"version\":2,\"note\":\"updated\"}";

        AtomicFileWriter.WriteAllText(path, updated);

        Assert.Equal(updated, File.ReadAllText(path));
        Assert.Empty(TempFiles(dir));
    }

    [Fact]
    public async Task WriteAllText_RetriesWhenTargetHeld_ThenEitherSucceedsOrLeavesOriginalIntact()
    {
        using var dir = new TempDirectory();
        var path = dir.Combine("config.json");
        File.WriteAllText(path, OriginalJson);
        var updated = "{\"version\":2,\"note\":\"retry\"}";

        Exception? failure = null;

        // FileShare.Read 不给 DELETE 权限 => 写方的 File.Replace 会撞共享冲突并进入重试。
        var holder = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var writer = Task.Run(() =>
            {
                try
                {
                    AtomicFileWriter.WriteAllText(path, updated);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            }, TestContext.Current.CancellationToken);

            // 重试窗口约 660ms，这里只占 200ms，正常情况下写方会在释放后成功
            await Task.Delay(200, TestContext.Current.CancellationToken);
            holder.Dispose();
            await writer;
        }
        finally
        {
            holder.Dispose();
        }

        var final = File.ReadAllText(path);
        Assert.True(final == OriginalJson || final == updated,
            $"目标文件内容被写坏（既不是旧内容也不是新内容）：{final}");

        if (failure is not null)
        {
            // 重试耗尽只允许是“被占用 / 无权限”，不允许是内容损坏
            Assert.True(failure is IOException or UnauthorizedAccessException, failure.ToString());
        }

        Assert.Empty(TempFiles(dir));
    }

    [Fact]
    public async Task WriteAllText_ConcurrentWriters_ResultIsValidJson()
    {
        using var dir = new TempDirectory();
        var path = dir.Combine("config.json");
        var payloads = Enumerable.Range(0, 20)
            .Select(i => $"{{ \"writer\": {i}, \"payload\": \"{new string('x', 64)}-{i}\" }}")
            .ToArray();

        await Task.WhenAll(payloads.Select(payload => Task.Run(() =>
            AtomicFileWriter.WriteAllText(path, payload))));

        var final = File.ReadAllText(path);
        using var document = JsonDocument.Parse(final); // 不是完整 JSON 会直接抛
        Assert.True(document.RootElement.TryGetProperty("writer", out var writer));
        Assert.InRange(writer.GetInt32(), 0, 19);
        Assert.Empty(TempFiles(dir));
    }

    [Fact]
    public void WriteAllText_StaleTmpSwept()
    {
        using var dir = new TempDirectory();
        var stale = dir.Combine("config.json.0123456789abcdef.tmp");
        File.WriteAllText(stale, "{}");
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddHours(-2));

        // 新鲜的 .tmp 属于正在写另一个文件的写者，必须留着
        var fresh = dir.Combine("config.json.fedcba9876543210.tmp");
        File.WriteAllText(fresh, "{}");

        AtomicFileWriter.WriteAllText(dir.Combine("config.json"), "{}");

        Assert.False(File.Exists(stale), "超过 1 小时的 .tmp 应被清扫");
        Assert.True(File.Exists(fresh), "新鲜的 .tmp 不得被误删");
    }

    [Fact]
    public void WriteAllText_ReadOnlyTarget_ClearsAttributeAndWrites()
    {
        using var dir = new TempDirectory();
        var path = dir.Combine("config.json");
        File.WriteAllText(path, OriginalJson);
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
        var updated = "{\"version\":3,\"note\":\"readonly\"}";

        AtomicFileWriter.WriteAllText(path, updated);

        Assert.Equal(updated, File.ReadAllText(path));
        Assert.Equal((FileAttributes)0, File.GetAttributes(path) & FileAttributes.ReadOnly);
        Assert.Empty(TempFiles(dir));
    }

    private static string[] TempFiles(TempDirectory dir) =>
        Directory.GetFiles(dir.Root, "*", SearchOption.TopDirectoryOnly)
            .Where(f => f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            .ToArray();

    private sealed class TempDirectory : IDisposable
    {
        public string Root { get; } = Path.Combine(
            Path.GetTempPath(),
            "dsh-atomic-writer-" + Guid.NewGuid().ToString("N"));

        public TempDirectory() => Directory.CreateDirectory(Root);

        public string Combine(params string[] parts) => Path.Combine(new[] { Root }.Concat(parts).ToArray());

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch
            {
                // 清理失败不影响断言结果
            }
        }
    }
}
