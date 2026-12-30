// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace StorageFerry.App.Services;

/// <summary>
/// Opens a window whole on the work area of its monitor (without the taskbar). A notebook 1920 × 1080 at 150 % has a
/// work area of only 1280 × 672: the window shrinks (at most to its smallest size) and moves so that its title bar and
/// its footer are never outside the screen. A window with an owner is centered over it, the main window on the monitor
/// with the mouse.
/// </summary>
internal static class WindowPlacement
{
    private const uint MonitorDefaultToNearest = 2;

    /// <summary>Call in the constructor of the window: the size and the position are set before the window shows.</summary>
    public static void KeepOnWorkArea(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.SourceInitialized += (_, _) => Place(window);
    }

    private static void Place(Window window)
    {
        var target = PresentationSource.FromVisual(window)?.CompositionTarget;
        if (target is null)
            return;

        var center = OwnerCenter(window) ?? CursorPosition();
        if (center is null)
            return;

        var monitor = MonitorFromPoint(center.Value, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
            return;

        // Device pixels to the units of WPF (1/96 inch).
        var fromDevice = target.TransformFromDevice;
        var work = new Rect(
            fromDevice.Transform(new Point(info.Work.Left, info.Work.Top)),
            fromDevice.Transform(new Point(info.Work.Right, info.Work.Bottom)));
        var middle = fromDevice.Transform(new Point(center.Value.X, center.Value.Y));

        var width = Math.Max(window.MinWidth, Math.Min(window.Width, work.Width));
        var height = Math.Max(window.MinHeight, Math.Min(window.Height, work.Height));
        window.Width = width;
        window.Height = height;
        window.Left = Math.Max(work.Left, Math.Min(middle.X - width / 2, work.Right - width));
        window.Top = Math.Max(work.Top, Math.Min(middle.Y - height / 2, work.Bottom - height));
    }

    /// <summary>Center of the owner as it is on the screen (also when it is maximized), in device pixels.</summary>
    private static NativePoint? OwnerCenter(Window window)
    {
        if (window.Owner is null)
            return null;

        var handle = new WindowInteropHelper(window.Owner).Handle;
        return handle != IntPtr.Zero && GetWindowRect(handle, out var rect)
            ? new NativePoint { X = (rect.Left + rect.Right) / 2, Y = (rect.Top + rect.Bottom) / 2 }
            : null;
    }

    private static NativePoint? CursorPosition() => GetCursorPos(out var point) ? point : null;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }
}
