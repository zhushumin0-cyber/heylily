using System;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Heylily
{
    internal sealed class DesktopInstance : IDisposable
    {
        readonly Mutex gate;
        readonly EventWaitHandle activate;
        readonly MemoryMappedFile owner;
        readonly bool owns;
        RegisteredWaitHandle watcher;
        bool disposed;

        internal DesktopInstance(string instanceId = null)
        {
            string id = @"Local\Heylily.Desktop." + (instanceId ?? WindowsIdentity.GetCurrent().User.Value);
            activate = new EventWaitHandle(false, EventResetMode.AutoReset, id + ".activate");
            try
            {
                gate = new Mutex(false, id + ".instance");
                try { owns = gate.WaitOne(0); }
                catch (AbandonedMutexException) { owns = true; }
                owner = MemoryMappedFile.CreateOrOpen(id + ".process", sizeof(int));
                if (owns)
                    using (var view = owner.CreateViewAccessor())
                    using (var process = Process.GetCurrentProcess()) view.Write(0, process.Id);
            }
            catch { if (owns) gate.ReleaseMutex(); if (gate != null) gate.Dispose(); if (owner != null) owner.Dispose(); activate.Dispose(); throw; }
        }

        internal bool IsPrimary { get { return owns; } }
        internal void NotifyPrimary()
        {
            using (var view = owner.CreateViewAccessor(0, sizeof(int), MemoryMappedFileAccess.Read))
            {
                int pid = view.ReadInt32(0);
                if (pid > 0) AllowSetForegroundWindow((uint)pid);
            }
            activate.Set();
        }

        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint processId);

        internal void Listen(Dispatcher dispatcher, Action open)
        {
            if (!owns) throw new InvalidOperationException("Only the primary instance may receive activation.");
            watcher = ThreadPool.RegisterWaitForSingleObject(activate, delegate
            {
                if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(new Action(delegate { if (!disposed) open(); }));
            }, null, Timeout.Infinite, false);
        }

        public void Dispose()
        {
            disposed = true;
            if (watcher != null) watcher.Unregister(null);
            if (owns) gate.ReleaseMutex();
            owner.Dispose(); gate.Dispose(); activate.Dispose();
        }
    }

    internal sealed class DesktopTray : IDisposable
    {
        readonly Forms.NotifyIcon tray;
        readonly Forms.ContextMenuStrip menu;
        readonly Forms.ToolStripMenuItem mute;
        readonly System.Drawing.Icon icon;

        internal DesktopTray(Action open, Action collapse, Action toggleMute, Action exit, Action openTasks)
        {
            using (var process = Process.GetCurrentProcess()) icon = System.Drawing.Icon.ExtractAssociatedIcon(process.MainModule.FileName);
            menu = new Forms.ContextMenuStrip();
            menu.Items.Add("打开 Lily", null, delegate { open(); });
            menu.Items.Add("收起到顶部", null, delegate { collapse(); });
            mute = new Forms.ToolStripMenuItem("静音") { CheckOnClick = false };
            mute.Click += delegate { toggleMute(); }; menu.Items.Add(mute);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("退出 Lily", null, delegate { exit(); });
            tray = new Forms.NotifyIcon { Text = "Heylily", Icon = icon ?? System.Drawing.SystemIcons.Application, ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += delegate(object sender, Forms.MouseEventArgs e) { if (e.Button == Forms.MouseButtons.Left) open(); };
            tray.BalloonTipClicked += delegate { openTasks(); };
        }

        internal void SetMuted(bool muted) { mute.Checked = muted; mute.Text = muted ? "取消静音" : "静音"; }

        internal void Remind(string message)
        {
            tray.ShowBalloonTip(10000, "Lily · 待办提醒", message, Forms.ToolTipIcon.Info);
        }

        public void Dispose()
        {
            tray.Visible = false; tray.Dispose(); menu.Dispose(); if (icon != null) icon.Dispose();
        }
    }

    internal static class DesktopAttention
    {
        internal static void BringForward(System.Windows.Window window)
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            if (!IsWindowEnabled(handle))
            {
                IntPtr popup = GetLastActivePopup(handle);
                if (popup != IntPtr.Zero && popup != handle && IsWindowVisible(popup))
                {
                    SetForegroundWindow(popup); return;
                }
            }
            if (window.Activate() || SetForegroundWindow(handle)) return;
            var flash = new Flash { Size = (uint)Marshal.SizeOf(typeof(Flash)), Window = handle, Flags = 2, Count = 2 };
            FlashWindowEx(ref flash);
        }

        [StructLayout(LayoutKind.Sequential)] struct Flash { internal uint Size; internal IntPtr Window; internal uint Flags, Count, Timeout; }
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr handle);
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr handle);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr handle);
        [DllImport("user32.dll")] static extern IntPtr GetLastActivePopup(IntPtr handle);
        [DllImport("user32.dll")] static extern bool FlashWindowEx(ref Flash info);
    }
}
