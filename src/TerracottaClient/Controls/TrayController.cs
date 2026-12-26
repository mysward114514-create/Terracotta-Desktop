using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using TerracottaClient.Core;

namespace TerracottaClient.Controls
{
    /// <summary>系统托盘图标与菜单（基于 WinForms NotifyIcon，图标由程序即时绘制）。</summary>
    public sealed class TrayController : IDisposable
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr handle);

        private readonly NotifyIcon _icon;
        private readonly Icon _idleIcon;
        private readonly Icon _activeIcon;
        private readonly ToolStripMenuItem _showItem;
        private readonly ToolStripMenuItem _copyItem;
        private readonly ToolStripMenuItem _leaveItem;
        private readonly ToolStripMenuItem _exitItem;

        private string _lastCode = "";

        public event Action ShowRequested;
        public event Action CopyCodeRequested;
        public event Action LeaveRoomRequested;
        public event Action ExitRequested;

        public TrayController()
        {
            _idleIcon = CreateIcon(false);
            _activeIcon = CreateIcon(true);

            _showItem = new ToolStripMenuItem("显示主窗口", null, (s, e) => Raise(ShowRequested));
            _copyItem = new ToolStripMenuItem("复制房间码", null, (s, e) => Raise(CopyCodeRequested));
            _leaveItem = new ToolStripMenuItem("退出房间", null, (s, e) => Raise(LeaveRoomRequested));
            _exitItem = new ToolStripMenuItem("退出陶瓦联机", null, (s, e) => Raise(ExitRequested));

            var menu = new ContextMenuStrip();
            menu.Items.Add(_showItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_copyItem);
            menu.Items.Add(_leaveItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_exitItem);

            _icon = new NotifyIcon
            {
                Icon = _idleIcon,
                Text = "陶瓦联机",
                Visible = true,
                ContextMenuStrip = menu
            };
            _icon.DoubleClick += (s, e) => Raise(ShowRequested);
        }

        private static void Raise(Action action)
        {
            if (action == null) return;
            try { action(); } catch (Exception ex) { LogBus.Error("Tray", ex.Message); }
        }

        private static Icon CreateIcon(bool active)
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (var path = RoundedRect(new RectangleF(3, 3, 26, 26), 7f))
                using (var brush = new LinearGradientBrush(new RectangleF(3, 3, 26, 26),
                           Color.FromArgb(0xF0, 0x8A, 0x5B), Color.FromArgb(0xB5, 0x4E, 0x2B),
                           LinearGradientMode.Vertical))
                {
                    g.FillPath(brush, path);
                }

                using (var tile = new SolidBrush(Color.FromArgb(0xFF, 0xF3, 0xE6)))
                using (var tile2 = new SolidBrush(Color.FromArgb(120, 255, 255, 255)))
                {
                    g.FillRectangle(tile, 9, 9, 6, 6);
                    g.FillRectangle(tile2, 17, 9, 6, 6);
                    g.FillRectangle(tile2, 9, 17, 6, 6);
                    g.FillRectangle(tile2, 17, 17, 6, 6);
                }

                if (active)
                {
                    using (var dot = new SolidBrush(Color.FromArgb(0x58, 0xC4, 0x6B)))
                    using (var ring = new SolidBrush(Color.FromArgb(0x15, 0x17, 0x1C)))
                    {
                        g.FillEllipse(ring, 19, 19, 13, 13);
                        g.FillEllipse(dot, 21, 21, 9, 9);
                    }
                }

                IntPtr handle = bmp.GetHicon();
                var icon = Icon.FromHandle(handle);
                // 复制一份，避免依赖位图句柄
                var clone = (Icon)icon.Clone();
                DestroyIcon(handle);
                return clone;
            }
        }

        private static GraphicsPath RoundedRect(RectangleF bounds, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2;
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public void Update(string tooltip, bool inRoom, bool hasCode, string code)
        {
            try
            {
                _icon.Icon = inRoom ? _activeIcon : _idleIcon;
                string text = string.IsNullOrEmpty(tooltip) ? "陶瓦联机" : tooltip;
                if (text.Length > 60) text = text.Substring(0, 60);
                _icon.Text = text;
                _lastCode = code ?? "";
                _copyItem.Enabled = hasCode;
                _leaveItem.Enabled = inRoom;
            }
            catch (Exception ex)
            {
                LogBus.Warn("Tray", "更新托盘失败：" + ex.Message);
            }
        }

        public void ShowBalloon(string title, string text)
        {
            try
            {
                _icon.BalloonTipTitle = title;
                _icon.BalloonTipText = text;
                _icon.ShowBalloonTip(3000);
            }
            catch { }
        }

        public string LastCode { get { return _lastCode; } }

        public void Dispose()
        {
            try
            {
                _icon.Visible = false;
                _icon.Dispose();
                _idleIcon.Dispose();
                _activeIcon.Dispose();
            }
            catch { }
        }
    }
}
