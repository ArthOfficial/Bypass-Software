using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace BypassSoftware
{
    internal static class TopmostGuardian
    {
        private static readonly IntPtr TopmostWindow = new IntPtr(-1);
        private static readonly IntPtr NotTopmostWindow = new IntPtr(-2);
        private static readonly int CurrentProcessId = Process.GetCurrentProcess().Id;

        private const int GetWindowPrev = 3;
        private const int GetWindowOwner = 4;
        private const int ExtendedStyleIndex = -20;
        private const int TopmostExtendedStyle = 0x00000008;
        private const int LayeredExtendedStyle = 0x00080000;
        private const int LayeredAlphaFlag = 0x00000002;
        private const int CloakedAttribute = 14;
        private const int ShowNormalNoActivate = 4;
        private const int RestoreCommand = 9;
        private const uint KeepSize = 0x0001;
        private const uint KeepPosition = 0x0002;
        private const uint KeepZOrder = 0x0004;
        private const uint KeepFocus = 0x0010;
        private const uint ShowWindowFlag = 0x0040;
        private const uint HideWindowFlag = 0x0080;
        private const int WindowPosChangingMessage = 0x0046;
        private const uint EventForeground = 0x0003;
        private const uint EventSwitchEnd = 0x0015;
        private const uint EventMinimizeStart = 0x0016;
        private const uint EventMinimizeEnd = 0x0017;
        private const uint EventReorder = 0x8004;
        private const uint WinEventOutOfContext = 0x0000;
        private const uint WinEventSkipOwnProcess = 0x0002;
        private const int WatchdogIntervalMilliseconds = 200;
        private const long MinRaiseIntervalMilliseconds = 45;
        private const int MaxWindowWalk = 512;

        [ThreadStatic]
        private static ThreadGuardian current;
        [ThreadStatic]
        private static int openDropdownDepth;

        public static bool HasOpenDropdown
        {
            get { return openDropdownDepth > 0; }
        }

        public static IDisposable EnterDropdown(ToolStripDropDown menu)
        {
            return new DropdownScope(menu);
        }

        internal interface IGuardPolicy
        {
            Form Form { get; }
            bool ShouldStayOnTop { get; }
            bool CanRaiseNow { get; }
            bool IsPriorityOverlay { get; }
        }

        public static IDisposable Register(Form form, Func<bool> shouldStayOnTop, Func<bool> canRaiseNow, bool isPriorityOverlay)
        {
            var guardian = current ?? (current = new ThreadGuardian());
            return guardian.Add(new GuardEntry(form, shouldStayOnTop, canRaiseNow, isPriorityOverlay));
        }

        public static void RequestCheck()
        {
            if (current != null) current.ScheduleCheck();
        }

        public static void ProtectWindowPosChanging(ref Message message, Func<bool> active)
        {
            if (openDropdownDepth > 0) return;
            if (message.Msg != WindowPosChangingMessage || message.LParam == IntPtr.Zero || !active()) return;
            var pos = (WindowPos)Marshal.PtrToStructure(message.LParam, typeof(WindowPos));
            if ((pos.Flags & HideWindowFlag) != 0 || (pos.Flags & KeepZOrder) != 0) return;
            if (pos.InsertAfter == TopmostWindow) return;
            if (!IsWindowEnabled(pos.Window)) return;
            if (HasOwnPopupAbove(pos.Window)) return;
            pos.InsertAfter = TopmostWindow;
            Marshal.StructureToPtr(pos, message.LParam, false);
        }

        public static bool IsWindowObscuredOrHidden(IntPtr targetHandle, bool allowOwnModalAbove, bool treatChatDialogAsObscuring)
        {
            if (targetHandle == IntPtr.Zero || !IsWindowVisible(targetHandle) || IsIconic(targetHandle) || IsCloaked(targetHandle))
                return true;
            if ((GetWindowExtendedStyle(targetHandle) & TopmostExtendedStyle) == 0)
                return true;

            NativeRect targetRect;
            if (!GetWindowRect(targetHandle, out targetRect)) return true;
            Rectangle targetBounds = targetRect.ToRectangle();
            if (targetBounds.Width <= 0 || targetBounds.Height <= 0) return true;

            IntPtr foreground = GetForegroundWindow();
            IntPtr currentWindow = GetWindow(targetHandle, GetWindowPrev);
            for (int step = 0; step < MaxWindowWalk && currentWindow != IntPtr.Zero; step++)
            {
                if (IsWindowVisible(currentWindow) && !IsIconic(currentWindow) && !IsCloaked(currentWindow))
                {
                    NativeRect otherRect;
                    if (GetWindowRect(currentWindow, out otherRect))
                    {
                        Rectangle otherBounds = otherRect.ToRectangle();
                        if (otherBounds.Width > 0 && otherBounds.Height > 0 && targetBounds.IntersectsWith(otherBounds) &&
                            !IsTransparentLayered(currentWindow))
                        {
                            uint processId;
                            GetWindowThreadProcessId(currentWindow, out processId);
                            if ((int)processId == CurrentProcessId)
                            {
                                if (IsIgnorableOwnWindow(currentWindow, targetHandle, allowOwnModalAbove, treatChatDialogAsObscuring, foreground))
                                {
                                    currentWindow = GetWindow(currentWindow, GetWindowPrev);
                                    continue;
                                }
                            }
                            return true;
                        }
                    }
                }
                currentWindow = GetWindow(currentWindow, GetWindowPrev);
            }
            return false;
        }

        public static void ForceBringToFront(Form form, Control focusTarget)
        {
            if (form == null || form.IsDisposed || !form.IsHandleCreated) return;
            IntPtr handle = form.Handle;
            if (IsIconic(handle)) ShowWindowNative(handle, RestoreCommand);
            SetWindowPos(handle, TopmostWindow, 0, 0, 0, 0, KeepSize | KeepPosition | ShowWindowFlag);

            form.Activate();
            if (focusTarget != null && !focusTarget.IsDisposed && focusTarget.CanFocus &&
                (Form.ActiveForm == form || GetForegroundWindow() == handle))
            {
                focusTarget.Focus();
            }
        }

        private static bool HasOwnPopupAbove(IntPtr targetHandle)
        {
            IntPtr currentWindow = GetWindow(targetHandle, GetWindowPrev);
            for (int step = 0; step < 64 && currentWindow != IntPtr.Zero; step++)
            {
                if (IsWindowVisible(currentWindow))
                {
                    uint processId;
                    GetWindowThreadProcessId(currentWindow, out processId);
                    if ((int)processId == CurrentProcessId &&
                        (GetWindow(currentWindow, GetWindowOwner) == targetHandle || IsPopupOrMenuWindow(currentWindow)))
                    {
                        return true;
                    }
                }
                currentWindow = GetWindow(currentWindow, GetWindowPrev);
            }
            return false;
        }

        private static bool IsIgnorableOwnWindow(IntPtr window, IntPtr targetHandle, bool allowOwnModalAbove,
            bool treatChatDialogAsObscuring, IntPtr foreground)
        {
            if (GetWindow(window, GetWindowOwner) == targetHandle) return allowOwnModalAbove;
            if (IsPopupOrMenuWindow(window)) return allowOwnModalAbove;
            Control control = Control.FromHandle(window);
            if (control is FloatingEyeButton) return true;
            if (control is ChatGptDialog)
                return !treatChatDialogAsObscuring && foreground == window;
            if (control is AlertPopup)
            {
                // Keep FloatingEyeButton above AlertPopup without causing AlertPopup to fight back.
                return Control.FromHandle(targetHandle) is FloatingEyeButton;
            }
            return false;
        }

        private static bool IsPopupOrMenuWindow(IntPtr window)
        {
            string className = WindowClassName(window);
            if (className == "#32768" || className == "tooltips_class32") return true;
            Control control = Control.FromHandle(window);
            return control is ToolStripDropDown;
        }

        private static string WindowClassName(IntPtr window)
        {
            var buffer = new StringBuilder(64);
            int length = GetClassName(window, buffer, buffer.Capacity);
            return length <= 0 ? "" : buffer.ToString(0, length);
        }

        private static bool IsTransparentLayered(IntPtr window)
        {
            if ((GetWindowExtendedStyle(window) & LayeredExtendedStyle) == 0) return false;
            uint key;
            byte alpha;
            uint flags;
            return GetLayeredWindowAttributes(window, out key, out alpha, out flags) &&
                (flags & LayeredAlphaFlag) != 0 && alpha == 0;
        }

        private static bool IsCloaked(IntPtr window)
        {
            uint cloaked;
            return DwmGetWindowAttribute(window, CloakedAttribute, out cloaked, sizeof(uint)) == 0 && cloaked != 0;
        }

        private static long GetWindowExtendedStyle(IntPtr window)
        {
            return IntPtr.Size == 8 ? GetWindowLongPtr64(window, ExtendedStyleIndex).ToInt64() : GetWindowLong32(window, ExtendedStyleIndex);
        }

        private sealed class GuardEntry : IGuardPolicy
        {
            private readonly Func<bool> shouldStayOnTop;
            private readonly Func<bool> canRaiseNow;
            public readonly Stopwatch RaiseClock = new Stopwatch();
            public bool HadPreviousAttemptFailed;

            public GuardEntry(Form form, Func<bool> shouldStayOnTop, Func<bool> canRaiseNow, bool isPriorityOverlay)
            {
                Form = form;
                this.shouldStayOnTop = shouldStayOnTop;
                this.canRaiseNow = canRaiseNow;
                IsPriorityOverlay = isPriorityOverlay;
            }

            public Form Form { get; private set; }
            public bool ShouldStayOnTop { get { return shouldStayOnTop(); } }
            public bool CanRaiseNow { get { return canRaiseNow(); } }
            public bool IsPriorityOverlay { get; private set; }
        }

        private sealed class ThreadGuardian
        {
            private readonly List<GuardEntry> entries = new List<GuardEntry>();
            private readonly Timer timer = new Timer { Interval = WatchdogIntervalMilliseconds };
            private readonly WinEventDelegate eventCallback;
            private IntPtr foregroundHook;
            private IntPtr minimizeHook;
            private IntPtr reorderHook;
            private bool checkQueued;
            private bool enforcing;

            public ThreadGuardian()
            {
                eventCallback = OnWinEvent;
                timer.Tick += (sender, args) => EnforceAll();
            }

            public IDisposable Add(GuardEntry entry)
            {
                entries.Add(entry);
                EnsureHooks();
                return new UnregisterHandle(this, entry);
            }

            public void ScheduleCheck()
            {
                if (checkQueued || entries.Count == 0) return;
                GuardEntry host = entries.Find(item => item.Form.IsHandleCreated && !item.Form.IsDisposed);
                if (host == null) return;
                checkQueued = true;
                try
                {
                    host.Form.BeginInvoke((Action)(() =>
                    {
                        checkQueued = false;
                        EnforceAll();
                    }));
                }
                catch (InvalidOperationException)
                {
                    checkQueued = false;
                }
            }

            private void Remove(GuardEntry entry)
            {
                entries.Remove(entry);
                if (entries.Count == 0) ReleaseHooks();
            }

            private void EnsureHooks()
            {
                if (foregroundHook == IntPtr.Zero)
                {
                    foregroundHook = SetWinEventHook(EventForeground, EventForeground, IntPtr.Zero,
                        eventCallback, 0, 0, WinEventOutOfContext | WinEventSkipOwnProcess);
                }
                if (minimizeHook == IntPtr.Zero)
                {
                    minimizeHook = SetWinEventHook(EventSwitchEnd, EventMinimizeEnd, IntPtr.Zero,
                        eventCallback, 0, 0, WinEventOutOfContext | WinEventSkipOwnProcess);
                }
                if (reorderHook == IntPtr.Zero)
                {
                    reorderHook = SetWinEventHook(EventReorder, EventReorder, IntPtr.Zero,
                        eventCallback, 0, 0, WinEventOutOfContext | WinEventSkipOwnProcess);
                }
                if (!timer.Enabled) timer.Start();
            }

            private void ReleaseHooks()
            {
                timer.Stop();
                if (foregroundHook != IntPtr.Zero) { UnhookWinEvent(foregroundHook); foregroundHook = IntPtr.Zero; }
                if (minimizeHook != IntPtr.Zero) { UnhookWinEvent(minimizeHook); minimizeHook = IntPtr.Zero; }
                if (reorderHook != IntPtr.Zero) { UnhookWinEvent(reorderHook); reorderHook = IntPtr.Zero; }
            }

            private void OnWinEvent(IntPtr hook, uint eventType, IntPtr window, int idObject, int idChild, uint thread, uint time)
            {
                if (enforcing || entries.Count == 0) return;
                if (eventType == EventForeground || eventType == EventMinimizeStart ||
                    eventType == EventMinimizeEnd || eventType == EventSwitchEnd ||
                    (eventType == EventReorder && idObject == 0))
                {
                    EnforceAll();
                }
            }

            private void EnforceAll()
            {
                if (enforcing) return;
                enforcing = true;
                try
                {
                    bool anyActive = false;
                    // Enforce standard overlays before priority overlays (FloatingEyeButton) so the corner button stays clickable above all.
                    for (int pass = 0; pass < 2; pass++)
                    {
                        bool priorityPass = pass == 1;
                        for (int i = 0; i < entries.Count; i++)
                        {
                            GuardEntry entry = entries[i];
                            if (entry.IsPriorityOverlay != priorityPass) continue;
                            if (!entry.ShouldStayOnTop) continue;
                            anyActive = true;
                            EnforceEntry(entry);
                        }
                    }
                    if (!anyActive && entries.Count == 0) ReleaseHooks();
                }
                finally
                {
                    enforcing = false;
                }
            }

            private static void EnforceEntry(GuardEntry entry)
            {
                if (openDropdownDepth > 0) return;
                Form form = entry.Form;
                if (form == null || form.IsDisposed || !form.IsHandleCreated || !entry.CanRaiseNow) return;
                IntPtr handle = form.Handle;
                if (!IsWindowEnabled(handle)) return;
                if (entry.RaiseClock.IsRunning && entry.RaiseClock.ElapsedMilliseconds < MinRaiseIntervalMilliseconds) return;

                bool hiddenOrMinimized = !IsWindowVisible(handle) || IsIconic(handle);
                if (hiddenOrMinimized)
                {
                    ShowWindowNative(handle, ShowNormalNoActivate);
                }

                bool obscured = IsWindowObscuredOrHidden(handle, allowOwnModalAbove: true, treatChatDialogAsObscuring: false);
                if (!hiddenOrMinimized && !obscured)
                {
                    entry.HadPreviousAttemptFailed = false;
                    return;
                }

                entry.RaiseClock.Restart();
                if (entry.HadPreviousAttemptFailed)
                {
                    SetWindowPos(handle, NotTopmostWindow, 0, 0, 0, 0, KeepSize | KeepPosition | KeepFocus);
                }
                SetWindowPos(handle, TopmostWindow, 0, 0, 0, 0, KeepSize | KeepPosition | KeepFocus | ShowWindowFlag);
                entry.HadPreviousAttemptFailed = IsWindowObscuredOrHidden(handle, allowOwnModalAbove: true, treatChatDialogAsObscuring: false);
            }

            private sealed class UnregisterHandle : IDisposable
            {
                private ThreadGuardian owner;
                private GuardEntry entry;

                public UnregisterHandle(ThreadGuardian owner, GuardEntry entry)
                {
                    this.owner = owner;
                    this.entry = entry;
                }

                public void Dispose()
                {
                    if (owner == null) return;
                    owner.Remove(entry);
                    owner = null;
                    entry = null;
                }
            }
        }

        private sealed class DropdownScope : IDisposable
        {
            private ToolStripDropDown menu;
            private bool released;

            public DropdownScope(ToolStripDropDown menu)
            {
                this.menu = menu;
                openDropdownDepth++;
                if (menu == null) return;
                menu.Opened += OnOpened;
                menu.Closed += OnClosed;
                menu.Disposed += OnDisposed;
            }

            private void OnOpened(object sender, EventArgs args)
            {
                if (menu != null && !menu.IsDisposed && menu.IsHandleCreated)
                {
                    SetWindowPos(menu.Handle, TopmostWindow, 0, 0, 0, 0, KeepSize | KeepPosition | KeepFocus | ShowWindowFlag);
                }
            }

            private void OnClosed(object sender, ToolStripDropDownClosedEventArgs args)
            {
                Dispose();
            }

            private void OnDisposed(object sender, EventArgs args)
            {
                Dispose();
            }

            public void Dispose()
            {
                if (released) return;
                released = true;
                if (openDropdownDepth > 0) openDropdownDepth--;
                if (menu != null)
                {
                    menu.Opened -= OnOpened;
                    menu.Closed -= OnClosed;
                    menu.Disposed -= OnDisposed;
                    menu = null;
                }
                RequestCheck();
            }
        }

        private delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr window,
            int idObject, int idChild, uint eventThread, uint eventTime);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left, Top, Right, Bottom;
            public Rectangle ToRectangle() { return Rectangle.FromLTRB(Left, Top, Right, Bottom); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowPos
        {
            public IntPtr Window;
            public IntPtr InsertAfter;
            public int X, Y, Width, Height;
            public uint Flags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
            WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        [DllImport("user32.dll", EntryPoint = "ShowWindow")]
        private static extern bool ShowWindowNative(IntPtr window, int command);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y,
            int width, int height, uint flags);

        [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
        private static extern int GetWindowLong32(IntPtr window, int index);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        private static extern IntPtr GetWindowLongPtr64(IntPtr window, int index);

        [DllImport("user32.dll")]
        private static extern bool GetLayeredWindowAttributes(IntPtr window, out uint key, out byte alpha, out uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder className, int maxCount);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out uint value, int size);

    }
}
