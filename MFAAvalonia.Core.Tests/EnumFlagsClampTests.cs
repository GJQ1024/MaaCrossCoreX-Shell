using System;
using System.Collections.Generic;
using MFAAvalonia.Helper;
using MaaFramework.Binding;
using Newtonsoft.Json;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>P-149：UInt64 标志枚举读越界值时钳到 All，且不丢身份字段。</summary>
public class EnumFlagsClampTests
{
    [Fact]
    public void Normalize_Clamps_Overflowed_Value_To_All()
    {
        var value = EnumFlagsClamp.Normalize<AdbInputMethods>(System.Numerics.BigInteger.Parse("18446744073709552000"), out var warning);

        Assert.Equal(AdbInputMethods.All, value);
        Assert.NotNull(warning);
        Assert.Contains("越界", warning);
        Assert.Contains("All", warning);
        Assert.Contains("18446744073709552000", warning);
    }

    [Fact]
    public void Normalize_Keeps_Legal_Value()
    {
        var value = EnumFlagsClamp.Normalize<AdbInputMethods>(0, out var warning);

        Assert.Equal(0UL, Convert.ToUInt64(value));
        Assert.Null(warning);
    }

    [Fact]
    public void Overflowed_Device_Json_Reads_As_All_And_Keeps_Identity()
    {
        var warnings = new List<string>();
        var previous = EnumFlagsClamp.WarningReported;
        EnumFlagsClamp.WarningReported = warnings.Add;
        try
        {
            const string json = """
            {"Name":"emu","AdbPath":"C:/fake/adb.exe","AdbSerial":"127.0.0.1:1","ScreencapMethods":18446744073709552000,"InputMethods":18446744073709552000,"Config":"{}"}
            """;

            var device = AdbDeviceJson.Deserialize(json);

            Assert.NotNull(device);
            Assert.Equal(AdbInputMethods.All, device!.InputMethods);
            Assert.Equal(AdbScreencapMethods.All, device.ScreencapMethods);
            // P-149：钳位不能连身份字段一起丢掉。
            Assert.Equal("127.0.0.1:1", device.AdbSerial);
            Assert.Equal("C:/fake/adb.exe", device.AdbPath);
            Assert.Equal("{}", device.Config);
            Assert.NotEmpty(warnings);
            Assert.Contains(warnings, w => w.Contains("越界") && w.Contains("All"));
        }
        finally
        {
            EnumFlagsClamp.WarningReported = previous;
        }
    }

    [Fact]
    public void Overflows_Are_Tolerated_Not_Treated_As_Missing_Config()
    {
        const string json = """
        {"Name":"emu","AdbPath":"C:/fake/adb.exe","AdbSerial":"127.0.0.1:1","ScreencapMethods":18446744073709552000,"InputMethods":18446744073709552000}
        """;

        var device = AdbDeviceJson.Deserialize(json);

        Assert.NotNull(device);
        Assert.Equal("127.0.0.1:1", device!.AdbSerial);
    }
}
