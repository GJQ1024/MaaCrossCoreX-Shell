using System;
using MFAAvalonia.Helper;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>
/// P-149：保存目标三态。Corrupt 必须硬失败（不得退化成「没配置目标」再 AutoSelect）；
/// Missing 仍保持 P-132 的「扫描恰好 1 台才自动选中」。
/// </summary>
public class AdbTargetPolicyTests
{
    private static DeviceGateTarget Device(string serial) =>
        DeviceTargetGate.Create("emu", "C:/fake/adb.exe", serial);

    [Fact]
    public void Corrupt_Saved_Target_Is_A_Hard_Failure()
    {
        var outcome = AdbTargetPolicy.Resolve(false, true, ConfigReadStatus.Corrupt, null,
            "数值 18446744073709552000 超过 UInt64 的范围");

        Assert.Equal(AdbTargetState.Corrupt, outcome.State);
        Assert.Null(outcome.Saved);
        Assert.False(outcome.HasTarget);
        Assert.NotNull(outcome.Warning);
        Assert.StartsWith(AdbTargetPolicy.CorruptWarningPrefix, outcome.Warning);
        Assert.Contains("超过 UInt64", outcome.Warning);
    }

    [Fact]
    public void Corrupt_Saved_Target_Never_Reaches_AutoSelect()
    {
        var outcome = AdbTargetPolicy.Resolve(false, true, ConfigReadStatus.Corrupt, null, "bad json");

        // 旧的等价实现是「拿不到目标就 AutoSelect」；Corrupt 时调用方必须直接拒绝。
        Assert.NotEqual(AdbTargetState.None, outcome.State);
        Assert.Equal(AdbTargetState.Corrupt, outcome.State);
    }

    [Fact]
    public void Missing_Target_Still_AutoSelects_Exactly_One_Scanned_Device()
    {
        var outcome = AdbTargetPolicy.Resolve(false, true, ConfigReadStatus.Missing, null);

        Assert.Equal(AdbTargetState.None, outcome.State);
        Assert.Null(outcome.Warning);

        var autoSelected = DeviceTargetGate.AutoSelect([Device("127.0.0.1:1")]);
        Assert.True(autoSelected.IsOnline);
        Assert.Equal("127.0.0.1:1", autoSelected.Device!.Value.AdbSerial);
    }

    [Fact]
    public void Missing_Target_Refuses_Zero_Or_Two_Scanned_Devices()
    {
        var outcome = AdbTargetPolicy.Resolve(false, true, ConfigReadStatus.Missing, null);
        Assert.Equal(AdbTargetState.None, outcome.State);

        Assert.Equal(DeviceGateStatus.NoTarget, DeviceTargetGate.AutoSelect([]).Status);
        Assert.Equal(DeviceGateStatus.Ambiguous,
            DeviceTargetGate.AutoSelect([Device("127.0.0.1:1"), Device("127.0.0.2:1")]).Status);
    }

    [Fact]
    public void Saved_Target_Is_Used_When_It_Parsed()
    {
        var saved = Device("127.0.0.1:1");
        var outcome = AdbTargetPolicy.Resolve(false, true, ConfigReadStatus.Ok, saved);

        Assert.Equal(AdbTargetState.Saved, outcome.State);
        Assert.True(outcome.HasTarget);
        Assert.Equal("127.0.0.1:1", outcome.Saved!.Value.AdbSerial);
        Assert.Null(outcome.Warning);
    }

    [Fact]
    public void Saved_Target_Without_Serial_Is_Treated_As_None()
    {
        var saved = DeviceTargetGate.Create("emu", "C:/fake/adb.exe", " ");

        var outcome = AdbTargetPolicy.Resolve(false, true, ConfigReadStatus.Ok, saved);

        Assert.Equal(AdbTargetState.None, outcome.State);
    }

    [Fact]
    public void In_Memory_Target_Wins_Over_Config()
    {
        var outcome = AdbTargetPolicy.Resolve(true, true, ConfigReadStatus.Corrupt, null, "bad json");

        Assert.Equal(AdbTargetState.InMemory, outcome.State);
        Assert.NotEqual(AdbTargetState.Corrupt, outcome.State);
    }

    [Fact]
    public void RememberAdb_Off_Ignores_Corrupt_Config_As_Before()
    {
        var outcome = AdbTargetPolicy.Resolve(false, false, ConfigReadStatus.Corrupt, null, "bad json");

        Assert.Equal(AdbTargetState.None, outcome.State);
        Assert.Null(outcome.Warning);
    }

    [Fact]
    public void Warning_Without_Exception_Summary_Still_Says_Why_It_Refused()
    {
        var outcome = AdbTargetPolicy.Resolve(false, true, ConfigReadStatus.Corrupt, null);

        Assert.Equal(AdbTargetPolicy.CorruptWarningPrefix, outcome.Warning);
    }
}
