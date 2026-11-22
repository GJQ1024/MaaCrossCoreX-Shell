using System;
using Newtonsoft.Json;

namespace MFAAvalonia.Helper;

/// <summary>P-149：配置读取的结果状态。Missing（没这个键）与 Corrupt（有这个键但读不出来）必须可区分。</summary>
public enum ConfigReadStatus
{
    Ok,
    Missing,
    Corrupt,
}

/// <summary>
/// P-149：把配置里的原始值读成 T，并把「没这个键」和「有但读不出来」分开报。
/// 不依赖 Avalonia / LoggerHelper，方便单测直接覆盖；日志由调用方（MFAConfiguration /
/// InstanceConfiguration）按自己已有的诊断通道记录。
/// </summary>
public static class ConfigValueReader
{
    /// <summary>
    /// keyPresent=false → Missing（旧实现里与读坏同形，正是 P-149 的根因）；
    /// 反序列化/序列化失败或结果为 null → Corrupt，异常放进 error，不向上抛。
    /// </summary>
    public static bool TryRead<T>(bool keyPresent, object? data, out T output, out ConfigReadStatus status,
        out Exception? error, params JsonConverter[] valueConverters)
    {
        output = default!;
        error = null;

        if (!keyPresent)
        {
            status = ConfigReadStatus.Missing;
            return false;
        }

        string json;
        try
        {
            json = data is null ? "null" : JsonConvert.SerializeObject(data);
        }
        catch (Exception ex)
        {
            status = ConfigReadStatus.Corrupt;
            error = ex;
            return false;
        }

        try
        {
            var settings = new JsonSerializerSettings();
            if (valueConverters != null)
            {
                foreach (var converter in valueConverters)
                {
                    if (converter != null)
                        settings.Converters.Add(converter);
                }
            }

            var value = JsonConvert.DeserializeObject<T>(json, settings);
            if (value is null)
            {
                status = ConfigReadStatus.Corrupt;
                error = new JsonSerializationException($"配置值解析为 null（原文 {Truncate(json)}）");
                return false;
            }

            output = value;
            status = ConfigReadStatus.Ok;
            return true;
        }
        catch (Exception ex)
        {
            status = ConfigReadStatus.Corrupt;
            error = ex;
            return false;
        }
    }

    private static string Truncate(string text)
    {
        const int max = 120;
        var single = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return single.Length <= max ? single : single[..max] + "…";
    }
}
