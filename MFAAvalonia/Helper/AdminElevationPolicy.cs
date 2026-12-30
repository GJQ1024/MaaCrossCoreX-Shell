using System;
using System.IO;
using System.Text.Json;

namespace MFAAvalonia.Helper;

/// <summary>
/// 启动时判断当前实例的控制器是否需要管理员权限。
/// 只读 appsettings.json、config/instances/*.json 与 interface.json，
/// 不依赖 Avalonia 初始化，便于在 Program.Main 早期调用与离线单测。
/// </summary>
public static class AdminElevationPolicy
{
    public static bool CurrentControllerRequiresAdministrator(string installRoot, string? instanceId = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(installRoot))
                return false;

            var root = Path.GetFullPath(installRoot);
            var activeInstance = string.IsNullOrWhiteSpace(instanceId)
                ? ReadActiveInstance(root)
                : instanceId.Trim();
            if (!IsSafeInstanceId(activeInstance))
                return false;

            var controllerName = ReadControllerName(Path.Combine(root, "config", "instances", activeInstance + ".json"));
            if (string.IsNullOrWhiteSpace(controllerName))
                return false;

            var interfacePath = Path.Combine(root, "interface.json");
            if (!File.Exists(interfacePath))
                return false;

            using var doc = JsonDocument.Parse(File.ReadAllText(interfacePath));
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("controller", out var controllers)
                || controllers.ValueKind != JsonValueKind.Array)
                return false;

            foreach (var controller in controllers.EnumerateArray())
            {
                if (controller.ValueKind != JsonValueKind.Object
                    || !controller.TryGetProperty("name", out var name)
                    || name.ValueKind != JsonValueKind.String
                    || !string.Equals(name.GetString(), controllerName, StringComparison.Ordinal))
                    continue;

                return controller.TryGetProperty("permission_required", out var required)
                    && required.ValueKind == JsonValueKind.True;
            }
        }
        catch
        {
            // 配置缺失或损坏时保持原行为，不因提权策略阻断启动。
        }

        return false;
    }

    private static string ReadActiveInstance(string root)
    {
        var path = Path.Combine(root, "appsettings.json");
        if (!File.Exists(path))
            return "default";

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (doc.RootElement.ValueKind == JsonValueKind.Object
            && doc.RootElement.TryGetProperty("Instances.LastActive", out var value)
            && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString()))
            return value.GetString()!;

        return "default";
    }

    private static string? ReadControllerName(string instancePath)
    {
        if (!File.Exists(instancePath))
            return null;

        using var doc = JsonDocument.Parse(File.ReadAllText(instancePath));
        if (doc.RootElement.ValueKind == JsonValueKind.Object
            && doc.RootElement.TryGetProperty("CurrentControllerName", out var value)
            && value.ValueKind == JsonValueKind.String)
            return value.GetString();

        return null;
    }

    private static bool IsSafeInstanceId(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            return false;
        if (instanceId is "." or ".." || instanceId.Contains("..", StringComparison.Ordinal))
            return false;
        return instanceId.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
            && instanceId.IndexOf('/') < 0
            && instanceId.IndexOf('\\') < 0;
    }
}
