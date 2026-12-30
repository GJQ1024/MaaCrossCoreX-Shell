using System;
using System.IO;
using MFAAvalonia.Helper;
using Xunit;

namespace MFAAvalonia.Core.Tests;

public class AdminElevationPolicyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mfa-admin-policy-" + Guid.NewGuid().ToString("N"));

    public AdminElevationPolicyTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "config", "instances"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // 临时目录清理失败不影响断言结果
        }
    }

    private void Write(string relativePath, string content)
    {
        var path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private void WriteInterface(bool pcRequiresAdmin = true)
    {
        var required = pcRequiresAdmin ? ", \"permission_required\": true" : "";
        Write("interface.json",
            "{\"controller\":[{\"name\":\"ADB 默认方式\",\"type\":\"Adb\"},"
            + "{\"name\":\"PC 客户端（Win32）\",\"type\":\"Win32\"" + required + "}]}");
    }

    private void WriteInstance(string instanceId, string controllerName)
    {
        Write("config/instances/" + instanceId + ".json",
            "{\"CurrentControllerName\":\"" + controllerName + "\"}");
    }

    [Fact]
    public void PcControllerWithPermissionRequiredNeedsElevation()
    {
        Write("appsettings.json", "{\"Instances.LastActive\":\"default\"}");
        WriteInstance("default", "PC 客户端（Win32）");
        WriteInterface();

        Assert.True(AdminElevationPolicy.CurrentControllerRequiresAdministrator(_root));
    }

    [Fact]
    public void AdbControllerDoesNotNeedElevation()
    {
        Write("appsettings.json", "{\"Instances.LastActive\":\"default\"}");
        WriteInstance("default", "ADB 默认方式");
        WriteInterface();

        Assert.False(AdminElevationPolicy.CurrentControllerRequiresAdministrator(_root));
    }

    [Fact]
    public void PcControllerWithoutPermissionRequiredDoesNotNeedElevation()
    {
        Write("appsettings.json", "{\"Instances.LastActive\":\"default\"}");
        WriteInstance("default", "PC 客户端（Win32）");
        WriteInterface(pcRequiresAdmin: false);

        Assert.False(AdminElevationPolicy.CurrentControllerRequiresAdministrator(_root));
    }

    [Fact]
    public void RequestedInstanceOverridesLastActive()
    {
        Write("appsettings.json", "{\"Instances.LastActive\":\"default\"}");
        WriteInstance("default", "ADB 默认方式");
        WriteInstance("pc", "PC 客户端（Win32）");
        WriteInterface();

        Assert.False(AdminElevationPolicy.CurrentControllerRequiresAdministrator(_root));
        Assert.True(AdminElevationPolicy.CurrentControllerRequiresAdministrator(_root, "pc"));
    }

    [Fact]
    public void MissingOrMalformedConfigDoesNotElevate()
    {
        Assert.False(AdminElevationPolicy.CurrentControllerRequiresAdministrator(_root));

        Write("appsettings.json", "{ not json");
        Assert.False(AdminElevationPolicy.CurrentControllerRequiresAdministrator(_root));

        Write("appsettings.json", "{\"Instances.LastActive\":\"../outside\"}");
        WriteInterface();
        Assert.False(AdminElevationPolicy.CurrentControllerRequiresAdministrator(_root));
    }
}
