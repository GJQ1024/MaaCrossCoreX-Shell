using System;
using MFAAvalonia.Helper;
using MaaFramework.Binding;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>P-149：读配置必须能区分「没这个键」和「有这个键但读不出来」。</summary>
public class ConfigReadStatusTests
{
    private static JsonConverter[] AdbConverters() => AdbDeviceJson.Converters();

    [Fact]
    public void Missing_Key_Reports_Missing_And_Old_Behaviour()
    {
        var ok = ConfigValueReader.TryRead<int>(false, null, out var value, out var status, out var error);

        Assert.False(ok);
        Assert.Equal(ConfigReadStatus.Missing, status);
        Assert.Null(error);
        Assert.Equal(0, value);
    }

    [Fact]
    public void Valid_Key_Reports_Ok()
    {
        var data = JObject.Parse("""
            {"Name":"emu","AdbPath":"C:/fake/adb.exe","AdbSerial":"127.0.0.1:1","Config":"{}"}
            """);

        var ok = ConfigValueReader.TryRead(true, data, out AdbDeviceInfo? device, out var status, out var error,
            AdbConverters());

        Assert.True(ok);
        Assert.Equal(ConfigReadStatus.Ok, status);
        Assert.Null(error);
        Assert.NotNull(device);
        Assert.Equal("127.0.0.1:1", device!.AdbSerial);
    }

    [Fact]
    public void Unparsable_Value_Reports_Corrupt_Without_Throwing()
    {
        // 名字不认识：真正读不出来，不能当成「没配置」。
        var data = JObject.Parse("""
            {"Name":"emu","AdbPath":"C:/fake/adb.exe","AdbSerial":"127.0.0.1:1","InputMethods":"NoSuchInputMethod"}
            """);

        var ok = ConfigValueReader.TryRead(true, data, out AdbDeviceInfo? device, out var status, out var error,
            AdbConverters());

        Assert.False(ok);
        Assert.Equal(ConfigReadStatus.Corrupt, status);
        Assert.NotNull(error);
        Assert.Null(device);
    }

    [Fact]
    public void Wrong_Shape_Reports_Corrupt()
    {
        // 字符串顶替对象：反序列化必然失败。
        var ok = ConfigValueReader.TryRead(true, "this is not a device", out AdbDeviceInfo? device,
            out var status, out var error);

        Assert.False(ok);
        Assert.Equal(ConfigReadStatus.Corrupt, status);
        Assert.NotNull(error);
        Assert.Null(device);
    }

    [Fact]
    public void Non_Enum_Numeric_Overflow_Reports_Corrupt()
    {
        // 普通 int 字段溢出仍然算「读坏」——越界容忍只给 UInt64 标志枚举。
        var data = JToken.Parse("99999999999999999999");

        var ok = ConfigValueReader.TryRead(true, data, out int value, out var status, out var error);

        Assert.False(ok);
        Assert.Equal(ConfigReadStatus.Corrupt, status);
        Assert.NotNull(error);
        Assert.Equal(0, value);
    }

    [Fact]
    public void Corrupt_Read_Is_Not_A_Missing_Read()
    {
        var missing = ConfigValueReader.TryRead<int>(false, null, out _, out var missingStatus, out _);
        var corrupt = ConfigValueReader.TryRead<int>(true, "junk", out _,
            out var corruptStatus, out _);

        Assert.False(missing);
        Assert.False(corrupt);
        Assert.NotEqual(missingStatus, corruptStatus);
        Assert.Equal(ConfigReadStatus.Missing, missingStatus);
        Assert.Equal(ConfigReadStatus.Corrupt, corruptStatus);
    }
}
