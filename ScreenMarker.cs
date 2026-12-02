using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Heylily
{
    internal sealed class ScreenMarker : Window
    {
        readonly DispatcherTimer check = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        bool clickThrough;

        internal ScreenMarker()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowActivated = false;
            ShowInTaskbar = false;
            Focusable = false;
            Topmost = true;
            Opacity = 0;
            Width = Height = 16;
            IsHitTestVisible = false;
            Content = new Border { BorderBrush = Brushes.Orange, BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(4) };
            SourceInitialized += delegate
            {
                var source = (HwndSource)PresentationSource.FromVisual(this);
                const int extendedStyle = -20;
                const int markerStyle = 0x080000A0;
                SetWindowLong(source.Handle, extendedStyle, GetWindowLong(source.Handle, extendedStyle) | markerStyle);
                clickThrough = (GetWindowLong(source.Handle, extendedStyle) & markerStyle) == markerStyle;
                source.AddHook(HitTest);
            };
            Closed += delegate { check.Stop(); };
        }

        internal bool Place(Rect box, Func<bool> stillValid)
        {
            if (box.IsEmpty || box.Width < 6 || box.Height < 6 || !stillValid()) return false;
            Show();
            if (!clickThrough) return false;
            int x = (int)Math.Floor(box.Left), y = (int)Math.Floor(box.Top);
            using (var dpi = new ScreenDpiScope(true))
                if (!SetWindowPos(new WindowInteropHelper(this).Handle, new IntPtr(-1), x, y,
                    (int)Math.Ceiling(box.Right) - x, (int)Math.Ceiling(box.Bottom) - y, 0x0010)) return false;
            Opacity = 1;
            var age = System.Diagnostics.Stopwatch.StartNew();
            check.Tick += delegate { if (age.Elapsed >= TimeSpan.FromSeconds(6) || !stillValid()) Close(); };
            check.Start();
            return true;
        }

        static IntPtr HitTest(IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message != 0x0084) return IntPtr.Zero;
            handled = true;
            return new IntPtr(-1);
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr handle, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong(IntPtr handle, int index, int value);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int width, int height, uint flags);
    }
}
