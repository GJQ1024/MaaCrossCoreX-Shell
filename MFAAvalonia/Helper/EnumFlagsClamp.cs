using System;
using System.Globalization;
using System.Numerics;

namespace MFAAvalonia.Helper;

/// <summary>
/// P-149：UInt64 标志枚举的读入钳位。
/// 配置被写成超出底层类型范围的值（例如 18446744073709552000）时，旧的 checked 转换会抛
/// OverflowException，整条 AdbDevice 随之读失败；门禁再把「读失败」当成「没配置目标」，
/// 于是 fail-open 去自动选中别的设备。越界值一律钳到 All，身份字段照常保留。
/// 局限：钳位是有损的（原始位被丢弃），所以必须同时留一条告警，不能静默继续。
/// </summary>
public static class EnumFlagsClamp
{
    /// <summary>钳位告警出口（壳里接到 LoggerHelper.Warn；单测可不接）。</summary>
    public static Action<string>? WarningReported { get; set; }

    /// <summary>把原始整数钳到 T 的合法范围；越界时返回 All 并给出告警文案。</summary>
    public static T Normalize<T>(BigInteger raw, out string? warning) where T : struct, Enum
    {
        warning = null;
        var (min, max) = GetRange(Enum.GetUnderlyingType(typeof(T)));
        var clamped = raw < min || raw > max;

        // 数值在底层类型范围内、但置了未声明的位（例如手写成 1 << 40）同样按越界处理。
        if (!clamped && raw != BigInteger.Zero && (raw & ~GetDeclaredMask<T>()) != BigInteger.Zero)
            clamped = true;

        if (clamped)
        {
            warning = $"配置项 {typeof(T).Name} 的原值 {raw} 越界，已按 All 处理";
            return GetAll<T>();
        }

        return FromBigInteger<T>(raw);
    }

    /// <summary>枚举里名为 All 的成员；没有就退化成「所有已声明位」。钳位目标。</summary>
    public static T GetAll<T>() where T : struct, Enum =>
        Enum.TryParse<T>("All", ignoreCase: true, out var all) ? all : FromBigInteger<T>(GetDeclaredMask<T>());

    private static (BigInteger Min, BigInteger Max) GetRange(Type underlying)
    {
        if (underlying == typeof(ulong)) return (BigInteger.Zero, new BigInteger(ulong.MaxValue));
        if (underlying == typeof(long)) return (new BigInteger(long.MinValue), new BigInteger(long.MaxValue));
        if (underlying == typeof(uint)) return (BigInteger.Zero, new BigInteger(uint.MaxValue));
        if (underlying == typeof(int)) return (new BigInteger(int.MinValue), new BigInteger(int.MaxValue));
        if (underlying == typeof(ushort)) return (BigInteger.Zero, new BigInteger(ushort.MaxValue));
        if (underlying == typeof(short)) return (new BigInteger(short.MinValue), new BigInteger(short.MaxValue));
        if (underlying == typeof(byte)) return (BigInteger.Zero, new BigInteger(byte.MaxValue));
        if (underlying == typeof(sbyte)) return (new BigInteger(sbyte.MinValue), new BigInteger(sbyte.MaxValue));
        throw new NotSupportedException($"不支持的枚举底层类型: {underlying.Name}");
    }

    private static BigInteger GetDeclaredMask<T>() where T : struct, Enum
    {
        var mask = BigInteger.Zero;
        foreach (var value in Enum.GetValues<T>())
            mask |= ToBigInteger(value);
        return mask;
    }

    private static BigInteger ToBigInteger<T>(T value) where T : struct, Enum =>
        Enum.GetUnderlyingType(typeof(T)) == typeof(ulong)
            ? new BigInteger(Convert.ToUInt64(value, CultureInfo.InvariantCulture))
            : new BigInteger(Convert.ToInt64(value, CultureInfo.InvariantCulture));

    private static T FromBigInteger<T>(BigInteger raw) where T : struct, Enum
    {
        var underlying = Enum.GetUnderlyingType(typeof(T));
        if (underlying == typeof(ulong)) return (T)Enum.ToObject(typeof(T), (ulong)raw);
        if (underlying == typeof(long)) return (T)Enum.ToObject(typeof(T), (long)raw);
        if (underlying == typeof(uint)) return (T)Enum.ToObject(typeof(T), (uint)raw);
        if (underlying == typeof(int)) return (T)Enum.ToObject(typeof(T), (int)raw);
        if (underlying == typeof(ushort)) return (T)Enum.ToObject(typeof(T), (ushort)raw);
        if (underlying == typeof(short)) return (T)Enum.ToObject(typeof(T), (short)raw);
        if (underlying == typeof(byte)) return (T)Enum.ToObject(typeof(T), (byte)raw);
        return (T)Enum.ToObject(typeof(T), (sbyte)raw);
    }
}
