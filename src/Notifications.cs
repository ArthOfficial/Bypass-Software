using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace BypassSoftware
{
    internal sealed class WindowsAlerts
    {
        public const int Callback = 0x8052;
        public const int AlertShown = 0x0402;
        private const int AlertHidden = 0x0403;
        private const int AlertTimedOut = 0x0404;
        private const int AlertClicked = 0x0405;
        private const uint AddIcon = 0;
        private const uint UpdateIcon = 1;
        private const uint DeleteIcon = 2;
        private const uint Info = 0x10;
        private const uint RealTime = 0x40;
        private IntPtr window;

        public bool AlertVisible { get; private set; }

        public bool Send(IntPtr handle, string text, string title = "Bypass Software")
        {
            if (window != handle && !Reconnect(handle)) return false;
            var data = Data(handle);
            data.Flags = Info | RealTime;
            data.Title = title;
            data.Message = text;
            data.InfoFlags = 0x01 | 0x10 | 0x80; // Information, silent, respect quiet time.
            return ShellNotifyIcon(UpdateIcon, ref data) ||
                (Reconnect(handle) && ShellNotifyIcon(UpdateIcon, ref data));
        }

        public bool Dismiss()
        {
            if (window == IntPtr.Zero) return false;
            var data = Data(window);
            data.Flags = Info;
            data.Message = "";
            if (!ShellNotifyIcon(UpdateIcon, ref data)) return false;
            AlertVisible = false;
            return true;
        }

        public bool UpdateVisibility(int message)
        {
            if (window == IntPtr.Zero) return false;
            if (message == AlertShown) AlertVisible = true;
            else if (message == AlertHidden || message == AlertTimedOut || message == AlertClicked) AlertVisible = false;
            else return false;
            return true;
        }

        private bool Reconnect(IntPtr handle)
        {
            Remove();
            var data = Data(handle);
            data.Flags = 0x01 | 0x02 | 0x04;
            data.Icon = SystemIcons.Information.Handle;
            data.Tip = "Bypass Software notifications";
            data.CallbackMessage = Callback;
            if (!ShellNotifyIcon(AddIcon, ref data)) return false;
            window = handle;
            return true;
        }

        public void Remove()
        {
            AlertVisible = false;
            if (window == IntPtr.Zero) return;
            var data = Data(window);
            ShellNotifyIcon(DeleteIcon, ref data);
            window = IntPtr.Zero;
        }

        private static IconData Data(IntPtr handle)
        {
            return new IconData { Size = (uint)Marshal.SizeOf(typeof(IconData)), Window = handle, Id = 1 };
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct IconData
        {
            public uint Size;
            public IntPtr Window;
            public uint Id, Flags, CallbackMessage;
            public IntPtr Icon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
            public uint State, StateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Message;
            public uint Timeout;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
            public uint InfoFlags;
            public Guid Guid;
            public IntPtr BalloonIcon;
        }

        [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)]
        private static extern bool ShellNotifyIcon(uint command, ref IconData data);
    }
}
