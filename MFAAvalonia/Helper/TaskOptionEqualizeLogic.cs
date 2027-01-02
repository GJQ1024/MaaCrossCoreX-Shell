using System;

namespace MFAAvalonia.Helper;

/// <summary>
/// TaskOptionGenerator 复选框组「等宽按钮」的宽度夹取纯逻辑。不引用 Avalonia 类型，便于单测。
/// </summary>
public static class TaskOptionEqualizeLogic
{
    /// <summary>按钮横向 Margin 之和（Margin Left + Right）。</summary>
    public const double ButtonHorizontalMargin = 2 + 6;

    /// <summary>
    /// 计算等宽按钮的 MinWidth。
    /// 仅当容器已布局（containerWidth &gt; 0）且扣掉横向 Margin 后仍有正空间时才夹取；
    /// 否则保留自然最大宽度，避免把 ≤0 的值赋给 MinWidth（Avalonia Layoutable.MinWidth 会抛 ArgumentException）。
    /// 返回 null 表示不应设置 MinWidth（自然宽度非正，或夹取结果非正）。
    /// </summary>
    public static double? ComputeEqualizedMinWidth(double maxNaturalWidth, double containerWidth)
    {
        if (!(maxNaturalWidth > 0)) return null;

        var width = maxNaturalWidth;
        if (containerWidth > 0)
        {
            var available = containerWidth - ButtonHorizontalMargin;
            if (available > 0)
                width = Math.Min(width, available);
        }

        return width > 0 ? width : null;
    }
}
