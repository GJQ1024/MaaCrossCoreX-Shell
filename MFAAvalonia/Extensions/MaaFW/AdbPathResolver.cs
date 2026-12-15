using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace MFAAvalonia.Extensions.MaaFW;

/// <summary>
/// adb.exe 路径解析。
/// 创建控制器前必须拿到一个真实存在的绝对路径；解析失败时返回 false，
/// 调用方必须报错，绝不能把裸 "adb" 传给 MaaAdbController（PATH 里没有 adb 时连接会在毫秒级失败）。
/// 解析顺序：配置值 → 设备名称中的 adb 路径 → MuMu 各安装布局 → PATH。
/// </summary>
internal static class AdbPathResolver
{
    private const string AdbExeName = "adb.exe";

    private static readonly string[] MumuRelativeLayouts =
    [
        Path.Combine("nx_main", "adb.exe"),
        Path.Combine("shell", "adb.exe"),
        Path.Combine("nx_device", "12.0", "shell", "adb.exe"),
        "adb.exe",
    ];

    private static readonly string[] MumuDefaultInstallRoots =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Netease", "MuMu Player 12"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Netease", "MuMuPlayer-12.0"),
    ];

    /// <summary>
    /// 解析 adb.exe 绝对路径。
    /// </summary>
    /// <param name="configured">用户配置的 adb 路径（可能是裸 "adb" 或空）。</param>
    /// <param name="deviceName">MaaToolkit 返回的设备名称。</param>
    /// <param name="softwarePath">设置里的模拟器程序路径（通常是 MuMuManager.exe）。</param>
    /// <param name="adbPath">解析成功时的绝对路径。</param>
    /// <param name="source">命中来源，用于日志。</param>
    public static bool TryResolve(string? configured, string? deviceName, string? softwarePath,
        out string adbPath, out string source) =>
        TryResolve(configured, deviceName, softwarePath, out adbPath, out source, includeSystemDefaults: true);

    internal static bool TryResolve(string? configured, string? deviceName, string? softwarePath,
        out string adbPath, out string source, bool includeSystemDefaults)
    {
        adbPath = string.Empty;
        source = string.Empty;

        // 1. 配置值：只接受真实存在的文件，裸 "adb" 视为未配置
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var configuredPath = configured.Trim().Trim('"');
            if (Accept(configuredPath, "配置值", out adbPath, out source))
                return true;
        }

        // 2. 设备名称里带的 adb 路径（用户只选了设备、没手填 adb 时的主要来源）
        foreach (var candidate in EnumerateDeviceNameCandidates(deviceName))
        {
            if (Accept(candidate, "设备名称", out adbPath, out source))
                return true;
        }

        // 3. MuMu 各安装布局（软件路径 + 可选系统默认目录与注册表安装目录）
        foreach (var root in EnumerateMumuRoots(softwarePath, includeSystemDefaults))
        {
            foreach (var layout in MumuRelativeLayouts)
            {
                var candidate = Path.Combine(root, layout);
                if (Accept(candidate, candidate, out adbPath, out source))
                    return true;
            }
        }

        // 4. PATH
        var fromPath = FindOnPath();
        if (fromPath != null)
        {
            adbPath = fromPath;
            source = "PATH";
            return true;
        }

        return false;
    }

    /// <summary>解析结果是否是可用的绝对路径。</summary>
    public static bool IsUsable(string? adbPath) =>
        !string.IsNullOrWhiteSpace(adbPath) && Path.IsPathFullyQualified(adbPath) && File.Exists(adbPath);

    private static bool Accept(string candidate, string sourceName, out string adbPath, out string source)
    {
        adbPath = string.Empty;
        source = string.Empty;
        if (string.IsNullOrWhiteSpace(candidate))
            return false;

        var trimmed = candidate.Trim().Trim('"');
        if (!File.Exists(trimmed))
            return false;

        adbPath = Path.GetFullPath(trimmed);
        source = sourceName;
        return true;
    }

    private static IEnumerable<string> EnumerateDeviceNameCandidates(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
            yield break;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // MaaToolkit 把 adb 路径拼在序列号后面："127.0.0.1:16384-C:/.../nx_main/adb.exe"。
        // 按 "adb.exe" 反查盘符起点，避免路径中间恰好含 "adb" 的目录名被截断。
        var searchIndex = 0;
        while (searchIndex < deviceName.Length)
        {
            var adbIndex = deviceName.IndexOf(AdbExeName, searchIndex, StringComparison.OrdinalIgnoreCase);
            if (adbIndex < 0)
                break;

            var end = adbIndex + AdbExeName.Length;
            var start = FindDriveLetterStart(deviceName, adbIndex);
            if (start >= 0)
            {
                var candidate = deviceName[start..end];
                if (seen.Add(candidate))
                    yield return candidate;
            }

            searchIndex = end;
        }

        // 兜底：设备名称用 "-" 拼接，取最后一段
        var dashIndex = deviceName.LastIndexOf('-');
        if (dashIndex >= 0 && dashIndex + 1 < deviceName.Length)
        {
            var tail = deviceName[(dashIndex + 1)..].Trim();
            if (tail.Length > 0 && seen.Add(tail))
                yield return tail;
        }
    }

    private static int FindDriveLetterStart(string text, int endExclusive)
    {
        for (var index = endExclusive - 1; index >= 1; index--)
        {
            // "X:" 且冒号前是字母；序列号里的冒号（127.0.0.1:16384）前面是数字，不会误判
            if (text[index] == ':' && char.IsLetter(text[index - 1]))
                return index - 1;
        }

        return -1;
    }

    private static IEnumerable<string> EnumerateMumuRoots(string? softwarePath, bool includeSystemDefaults)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(softwarePath))
        {
            var path = softwarePath.Trim().Trim('"');

            // SoftwarePath 指向 <MuMu 安装目录>\nx_main\MuMuManager.exe（旧版为 \shell\MuMuManager.exe）
            if (File.Exists(path))
            {
                var directory = Path.GetDirectoryName(path);
                var root = directory == null ? null : Path.GetDirectoryName(directory);
                if (root != null && seen.Add(root))
                    yield return root;
            }
            else if (Directory.Exists(path) && seen.Add(path))
            {
                yield return path;
            }
        }

        if (!includeSystemDefaults)
            yield break;

        foreach (var root in EnumerateWindowsRegistryMumuRoots())
        {
            if (Directory.Exists(root) && seen.Add(root))
                yield return root;
        }

        foreach (var root in MumuDefaultInstallRoots)
        {
            if (Directory.Exists(root) && seen.Add(root))
                yield return root;
        }
    }

    private static readonly string[] MumuUninstallSubKeys =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MuMuPlayer",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MuMuPlayer-12.0",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\MuMuPlayer",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\MuMuPlayer-12.0",
    ];

    private static readonly string[] MumuRegistryValueNames =
    [
        "InstallLocation",
        "UninstallString",
        "DisplayIcon",
    ];

    private static IEnumerable<string> EnumerateWindowsRegistryMumuRoots()
    {
        if (!OperatingSystem.IsWindows())
            yield break;

        nint[] hives = [unchecked((nint)0x80000002), unchecked((nint)0x80000001)]; // HKLM, HKCU
        foreach (var hive in hives)
        {
            foreach (var subKey in MumuUninstallSubKeys)
            {
                foreach (var valueName in MumuRegistryValueNames)
                {
                    var rawValue = TryReadRegistryString(hive, subKey, valueName);
                    var root = TryExtractMumuRootFromRegistryValue(rawValue);
                    if (!string.IsNullOrWhiteSpace(root))
                        yield return root;
                }
            }
        }
    }

    internal static string? TryExtractMumuRootFromRegistryValue(string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
            return null;

        var text = rawValue.Trim();
        if (text.StartsWith('"'))
        {
            var closingQuote = text.IndexOf('"', 1);
            text = closingQuote > 1 ? text[1..closingQuote] : text.Trim('"');
        }
        else
        {
            // DisplayIcon 可能带 ",0" 后缀，UninstallString 可能带参数
            var commaIndex = text.IndexOf(',');
            if (commaIndex > 0)
                text = text[..commaIndex];
        }

        text = text.Trim().Trim('"');
        if (text.Length == 0)
            return null;

        var ext = Path.GetExtension(text);
        if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ico", StringComparison.OrdinalIgnoreCase))
        {
            var dir = Path.GetDirectoryName(text);
            if (string.IsNullOrWhiteSpace(dir))
                return null;

            var leaf = Path.GetFileName(dir);
            if (leaf.Equals("nx_main", StringComparison.OrdinalIgnoreCase)
                || leaf.Equals("shell", StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetDirectoryName(dir);
            }

            return dir;
        }

        return text;
    }

    private const uint KeyQueryValue = 0x0001;
    private const uint RegSz = 1;
    private const uint RegExpandSz = 2;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegOpenKeyExW(nint hKey, string lpSubKey, uint ulOptions, uint samDesired, out nint phkResult);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegQueryValueExW(nint hKey, string lpValueName, nint lpReserved, out uint lpType, byte[]? lpData, ref uint lpcbData);

    [DllImport("advapi32.dll")]
    private static extern int RegCloseKey(nint hKey);

    private static string? TryReadRegistryString(nint hive, string subKey, string valueName)
    {
        if (RegOpenKeyExW(hive, subKey, 0, KeyQueryValue, out var hKey) != 0 || hKey == 0)
            return null;

        try
        {
            uint type = 0;
            uint size = 0;
            if (RegQueryValueExW(hKey, valueName, 0, out type, null, ref size) != 0 || size == 0)
                return null;

            if (type != RegSz && type != RegExpandSz)
                return null;

            var buffer = new byte[size];
            if (RegQueryValueExW(hKey, valueName, 0, out type, buffer, ref size) != 0)
                return null;

            var raw = System.Text.Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0');
            return type == RegExpandSz ? Environment.ExpandEnvironmentVariables(raw) : raw;
        }
        catch
        {
            return null;
        }
        finally
        {
            RegCloseKey(hKey);
        }
    }

    private static string? FindOnPath()
    {
        var pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathVariable))
            return null;

        foreach (var rawDirectory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = rawDirectory.Trim().Trim('"');
            if (directory.Length == 0)
                continue;

            foreach (var name in new[] { "adb.exe", "adb" })
            {
                try
                {
                    var candidate = Path.Combine(directory, name);
                    if (File.Exists(candidate))
                        return Path.GetFullPath(candidate);
                }
                catch (ArgumentException)
                {
                    // PATH 里的非法片段直接跳过
                }
            }
        }

        return null;
    }
}
