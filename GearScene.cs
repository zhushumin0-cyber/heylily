using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Heylily
{
    internal sealed class GearScene : Window
    {
        internal static readonly string[] Names = { "整体", "太阳轮", "行星轮", "齿圈" };
        internal static readonly string[] Lines = {
            "中间是太阳轮，周围三颗是行星轮，外侧是带内齿的齿圈。这个示例固定齿圈，转动太阳轮。你可以拖动模型，也可以问我其中一个部件。",
            "亮起的是太阳轮。它是这个示例的动力输入，通过外齿推动周围三颗行星轮。",
            "亮起的是行星轮。每颗行星轮一边绕自己的轴转，一边随行星架绕太阳轮公转。",
            "亮起的是外侧齿圈。它的齿朝内，在这个示例里保持固定。行星轮沿着它公转，让行星架比太阳轮转得更慢。"
        };

        readonly GeometryModel3D[] gears = new GeometryModel3D[5];
        readonly AxisAngleRotation3D sun = new AxisAngleRotation3D(new Vector3D(0, 0, 1), 0);
        readonly AxisAngleRotation3D carrier = new AxisAngleRotation3D(new Vector3D(0, 0, 1), 0);
        readonly AxisAngleRotation3D[] planets = new AxisAngleRotation3D[3];
        readonly AxisAngleRotation3D pitch = new AxisAngleRotation3D(new Vector3D(1, 0, 0), 24);
        readonly AxisAngleRotation3D yaw = new AxisAngleRotation3D(new Vector3D(0, 1, 0), -14);
        readonly PerspectiveCamera camera = new PerspectiveCamera(new Point3D(0, 0, 21), new Vector3D(0, 0, -1), new Vector3D(0, 1, 0), 42);
        readonly TextBlock caption = new TextBlock { Foreground = Brushes.WhiteSmoke, TextWrapping = TextWrapping.Wrap, MinHeight = 52, Margin = new Thickness(0, 12, 0, 0) };
        readonly EventHandler frame;
        readonly System.Diagnostics.Stopwatch motion = new System.Diagnostics.Stopwatch();
        double lastFrame;
        double angle;

        internal int ActivePart { get; private set; }

        internal GearScene(Action<int> explain, IntPtr target = default(IntPtr))
        {
            Title = "Lily · 行星齿轮";
            Width = 500; Height = 445;
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true; Background = Brushes.Transparent; ShowActivated = false;
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
            Topmost = true; ShowInTaskbar = false;

            var layout = new Grid();
            var subtitles = new Border { Background = new SolidColorBrush(Color.FromRgb(22, 45, 40)), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(11, 7, 11, 7), Margin = new Thickness(0, 8, 0, 0), Child = caption, HorizontalAlignment = HorizontalAlignment.Center };
            caption.Margin = new Thickness(0); caption.MinHeight = 0;
            var parts = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
            for (int i = 0; i < Names.Length; i++)
            {
                int part = i;
                var button = MakeButton(Names[i]);
                button.Click += delegate { explain(part); };
                parts.Children.Add(button);
            }
            var pause = MakeButton("暂停转动");
            pause.Click += delegate
            {
                if (motion.IsRunning) { motion.Stop(); pause.Content = "继续转动"; }
                else { motion.Start(); pause.Content = "暂停转动"; }
            };
            parts.Children.Add(pause);
            var dismiss = MakeButton("收起 3D");
            dismiss.Click += delegate { Close(); };
            parts.Children.Add(dismiss);

            // Leave all non-model pixels transparent so the underlying desktop remains clickable.
            var view = new Viewport3D { Camera = camera, Cursor = Cursors.SizeAll, ToolTip = "拖动旋转 · 滚轮缩放" };
            layout.Children.Add(view);
            var footer = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
            footer.Children.Add(parts); footer.Children.Add(subtitles); layout.Children.Add(footer);
            Point previous = new Point();
            view.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) { previous = e.GetPosition(view); view.CaptureMouse(); };
            view.MouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (!view.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
                Point current = e.GetPosition(view);
                yaw.Angle += (current.X - previous.X) * 0.65;
                pitch.Angle -= (current.Y - previous.Y) * 0.65;
                previous = current;
            };
            view.MouseLeftButtonUp += delegate { view.ReleaseMouseCapture(); };
            view.MouseWheel += delegate(object sender, MouseWheelEventArgs e)
            {
                camera.Position = new Point3D(0, 0, Math.Max(9, Math.Min(30, camera.Position.Z - e.Delta / 120.0)));
            };
            Content = layout;

            var world = new Model3DGroup();
            world.Children.Add(new AmbientLight(Color.FromRgb(115, 115, 115)));
            world.Children.Add(new DirectionalLight(Colors.White, new Vector3D(-2, -3, -5)));
            var assembly = new Model3DGroup();
            var orientation = new Transform3DGroup();
            orientation.Children.Add(new RotateTransform3D(pitch)); orientation.Children.Add(new RotateTransform3D(yaw));
            assembly.Transform = orientation;
            world.Children.Add(assembly);
            gears[0] = Gear(18, 1.26, 0.26, false);
            gears[0].Transform = new RotateTransform3D(sun);
            assembly.Children.Add(gears[0]);
            var orbit = new Model3DGroup { Transform = new RotateTransform3D(carrier) };
            assembly.Children.Add(orbit);
            for (int i = 0; i < planets.Length; i++)
            {
                double direction = i * Math.PI * 2 / planets.Length;
                planets[i] = new AxisAngleRotation3D(new Vector3D(0, 0, 1), 15);
                var transform = new Transform3DGroup();
                transform.Children.Add(new RotateTransform3D(planets[i]));
                transform.Children.Add(new TranslateTransform3D(2.10 * Math.Cos(direction), 2.10 * Math.Sin(direction), 0));
                gears[i + 1] = Gear(12, 0.84, 0.18, false);
                gears[i + 1].Transform = transform;
                orbit.Children.Add(gears[i + 1]);
            }
            gears[4] = Gear(42, 2.94, 3.32, true);
            assembly.Children.Add(gears[4]);
            view.Children.Add(new ModelVisual3D { Content = world });
            FocusPart(0);

            frame = delegate
            {
                double current = motion.Elapsed.TotalSeconds;
                angle = (angle + Math.Min(0.1, current - lastFrame) * 56) % 3600;
                lastFrame = current;
                sun.Angle = angle;
                carrier.Angle = angle * 0.3;
                foreach (var planet in planets) planet.Angle = 15 - angle * 1.05;
            };
            ConfigureOverlay(this, target);
            Loaded += delegate { motion.Start(); CompositionTarget.Rendering += frame; };
            Closed += delegate { CompositionTarget.Rendering -= frame; };
        }

        internal static void ConfigureOverlay(Window overlay, IntPtr target)
        {
            overlay.SourceInitialized += delegate
            {
                var source = (HwndSource)PresentationSource.FromVisual(overlay);
                source.AddHook(delegate(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
                {
                    if (message != 0x21) return IntPtr.Zero;
                    handled = true; return new IntPtr(3); // MA_NOACTIVATE
                });
                CenterOnDisplay(source.Handle, target);
            };
            overlay.Loaded += delegate { CenterOnDisplay(new WindowInteropHelper(overlay).Handle, target); };
        }

        static void CenterOnDisplay(IntPtr window, IntPtr target)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            NativeRect bounds;
            if (!GetMonitorInfo(MonitorFromWindow(target, 2), ref info) || !GetWindowRect(window, out bounds)) return;
            int height = bounds.Bottom - bounds.Top, width = bounds.Right - bounds.Left;
            var center = Center(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom, width, height);
            SetWindowPos(window, IntPtr.Zero, (int)center.X, (int)center.Y, 0, 0, 0x15);
        }

        internal static Point Center(int left, int top, int right, int bottom, int width, int height)
        {
            return new Point(left + (right - left - width) / 2, top + (bottom - top - height) / 2);
        }

        [StructLayout(LayoutKind.Sequential)] struct NativeRect { internal int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { internal int Size; internal NativeRect Monitor, Work; internal uint Flags; }
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out NativeRect bounds);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

        static Button MakeButton(string text)
        {
            return new Button { Content = text, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(9, 4, 9, 4),
                Background = new SolidColorBrush(Color.FromRgb(220, 237, 225)), BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
        }

        internal void FocusPart(int part)
        {
            ActivePart = part;
            caption.Text = Lines[part];
            for (int i = 0; i < gears.Length; i++)
            {
                int group = i == 0 ? 1 : i == 4 ? 3 : 2;
                Color color = group == 1 ? Color.FromRgb(240, 190, 101) : group == 2 ? Color.FromRgb(118, 203, 167) : Color.FromRgb(146, 179, 212);
                if (part != 0 && part != group) color = Color.FromRgb(67, 104, 96);
                gears[i].Material = gears[i].BackMaterial = new DiffuseMaterial(new SolidColorBrush(color));
            }
        }

        internal static int PickPart(string text, int current)
        {
            if (text.Contains("齿圈") || text.Contains("外圈")) return 3;
            if (text.Contains("行星轮")) return 2;
            if (text.Contains("太阳轮") || text.Contains("中间的齿轮")) return 1;
            if (text.Contains("亮起") || text.Contains("这个部件") || text.Contains("刚才讲的")) return current;
            return current >= 0 && text.Contains("行星齿轮") ? 0 : -1;
        }

        static GeometryModel3D Gear(int teeth, double radius, double rim, bool internalTeeth)
        {
            var mesh = new MeshGeometry3D();
            int count = teeth * 4;
            var profilePoints = new Point3D[count * 4];
            for (int i = 0; i < count; i++)
            {
                double angle = Math.PI * 2 * i / count;
                double profile = radius + ((i % 4 == 1 || i % 4 == 2) ? 0.085 : -0.085);
                double outer = internalTeeth ? rim : profile;
                double inner = internalTeeth ? 2 * radius - profile : rim;
                double x = Math.Cos(angle), y = Math.Sin(angle);
                profilePoints[i * 4] = new Point3D(outer * x, outer * y, 0.23);
                profilePoints[i * 4 + 1] = new Point3D(inner * x, inner * y, 0.23);
                profilePoints[i * 4 + 2] = new Point3D(outer * x, outer * y, -0.23);
                profilePoints[i * 4 + 3] = new Point3D(inner * x, inner * y, -0.23);
            }
            for (int i = 0; i < count; i++)
            {
                int a = i * 4, b = ((i + 1) % count) * 4;
                Quad(mesh, profilePoints[a], profilePoints[b], profilePoints[b + 1], profilePoints[a + 1]);
                Quad(mesh, profilePoints[a + 2], profilePoints[a + 3], profilePoints[b + 3], profilePoints[b + 2]);
                Quad(mesh, profilePoints[a], profilePoints[a + 2], profilePoints[b + 2], profilePoints[b]);
                Quad(mesh, profilePoints[a + 1], profilePoints[b + 1], profilePoints[b + 3], profilePoints[a + 3]);
            }
            mesh.Freeze();
            return new GeometryModel3D { Geometry = mesh };
        }

        static void Quad(MeshGeometry3D mesh, Point3D a, Point3D b, Point3D c, Point3D d)
        {
            int start = mesh.Positions.Count;
            foreach (Point3D point in new[] { a, b, c, d }) mesh.Positions.Add(point);
            foreach (int offset in new[] { 0, 1, 2, 0, 2, 3 }) mesh.TriangleIndices.Add(start + offset);
        }
    }
}
