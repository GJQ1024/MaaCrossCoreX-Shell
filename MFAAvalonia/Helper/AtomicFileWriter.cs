using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;

namespace MFAAvalonia.Helper;

/// <summary>
/// 配置文件写盘工具：同路径串行化 + 临时文件原子替换。
/// 直接 File.WriteAllText 在“切换设备 / 启动任务 / 界面保存”并发时会撞上
/// "The process cannot access the file because it is being used by another process"，
/// 结果是用户的配置改动被静默丢弃。
///
/// 契约：成功返回即内容已完整落盘；抛异常时目标文件保持调用前的内容，
/// 不产生半截文件，下一次写入会顺带清理崩溃残留的 .tmp。
/// </summary>
public static class AtomicFileWriter
{
    private const int MaxAttempts = 8;
    private const int RetryDelayStepMs = 20;
    private const int MaxRetryDelayMs = 120;

    /// <summary>超过这个年龄的 .tmp 视为崩溃残留（正在写入的临时文件寿命是毫秒级）。</summary>
    private static readonly TimeSpan StaleTempAge = TimeSpan.FromHours(1);

    /// <summary>
    /// 非致命问题的观测点（目标带只读属性被清掉、残留 .tmp 清理失败等）。
    /// 本类不能直接引用 LoggerHelper：单测工程只 link 了这一个文件，
    /// 由 JsonHelper 的静态构造订阅后转发到日志。未订阅时静默。
    /// </summary>
    public static event Action<string>? WarningReported;

    private static readonly ConcurrentDictionary<string, object> Gates =
        new(StringComparer.OrdinalIgnoreCase);

    public static void WriteAllText(string filePath, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var fullPath = Path.GetFullPath(filePath);
        var gate = Gates.GetOrAdd(fullPath, static _ => new object());

        lock (gate)
        {
            var directory = Path.GetDirectoryName(fullPath) ?? string.Empty;
            if (directory.Length > 0 && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                // 临时文件必须在目标同卷同目录，否则 Replace/Move 会退化成“拷贝 + 删除”，
                // 那条路径上没有原子性，宕机会留下半截配置。跨卷时明确失败，不静默降级。
                AssertSameVolume(fullPath, tempPath);

                // 只读属性会让 Replace/Move 一直失败并耗光重试；先摘掉，摘不掉就交给重试去报错。
                ClearReadOnly(fullPath);

                // 清掉上次崩溃留下的临时文件，避免配置目录无限堆积。
                SweepStaleTemps(directory);

                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        File.WriteAllText(tempPath, content);

                        if (File.Exists(fullPath))
                        {
                            // 同目录同卷，NTFS 上是原子替换；读取方要么看到旧文件，要么看到新文件。
                            try
                            {
                                File.Replace(tempPath, fullPath, null, ignoreMetadataErrors: true);
                            }
                            catch (FileNotFoundException)
                            {
                                // Exists 与 Replace 之间目标被删掉（迁移 / 删除实例并发），退化成 Move。
                                File.Move(tempPath, fullPath);
                            }
                        }
                        else
                        {
                            File.Move(tempPath, fullPath);
                        }

                        return;
                    }
                    catch (IOException) when (attempt < MaxAttempts)
                    {
                        Thread.Sleep(RetryDelay(attempt));
                    }
                    catch (UnauthorizedAccessException) when (attempt < MaxAttempts)
                    {
                        Thread.Sleep(RetryDelay(attempt));
                    }
                }
            }
            finally
            {
                TryDelete(tempPath);
            }
        }
    }

    // 退避：20/40/60/80/100/120/120/120 ms，累计约 660ms，比原来 20*1..20*6=420ms 更能扛住瞬时占用
    private static int RetryDelay(int attempt) => Math.Min(RetryDelayStepMs * attempt, MaxRetryDelayMs);

    private static void AssertSameVolume(string fullPath, string tempPath)
    {
        var destinationRoot = Path.GetPathRoot(fullPath);
        var tempRoot = Path.GetPathRoot(tempPath);
        if (!string.Equals(destinationRoot, tempRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"临时文件与目标文件不在同一卷，拒绝非原子写入：temp={tempPath}，destination={fullPath}");
        }
    }

    private static void ClearReadOnly(string fullPath)
    {
        try
        {
            var attributes = File.GetAttributes(fullPath);
            if ((attributes & FileAttributes.ReadOnly) == 0) return;

            File.SetAttributes(fullPath, attributes & ~FileAttributes.ReadOnly);
            WarningReported?.Invoke($"配置文件带只读属性，已清除后写入：{fullPath}");
        }
        catch (FileNotFoundException)
        {
            // 目标还不存在（首次写入），没有属性可清
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清不掉不算致命：后续写入会失败并走重试 / 抛给调用方
            WarningReported?.Invoke($"检查只读属性失败：{fullPath}：{ex.Message}");
        }
    }

    private static void SweepStaleTemps(string directory)
    {
        if (directory.Length == 0 || !Directory.Exists(directory)) return;

        var cutoff = DateTime.UtcNow - StaleTempAge;
        try
        {
            foreach (var candidate in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
            {
                // 不用 "*.tmp" 通配：Windows 上会把 .tmp1 之类的长扩展名也匹配进来
                if (!candidate.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;

                try
                {
                    if (File.GetLastWriteTimeUtc(candidate) > cutoff) continue;
                    File.Delete(candidate);
                }
                catch (IOException)
                {
                    // 正被其它写者 / 杀毒软件占用，下次再说
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // 清理失败不影响主流程，残留的 .tmp 不会覆盖任何配置
        }
    }
}
