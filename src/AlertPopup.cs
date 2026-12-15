using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BypassSoftware
{
    internal sealed partial class AlertPopup : Form
    {
        private static readonly IntPtr TopmostWindow = new IntPtr(-1);
        private const int NoActivation = 0x08000000;
        private const int ToolWindow = 0x00000080;
        private const int TaskbarWindow = 0x00040000;
        private const int TransparentInput = 0x00000020;
        private const int ShowNormalWithoutFocus = 4;
        private const uint KeepSize = 0x0001;
        private const uint KeepPosition = 0x0002;
        private const uint KeepFocus = 0x0010;
        private const uint ShowWindow = 0x0040;

        private readonly Timer hideTimer = new Timer { Interval = 6500 };
        private readonly Label message;
        private readonly bool interactive;
        private readonly IDisposable topmostGuard;
        private bool keepOnTop;

        public AlertPopup() : this(false) { }

        private AlertPopup(bool interactive)
        {
            this.interactive = interactive;
            Text = interactive ? "Bypass Software chat notification" : "Bypass Software alert";
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            // WinForms focuses topmost forms on Show. PlaceAboveApps raises passive alerts without activation.
            TopMost = interactive;
            BackColor = Theme.Card;
            ClientSize = new Size(410, 96);
            Theme.StyleCard(this);
            if (!interactive) Opacity = .98; // Layered Windows can pass pointer input through the passive popup.

            Theme.Place(this, new AppMark(), 16, 20, 40, 40);
            Theme.Place(this, Theme.Label("Bypass Software notification", Theme.Heading, Theme.Accent), 68, 12, interactive ? 232 : 322, 25);
            if (!interactive)
            {
                message = Theme.Label("", Theme.Body, Theme.Text);
                message.UseMnemonic = false;
                Theme.Place(this, message, 68, 40, 322, 34);
            }
            hideTimer.Tick += (sender, args) => Dismiss();
            topmostGuard = TopmostGuardian.Register(this,
                () => keepOnTop && !Disposing && !IsDisposed,
                () => Opacity > 0 && !TopmostGuardian.HasOpenDropdown,
                isPriorityOverlay: false);
        }

        partial void DisposeChatExtras();

        protected override bool ShowWithoutActivation { get { return !interactive; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams settings = base.CreateParams;
                // Use the tool-window style to keep this popup out of the taskbar without a hidden owner.
                settings.ExStyle &= ~TaskbarWindow;
                settings.ExStyle |= ToolWindow;
                if (!interactive) settings.ExStyle |= NoActivation | TransparentInput;
                return settings;
            }
        }

        public bool Present(string text, Rectangle chatBounds)
        {
            message.Text = text;
            Rectangle area = ForegroundWorkArea();
            keepOnTop = true;
            OpenOnScreen(area);
            Size textSize = TextRenderer.MeasureText(text, message.Font, new Size(message.Width, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix);
            message.Height = Math.Max(34, textSize.Height + 6);
            ClientSize = new Size(ClientSize.Width, message.Bottom + 20);
            bool opened = PlaceAboveApps(area, chatBounds);
            if (opened)
            {
                Update();
                hideTimer.Stop();
                hideTimer.Start();
                TopmostGuardian.RequestCheck();
            }
            else Dismiss();
            return opened;
        }

        private void OpenOnScreen(Rectangle area)
        {
            Location = PopupLocation(area);
            Show();
            if (IsIconic(Handle)) ShowWindowWithoutActivation(Handle, ShowNormalWithoutFocus);
        }

        private static Rectangle ForegroundWorkArea()
        {
            IntPtr foreground = GetForegroundWindow();
            return (foreground == IntPtr.Zero ? Screen.FromPoint(Cursor.Position) : Screen.FromHandle(foreground)).WorkingArea;
        }

        private bool PlaceAboveApps(Rectangle area, Rectangle occupied)
        {
            Point position = PopupLocation(area);
            if (!occupied.IsEmpty && occupied.IntersectsWith(new Rectangle(position, Size)))
            {
                int margin = Math.Max(12, Width / 21);
                int below = occupied.Bottom + margin;
                position = below + Height <= area.Bottom ? new Point(position.X, below) : new Point(area.Left + margin, position.Y);
            }
            if (IsIconic(Handle)) ShowWindowWithoutActivation(Handle, ShowNormalWithoutFocus);
            uint flags = KeepSize | ShowWindow;
            if (!interactive) flags |= KeepFocus;
            return SetWindowPos(Handle, TopmostWindow, position.X, position.Y, 0, 0, flags)
                && IsWindowVisible(Handle) && !IsIconic(Handle);
        }

        protected override void WndProc(ref Message message)
        {
            TopmostGuardian.ProtectWindowPosChanging(ref message,
                () => keepOnTop && !Disposing && !IsDisposed && Opacity > 0);
            base.WndProc(ref message);
        }

        protected override void OnDeactivate(EventArgs args)
        {
            base.OnDeactivate(args);
            if (!interactive || !keepOnTop || !Visible || !IsHandleCreated || Disposing || TopmostGuardian.HasOpenDropdown) return;
            // Let Windows finish activating the other window before restoring our stacking position.
            BeginInvoke(new MethodInvoker(() =>
            {
                if (keepOnTop && !IsDisposed && IsHandleCreated && Opacity > 0 && !TopmostGuardian.HasOpenDropdown)
                {
                    SetWindowPos(Handle, TopmostWindow, 0, 0, 0, 0, KeepSize | KeepPosition | KeepFocus | ShowWindow);
                    TopmostGuardian.RequestCheck();
                }
            }));
        }

        private Point PopupLocation(Rectangle area)
        {
            int margin = Math.Max(12, Width / 21);
            return new Point(Math.Max(area.Left, area.Right - Width - margin), area.Top + margin);
        }

        public void Dismiss()
        {
            keepOnTop = false;
            hideTimer.Stop();
            Hide();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                keepOnTop = false;
                if (topmostGuard != null) topmostGuard.Dispose();
                DisposeChatExtras();
                hideTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll", EntryPoint = "ShowWindow")]
        private static extern bool ShowWindowWithoutActivation(IntPtr window, int command);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y,
            int width, int height, uint flags);
    }
}
