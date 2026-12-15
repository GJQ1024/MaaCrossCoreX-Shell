using System;
using System.Collections.Generic;
using System.Linq;
using MFAAvalonia.Helper;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>
/// P-132 设备门禁的回归测试：0 台硬失败、>=2 台硬失败、只有唯一命中才放行，
/// 并且非 Online 时绝不交出设备对象。
/// </summary>
public class DeviceTargetGateTests
{
    private const string AdbPath = "D:/Program Files/MuMu/adb.exe";

    private static DeviceGateTarget Device(string serial, string name = "MuMu", int index = 0, string path = AdbPath) =>
        DeviceTargetGate.Create(name, path, serial, index);

    [Fact]
    public void Resolve_NullSavedTarget_ReturnsNoTarget()
    {
        var result = DeviceTargetGate.Resolve(null, Array.Empty<DeviceGateTarget>(), useFingerprint: true);

        Assert.Equal(DeviceGateStatus.NoTarget, result.Status);
        Assert.Null(result.Device);
    }

    [Fact]
    public void Resolve_SavedTargetWithEmptyScan_ReturnsNoMatch()
    {
        // P-132 本体：旧实现会把保存的离线目标塞回设备列表并返回它的下标（fail-open）。
        var saved = Device("127.0.0.1:16384", index: 0);

        var result = DeviceTargetGate.Resolve(saved, Array.Empty<DeviceGateTarget>(), useFingerprint: true);

        Assert.Equal(DeviceGateStatus.NoMatch, result.Status);
        Assert.Null(result.Device);
        Assert.Empty(result.Candidates);
    }

    [Fact]
    public void Resolve_ExactSerialAndPath_ReturnsOnlineWithScannedDevice()
    {
        var saved = Device("127.0.0.1:16384", name: "MuMu-0", index: 0);
        var scanned = new List<DeviceGateTarget> { Device("127.0.0.1:16384", name: "MuMu", index: 0) };

        var result = DeviceTargetGate.Resolve(saved, scanned, useFingerprint: true);

        Assert.Equal(DeviceGateStatus.Online, result.Status);
        Assert.NotNull(result.Device);
        Assert.Equal("127.0.0.1:16384", result.Device!.Value.Serial);
        // 交出去的必须是扫描结果里的对象，而不是保存的离线快照。
        Assert.Equal(scanned[0], result.Device.Value);
    }

    [Fact]
    public void Resolve_FingerprintThreeFields_ReturnsOnline()
    {
        // 端口换了（模拟器重启换端口），Name/Index/Address 三项一致 + 端口可比但不同 => 3 项命中。
        var saved = Device("127.0.0.1:16384", name: "MuMu", index: 0);
        var scanned = new List<DeviceGateTarget> { Device("127.0.0.1:16416", name: "MuMu", index: 0) };

        var result = DeviceTargetGate.Resolve(saved, scanned, useFingerprint: true);

        Assert.Equal(DeviceGateStatus.Online, result.Status);
        Assert.Equal("127.0.0.1:16416", result.Device!.Value.Serial);
    }

    [Fact]
    public void Resolve_TwoFingerprintMatches_ReturnsAmbiguousWithBothCandidates()
    {
        var saved = Device("127.0.0.1:16384", name: "MuMu", index: 0);
        var scanned = new List<DeviceGateTarget>
        {
            Device("127.0.0.1:16416", name: "MuMu", index: 0),
            Device("127.0.0.1:16448", name: "MuMu", index: 0),
        };

        var result = DeviceTargetGate.Resolve(saved, scanned, useFingerprint: true);

        Assert.Equal(DeviceGateStatus.Ambiguous, result.Status);
        Assert.Null(result.Device);
        Assert.Equal(2, result.Candidates.Count);
        Assert.Contains(result.Candidates, device => device.Serial == "127.0.0.1:16416");
        Assert.Contains(result.Candidates, device => device.Serial == "127.0.0.1:16448");
    }

    [Fact]
    public void Resolve_FingerprintNotComparableEnough_ReturnsNoMatch()
    {
        // Name 缺失、Index 未知（-1）=> 只有 Address/Port 可比 => comparable < 3，必须判为不匹配。
        var saved = Device("127.0.0.1:16384", name: null!, index: -1);
        var scanned = new List<DeviceGateTarget> { Device("127.0.0.1:16416", name: "MuMu", index: -1) };

        var result = DeviceTargetGate.Resolve(saved, scanned, useFingerprint: true);

        Assert.Equal(DeviceGateStatus.NoMatch, result.Status);
        Assert.Null(result.Device);
    }

    [Fact]
    public void Resolve_FingerprintDisabled_ReturnsNoMatchForFuzzyCandidate()
    {
        var saved = Device("127.0.0.1:16384", name: "MuMu", index: 0);
        var scanned = new List<DeviceGateTarget> { Device("127.0.0.1:16416", name: "MuMu", index: 0) };

        var result = DeviceTargetGate.Resolve(saved, scanned, useFingerprint: false);

        Assert.Equal(DeviceGateStatus.NoMatch, result.Status);
        Assert.Null(result.Device);
    }

    [Fact]
    public void Resolve_EveryNonOnlineStatus_NeverExposesDevice()
    {
        var saved = Device("127.0.0.1:16384");
        var twoMatches = new List<DeviceGateTarget>
        {
            Device("127.0.0.1:16416"),
            Device("127.0.0.1:16448"),
        };
        var otherDevice = new List<DeviceGateTarget> { Device("127.0.0.1:9999", name: "Other", index: 7) };

        var cases = new[]
        {
            DeviceTargetGate.Resolve(null, otherDevice, useFingerprint: true),
            DeviceTargetGate.Resolve(saved, Array.Empty<DeviceGateTarget>(), useFingerprint: true),
            DeviceTargetGate.Resolve(saved, otherDevice, useFingerprint: true),
            DeviceTargetGate.Resolve(saved, twoMatches, useFingerprint: true),
            DeviceTargetGate.Resolve(saved, twoMatches, useFingerprint: false),
        };

        foreach (var result in cases)
        {
            Assert.NotEqual(DeviceGateStatus.Online, result.Status);
            Assert.Null(result.Device);
        }
    }

    [Fact]
    public void DescribeCandidates_ListsEveryCandidateSerial()
    {
        var candidates = new List<DeviceGateTarget>
        {
            Device("127.0.0.1:16448", name: "MuMu-B", index: 1),
            Device("127.0.0.1:16416", name: "MuMu-A", index: 0),
        };

        var text = DeviceTargetGate.DescribeCandidates(candidates);

        Assert.Contains("127.0.0.1:16416", text, StringComparison.Ordinal);
        Assert.Contains("127.0.0.1:16448", text, StringComparison.Ordinal);
        Assert.Contains("MuMu-A", text, StringComparison.Ordinal);
        Assert.Contains("MuMu-B", text, StringComparison.Ordinal);
    }
    [Fact]
    public void AutoSelect_ZeroDevices_ReturnsNoTarget()
    {
        var result = DeviceTargetGate.AutoSelect(Array.Empty<DeviceGateTarget>());

        Assert.Equal(DeviceGateStatus.NoTarget, result.Status);
        Assert.Null(result.Device);
    }

    [Fact]
    public void AutoSelect_SingleDevice_ReturnsOnlineWithThatDevice()
    {
        // 只有「唯一一台」才允许在没选目标时自动选中。
        var scanned = new List<DeviceGateTarget> { Device("127.0.0.1:16384", index: 0) };

        var result = DeviceTargetGate.AutoSelect(scanned);

        Assert.Equal(DeviceGateStatus.Online, result.Status);
        Assert.Equal(scanned[0], result.Device);
    }

    [Fact]
    public void AutoSelect_TwoDevices_ReturnsAmbiguousWithBothCandidates()
    {
        // 本机就有两台模拟器：按列表顺序取第一台等于猜身份，必须硬失败。
        var scanned = new List<DeviceGateTarget>
        {
            Device("127.0.0.1:16384", name: "碧蓝航线", index: 0),
            Device("127.0.0.1:16416", name: "本项目", index: 1),
        };

        var result = DeviceTargetGate.AutoSelect(scanned);

        Assert.Equal(DeviceGateStatus.Ambiguous, result.Status);
        Assert.Null(result.Device);
        Assert.Equal(2, result.Candidates.Count);
    }

    [Fact]
    public void Resolve_ExactMatchIgnoresAdbPathSlashDirection()
    {
        var saved = DeviceTargetGate.Create(
            "JCZX-MuMuPlayer v5+",
            "D:/Program Files/Netease/MuMu/nx_main/adb.exe",
            "127.0.0.1:16416",
            emulatorIndex: 1);
        var scanned = new List<DeviceGateTarget>
        {
            DeviceTargetGate.Create(
                "127.0.0.1:16416-D:/Program Files/Netease/MuMu/nx_main/adb.exe",
                @"D:\Program Files\Netease\MuMu\nx_main\adb.exe",
                "127.0.0.1:16416",
                emulatorIndex: -1),
        };

        var result = DeviceTargetGate.Resolve(saved, scanned, useFingerprint: true);

        Assert.Equal(DeviceGateStatus.Online, result.Status);
        Assert.Equal(scanned[0], result.Device);
    }
}
