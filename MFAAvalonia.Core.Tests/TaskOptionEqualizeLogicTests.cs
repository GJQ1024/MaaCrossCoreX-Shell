using MFAAvalonia.Helper;
using Xunit;

namespace MFAAvalonia.Core.Tests;

/// <summary>
/// 回归：TaskOptionGenerator.EqualizeOnce 在容器宽度小于按钮横向 Margin（8）时把负数赋给 MinWidth，
/// 触发 System.ArgumentException: -6.666666666666667 is not a valid value for 'MinWidth'。
/// </summary>
public class TaskOptionEqualizeLogicTests
{
    [Fact]
    public void ButtonHorizontalMargin_IsEight()
    {
        Assert.Equal(8, TaskOptionEqualizeLogic.ButtonHorizontalMargin);
    }

    [Theory]
    [InlineData(0.0, 50.0, 50.0)]    // 容器尚未布局：保留自然宽度
    [InlineData(3.0, 50.0, 50.0)]    // 0 < w < 8：不夹取，避免负数
    [InlineData(6.67, 50.0, 50.0)]   // 0 < w < 8：同上
    [InlineData(8.0, 50.0, 50.0)]    // 扣完 Margin 正好 0：不夹取
    [InlineData(200.0, 50.0, 50.0)]  // 容器够宽：保持自然宽度
    [InlineData(30.0, 50.0, 22.0)]   // 扣完 Margin 仍为正：夹取到 containerWidth - 8
    [InlineData(100.0, 120.0, 92.0)] // 自然宽度大于容器可用宽度：夹取
    [InlineData(8.5, 50.0, 0.5)]     // 容器刚过 Margin：夹取到 0.5（仍为正）
    public void ComputeEqualizedMinWidth_ReturnsExpected(double containerWidth, double maxNaturalWidth, double expected)
    {
        var result = TaskOptionEqualizeLogic.ComputeEqualizedMinWidth(maxNaturalWidth, containerWidth);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(0.0, 0.0)]   // 自然宽度为 0：不设置 MinWidth
    [InlineData(200.0, 0.0)]
    [InlineData(200.0, -1.0)]
    [InlineData(200.0, double.NaN)]
    [InlineData(200.0, double.NegativeInfinity)]
    public void ComputeEqualizedMinWidth_NonPositiveNaturalWidth_ReturnsNull(double containerWidth, double maxNaturalWidth)
    {
        Assert.Null(TaskOptionEqualizeLogic.ComputeEqualizedMinWidth(maxNaturalWidth, containerWidth));
    }

    [Fact]
    public void ComputeEqualizedMinWidth_TinyContainerSweep_NeverNonPositive()
    {
        // 复现输入：container.Bounds.Width ≈ 1.3333 时旧实现算出 maxWidth = -6.666666666666667。
        for (var w = 0.0; w <= 12.0; w += 0.25)
        {
            var result = TaskOptionEqualizeLogic.ComputeEqualizedMinWidth(50, w);

            Assert.NotNull(result);
            Assert.True(result > 0, $"containerWidth={w} produced {result}");
        }
    }

    [Fact]
    public void ComputeEqualizedMinWidth_ReproContainerWidth_KeepsNaturalWidth()
    {
        // 用户报错：containerWidth - 8 = -6.666666666666667 ⇒ containerWidth ≈ 1.3333。
        var result = TaskOptionEqualizeLogic.ComputeEqualizedMinWidth(50, 1.333333333333333);

        Assert.Equal(50, result);
    }

    [Fact]
    public void ComputeEqualizedMinWidth_NaNContainer_KeepsNaturalWidth()
    {
        Assert.Equal(50, TaskOptionEqualizeLogic.ComputeEqualizedMinWidth(50, double.NaN));
    }
}
