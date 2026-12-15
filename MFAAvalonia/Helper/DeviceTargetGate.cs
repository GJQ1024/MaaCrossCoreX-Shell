#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MFAAvalonia.Helper;

/// <summary>
/// 设备门禁的判定结果。任何非 <see cref="Online"/> 的结果都意味着「本次不允许启动任务队列」。
/// </summary>
public enum DeviceGateStatus
{
    /// <summary>没有保存过目标，也没有可比较的目标（首次使用）。</summary>
    NoTarget,

    /// <summary>目标已在本次扫描结果中确认在线，且身份唯一。</summary>
    Online,

    /// <summary>有保存的目标，但本次扫描里没有一台匹配。</summary>
    NoMatch,

    /// <summary>有保存的目标，但本次扫描里有多台匹配，身份不唯一。</summary>
    Ambiguous,
}

/// <summary>
/// 设备门禁使用的纯数据快照：只包含判定需要的字段，不引用 Avalonia / MaaFramework / Newtonsoft，
/// 以便被 MFAAvalonia.Core.Tests 直接链入做单元测试。
/// </summary>
public readonly record struct DeviceGateTarget(
    string? Name,
    string? AdbPath,
    string? AdbSerial,
    int EmulatorIndex,
    string? Address,
    int? Port)
{
    /// <summary>ADB 序列号是否可用（空序列号既不能连接，也不能参与门禁判定）。</summary>
    public bool HasSerial => !string.IsNullOrWhiteSpace(AdbSerial);

    public string Serial => AdbSerial ?? string.Empty;

    /// <summary>日志/提示用的可读标签。</summary>
    public string Label => string.IsNullOrWhiteSpace(Name) ? Serial : $"{Name} ({Serial})";
}

/// <summary>
/// 门禁判定结果。不变量：<see cref="Status"/> 不是 <see cref="DeviceGateStatus.Online"/> 时，
/// <see cref="Device"/> 必须为 null——绝不允许把一台离线/不在扫描结果里的设备当作可跑目标交出去。
/// </summary>
public readonly record struct DeviceGateResult(
    DeviceGateStatus Status,
    DeviceGateTarget? Device,
    IReadOnlyList<DeviceGateTarget> Candidates)
{
    public bool IsOnline => Status == DeviceGateStatus.Online;

    public static DeviceGateResult Online(DeviceGateTarget device) =>
        new(DeviceGateStatus.Online, device, Array.Empty<DeviceGateTarget>());

    public static DeviceGateResult Fail(DeviceGateStatus status, IReadOnlyList<DeviceGateTarget>? candidates = null) =>
        new(status, null, candidates ?? Array.Empty<DeviceGateTarget>());
}

/// <summary>
/// P-132：设备门禁的纯函数实现。
///
/// 背景：旧实现（TaskQueueViewModel.CalculateAdbDeviceIndex）在扫描结果为 0 台时把保存的离线目标
/// 直接 devices.Add 进设备列表并当成可跑目标，>=2 台指纹命中时又静默取第一台，导致「启动到错误实例
/// / 启动到不存在的实例」这两类 fail-open。这里的判定一律 fail-closed：
/// 只有「本次扫描结果里唯一命中」才算 Online，其余全部拒绝。
/// </summary>
public static class DeviceTargetGate
{
    /// <summary>
    /// 由已解析的字段构造快照；Address/Port 按 ADB 序列号的通行写法（host:port、emulator-5554、
    /// 127.0.0.1_16384）解析，与 MFAExtensions.ParseAdbSerial 的语义保持一致。
    /// </summary>
    public static DeviceGateTarget Create(string? name, string? adbPath, string? adbSerial, int emulatorIndex = -1)
    {
        var (address, port) = ParseAdbSerial(adbSerial);
        return new DeviceGateTarget(name, adbPath, adbSerial, emulatorIndex, address, port);
    }

    /// <summary>
    /// 判定保存的目标本次是否可用。
    /// </summary>
    /// <param name="savedTarget">上次保存/选中的目标；null 表示没有目标。</param>
    /// <param name="scannedDevices">本次 adb devices 的真实扫描结果（未扫描过就传 null/空集合，不要传离线对象）。</param>
    /// <param name="useFingerprint">是否允许用 Name/Index/Address/Port 指纹做等价匹配。</param>
    /// <param name="emulatorIndexResolver">可选的「快照 → 多开号」解析器，返回负数表示未知；为空则用快照自带的 EmulatorIndex。</param>
    public static DeviceGateResult Resolve(
        DeviceGateTarget? savedTarget,
        IReadOnlyList<DeviceGateTarget>? scannedDevices,
        bool useFingerprint,
        Func<DeviceGateTarget, int>? emulatorIndexResolver = null)
    {
        var scanned = Normalize(scannedDevices, emulatorIndexResolver);

        if (savedTarget is not { } saved || !saved.HasSerial)
        {
            return DeviceGateResult.Fail(DeviceGateStatus.NoTarget);
        }

        var probe = NormalizeOne(saved, emulatorIndexResolver);
        var exact = scanned.Where(device => IsExactMatch(device, probe)).ToList();
        if (exact.Count > 0)
        {
            // 完全相同的 adb 路径 + 序列号即同一台设备；即使有多条重复记录也只取第一条。
            return DeviceGateResult.Online(exact[0]);
        }

        if (!useFingerprint)
        {
            return DeviceGateResult.Fail(DeviceGateStatus.NoMatch);
        }

        var matched = scanned
            .Where(device => MatchesFingerprint(device, probe))
            .OrderBy(device => device.Serial, StringComparer.Ordinal)
            .ToList();
        if (matched.Count == 1)
        {
            return DeviceGateResult.Online(matched[0]);
        }

        return matched.Count > 1
            ? DeviceGateResult.Fail(DeviceGateStatus.Ambiguous, matched)
            : DeviceGateResult.Fail(DeviceGateStatus.NoMatch);
    }

    /// <summary>
    /// P-132：没有保存目标时的自动选中规则——只有扫描结果「恰好 1 台」才允许自动选中。
    /// 0 台返回 NoTarget；≥2 台返回 Ambiguous（未知身份就是不确定，不能按列表顺序取第一台）。
    /// </summary>
    public static DeviceGateResult AutoSelect(IReadOnlyList<DeviceGateTarget>? scannedDevices)
    {
        var scanned = Normalize(scannedDevices, null);
        if (scanned.Count == 1)
        {
            return DeviceGateResult.Online(scanned[0]);
        }

        return scanned.Count == 0
            ? DeviceGateResult.Fail(DeviceGateStatus.NoTarget)
            : DeviceGateResult.Fail(DeviceGateStatus.Ambiguous, scanned);
    }

    /// <summary>规范化 adb 路径以消除 / 与 \ 及首尾引号/空白差异。</summary>
    public static string NormalizeAdbPath(string? adbPath)
    {
        if (string.IsNullOrWhiteSpace(adbPath))
            return string.Empty;

        var normalized = adbPath.Trim().Trim('"').Replace('/', '\\');
        return normalized.Length > 3 ? normalized.TrimEnd('\\') : normalized;
    }

    /// <summary>两个 adb 路径是否指向同一路径（忽略大小写与斜杠方向）。</summary>
    public static bool AreSameAdbPath(string? left, string? right) =>
        string.Equals(NormalizeAdbPath(left), NormalizeAdbPath(right), StringComparison.OrdinalIgnoreCase);

    /// <summary>两条记录是否指向同一台设备（adb 路径 + 序列号都相同）。</summary>
    public static bool IsExactMatch(DeviceGateTarget device, DeviceGateTarget target) =>
        device.HasSerial
        && target.HasSerial
        && string.Equals(device.AdbSerial, target.AdbSerial, StringComparison.Ordinal)
        && AreSameAdbPath(device.AdbPath, target.AdbPath);

    /// <summary>
    /// 指纹匹配：Name / Index / Address / Port 至少可比 3 项、且至少命中 3 项。
    /// 与 MFAExtensions.MatchesFingerprint 语义一致（P-132 的判定必须与 DEVICE 指纹定义同源）。
    /// </summary>
    public static bool MatchesFingerprint(DeviceGateTarget device, DeviceGateTarget savedDevice)
    {
        var comparable = 0;
        var matches = 0;

        if (!string.IsNullOrWhiteSpace(device.Name) && !string.IsNullOrWhiteSpace(savedDevice.Name))
        {
            comparable++;
            if (string.Equals(device.Name, savedDevice.Name, StringComparison.OrdinalIgnoreCase))
            {
                matches++;
            }
        }

        if (device.EmulatorIndex >= 0 && savedDevice.EmulatorIndex >= 0)
        {
            comparable++;
            if (device.EmulatorIndex == savedDevice.EmulatorIndex)
            {
                matches++;
            }
        }

        if (!string.IsNullOrWhiteSpace(device.Address) && !string.IsNullOrWhiteSpace(savedDevice.Address))
        {
            comparable++;
            if (string.Equals(device.Address, savedDevice.Address, StringComparison.OrdinalIgnoreCase))
            {
                matches++;
            }
        }

        if (device.Port is > 0 && savedDevice.Port is > 0)
        {
            comparable++;
            if (device.Port == savedDevice.Port)
            {
                matches++;
            }
        }

        return comparable >= 3 && matches >= 3;
    }

    /// <summary>把候选列表拼成一句可读文案（用于 Ambiguous 的 {1} 占位）。</summary>
    public static string DescribeCandidates(IEnumerable<DeviceGateTarget>? candidates)
    {
        if (candidates == null)
        {
            return string.Empty;
        }

        return string.Join("、", candidates
            .Where(candidate => !string.IsNullOrWhiteSpace(candidate.Serial))
            .OrderBy(candidate => candidate.Serial, StringComparer.Ordinal)
            .Select(candidate => candidate.Label));
    }

    private static List<DeviceGateTarget> Normalize(IReadOnlyList<DeviceGateTarget>? devices, Func<DeviceGateTarget, int>? resolver)
    {
        if (devices == null || devices.Count == 0)
        {
            return new List<DeviceGateTarget>();
        }

        var result = new List<DeviceGateTarget>(devices.Count);
        foreach (var device in devices)
        {
            if (!device.HasSerial)
            {
                continue;
            }

            result.Add(NormalizeOne(device, resolver));
        }

        return result;
    }

    private static DeviceGateTarget NormalizeOne(DeviceGateTarget device, Func<DeviceGateTarget, int>? resolver)
    {
        if (resolver == null)
        {
            return device;
        }

        var index = resolver(device);
        return index < 0 ? device : device with { EmulatorIndex = index };
    }

    private static (string? address, int? port) ParseAdbSerial(string? adbSerial)
    {
        if (string.IsNullOrWhiteSpace(adbSerial))
        {
            return (null, null);
        }

        var token = adbSerial.Trim();
        var splitIndex = token.IndexOfAny(new[] { ' ', '\t', '\r', '\n' });
        if (splitIndex >= 0)
        {
            token = token[..splitIndex];
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            return (null, null);
        }

        var lastColon = token.LastIndexOf(':');
        if (lastColon > 0 && lastColon < token.Length - 1)
        {
            var addressPart = token[..lastColon];
            var portPart = token[(lastColon + 1)..];
            if (int.TryParse(portPart, out var colonPort))
            {
                return (NormalizeAddress(addressPart), colonPort);
            }
        }

        var separatorMatch = Regex.Match(token, @"^(?<address>.+?)[-_](?<port>\d+)$");
        if (separatorMatch.Success && int.TryParse(separatorMatch.Groups["port"].Value, out var separatorPort))
        {
            return (NormalizeAddress(separatorMatch.Groups["address"].Value), separatorPort);
        }

        var prefixMatch = Regex.Match(token, @"^(?<address>[A-Za-z][A-Za-z0-9_-]*?)(?<port>\d+)$");
        if (prefixMatch.Success
            && !prefixMatch.Groups["address"].Value.Contains('.', StringComparison.Ordinal)
            && int.TryParse(prefixMatch.Groups["port"].Value, out var prefixPort))
        {
            return (NormalizeAddress(prefixMatch.Groups["address"].Value), prefixPort);
        }

        return (NormalizeAddress(token), null);
    }

    private static string NormalizeAddress(string address) => address.Trim().TrimEnd(':', '-', '_');
}
