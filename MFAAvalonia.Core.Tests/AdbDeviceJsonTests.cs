using MFAAvalonia.Helper;
using MaaFramework.Binding;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>P-149：写侧用枚举名 / 钳位后的值，读→写→读不会产生越界值。</summary>
public class AdbDeviceJsonTests
{
    private static AdbDeviceInfo SampleDevice() => new(
        "emu",
        "C:/fake/adb.exe",
        "127.0.0.1:1",
        AdbScreencapMethods.All,
        AdbInputMethods.All,
        "{}");

    [Fact]
    public void Serialize_Writes_Enum_Names_Not_Huge_Numbers()
    {
        var json = AdbDeviceJson.Serialize(SampleDevice());

        Assert.DoesNotContain("18446744073709552000", json);
        Assert.DoesNotContain("18446744073709551615", json);
        Assert.Contains("\"InputMethods\":\"All\"", json);
        Assert.Contains("\"ScreencapMethods\":\"All\"", json);
    }

    [Fact]
    public void Write_Then_Read_Keeps_Values_In_Range()
    {
        var json = AdbDeviceJson.Serialize(SampleDevice());
        var back = AdbDeviceJson.Deserialize(json);

        Assert.NotNull(back);
        Assert.Equal(AdbInputMethods.All, back!.InputMethods);
        Assert.Equal(AdbScreencapMethods.All, back.ScreencapMethods);
        Assert.Equal("127.0.0.1:1", back.AdbSerial);
        Assert.Equal("C:/fake/adb.exe", back.AdbPath);
        Assert.Equal("{}", back.Config);
    }

    [Fact]
    public void Second_Round_Trip_Is_Stable()
    {
        var first = AdbDeviceJson.Serialize(SampleDevice());
        var second = AdbDeviceJson.Serialize(AdbDeviceJson.Deserialize(first)!);

        Assert.Equal(first, second);
    }
}
