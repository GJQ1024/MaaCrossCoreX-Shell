using MFAAvalonia.Helper;
using System.Diagnostics;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>
/// issue #3 回归：多实例壳必须把当前实例配置路径传给 pretask，
/// 不能再只依赖 config/instances/default.json。
/// </summary>
public class PretaskEnvironmentTests
{
    [Fact]
    public void Apply_SetsAllInstanceConfigEnvironmentVariables()
    {
        var info = new ProcessStartInfo { FileName = "python.exe" };
        var path = @"D:\Maa\config\instances\adfe8750.json";

        PretaskEnvironment.Apply(info, path);

        Assert.Equal(path, info.Environment[PretaskEnvironment.InstanceConfigPathVariable]);
        Assert.Equal(path, info.Environment[PretaskEnvironment.LegacyInstanceConfigVariable]);
        Assert.Equal(path, info.Environment[PretaskEnvironment.MaainstanceConfigPathVariable]);
    }

    [Fact]
    public void Apply_DoesNotSetVariablesWhenPathIsBlank()
    {
        var info = new ProcessStartInfo { FileName = "python.exe" };

        PretaskEnvironment.Apply(info, "   ");

        Assert.False(info.Environment.ContainsKey(PretaskEnvironment.InstanceConfigPathVariable));
        Assert.False(info.Environment.ContainsKey(PretaskEnvironment.LegacyInstanceConfigVariable));
        Assert.False(info.Environment.ContainsKey(PretaskEnvironment.MaainstanceConfigPathVariable));
    }
}
