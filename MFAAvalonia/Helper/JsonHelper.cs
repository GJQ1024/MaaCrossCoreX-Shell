using Avalonia.Threading;
using MFAAvalonia.Extensions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Text;

namespace MFAAvalonia.Helper;

public static class JsonHelper
{
    static JsonHelper()
    {
        // AtomicFileWriter 不能直接依赖 LoggerHelper（单测工程只 link 了 AtomicFileWriter.cs），
        // 用事件把“清掉只读属性 / 拒绝跨卷写入”这类非致命问题接到日志上。
        // 局限：JsonHelper 首次被使用之前的告警会丢失，属可接受范围。
        AtomicFileWriter.WarningReported += message => LoggerHelper.Warn(message);
        // P-149：UInt64 标志枚举越界值被钳到 All 时也必须留痕（读配置不再因为越界整条失败）。
        EnumFlagsClamp.WarningReported += message => LoggerHelper.Warn(message);
    }

    // 加载JSON配置（自动处理线程问题，Newtonsoft.Json 反序列化到实体类时会自动忽略注释）
    public static T LoadJson<T>(string filePath, T defaultValue = default, params JsonConverter[] converters)
    {
        return LoadJson(filePath, defaultValue, null, converters);
    }

    public static T LoadJson<T>(string filePath, T defaultValue = default, Action? errorHandle = null, params JsonConverter[] converters)
    {
        try
        {
            EnsureDirectory(filePath);
            if (!File.Exists(filePath)) return defaultValue;

            // FileShare.ReadWrite | FileShare.Delete：读侧不能挡住写侧的原子替换。
            // 原来 File.ReadAllText 只给 FileShare.Read，与 AtomicFileWriter 的 File.Replace 互相打架，
            // 并发读取时会让保存失败（并被静默吞掉）。
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var json = reader.ReadToEnd();
            // Newtonsoft.Json 反序列化到实体类时会自动忽略注释，支持 JSONC 格式
            return TryDeserialize<T>(json, converters) ?? defaultValue;
        }
        catch (Exception ex) when (IsThreadAccessException(ex))
        {
            // 线程错误：切换到UI线程重试
            return DispatcherHelper.RunOnMainThread(() => LoadJson(filePath, defaultValue, errorHandle, converters));
        }
        catch (Exception ex)
        {
            errorHandle?.Invoke();
            LoggerHelper.Error($"配置加载失败：{Path.GetFileName(filePath)}", ex);
            return defaultValue;
        }
    }

    /// <summary>
    /// 最近一次保存失败的原因（文件名 + 异常类型 + Message + HResult）；保存成功后清空。
    /// 失败不再只写日志：调用方必须检查 SaveJson / SaveConfig 的返回值，
    /// 迁移、重命名、删除实例等流程在返回 false 时必须中止，绝不能删源数据。
    /// </summary>
    public static string? LastSaveError { get; private set; }

    // 保存JSON配置（自动处理线程问题），返回是否真的写进了磁盘
    public static bool SaveJson<T>(string filePath, T config, params JsonConverter[] converters)
    {
        try
        {
            EnsureDirectory(filePath);
            // 先尝试正常序列化
            var json = TrySerialize(config, converters);
            AtomicFileWriter.WriteAllText(filePath, json);
            LastSaveError = null;
            return true;
        }
        catch (Exception ex) when (IsThreadAccessException(ex))
        {
            // 线程错误：序列化 TaskItems 这类 UI 绑定集合必须在 UI 线程完成。
            // 这里同步派发（与 LoadJson 一致）而不是 Post：否则拿不到真实的保存结果，
            // 调用方就无法判断能不能删掉源数据。
            return DispatcherHelper.RunOnMainThread(() => SaveJson(filePath, config, converters));
        }
        catch (Exception ex)
        {
            LastSaveError = DescribeSaveFailure(filePath, ex);
            LoggerHelper.Error($"配置保存失败：{Path.GetFileName(filePath)}", ex);
            return false;
        }
    }

    // 辅助方法：把失败原因压成一行，交给调用方记日志 / 上报
    private static string DescribeSaveFailure(string filePath, Exception ex)
    {
        var inner = ex.InnerException is null
            ? string.Empty
            : $"；Inner={ex.InnerException.GetType().Name}: {ex.InnerException.Message}";
        return $"{Path.GetFileName(filePath)}：{ex.GetType().Name} (HResult=0x{ex.HResult:X8})：{ex.Message}{inner}";
    }

    // 加载配置（基于LoadJson）
    public static T LoadConfig<T>(string configName, T defaultValue = default, params JsonConverter[] converters)
    {
        var filePath = GetConfigPath(configName);
        return LoadJson(filePath, defaultValue, converters);
    }

    // 保存配置（基于SaveJson）
    public static bool SaveConfig<T>(string configName, T config, params JsonConverter[] converters)
    {
        var filePath = GetConfigPath(configName);
        return SaveJson(filePath, config, converters);
    }

    // 辅助方法：确保目录存在
    private static void EnsureDirectory(string filePath)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
            LoggerHelper.Info($"自动创建配置目录：{directory}");
        }
    }

    // 辅助方法：获取配置文件路径
    private static string GetConfigPath(string configName)
    {
        AppPaths.Initialize();
        if (!Directory.Exists(AppPaths.ConfigDirectory))
            Directory.CreateDirectory(AppPaths.ConfigDirectory);
        return Path.Combine(AppPaths.ConfigDirectory, $"{configName}.json");
    }

    // 辅助方法：尝试序列化（带线程错误检测）
    private static string TrySerialize<T>(T value, JsonConverter[] converters)
    {
        var settings = GetSerializerSettings(converters);
        return JsonConvert.SerializeObject(value, settings);
    }

    // 辅助方法：尝试反序列化（带线程错误检测）
    private static T? TryDeserialize<T>(string json, JsonConverter[] converters)
    {
        var settings = GetDeserializerSettings(converters);
        var token = JToken.Parse(json, new JsonLoadSettings
        {
            CommentHandling = CommentHandling.Ignore
        });
        return token.ToObject<T>(JsonSerializer.Create(settings));
    }

    // 辅助方法：创建JSON序列化设置
    private static JsonSerializerSettings GetSerializerSettings(JsonConverter[] converters)
    {
        var settings = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,
            NullValueHandling = NullValueHandling.Ignore,
            DefaultValueHandling = DefaultValueHandling.Ignore
        };
        if (converters is { Length: > 0 })
        {
            settings.Converters.AddRange(converters);
        }
        return settings;
    }
    
    private static JsonSerializerSettings GetDeserializerSettings(JsonConverter[] converters)
    {
        var settings = new JsonSerializerSettings();
        if (converters is { Length: > 0 })
        {
            settings.Converters.AddRange(converters);
        }
        return settings;
    }
    
    // 辅助方法：判断是否为线程访问错误
    private static bool IsThreadAccessException(Exception ex)
    {
        // 检查是否为Avalonia线程访问异常
        return ex is InvalidOperationException 
            && ex.Message.Contains("Call from invalid thread") 
            || (ex.InnerException != null && IsThreadAccessException(ex.InnerException));
    }
}
