using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BypassSoftware
{
    internal sealed class FloatingEyeButton : Form
    {
        private const double IdleOpacity = 0.14;
        private const double ActiveOpacity = 0.96;
        private static readonly Color IdleFill = Color.FromArgb(248, 248, 250);
        private static readonly Color ActiveFill = Color.White;
        private static readonly Color IdleRing = Color.FromArgb(224, 224, 230);
        private static readonly Color ActiveRing = Color.FromArgb(196, 200, 208);
        private static readonly Color ActiveAlertRing = Color.FromArgb(46, 160, 108);
        private static readonly Color IdleIcon = Color.FromArgb(95, 95, 102);
        private static readonly Color ActiveIcon = Color.FromArgb(28, 30, 34);
        private static readonly Color ActiveAlertIcon = Color.FromArgb(24, 128, 82);
        private static readonly IntPtr TopmostWindow = new IntPtr(-1);
        private const int WmClose = 0x0010;
        private const int NoActivation = 0x08000000;
        private const int ToolWindow = 0x00000080;
        private const int TaskbarWindow = 0x00040000;
        private const uint KeepSize = 0x0001;
        private const uint KeepFocus = 0x0010;
        private const uint ShowWindowFlag = 0x0040;

        private readonly Action toggleAlert;
        private readonly Action bringOnTop;
        private readonly Action openApp;
        private readonly Action<bool> visibilityChanged;
        private readonly ContextMenuStrip menu;
        private readonly ToolStripMenuItem toggleMenuItem;
        private readonly ToolTip tip = new ToolTip();
        private readonly IDisposable topmostGuard;
        private Rectangle anchorArea;
        private bool alertOpen;
        private bool desiredVisible = true;
        private bool hovered;
        private bool menuOpen;
        private bool allowClose;

        public FloatingEyeButton(Action toggleAlert, Action bringOnTop, Action openApp,
            Action<bool> visibilityChanged)
        {
            this.toggleAlert = toggleAlert;
            this.bringOnTop = bringOnTop;
            this.openApp = openApp;
            this.visibilityChanged = visibilityChanged;

            Text = "Bypass Software quick toggle";
            AccessibleName = "Bypass Software eye toggle";
            AccessibleDescription = "Show, hide, or bring the Bypass Software notification on the Windows desktop.";
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            Cursor = Cursors.Hand;
            BackColor = IdleFill;
            Opacity = IdleOpacity;
            ClientSize = new Size(40, 40);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            UpdateRoundRegion();
            SizeChanged += (sender, args) => UpdateRoundRegion();

            menu = new ContextMenuStrip
            {
                Renderer = new ToolStripProfessionalRenderer(new MenuColors()),
                BackColor = Theme.Card, ForeColor = Theme.Text,
                ShowImageMargin = false, Font = Theme.Body
            };
            toggleMenuItem = new ToolStripMenuItem("Show notification (F9)", null, (sender, args) => this.toggleAlert());
            var raiseMenuItem = new ToolStripMenuItem("Bring notification on top", null, (sender, args) => this.bringOnTop());
            var openMenuItem = new ToolStripMenuItem("Open Bypass Software", null, (sender, args) => this.openApp());
            var hideButtonItem = new ToolStripMenuItem("Hide eye button", null, (sender, args) => SetDesiredVisible(false));
            foreach (ToolStripItem item in new ToolStripItem[]
            {
                toggleMenuItem, raiseMenuItem, new ToolStripSeparator(), openMenuItem, hideButtonItem
            })
            {
                item.ForeColor = Theme.Text;
                menu.Items.Add(item);
            }
            menu.Opening += (sender, args) =>
            {
                toggleMenuItem.Text = alertOpen ? "Hide notification (F9)" : "Show notification (F9)";
            };
            menu.Opened += (sender, args) => { menuOpen = true; UpdateVisualState(); };
            menu.Closed += (sender, args) =>
            {
                menuOpen = false;
                UpdateVisualState();
                TopmostGuardian.RequestCheck();
            };

            tip.SetToolTip(this, "Show or hide notification (F9) · Right-click for options");
            MouseEnter += (sender, args) => { hovered = true; UpdateVisualState(); };
            MouseLeave += (sender, args) => { hovered = false; UpdateVisualState(); };
            MouseUp += HandleMouseUp;

            topmostGuard = TopmostGuardian.Register(this,
                () => desiredVisible && !allowClose && !Disposing && !IsDisposed,
                () => !menuOpen && !TopmostGuardian.HasOpenDropdown,
                isPriorityOverlay: true);
        }

        public bool DesiredVisible { get { return desiredVisible; } }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams settings = base.CreateParams;
                settings.ExStyle &= ~TaskbarWindow;
                settings.ExStyle |= ToolWindow | NoActivation;
                return settings;
            }
        }

        private void UpdateVisualState()
        {
            bool active = hovered || menuOpen;
            double targetOpacity = active ? ActiveOpacity : IdleOpacity;
            if (Math.Abs(Opacity - targetOpacity) > 0.001) Opacity = targetOpacity;
            Invalidate();
        }

        public void SetAlertVisible(bool visible)
        {
            if (alertOpen == visible) return;
            alertOpen = visible;
            Invalidate();
        }

        public void SetDesiredVisible(bool visible)
        {
            desiredVisible = visible;
            if (visible)
            {
                if (!Visible) Show();
                if (!anchorArea.IsEmpty) AnchorToWorkArea(anchorArea);
                TopmostGuardian.RequestCheck();
            }
            else
            {
                Hide();
            }
            if (visibilityChanged != null) visibilityChanged(visible);
        }

        public void AnchorToWorkArea(Rectangle area)
        {
            if (area.Width <= 0 || area.Height <= 0) return;
            anchorArea = area;
            int margin = Math.Max(12, Width / 3);
            int x = Math.Max(area.Left, area.Right - Width - margin);
            int y = Math.Max(area.Top, area.Bottom - Height - margin);
            if (!IsHandleCreated)
            {
                Location = new Point(x, y);
                return;
            }
            if (desiredVisible)
            {
                SetWindowPos(Handle, TopmostWindow, x, y, 0, 0, KeepSize | KeepFocus | ShowWindowFlag);
            }
            else
            {
                Location = new Point(x, y);
            }
        }

        public void AllowCloseAndDispose()
        {
            allowClose = true;
            desiredVisible = false;
            Dispose();
        }

        private void HandleMouseUp(object sender, MouseEventArgs args)
        {
            if (!ClientRectangle.Contains(args.Location)) return;
            if (args.Button == MouseButtons.Left)
            {
                toggleAlert();
                return;
            }
            if (args.Button == MouseButtons.Right)
            {
                SetForegroundWindow(Handle);
                menu.Show(this, new Point(args.X, args.Y));
            }
        }

        private void UpdateRoundRegion()
        {
            if (Width < 2 || Height < 2) return;
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(0, 0, Width, Height);
                Region previous = Region;
                Region = new Region(path);
                if (previous != null) previous.Dispose();
            }
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            Graphics graphics = args.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            bool active = hovered || menuOpen;
            graphics.Clear(active ? ActiveFill : IdleFill);

            Color ringColor = active ? (alertOpen ? ActiveAlertRing : ActiveRing) : IdleRing;
            float ringWidth = active && alertOpen ? 1.8f : 1.4f;
            using (var ring = new Pen(ringColor, ringWidth))
                graphics.DrawEllipse(ring, 1.5f, 1.5f, Width - 3f, Height - 3f);

            Color iconColor = active ? (alertOpen ? ActiveAlertIcon : ActiveIcon) : IdleIcon;
            float cx = Width / 2f;
            float cy = Height / 2f;
            float halfW = Width * 0.28f;
            float ctrlY = Height * 0.24f;
            using (var eyePath = new GraphicsPath())
            {
                eyePath.AddBezier(cx - halfW, cy, cx - halfW * 0.45f, cy - ctrlY, cx + halfW * 0.45f, cy - ctrlY, cx + halfW, cy);
                eyePath.AddBezier(cx + halfW, cy, cx + halfW * 0.45f, cy + ctrlY, cx - halfW * 0.45f, cy + ctrlY, cx - halfW, cy);
                eyePath.CloseFigure();
                using (var outline = new Pen(iconColor, Math.Max(1.5f, Width * 0.045f)))
                    graphics.DrawPath(outline, eyePath);
            }

            float pupilRadius = Width * 0.095f;
            using (var fill = new SolidBrush(iconColor))
                graphics.FillEllipse(fill, cx - pupilRadius, cy - pupilRadius, pupilRadius * 2f, pupilRadius * 2f);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == WmClose && !allowClose)
            {
                message.Result = IntPtr.Zero;
                return;
            }
            TopmostGuardian.ProtectWindowPosChanging(ref message,
                () => desiredVisible && !allowClose && !Disposing && !IsDisposed && !menuOpen);
            base.WndProc(ref message);
        }

        protected override void OnFormClosing(FormClosingEventArgs args)
        {
            if (!allowClose && args.CloseReason != CloseReason.WindowsShutDown &&
                args.CloseReason != CloseReason.ApplicationExitCall)
            {
                args.Cancel = true;
                return;
            }
            base.OnFormClosing(args);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                desiredVisible = false;
                if (topmostGuard != null) topmostGuard.Dispose();
                menu.Dispose();
                tip.Dispose();
            }
            base.Dispose(disposing);
        }

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y,
            int width, int height, uint flags);

        private sealed class MenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Theme.Card; } }
            public override Color MenuBorder { get { return Theme.Border; } }
            public override Color MenuItemSelected { get { return Theme.SecondaryHover; } }
            public override Color MenuItemBorder { get { return Theme.SecondaryHover; } }
        }
    }
}
