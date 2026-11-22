using Newtonsoft.Json;
using System;
using System.Globalization;
using System.Numerics;

namespace MFAAvalonia.Helper.Converters;


/// <summary>
/// 枚举 ↔ JSON。写侧输出枚举名；读侧除了名字/数字，也接受越界的 UInt64 标志值
/// （P-149：18446744073709552000 这类被 double 截断过的值钳到 All 并告警，
/// 而不是抛异常把整条 AdbDevice 读失败、连带丢掉 AdbSerial 等身份字段）。
/// </summary>
public class UniversalEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    public override T ReadJson(JsonReader reader, Type objectType, T existingValue, bool hasExistingValue, JsonSerializer serializer)
    {
        if (reader.Value is BigInteger bigInt)
            return Normalize(bigInt);

        switch (reader.TokenType)
        {
            case JsonToken.Integer:
                return Normalize(ToBigInteger(reader.Value));
            case JsonToken.Float:
                // 18446744073709552000 之类会先被读成 double，再转 BigInteger 后按越界钳位。
                return Normalize(new BigInteger(Convert.ToDouble(reader.Value, CultureInfo.InvariantCulture)));
            case JsonToken.String:
                var text = reader.Value?.ToString() ?? string.Empty;
                if (TryParseIntegerText(text, out var raw))
                    return Normalize(raw);
                // 名字或「名字, 名字」组合；不认识的名字仍然算读坏，交给上层判 Corrupt。
                return Enum.Parse<T>(text, true);
            default:
                throw new JsonException($"无法转换 {reader.Value} 到 {typeof(T)}");
        }
    }

    private static T Normalize(BigInteger raw)
    {
        var value = EnumFlagsClamp.Normalize<T>(raw, out var warning);
        if (warning != null)
            EnumFlagsClamp.WarningReported?.Invoke(warning);
        return value;
    }

    private static BigInteger ToBigInteger(object? value) => value switch
    {
        null => BigInteger.Zero,
        ulong u => new BigInteger(u),
        long l => new BigInteger(l),
        uint ui => new BigInteger(ui),
        int i => new BigInteger(i),
        ushort us => new BigInteger(us),
        short s => new BigInteger(s),
        byte b => new BigInteger(b),
        sbyte sb => new BigInteger(sb),
        decimal d => new BigInteger(d),
        double db => new BigInteger(db),
        string str => BigInteger.Parse(str, CultureInfo.InvariantCulture),
        _ => BigInteger.Parse(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0", CultureInfo.InvariantCulture),
    };

    private static bool TryParseIntegerText(string text, out BigInteger raw)
    {
        raw = BigInteger.Zero;
        var trimmed = text.Trim();
        return trimmed.Length != 0
            && BigInteger.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out raw);
    }

    public override void WriteJson(JsonWriter writer, T value, JsonSerializer serializer)
    {
        // 写枚举名：UInt64 的 All 写成 18446744073709551615 会反过来变成下次读入的越界源。
        writer.WriteValue(value.ToString());
    }
}
