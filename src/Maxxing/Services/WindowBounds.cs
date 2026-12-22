using System;
using System.Windows;

namespace Maxxing.Services;

/// <summary>记住上次窗口位置，同时防止换显示器/拔掉副屏后窗口落在屏幕外。</summary>
public static class WindowBounds
{
    public static bool TryResolve(
        double? left, double? top, double? width, double? height,
        double minWidth, double minHeight,
        double virtualLeft, double virtualTop, double virtualWidth, double virtualHeight,
        out Rect rect)
    {
        rect = Rect.Empty;
        if (left is null || top is null || width is null || height is null) return false;
        if (double.IsNaN(left.Value) || double.IsNaN(top.Value) || double.IsNaN(width.Value) || double.IsNaN(height.Value)) return false;
        if (double.IsInfinity(left.Value) || double.IsInfinity(top.Value) || double.IsInfinity(width.Value) || double.IsInfinity(height.Value)) return false;
        if (virtualWidth <= 0 || virtualHeight <= 0) return false;

        double w = Math.Clamp(width.Value, minWidth, Math.Max(minWidth, virtualWidth));
        double h = Math.Clamp(height.Value, minHeight, Math.Max(minHeight, virtualHeight));
        double maxLeft = Math.Max(virtualLeft, virtualLeft + virtualWidth - w);
        double maxTop = Math.Max(virtualTop, virtualTop + virtualHeight - h);
        double l = Math.Clamp(left.Value, virtualLeft, maxLeft);
        double t = Math.Clamp(top.Value, virtualTop, maxTop);
        rect = new Rect(l, t, w, h);
        return true;
    }
}