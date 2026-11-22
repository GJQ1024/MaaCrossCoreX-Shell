using MFAAvalonia.Helper.Converters;
using MaaFramework.Binding;
using Newtonsoft.Json;

namespace MFAAvalonia.Helper;

/// <summary>
/// P-149：AdbDevice 的读/写共用同一组转换器 —— 读能容忍越界值（钳到 All），写产出枚举名，
/// 保证「读 → 写 → 读」不会产生越界值。壳里的读点、保存点都从这里取，避免两套口径漂移。
/// </summary>
public static class AdbDeviceJson
{
    public static JsonConverter[] Converters() =>
    [
        new UniversalEnumConverter<AdbInputMethods>(),
        new UniversalEnumConverter<AdbScreencapMethods>(),
    ];

    public static JsonSerializerSettings CreateSettings()
    {
        var settings = new JsonSerializerSettings();
        foreach (var converter in Converters())
            settings.Converters.Add(converter);
        return settings;
    }

    public static string Serialize(AdbDeviceInfo device) => JsonConvert.SerializeObject(device, CreateSettings());

    public static AdbDeviceInfo? Deserialize(string json) =>
        JsonConvert.DeserializeObject<AdbDeviceInfo>(json, CreateSettings());
}
