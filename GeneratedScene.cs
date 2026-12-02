using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Heylily
{
    internal sealed class ScenePlan
    {
        static readonly HashSet<string> Shapes = new HashSet<string> { "box", "sphere", "cylinder", "cone", "ring", "arrow" };
        internal static readonly Dictionary<string, Color> Colors = new Dictionary<string, Color>
        {
            { "red", Color.FromRgb(235, 112, 99) }, { "orange", Color.FromRgb(245, 159, 77) }, { "yellow", Color.FromRgb(244, 212, 99) },
            { "green", Color.FromRgb(111, 211, 159) }, { "blue", Color.FromRgb(108, 173, 237) }, { "purple", Color.FromRgb(181, 140, 238) },
            { "white", Color.FromRgb(226, 237, 239) }, { "gray", Color.FromRgb(157, 174, 185) }
        };
        internal sealed class Part
        {
            internal string Shape, Color, Label;
            internal double X, Y, Z, Width, Height, Depth, Rotation;
        }

        internal string Title { get; private set; }
        internal string Source { get; private set; }
        internal List<Part> Parts { get; private set; }

        internal static ScenePlan Read(string topic, string source)
        {
            if (String.IsNullOrWhiteSpace(topic) || String.IsNullOrWhiteSpace(source) || source.Length > 4800) return null;
            var plan = new ScenePlan { Title = ShortLabel(topic, 36), Parts = new List<Part>() };
            if (plan.Title.Length == 0) return null;
            foreach (var line in source.Split('\n'))
            {
                var f = line.Trim().Trim('|').Split('|').Select(value => value.Trim()).ToArray();
                if (f.Length != 10 || !Shapes.Contains(f[0]) || !Colors.ContainsKey(f[1])) continue;
                var n = new double[7];
                bool valid = true;
                for (int i = 0; i < n.Length; i++)
                    if (!Double.TryParse(f[i + 2], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out n[i]) || Double.IsNaN(n[i]) || Double.IsInfinity(n[i])) valid = false;
                if (!valid || n.Take(3).Any(value => Math.Abs(value) > 12) || n.Skip(3).Take(3).Any(value => value < 0.12 || value > 12) || Math.Abs(n[6]) > 360) continue;
                string label = ShortLabel(f[9], 20);
                if (label.Length == 0 || label == "零件甲") continue;
                if (plan.Parts.Any(p => p.Shape == f[0] && p.X == n[0] && p.Y == n[1] && p.Z == n[2] && p.Width == n[3] && p.Height == n[4] && p.Depth == n[5] && p.Rotation == n[6])) continue;
                plan.Parts.Add(new Part { Shape = f[0], Color = f[1], Label = label, X = n[0], Y = n[1], Z = n[2], Width = n[3], Height = n[4], Depth = n[5], Rotation = n[6] });
                if (plan.Parts.Count >= 8) break;
            }
            if (plan.Parts.Count < 2 || plan.Parts.Select(part => part.Label).Distinct().Count() < 2
                || plan.Parts.Select(part => new Point3D(part.X, part.Y, part.Z)).Distinct().Count() < 2) return null;
            plan.RefreshSource();
            return plan;
        }

        void RefreshSource()
        {
            Source = String.Join("\n", Parts.Select(p => String.Join("|", new[] { p.Shape, p.Color }.Concat(new[] { p.X, p.Y, p.Z, p.Width, p.Height, p.Depth, p.Rotation }.Select(n => n.ToString(CultureInfo.InvariantCulture))).Concat(new[] { p.Label }))));
        }

        internal static string RequiredParts(string subject)
        {
            if (subject.Contains("杠杆")) return "必画：横向杠杆杆身（细长盒子）、杆身下方的支点（圆锥）、放在阻力一端的重物（盒子），三者名称必须分别含杠杆、支点、重物。可再加一个向下的用力箭头。";
            if (subject.Contains("火山")) return "必画：圆锥火山体、顶部火山口、纵向岩浆通道、下方岩浆房，四者标签必须分别含火山体、火山口、岩浆通道、岩浆房。火山体半透明，岩浆用红橙色。不要画地球、太阳或地核。";
            return "画出与题目直接相关的关键部件，省略无关物体。";
        }

        internal bool RelevantTo(string subject)
        {
            Func<string, bool> has = text => Parts.Any(part => part.Label.Contains(text));
            if (subject.Contains("杠杆")) return has("杠杆") && has("支点") && has("重物");
            if (subject.Contains("火山")) return has("火山体") && has("火山口") && has("岩浆通道") && has("岩浆房") && !has("太阳") && !has("地球") && !has("地核");
            return true;
        }

        internal void RefineLayout(string subject)
        {
            if (subject.Contains("杠杆"))
            {
                var beam = Place("杠杆", "box", -0.4, 0, 0, 7.2, 0.22, 0.7);
                var pivot = Place("支点", "cone", 1.05, -0.55, 0, 0.9, 0.9, 0.9);
                var load = Place("重物", "box", 2.65, 0.49, 0, 0.75, 0.75, 0.75);
                Parts = new List<Part> { beam, pivot, load };
                Parts.Add(new Part { Shape="arrow", Color="green", Label="向下用力", X=-3.3, Y=0.95, Width=0.48, Height=1.3, Depth=0.48, Rotation=180 });
            }
            else if (subject.Contains("火山"))
            {
                var cone = Place("火山体", "cone", 0, 0, 0, 4.8, 4.1, 4.8);
                var crater = Place("火山口", "ring", 0, 2.08, 0, 0.82, 0.55, 0.82);
                var conduit = Place("岩浆通道", "cylinder", 0, 0.22, 0.17, 0.34, 3.65, 0.34);
                var chamber = Place("岩浆房", "sphere", 0, -1.9, 0.17, 1.8, 0.95, 1.15);
                cone.Color="gray"; crater.Color="orange"; conduit.Color="red"; chamber.Color="orange";
                Parts = new List<Part> { chamber, conduit, crater, cone };
            }
            RefreshSource();
        }

        Part Place(string label, string shape, double x, double y, double z, double width, double height, double depth)
        {
            var found = Parts.FirstOrDefault(part => part.Label.Contains(label));
            string color = found != null ? found.Color : label == "杠杆" ? "blue" : label == "支点" ? "yellow" : "gray";
            return new Part { Label = label, Color = color, Shape = shape, X=x, Y=y, Z=z, Width=width, Height=height, Depth=depth };
        }

        internal static ScenePlan ReferenceLayout(string title, string subject)
        {
            var plan = new ScenePlan { Title = ShortLabel(title, 36), Parts = new List<Part>() };
            plan.RefineLayout(subject);
            return plan.Parts.Count > 0 ? plan : null;
        }

        internal static ScenePlan ExplicitGeometry(string title, string question)
        {
            var objects = Regex.Matches(question, "([红蓝绿黄橙紫灰白])色(立方体|盒子|球体|球|圆柱|圆锥)").Cast<Match>().ToList();
            if (objects.Count != 2 || objects[0].Groups[1].Value == objects[1].Groups[1].Value) return null;
            string tail = question.Substring(objects[1].Index + objects[1].Length);
            var position = Regex.Match(tail, "上方|上面|下方|下面|左边|左侧|右边|右侧");
            if (!position.Success) return null;
            int a = tail.IndexOf(objects[0].Groups[1].Value, StringComparison.Ordinal);
            int b = tail.IndexOf(objects[1].Groups[1].Value, StringComparison.Ordinal);
            int moving = a >= 0 && (b < 0 || a < b) ? 0 : 1;
            var plan = new ScenePlan { Title = ShortLabel(title, 36), Parts = new List<Part>() };
            string[] palette = { "red", "blue", "green", "yellow", "orange", "purple", "gray", "white" };
            foreach (var item in objects)
            {
                string name = item.Groups[2].Value;
                string shape = name.StartsWith("球") ? "sphere" : name == "圆柱" ? "cylinder" : name == "圆锥" ? "cone" : "box";
                plan.Parts.Add(new Part { Shape = shape, Color = palette["红蓝绿黄橙紫灰白".IndexOf(item.Groups[1].Value, StringComparison.Ordinal)],
                    Label = item.Value, Width = name == "盒子" ? 2.2 : 1.6, Height = 1.6, Depth = 1.6 });
            }
            var related = plan.Parts[moving]; var basePart = plan.Parts[1-moving];
            char direction = position.Value[0];
            if (direction == '上' || direction == '下') related.Y = (direction == '上' ? 1 : -1) * (related.Height + basePart.Height) / 2;
            else related.X = (direction == '右' ? 1 : -1) * (related.Width + basePart.Width) / 2;
            plan.RefreshSource(); return plan;
        }

        static string ShortLabel(string text, int limit)
        {
            text = Regex.Replace(text, @"[^\p{L}\p{N} \-·（）()]", "").Trim();
            return text.Length > limit ? text.Substring(0, limit) : text;
        }

        internal static string TakeSuggestion(ref string answer)
        {
            var match = Regex.Match(answer, @"(?m)^\s*【演示】\s*([^\r\n]{1,70})\s*$");
            if (!match.Success) return null;
            answer = (answer.Substring(0, match.Index) + answer.Substring(match.Index + match.Length)).Trim();
            var title = ShortLabel(match.Groups[1].Value, 36);
            return title.Length > 0 && title != "无" && title != "不需要" && title != "无需演示" ? title : null;
        }
    }

    internal sealed class GeneratedScene : Window
    {
        internal ScenePlan Plan { get; private set; }
        internal string Selected { get; private set; }
        readonly List<GeometryModel3D> models = new List<GeometryModel3D>();
        readonly Stopwatch motion = new Stopwatch();
        readonly TextBlock label = new TextBlock { Foreground = Brushes.WhiteSmoke, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        readonly AxisAngleRotation3D tilt = new AxisAngleRotation3D(new Vector3D(1, 0, 0), 22);
        readonly AxisAngleRotation3D turn = new AxisAngleRotation3D(new Vector3D(0, 1, 0), -18);

        internal GeneratedScene(ScenePlan plan, IntPtr target)
        {
            Plan = plan; Title = "Lily · " + plan.Title;
            Width = 540; Height = 470; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
            Background = Brushes.Transparent; AllowsTransparency = true; ShowActivated = false; ShowInTaskbar = false; Topmost = true;
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
            GearScene.ConfigureOverlay(this, target);

            var camera = new PerspectiveCamera(new Point3D(0, 0, 22), new Vector3D(0, 0, -1), new Vector3D(0, 1, 0), 44);
            var view = new Viewport3D { Camera = camera, Cursor = Cursors.SizeAll, ToolTip = "拖动旋转 · 滚轮缩放" };
            var world = new Model3DGroup();
            world.Children.Add(new AmbientLight(Color.FromRgb(115, 115, 115)));
            world.Children.Add(new DirectionalLight(Colors.White, new Vector3D(-2, -3, -5)));
            world.Children.Add(new DirectionalLight(Color.FromRgb(107, 173, 175), new Vector3D(3, 1, 3)));
            var items = new Model3DGroup();
            foreach (var part in plan.Parts)
            {
                var item = new GeometryModel3D { Geometry = Mesh(part.Shape) };
                var transform = new Transform3DGroup();
                transform.Children.Add(new ScaleTransform3D(part.Width, part.Height, part.Depth));
                transform.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 0, 1), part.Rotation)));
                transform.Children.Add(new TranslateTransform3D(part.X, part.Y, part.Z));
                item.Transform = transform; items.Children.Add(item); models.Add(item);
            }
            Rect3D b = items.Bounds;
            var assembly = new Transform3DGroup();
            assembly.Children.Add(new TranslateTransform3D(-b.X-b.SizeX/2, -b.Y-b.SizeY/2, -b.Z-b.SizeZ/2));
            var span = Math.Sqrt(b.SizeX*b.SizeX + b.SizeY*b.SizeY + b.SizeZ*b.SizeZ);
            var ratio = 10 / Math.Max(span, 0.3);
            assembly.Children.Add(new ScaleTransform3D(ratio, ratio, ratio));
            assembly.Children.Add(new RotateTransform3D(tilt)); assembly.Children.Add(new RotateTransform3D(turn));
            items.Transform = assembly; world.Children.Add(items); view.Children.Add(new ModelVisual3D { Content = world });
            var pivot = plan.Parts.FirstOrDefault(part => part.Label == "支点" && part.Shape == "cone");
            var conduit = plan.Parts.FirstOrDefault(part => part.Label == "岩浆通道" && part.Shape == "cylinder");
            AxisAngleRotation3D leverAngle = null;
            TranslateTransform3D force = null;
            var magma = new List<TranslateTransform3D>();
            if (pivot != null && plan.Parts.Any(part => part.Label == "杠杆"))
            {
                leverAngle = new AxisAngleRotation3D(new Vector3D(0, 0, 1), 0);
                var hinge = new RotateTransform3D(leverAngle, pivot.X, pivot.Y + pivot.Height / 2, pivot.Z);
                for (int i = 0; i < plan.Parts.Count; i++)
                {
                    var transform = (Transform3DGroup)models[i].Transform;
                    string kind = plan.Parts[i].Label;
                    if (kind == "杠杆" || kind == "重物") transform.Children.Add(hinge);
                    else if (kind == "向下用力") { force = new TranslateTransform3D(); transform.Children.Add(force); }
                }
            }
            else if (conduit != null)
            {
                var shell = items.Children.LastOrDefault();
                for (int i = 0; i < 4; i++)
                {
                    var bubble = new GeometryModel3D { Geometry = Mesh("sphere"), Material = new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(255, 190, 76))) };
                    var group = new Transform3DGroup();
                    group.Children.Add(new ScaleTransform3D(0.15, 0.17, 0.15));
                    var shift = new TranslateTransform3D(conduit.X, MagmaHeight(conduit.Y, conduit.Height, 0, i, 4), conduit.Z + 0.19);
                    magma.Add(shift); group.Children.Add(shift); bubble.Transform = group;
                    if (shell != null) items.Children.Insert(items.Children.IndexOf(shell), bubble); else items.Children.Add(bubble);
                }
            }
            bool semanticMotion = leverAngle != null || magma.Count != 0;
            var inspection = new AxisAngleRotation3D(new Vector3D(0, 1, 0), 0);
            if (!semanticMotion) assembly.Children.Add(new RotateTransform3D(inspection));
            EventHandler animate = delegate
            {
                if (!IsVisible || !motion.IsRunning) return;
                double elapsed = motion.Elapsed.TotalSeconds;
                if (leverAngle != null)
                {
                    leverAngle.Angle = LeverAngle(elapsed);
                    if (force != null) force.OffsetY = -0.36 * leverAngle.Angle / 9.0;
                }
                else if (conduit != null)
                    for (int i = 0; i < magma.Count; i++) magma[i].OffsetY = MagmaHeight(conduit.Y, conduit.Height, elapsed, i, magma.Count);
                else inspection.Angle = elapsed * 18 % 360;
            };
            Loaded += delegate { CompositionTarget.Rendering += animate; if (semanticMotion && SystemParameters.ClientAreaAnimation) motion.Start(); };
            Closed += delegate { motion.Stop(); CompositionTarget.Rendering -= animate; };

            Point previous = new Point();
            view.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) { previous = e.GetPosition(view); view.CaptureMouse(); };
            view.MouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (!view.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
                Point point = e.GetPosition(view); turn.Angle += (point.X-previous.X)*0.65; tilt.Angle -= (point.Y-previous.Y)*0.65; previous = point;
            };
            view.MouseLeftButtonUp += delegate { view.ReleaseMouseCapture(); };
            view.MouseWheel += delegate(object sender, MouseWheelEventArgs e) { camera.Position = new Point3D(0, 0, Math.Max(15, Math.Min(39, camera.Position.Z-e.Delta/120.0))); };

            var layout = new Grid(); layout.Children.Add(view);
            var footer = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center };
            var choices = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
            choices.Children.Add(Button("整体", delegate { Highlight(-1); }));
            foreach (var group in plan.Parts.Select(part => part.Label).Distinct().Take(8))
            {
                string part = group;
                choices.Children.Add(Button(part, delegate { Highlight(plan.Parts.FindIndex(item => item.Label == part)); }));
            }
            var motionButton = Button(semanticMotion && SystemParameters.ClientAreaAnimation ? "暂停动作" : semanticMotion ? "播放动作" : "自动旋转", delegate { });
            motionButton.Click += delegate
            {
                if (motion.IsRunning) { motion.Stop(); motionButton.Content = semanticMotion ? "继续动作" : "继续旋转"; }
                else { motion.Start(); motionButton.Content = semanticMotion ? "暂停动作" : "暂停旋转"; }
            };
            choices.Children.Add(motionButton);
            choices.Children.Add(Button("收起 3D", Close)); footer.Children.Add(choices);
            footer.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(22, 45, 40)), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(11, 7, 11, 7), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Child = label });
            layout.Children.Add(footer); Content = layout;
            Highlight(-1);
        }

        internal static double LeverAngle(double seconds) { return 4.5 * (1 - Math.Cos(seconds * Math.PI / 1.65)); }

        internal static double MagmaHeight(double center, double height, double time, int index, int count)
        {
            double phase = (time / 2.8 + (double)index / count) % 1;
            return center + height * (phase - 0.5);
        }

        void Highlight(int index)
        {
            Selected = index >= 0 ? Plan.Parts[index].Label : null;
            label.Text = Plan.Title + (Selected == null ? " · 示意模型" : " · " + Selected);
            for (int i = 0; i < models.Count; i++)
            {
                var part = Plan.Parts[i]; var color = ScenePlan.Colors[part.Color];
                if (Selected != null && part.Label != Selected) color = Color.FromRgb(80, 109, 103);
                var brush = new SolidColorBrush(color);
                if (part.Label.Contains("火山体")) brush.Opacity = 0.50;
                var surfaces = new MaterialGroup(); surfaces.Children.Add(new DiffuseMaterial(brush));
                if (brush.Opacity == 1) surfaces.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromArgb(70, 230, 250, 239)), 24));
                models[i].Material = models[i].BackMaterial = surfaces;
            }
        }

        static Button Button(string text, Action action)
        {
            var button = new Button { Content = text, Margin = new Thickness(2), Padding = new Thickness(6, 3, 6, 3), Background = new SolidColorBrush(Color.FromRgb(220,237,225)) };
            button.Click += delegate { action(); }; return button;
        }

        static MeshGeometry3D Mesh(string shape)
        {
            var mesh = new MeshGeometry3D();
            if (shape == "box")
            {
                Point3D[] v = Enumerable.Range(0, 8).Select(i => new Point3D((i&1)-0.5, ((i>>1)&1)-0.5, ((i>>2)&1)-0.5)).ToArray();
                int[][] faces = { new[]{0,2,3,1}, new[]{4,5,7,6}, new[]{0,4,6,2}, new[]{1,3,7,5}, new[]{0,1,5,4}, new[]{2,6,7,3} };
                foreach (int[] f in faces) Quad(mesh,v[f[0]],v[f[1]],v[f[2]],v[f[3]]);
            }
            else if (shape == "sphere" || shape == "ring")
            {
                for (int i=0;i<28;i++) for (int j=0;j<18;j++)
                    Quad(mesh,Curved(shape,i,j),Curved(shape,i+1,j),Curved(shape,i+1,j+1),Curved(shape,i,j+1));
            }
            else if (shape == "arrow")
            {
                Sides(mesh,0.13,0.13,-0.5,0.11); Sides(mesh,0.13,0.45,0.11,0.11); Sides(mesh,0.45,0,0.11,0.5);
            }
            else Sides(mesh,0.5,shape=="cone"?0:0.5,-0.5,0.5);
            mesh.Freeze(); return mesh;
        }

        static Point3D Curved(string shape,int i,int j)
        {
            double a=i*Math.PI/14, b=j*Math.PI/(shape=="ring"?9:18);
            if (shape=="ring") return new Point3D((0.39+0.11*Math.Cos(b))*Math.Cos(a),0.11*Math.Sin(b),(0.39+0.11*Math.Cos(b))*Math.Sin(a));
            return new Point3D(0.5*Math.Sin(b)*Math.Cos(a),0.5*Math.Cos(b),0.5*Math.Sin(b)*Math.Sin(a));
        }

        static void Sides(MeshGeometry3D mesh,double bottom,double top,double from,double to)
        {
            for (int i=0;i<24;i++)
            {
                double a=i*Math.PI/12,b=(i+1)*Math.PI/12;
                var p=new Point3D(bottom*Math.Cos(a),from,bottom*Math.Sin(a)); var q=new Point3D(bottom*Math.Cos(b),from,bottom*Math.Sin(b));
                var r=new Point3D(top*Math.Cos(b),to,top*Math.Sin(b)); var s=new Point3D(top*Math.Cos(a),to,top*Math.Sin(a));
                Quad(mesh,p,q,r,s); if(bottom>0) Quad(mesh,new Point3D(0,from,0),q,p,p); if(top>0) Quad(mesh,new Point3D(0,to,0),s,r,r);
            }
        }

        static void Quad(MeshGeometry3D mesh,Point3D a,Point3D b,Point3D c,Point3D d)
        {
            int start=mesh.Positions.Count;
            foreach(var p in new[]{a,b,c,d}) mesh.Positions.Add(p);
            foreach(int i in new[]{0,1,2,0,2,3}) mesh.TriangleIndices.Add(start+i);
        }
    }
}
