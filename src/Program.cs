using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Bypass Software")]
[assembly: System.Reflection.AssemblyDescription("Screen sharing and notification testing")]
[assembly: System.Reflection.AssemblyProduct("Bypass Software")]
[assembly: System.Reflection.AssemblyVersion("1.26.1.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.26.1.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace BypassSoftware
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            AppPaths.Initialize(args);
            Application.Run(new MainWindow());
        }
    }

    internal sealed class MainWindow : Form
    {
        private enum ChatHotkeyChoice { F9, CtrlShift, Off }

        private const string ShareHelp = "Send the link to a viewer on the same network.";
        private const int HotkeyMessage = 0x0312;
        private const int NotificationHotkey = 1;
        private const int ChatAlertHotkey = 2;
        private const Keys NotificationKey = Keys.Y;
        private const uint CtrlShift = 0x0002 | 0x0004;
        private const uint NoKeyRepeat = 0x4000;
        private const long PreviousKeyState = 1L << 30;
        private const int ShortcutCooldownMilliseconds = 200;
        private static readonly string NotificationShortcut = "Ctrl+Shift+" + NotificationKey;
        private readonly ComboBox source = new ComboBox();
        private readonly CheckBox network = new CheckBox();
        private readonly TextBox link = new TextBox();
        private readonly ScreenPreview preview = new ScreenPreview();
        private readonly Label shareState = Theme.Label("Idle", Theme.Body, Theme.Muted);
        private readonly Label previewState = Theme.Label("Choose a source and start sharing.", Theme.Small, Theme.Muted);
        private readonly Label shareHelp = Theme.Label(ShareHelp, Theme.Small, Theme.Muted);
        private readonly Label notificationState = Theme.Label("Off", Theme.Small, Theme.Muted);
        private readonly Button share = Theme.Button("Start sharing", true);
        private readonly Button copy = Theme.Button("Copy link");
        private readonly Button open = Theme.Button("Open viewer");
        private readonly Button captureScreenshot = Theme.Button("Capture screenshot");
        private readonly Button record = Theme.Button("Record");
        private readonly Button play = Theme.Button("Play recording");
        private readonly Label recordingState = Theme.Label("", Theme.Small, Theme.Muted);
        private readonly Button notifications = Theme.Button("Start auto alerts");
        private readonly Button toggleAlert = Theme.Button("Show alert");
        private readonly Button openLog = Theme.Button("Log");
        private readonly CheckBox popupMode = new CheckBox();
        private readonly CheckBox hotkeyMode = new CheckBox();
        private readonly ChatPicker chatHotkeyPicker = new ChatPicker("Chat alert shortcut");
        private readonly CheckBox keepInTray = new CheckBox();
        private readonly NotifyIcon tray = new NotifyIcon { Text = "Bypass Software", Icon = SystemIcons.Application };
        private readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
        private readonly TextBox alertMessage = new TextBox();
        private readonly Timer displayTimer = new Timer { Interval = 100 };
        private readonly Timer notificationTimer = new Timer();
        private readonly Random notificationDelay = new Random();
        private readonly Stopwatch hotkeyClock = Stopwatch.StartNew();
        private readonly string recordingsPath = AppPaths.RecordingsDirectory;
        private readonly ActivityLog log = new ActivityLog(Path.Combine(AppPaths.LogsDirectory, "bypass-software.log"));
        private readonly WindowsAlerts windows = new WindowsAlerts();
        private ShareSession session;
        private Frame shown;
        private ScreenRecording recording;
        private AlertPopup popup;
        private ChatGptDialog chat;
        private FloatingEyeButton eyeButton;
        private ToolStripMenuItem trayEyeToggle;
        private string lastRecording;
        private int notificationCount;
        private IntPtr hotkeyWindow;
        private IntPtr chatHotkeyWindow;
        private string chatShortcut;
        private uint chatHotkeyData;
        private long lastShortcutTime = -ShortcutCooldownMilliseconds;
        private bool disposing;
        private bool exitFromTray;

        public MainWindow()
        {
            log.Write(AppPaths.IsPortable ? "Bypass Software started with portable storage." : "Bypass Software started.");
            lastRecording = FindLastRecording();
            Text = "Bypass Software";
            ClientSize = new Size(1040, 708);
            MinimumSize = new Size(854, 725);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Theme.Background;
            Font = Theme.Body;
            Theme.DarkTitleBar(this);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), RowCount = 2, ColumnCount = 1 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 69));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var columns = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 3, RowCount = 1 };
            columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            columns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 18));
            columns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 338));
            columns.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var controls = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 1, RowCount = 4 };
            controls.RowStyles.Add(new RowStyle(SizeType.Absolute, 298));
            controls.RowStyles.Add(new RowStyle(SizeType.Absolute, 14));
            controls.RowStyles.Add(new RowStyle(SizeType.Absolute, 257));
            controls.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            controls.Controls.Add(BuildSharing(), 0, 0);
            controls.Controls.Add(BuildNotifications(), 0, 2);
            columns.Controls.Add(BuildPreview(), 0, 0);
            columns.Controls.Add(controls, 2, 0);
            layout.Controls.Add(BuildHeader(), 0, 0);
            layout.Controls.Add(columns, 0, 1);
            Controls.Add(layout);

            share.Click += (sender, args) => ToggleShare();
            copy.Click += (sender, args) => CopyLink();
            open.Click += (sender, args) => OpenViewer();
            captureScreenshot.Click += (sender, args) => CaptureScreenshot();
            record.Click += (sender, args) => ToggleRecording();
            play.Click += (sender, args) => PlayRecording();
            notifications.Click += (sender, args) => ToggleNotifications();
            toggleAlert.Click += (sender, args) => ToggleAlert("button");
            openLog.Click += (sender, args) => OpenPath(log.Path);
            trayMenu.Items.Add("Open Bypass Software", null, (sender, args) => RestoreFromTray());
            trayMenu.Items.Add("Open chat alert", null, (sender, args) => OpenChatGpt(true));
            trayEyeToggle = new ToolStripMenuItem("Hide eye button", null, (sender, args) => ToggleEyeButtonVisibility());
            trayMenu.Items.Add(trayEyeToggle);
            trayMenu.Items.Add("Exit Bypass Software", null, (sender, args) => { exitFromTray = true; Close(); });
            tray.ContextMenuStrip = trayMenu;
            tray.DoubleClick += (sender, args) => RestoreFromTray();
            VisibleChanged += (sender, args) => { if (Visible) tray.Visible = false; };
            notificationTimer.Tick += (sender, args) =>
            {
                SendNotification("timer");
                notificationTimer.Interval = notificationDelay.Next(5000, 10001);
            };
            popupMode.CheckedChanged += (sender, args) => ChangeNotificationMode();
            hotkeyMode.CheckedChanged += (sender, args) => ChangeHotkey();
            chatHotkeyPicker.SelectedIndexChanged += (sender, args) => ChangeChatHotkey();
            network.CheckedChanged += (sender, args) => RestoreShareHelp();
            source.SelectedIndexChanged += (sender, args) => RefreshChatCapture();
            displayTimer.Tick += (sender, args) => UpdatePreview();
            RefreshDisplays();
            SetShareControls(false);
            SystemEvents.DisplaySettingsChanged += DisplaySettingsChanged;
        }

        private Control BuildHeader()
        {
            var header = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            var mark = new AppMark { Location = new Point(0, 5), Size = new Size(44, 44) };
            Theme.Place(header, mark);
            Theme.Place(header, Theme.Label("Bypass Software", Theme.Title, Theme.Text), 55, 0, 220, 34);
            Theme.Place(header, Theme.Label("Screen sharing and notification testing", Theme.Small, Theme.Muted), 56, 36, 320, 19);
            shareState.AutoSize = false;
            shareState.BackColor = Theme.Secondary;
            shareState.TextAlign = ContentAlignment.MiddleCenter;
            var chatGpt = Theme.Button("ChatGPT");
            chatGpt.Click += (sender, args) => OpenChatGpt();
            header.Resize += (sender, args) =>
            {
                shareState.SetBounds(header.Width - 88, 12, 88, 28);
                chatGpt.SetBounds(header.Width - 206, 8, 106, 36);
            };
            Theme.Round(shareState, 14);
            Theme.Place(header, shareState);
            Theme.Place(header, chatGpt);
            return header;
        }

        private void OpenChatGpt(bool quick = false)
        {
            try
            {
                if (chat == null || chat.IsDisposed)
                {
                    chat = new ChatGptDialog(session, ChatCaptureArea(), ShowChatGptReply, message => log.Write("ChatGPT: " + message));
                    chat.Owner = this;
                    chat.ChatAlertStateChanged += (sender, args) => UpdateEyeButtonState();
                    chat.FormClosing += (sender, args) =>
                    {
                        if (disposing || args.CloseReason != CloseReason.UserClosing) return;
                        args.Cancel = true;
                        ((Form)sender).Hide();
                    };
                }
                chat.UpdateCaptureContext(session, ChatCaptureArea(), !quick);
                if (quick) chat.PresentChatAlert();
                else chat.PresentChat();
                UpdateEyeButtonState();
            }
            catch (Exception) { MessageBox.Show(this, "Bypass Software couldn't open the ChatGPT account settings.", "ChatGPT", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private Rectangle ChatCaptureArea()
        {
            var choice = source.SelectedItem as DisplayChoice;
            return choice == null ? Screen.FromControl(this).Bounds : choice.Area;
        }

        private void RestoreFromTray()
        {
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        private void RefreshChatCapture()
        {
            if (chat != null && !chat.IsDisposed) chat.UpdateCaptureContext(session, ChatCaptureArea());
            if (eyeButton != null && !eyeButton.IsDisposed) eyeButton.AnchorToWorkArea(EyeAnchorArea());
        }

        private Rectangle EyeAnchorArea()
        {
            var choice = source.SelectedItem as DisplayChoice;
            if (choice != null && choice.DeviceName != null)
                return Screen.FromRectangle(choice.Area).WorkingArea;
            return Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea : Screen.FromControl(this).WorkingArea;
        }

        private void EnsureEyeButton()
        {
            if (disposing || IsDisposed) return;
            if (eyeButton == null || eyeButton.IsDisposed)
            {
                eyeButton = new FloatingEyeButton(
                    () => ToggleChatAlert("eye button"),
                    () => { OpenChatGpt(true); log.Write("Chat alert raised on top (eye button)."); },
                    RestoreFromTray,
                    UpdateEyeMenuLabel);
                eyeButton.AnchorToWorkArea(EyeAnchorArea());
                eyeButton.Show();
                eyeButton.AnchorToWorkArea(EyeAnchorArea());
                UpdateEyeButtonState();
            }
            UpdateEyeMenuLabel(eyeButton.DesiredVisible);
        }

        private void ToggleEyeButtonVisibility()
        {
            EnsureEyeButton();
            if (eyeButton != null && !eyeButton.IsDisposed)
                eyeButton.SetDesiredVisible(!eyeButton.DesiredVisible);
        }

        private void UpdateEyeButtonState()
        {
            if (eyeButton == null || eyeButton.IsDisposed) return;
            eyeButton.SetAlertVisible(chat != null && !chat.IsDisposed && chat.IsChatAlertVisible);
        }

        private void UpdateEyeMenuLabel(bool visible)
        {
            if (trayEyeToggle != null) trayEyeToggle.Text = visible ? "Hide eye button" : "Show eye button";
        }

        private bool ShowChatGptReply(string reply)
        {
            string text = String.Join(" ", reply.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            if (text.Length > 200)
            {
                int length = Char.IsHighSurrogate(text[198]) ? 198 : 199;
                text = text.Substring(0, length).TrimEnd() + "…";
            }
            bool accepted = windows.Send(Handle, text, "Bypass Software · ChatGPT");
            log.Write(accepted ? "ChatGPT reply notification accepted by Windows." : "Windows did not accept the ChatGPT reply notification.");
            return accepted;
        }

        private Control BuildPreview()
        {
            var card = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, Margin = Padding.Empty,
                Padding = new Padding(16, 11, 16, 12), RowCount = 4, ColumnCount = 1
            };
            Theme.StyleCard(card);
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            Label heading = Theme.Label("Screen preview", Theme.Heading, Theme.Text);
            heading.Dock = DockStyle.Fill;
            heading.Margin = new Padding(2, 0, 0, 0);
            var previewHeader = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, RowCount = 1, ColumnCount = 3 };
            previewHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            previewHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 152));
            previewHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
            captureScreenshot.Dock = DockStyle.Fill;
            captureScreenshot.Margin = new Padding(0, 4, 0, 8);
            captureScreenshot.AccessibleDescription = "Capture the current shared screen and show the screenshot in the viewer.";
            record.Dock = DockStyle.Fill;
            record.Margin = new Padding(0, 4, 0, 8);
            previewHeader.Controls.Add(heading, 0, 0);
            previewHeader.Controls.Add(captureScreenshot, 1, 0);
            previewHeader.Controls.Add(record, 2, 0);
            preview.Dock = DockStyle.Fill;
            preview.Margin = Padding.Empty;
            preview.AccessibleName = "Shared screen preview";
            Theme.Round(preview, 10);
            previewState.Dock = DockStyle.Fill;
            previewState.Margin = new Padding(2, 0, 0, 0);
            previewState.AutoEllipsis = true;
            var recordingFooter = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, RowCount = 1, ColumnCount = 2 };
            recordingFooter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            recordingFooter.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
            recordingState.Dock = DockStyle.Fill;
            recordingState.Margin = new Padding(2, 0, 5, 0);
            recordingState.AutoEllipsis = true;
            play.Dock = DockStyle.Fill;
            play.Margin = Padding.Empty;
            play.Visible = lastRecording != null;
            recordingFooter.Controls.Add(recordingState, 0, 0);
            recordingFooter.Controls.Add(play, 1, 0);
            card.Controls.Add(previewHeader, 0, 0);
            card.Controls.Add(preview, 0, 1);
            card.Controls.Add(previewState, 0, 2);
            card.Controls.Add(recordingFooter, 0, 3);
            return card;
        }

        private Control BuildSharing()
        {
            var card = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            Theme.StyleCard(card);
            Theme.Place(card, Theme.Label("Screen sharing", Theme.Heading, Theme.Text), 16, 12, 306, 26);
            Theme.Place(card, Theme.Label("Source", Theme.SmallBold, Theme.Muted), 16, 48, 306, 18);
            source.AccessibleName = "Screen source";
            source.DropDownStyle = ComboBoxStyle.DropDownList;
            source.FlatStyle = FlatStyle.Flat;
            source.BackColor = Theme.Field;
            source.ForeColor = Theme.Text;
            Theme.Place(card, source, 16, 70, 306, 30);
            network.Text = "Allow viewers on my network";
            network.Checked = true;
            network.ForeColor = Theme.Text;
            Theme.Place(card, network, 16, 104, 306, 25);
            Theme.Place(card, share, 16, 136, 306, 36);
            Theme.Place(card, Theme.Label("Viewer link", Theme.SmallBold, Theme.Muted), 16, 184, 306, 18);

            link.ReadOnly = true;
            link.BackColor = Theme.Field;
            link.ForeColor = Theme.Text;
            link.BorderStyle = BorderStyle.None;
            link.AccessibleName = "Viewer link";
            var linkField = new Panel { BackColor = Theme.Field };
            Theme.Round(linkField, 8);
            Theme.Place(linkField, link, 8, 6, 290, 20);
            Theme.Place(card, linkField, 16, 206, 306, 29);
            Theme.Place(card, copy, 16, 242, 149, 31);
            Theme.Place(card, open, 173, 242, 149, 31);
            shareHelp.AutoEllipsis = true;
            Theme.Place(card, shareHelp, 16, 275, 306, 19);
            return card;
        }

        private Control BuildNotifications()
        {
            var card = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            Theme.StyleCard(card);
            Theme.Place(card, Theme.Label("Notifications", Theme.Heading, Theme.Text), 16, 12, 185, 26);
            var quickChat = Theme.Button("Chat alert");
            quickChat.AccessibleDescription = "Open a Bypass Software notification with a text field and display capture for the current ChatGPT conversation.";
            quickChat.Click += (sender, args) => OpenChatGpt(true);
            Theme.Place(card, quickChat, 215, 11, 107, 28);
            popupMode.Text = "Show popup above other apps";
            popupMode.Checked = true;
            popupMode.ForeColor = Theme.Text;
            popupMode.AccessibleDescription = "Clear to use native Windows notifications.";
            Theme.Place(card, popupMode, 16, 42, 306, 23);
            hotkeyMode.Text = "Alert " + NotificationShortcut;
            hotkeyMode.Checked = true;
            hotkeyMode.ForeColor = Theme.Text;
            hotkeyMode.AccessibleDescription = "Send an alert while Bypass Software is open, even when another app is focused.";
            Theme.Place(card, hotkeyMode, 16, 67, 147, 23);
            chatHotkeyPicker.AddRange(new[] { "Chat F9", "Chat Ctrl+Shift+O", "Chat shortcut off" });
            chatHotkeyPicker.SelectedIndex = (int)ChatHotkeyChoice.F9;
            chatHotkeyPicker.AccessibleDescription = "Choose the key that shows or hides the Chat alert while Bypass Software runs.";
            Theme.Place(card, chatHotkeyPicker, 171, 66, 151, 26);
            Theme.Place(card, Theme.Label("Alert message (optional)", Theme.SmallBold, Theme.Muted), 16, 94, 306, 19);
            alertMessage.AccessibleName = "Alert message";
            alertMessage.MaxLength = 180;
            alertMessage.BackColor = Theme.Field;
            alertMessage.ForeColor = Theme.Text;
            alertMessage.BorderStyle = BorderStyle.None;
            var messageField = new Panel { BackColor = Theme.Field };
            Theme.Round(messageField, 8);
            Theme.Place(messageField, alertMessage, 8, 6, 290, 20);
            Theme.Place(card, messageField, 16, 115, 306, 29);
            Theme.Place(card, notifications, 16, 153, 128, 36);
            toggleAlert.AccessibleDescription = "Show or hide the current alert. Shortcut: " + NotificationShortcut;
            Theme.Place(card, toggleAlert, 151, 153, 94, 36);
            openLog.AccessibleName = "Open activity log";
            Theme.Place(card, openLog, 252, 153, 70, 36);
            Theme.Place(card, notificationState, 16, 198, 306, 21);
            keepInTray.Text = "Keep running in tray when closed";
            keepInTray.ForeColor = Theme.Text;
            keepInTray.AccessibleDescription = "Closing the dashboard hides it. Use Exit Bypass Software from the tray to quit.";
            Theme.Place(card, keepInTray, 16, 224, 306, 22);
            return card;
        }

        private void RefreshDisplays()
        {
            var selected = source.SelectedItem as DisplayChoice;
            source.BeginUpdate();
            try
            {
                source.Items.Clear();
                source.Items.AddRange(DisplayChoice.Available());

                if (source.Items.Count == 0) return;
                source.SelectedIndex = 0;
                if (selected == null || selected.DeviceName == null) return;
                for (int i = 0; i < source.Items.Count; i++)
                {
                    if (((DisplayChoice)source.Items[i]).DeviceName == selected.DeviceName) source.SelectedIndex = i;
                }
            }
            finally { source.EndUpdate(); }
        }

        private void DisplaySettingsChanged(object sender, EventArgs args)
        {
            if (!IsHandleCreated || IsDisposed) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (session != null) StopShare("Display settings changed. Start sharing again.");
                    RefreshDisplays();
                    SetShareControls(false);
                    if (eyeButton != null && !eyeButton.IsDisposed) eyeButton.AnchorToWorkArea(EyeAnchorArea());
                }));
            }
            catch (InvalidOperationException) { }
        }

        private void ToggleShare()
        {
            if (session != null)
            {
                StopShare("Sharing stopped.");
                return;
            }

            RefreshDisplays();
            var choice = source.SelectedItem as DisplayChoice;
            if (choice == null) return;
            try { session = new ShareSession(choice.Area, !network.Checked); }
            catch (SocketException error)
            {
                previewState.Text = "Could not start the viewer. " + error.Message;
                log.Write("Screen sharing start failed: " + error.Message);
                return;
            }

            log.Write("Screen sharing started: " + choice.Title + ".");
            previewState.Text = "Starting screen capture…";
            SetShareControls(true);
            displayTimer.Start();
        }

        private void StopShare(string detail)
        {
            if (recording != null) recording.RequestStop();
            else displayTimer.Stop();
            session.Dispose();
            session = null;
            shown = null;
            preview.SetImage(null);
            previewState.Text = detail;
            SetShareControls(false);
            log.Write(detail);
        }

        private void SetShareControls(bool live)
        {
            source.Enabled = !live;
            network.Enabled = !live;
            share.Enabled = live || source.Items.Count > 0;
            share.Text = live ? "Stop sharing" : "Start sharing";
            share.BackColor = live ? Theme.StopBackground : Theme.Accent;
            share.ForeColor = live ? Theme.StopText : Theme.AccentText;
            share.FlatAppearance.MouseOverBackColor = live ? Theme.StopHover : Theme.AccentHover;
            shareState.Text = live ? "Sharing" : "Idle";
            shareState.ForeColor = live ? Theme.LiveText : Theme.Muted;
            shareState.BackColor = live ? Theme.LiveBackground : Theme.Secondary;
            link.Text = live ? session.ViewerUrl : "";
            link.TabStop = live;
            copy.Enabled = live;
            copy.Text = "Copy link";
            open.Enabled = live;
            captureScreenshot.Visible = live;
            captureScreenshot.Enabled = false;
            record.Visible = live;
            record.Enabled = false;
            RestoreShareHelp();
            RefreshChatCapture();
        }

        private void RestoreShareHelp()
        {
            if (session != null && network.Checked && session.ViewerUrl == session.LocalUrl)
                shareHelp.Text = "No network address found. Local viewer is available.";
            else
                shareHelp.Text = network.Checked ? ShareHelp : "The viewer link works on this PC.";
        }

        private void CopyLink()
        {
            if (session == null) return;
            try
            {
                Clipboard.SetText(session.ViewerUrl);
                copy.Text = "Copied";
            }
            catch (ExternalException)
            {
                link.SelectAll();
                link.Focus();
                shareHelp.Text = "Clipboard busy. Press Ctrl+C to copy the link.";
            }
        }

        private void OpenViewer()
        {
            if (session == null) return;
            try { Process.Start(new ProcessStartInfo(session.LocalUrl) { UseShellExecute = true }); }
            catch (Win32Exception) { shareHelp.Text = "Open the viewer link in a browser."; }
        }

        private void UpdatePreview()
        {
            UpdateRecording();
            if (session == null)
            {
                if (recording == null) displayTimer.Stop();
                return;
            }
            string reason = session.EndReason;
            if (reason != null)
            {
                StopShare(reason);
                return;
            }

            Frame frame = session.LatestFrame;
            if (frame == null) return;
            captureScreenshot.Enabled = true;
            record.Enabled = recording == null || !recording.Stopping;
            if (frame != shown && WindowState != FormWindowState.Minimized)
            {
                using (var data = new MemoryStream(frame.Bytes, false))
                using (Image jpeg = Image.FromStream(data))
                    preview.SetImage(new Bitmap(jpeg));
                shown = frame;
            }

            int count = session.ViewerCount;
            var choice = (DisplayChoice)source.SelectedItem;
            string detail = choice.Title + "   ·   " + count + (count == 1 ? " viewer" : " viewers");
            Screenshot screenshot = session.LatestScreenshot;
            if (screenshot != null) detail += "   ·   Screenshot " + screenshot.Number + " ready";
            if (previewState.Text != detail) previewState.Text = detail;
        }

        private void CaptureScreenshot()
        {
            if (session == null) return;
            Screenshot screenshot = session.CaptureScreenshot();
            if (screenshot != null) log.Write("Screenshot #" + screenshot.Number + " ready in the viewer.");
        }

        private void ToggleRecording()
        {
            if (recording != null)
            {
                recording.RequestStop();
                UpdateRecording();
                return;
            }

            ShareSession sharing = session;
            Frame first = sharing == null ? null : sharing.LatestFrame;
            if (first == null) return;
            recording = new ScreenRecording(recordingsPath, sharing.OutputSize, () => sharing.LatestFrame, first, log);
            UpdateRecording();
        }

        private void UpdateRecording()
        {
            if (recording == null) return;
            if (!recording.Finished)
            {
                bool stopping = recording.Stopping;
                record.Text = stopping ? "Saving…" : "Stop recording";
                record.Enabled = !stopping;
                record.BackColor = Theme.StopBackground;
                record.ForeColor = Theme.StopText;
                record.FlatAppearance.MouseOverBackColor = Theme.StopHover;
                recordingState.ForeColor = Theme.StopText;
                recordingState.Text = stopping ? "Saving recording…" : "Recording   ·   " + recording.Elapsed.ToString(@"hh\:mm\:ss");
                return;
            }

            recordingState.ForeColor = recording.Error == null ? Theme.Muted : Theme.StopText;
            if (recording.Error != null) recordingState.Text = "Recording error. See the activity log.";
            else recordingState.Text = "Saved " + Path.GetFileName(recording.LastSavedFile);
            if (recording.LastSavedFile != null)
            {
                lastRecording = recording.LastSavedFile;
                play.Visible = true;
            }
            recording.Dispose();
            recording = null;
            record.Text = "Record";
            record.BackColor = Theme.Secondary;
            record.ForeColor = Theme.Text;
            record.FlatAppearance.MouseOverBackColor = Theme.SecondaryHover;
        }

        private void ToggleNotifications()
        {
            if (notificationTimer.Enabled)
            {
                StopNotifications();
                return;
            }

            notificationTimer.Interval = notificationDelay.Next(5000, 10001);
            notificationTimer.Start();
            notifications.Text = "Stop auto alerts";
            notificationState.Text = "On   ·   First alert in 5–10 seconds";
            log.Write(popupMode.Checked ? "Automatic popup alerts started." : "Automatic Windows notifications started.");
        }

        private void SendNotification(string trigger)
        {
            string alert = "Alert #" + ++notificationCount;
            string logEntry = alert + " (" + trigger + ")";
            string message = alertMessage.Text.Trim();
            if (message.Length == 0) message = "Screen sharing test notification";
            if (popupMode.Checked)
            {
                if (popup == null)
                {
                    popup = new AlertPopup();
                    popup.VisibleChanged += (sender, args) => UpdateAlertButton();
                }
                bool opened = popup.Present(message, chat == null ? Rectangle.Empty : chat.ChatAlertBounds);
                log.Write(opened ? "SUCCESS — " + logEntry + " displayed a Bypass Software popup." : "FAILED — " + logEntry + " popup was not visible.");
                notificationState.Text = alert + (opened ? " shown at the top right" : " popup was not visible");
            }
            else
            {
                bool accepted = windows.Send(Handle, message);
                log.Write(accepted ? "SUCCESS — " + logEntry + " accepted by Windows." : "FAILED — " + logEntry + " could not be sent to Windows.");
                notificationState.Text = alert + (accepted ? " sent to Windows" : " could not be sent to Windows");
            }
        }

        private bool AlertIsVisible()
        {
            return popupMode.Checked ? popup != null && popup.Visible : windows.AlertVisible;
        }

        private void UpdateAlertButton()
        {
            if (!disposing) toggleAlert.Text = AlertIsVisible() ? "Hide alert" : "Show alert";
        }

        private void ToggleAlert(string trigger)
        {
            if (!AlertIsVisible())
            {
                SendNotification(trigger);
                return;
            }

            bool hidden = true;
            if (popupMode.Checked) popup.Dismiss();
            else hidden = windows.Dismiss();
            notificationState.Text = hidden ? "Alert hidden" : "Could not hide the Windows alert";
            log.Write((hidden ? "Alert dismissed" : "Could not dismiss the Windows alert") + " (" + trigger + ").");
            UpdateAlertButton();
        }

        private void ChangeHotkey()
        {
            if (!hotkeyMode.Checked)
            {
                UnregisterNotificationHotkey();
                notificationState.Text = NotificationShortcut + " disabled";
                log.Write(NotificationShortcut + " disabled.");
                return;
            }

            if (!IsHandleCreated || hotkeyWindow != IntPtr.Zero) return;
            IntPtr window = Handle;
            if (RegisterHotKey(window, NotificationHotkey, CtrlShift | NoKeyRepeat, (uint)NotificationKey))
            {
                hotkeyWindow = window;
                notificationState.Text = NotificationShortcut + " is ready";
                log.Write(NotificationShortcut + " registered.");
                return;
            }

            int error = Marshal.GetLastWin32Error();
            notificationState.Text = error == 1409 ? NotificationShortcut + " is already in use" : "Global " + NotificationShortcut + " unavailable";
            log.Write("Could not register " + NotificationShortcut + " (Windows error " + error + ").");
        }

        private void UnregisterNotificationHotkey()
        {
            if (hotkeyWindow == IntPtr.Zero) return;
            UnregisterHotKey(hotkeyWindow, NotificationHotkey);
            hotkeyWindow = IntPtr.Zero;
        }

        private void ChangeChatHotkey()
        {
            if (!IsHandleCreated || chatHotkeyPicker.SelectedItem == null) return;
            UnregisterChatHotkey();
            var choice = (ChatHotkeyChoice)chatHotkeyPicker.SelectedIndex;
            if (choice == ChatHotkeyChoice.Off)
            {
                log.Write("Chat alert shortcut disabled.");
                return;
            }

            bool singleKey = choice == ChatHotkeyChoice.F9;
            uint modifiers = singleKey ? 0 : CtrlShift;
            IntPtr window = Handle;
            foreach (Keys key in singleKey ? new[] { Keys.F9 } : new[] { Keys.O, Keys.I })
            {
                string shortcut = singleKey ? "F9" : "Ctrl+Shift+" + key;
                if (RegisterHotKey(window, ChatAlertHotkey, modifiers | NoKeyRepeat, (uint)key))
                {
                    chatHotkeyWindow = window;
                    chatShortcut = shortcut;
                    chatHotkeyData = ((uint)key << 16) | modifiers;
                    chatHotkeyPicker.Text = "Chat " + shortcut;
                    log.Write(chatShortcut + " registered for Chat alert.");
                    return;
                }
                int error = Marshal.GetLastWin32Error();
                log.Write("Could not register " + shortcut + " for Chat alert (Windows error " + error + ").");
            }
            chatHotkeyPicker.Text = singleKey ? "F9 unavailable" : "Shortcut busy";
        }

        private void UnregisterChatHotkey()
        {
            if (chatHotkeyWindow == IntPtr.Zero) return;
            UnregisterHotKey(chatHotkeyWindow, ChatAlertHotkey);
            chatHotkeyWindow = IntPtr.Zero;
            chatHotkeyData = 0;
            chatShortcut = null;
        }

        private void ToggleChatAlert(string trigger)
        {
            if (chat != null && chat.DismissVisibleChatAlert())
            {
                log.Write("Chat alert hidden (" + trigger + ").");
                UpdateEyeButtonState();
                return;
            }
            OpenChatGpt(true);
            bool opened = chat != null && !chat.ChatAlertBounds.IsEmpty;
            log.Write((opened ? "Chat alert visible" : "Chat alert was not visible") + " (" + trigger + ").");
            UpdateEyeButtonState();
        }

        private bool AcceptShortcutPress()
        {
            long now = hotkeyClock.ElapsedMilliseconds;
            // Both shortcuts change what is visible. A burst of either key should have one effect.
            if (now - lastShortcutTime < ShortcutCooldownMilliseconds) return false;
            lastShortcutTime = now;
            return true;
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            // Use the local shortcut only when Windows could not register the global one.
            if (!disposing && hotkeyMode.Checked && hotkeyWindow == IntPtr.Zero &&
                keyData == (Keys.Control | Keys.Shift | NotificationKey))
            {
                if ((message.LParam.ToInt64() & PreviousKeyState) == 0 && AcceptShortcutPress())
                    ToggleAlert(NotificationShortcut);
                return true;
            }
            return base.ProcessCmdKey(ref message, keyData);
        }

        protected override void OnShown(EventArgs args)
        {
            base.OnShown(args);
            EnsureEyeButton();
        }

        protected override void OnHandleCreated(EventArgs args)
        {
            base.OnHandleCreated(args);
            if (hotkeyMode != null && hotkeyMode.Checked) ChangeHotkey();
            if (chatHotkeyPicker != null) ChangeChatHotkey();
        }

        protected override void OnHandleDestroyed(EventArgs args)
        {
            UnregisterNotificationHotkey();
            UnregisterChatHotkey();
            base.OnHandleDestroyed(args);
        }

        private void ChangeNotificationMode()
        {
            if (popupMode.Checked) windows.Remove();
            else if (popup != null) popup.Dismiss();
            UpdateAlertButton();
            if (!notificationTimer.Enabled) return;
            notificationState.Text = popupMode.Checked ? "On   ·   Bypass Software popups" : "On   ·   Windows notifications";
            log.Write(popupMode.Checked ? "Switched to Bypass Software popups." : "Switched to Windows notifications.");
        }

        private void StopNotifications()
        {
            if (!notificationTimer.Enabled) return;
            notificationTimer.Stop();
            windows.Remove();
            if (popup != null) popup.Dismiss();
            UpdateAlertButton();
            notifications.Text = "Start auto alerts";
            notificationState.Text = "Off";
            log.Write("Automatic alerts stopped.");
        }

        private string FindLastRecording()
        {
            try
            {
                return Directory.Exists(recordingsPath) ? new[] { ScreenRecording.FilePrefix + "*.avi", "Niilit-*.avi" }
                    .SelectMany(pattern => Directory.EnumerateFiles(recordingsPath, pattern))
                    .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private void PlayRecording()
        {
            if (!File.Exists(lastRecording)) lastRecording = FindLastRecording();
            if (lastRecording != null) OpenPath(lastRecording);
            else
            {
                play.Visible = false;
                recordingState.Text = "No saved recording found.";
            }
        }

        private void OpenPath(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Win32Exception error)
            {
                MessageBox.Show(this, error.Message, "Bypass Software", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        protected override void WndProc(ref Message message)
        {
            if (!disposing && message.Msg == HotkeyMessage && message.WParam == new IntPtr(NotificationHotkey) &&
                hotkeyWindow != IntPtr.Zero)
            {
                if (AcceptShortcutPress()) ToggleAlert(NotificationShortcut);
                return;
            }
            // Match the key and modifier bits so a queued event for an old binding is ignored.
            if (!disposing && message.Msg == HotkeyMessage && message.WParam == new IntPtr(ChatAlertHotkey) &&
                chatHotkeyWindow != IntPtr.Zero && (message.LParam.ToInt64() & 0xffff000fL) == chatHotkeyData)
            {
                if (AcceptShortcutPress()) ToggleChatAlert(chatShortcut ?? "F9");
                return;
            }
            if (!disposing && message.Msg == WindowsAlerts.Callback && windows != null && windows.UpdateVisibility((int)message.LParam))
            {
                if ((int)message.LParam == WindowsAlerts.AlertShown) log.Write("Windows displayed a notification.");
                UpdateAlertButton();
            }
            base.WndProc(ref message);
        }

        protected override void OnFormClosing(FormClosingEventArgs args)
        {
            base.OnFormClosing(args);
            if (args.Cancel || args.CloseReason != CloseReason.UserClosing || !keepInTray.Checked || exitFromTray) return;
            args.Cancel = true;
            tray.Visible = true;
            Hide();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !this.disposing)
            {
                this.disposing = true;
                UnregisterNotificationHotkey();
                UnregisterChatHotkey();
                if (eyeButton != null) eyeButton.AllowCloseAndDispose();
                SystemEvents.DisplaySettingsChanged -= DisplaySettingsChanged;
                displayTimer.Dispose();
                if (chat != null) chat.Dispose();
                if (session != null)
                {
                    session.Dispose();
                    log.Write("Screen sharing ended as the app closed.");
                }
                if (recording != null) recording.Dispose();
                StopNotifications();
                notificationTimer.Dispose();
                windows.Remove();
                if (popup != null) popup.Dispose();
                tray.Visible = false;
                tray.Dispose();
                trayMenu.Dispose();
                log.Write("Bypass Software closed.");
                log.Dispose();
            }
            base.Dispose(disposing);
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr window, int id);

    }

    internal static class Theme
    {
        public static readonly Color Background = Color.FromArgb(25, 25, 25);
        public static readonly Color Card = Color.FromArgb(36, 36, 36);
        public static readonly Color Field = Color.FromArgb(48, 48, 48);
        public static readonly Color Stage = Color.FromArgb(19, 19, 19);
        public static readonly Color Border = Color.FromArgb(68, 68, 68);
        public static readonly Color Secondary = Color.FromArgb(48, 48, 48);
        public static readonly Color SecondaryHover = Color.FromArgb(64, 64, 64);
        public static readonly Color Text = Color.FromArgb(242, 242, 242);
        public static readonly Color Muted = Color.FromArgb(183, 183, 183);
        private static readonly Color DisabledText = Color.FromArgb(131, 131, 131);
        public static readonly Color Accent = Color.FromArgb(242, 242, 242);
        public static readonly Color AccentHover = Color.FromArgb(218, 218, 218);
        public static readonly Color AccentText = Color.FromArgb(24, 24, 24);
        public static readonly Color LiveBackground = Color.FromArgb(32, 61, 48);
        public static readonly Color LiveText = Color.FromArgb(156, 228, 195);
        public static readonly Color StopBackground = Color.FromArgb(75, 39, 43);
        public static readonly Color StopHover = Color.FromArgb(95, 49, 54);
        public static readonly Color StopText = Color.FromArgb(255, 203, 207);

        public static readonly Font Title = new Font("Segoe UI", 25f, FontStyle.Bold, GraphicsUnit.Pixel);
        public static readonly Font Heading = new Font("Segoe UI", 18f, FontStyle.Bold, GraphicsUnit.Pixel);
        public static readonly Font Body = new Font("Segoe UI", 14f, FontStyle.Regular, GraphicsUnit.Pixel);
        public static readonly Font Small = new Font("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
        public static readonly Font SmallBold = new Font("Segoe UI", 12f, FontStyle.Bold, GraphicsUnit.Pixel);
        private static readonly Font ButtonText = new Font("Segoe UI", 13f, FontStyle.Bold, GraphicsUnit.Pixel);

        public static Label Label(string text, Font font, Color color)
        {
            return new Label { Text = text, Font = font, ForeColor = color, TextAlign = ContentAlignment.MiddleLeft };
        }

        public static Button Button(string text, bool primary = false)
        {
            var button = new Button
            {
                Text = text, Font = ButtonText, Cursor = Cursors.Hand, FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Accent : Secondary, ForeColor = primary ? AccentText : Text,
                UseVisualStyleBackColor = false
            };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = primary ? AccentHover : SecondaryHover;
            button.Paint += (sender, args) =>
            {
                if (button.Enabled) return;
                args.Graphics.Clear(Secondary);
                TextRenderer.DrawText(args.Graphics, button.Text, button.Font, button.ClientRectangle,
                    DisabledText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            };
            Round(button, 10);
            return button;
        }

        public static void DarkTitleBar(Form form)
        {
            form.HandleCreated += delegate
            {
                const int UseImmersiveDarkMode = 20;
                int enabled = 1;
                DwmSetWindowAttribute(form.Handle, UseImmersiveDarkMode, ref enabled, sizeof(int));
            };
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        public static void StyleCard(Control card)
        {
            card.BackColor = Card;
            Round(card, 14);
            card.Paint += (sender, args) =>
            {
                if (card.ClientSize.Width < 2 || card.ClientSize.Height < 2) return;
                args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = RoundedPath(card.ClientSize.Width - 1, card.ClientSize.Height - 1, 14))
                using (var line = new Pen(Border))
                    args.Graphics.DrawPath(line, path);
            };
        }

        public static void Round(Control control, int radius)
        {
            Action update = delegate
            {
                if (control.Width < 2 || control.Height < 2) return;
                using (var path = RoundedPath(control.Width, control.Height, radius))
                    control.Region = new Region(path);
            };
            control.SizeChanged += (sender, args) => update();
            update();
        }

        private static GraphicsPath RoundedPath(int width, int height, int radius)
        {
            int diameter = Math.Min(radius * 2, Math.Min(width, height));
            var path = new GraphicsPath();
            path.AddArc(0, 0, diameter, diameter, 180, 90);
            path.AddArc(width - diameter, 0, diameter, diameter, 270, 90);
            path.AddArc(width - diameter, height - diameter, diameter, diameter, 0, 90);
            path.AddArc(0, height - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void Place(Control parent, Control child, int x, int y, int width, int height)
        {
            child.SetBounds(x, y, width, height);
            Place(parent, child);
        }

        public static void Place(Control parent, Control child) { parent.Controls.Add(child); }

        public static void DrawMonitor(Graphics graphics, Pen pen, Rectangle frame)
        {
            graphics.DrawRectangle(pen, frame);
            int middle = frame.X + frame.Width / 2;
            int stem = Math.Max(4, frame.Height / 4);
            graphics.DrawLine(pen, middle, frame.Bottom, middle, frame.Bottom + stem);
            graphics.DrawLine(pen, middle - frame.Width / 4, frame.Bottom + stem,
                middle + frame.Width / 4, frame.Bottom + stem);
        }
    }

    internal sealed class AppMark : Control
    {
        public AppMark()
        {
            TabStop = false;
            Theme.Round(this, 12);
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            Graphics graphics = args.Graphics;
            graphics.Clear(Theme.Secondary);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int width = Width / 2;
            int height = Height / 3;
            using (var line = new Pen(Theme.Accent, 1.8f))
                Theme.DrawMonitor(graphics, line, new Rectangle((Width - width) / 2, (Height - height) / 2 - 2, width, height));
        }
    }

    internal sealed class ScreenPreview : Control
    {
        private Image image;

        public ScreenPreview()
        {
            BackColor = Theme.Stage;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void SetImage(Image next)
        {
            if (image != null) image.Dispose();
            image = next;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            Graphics graphics = args.Graphics;
            if (image != null)
            {
                double scale = Math.Min((double)Width / image.Width, (double)Height / image.Height);
                int width = (int)(image.Width * scale);
                int height = (int)(image.Height * scale);
                graphics.InterpolationMode = InterpolationMode.Bilinear;
                graphics.DrawImage(image, (Width - width) / 2, (Height - height) / 2, width, height);
                return;
            }

            int center = Height / 2 - 12;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var fill = new SolidBrush(Theme.Card)) graphics.FillEllipse(fill, Width / 2 - 31, center - 37, 62, 62);
            using (var line = new Pen(Theme.Accent, 1.7f))
                Theme.DrawMonitor(graphics, line, new Rectangle(Width / 2 - 13, center - 17, 26, 17));
            TextRenderer.DrawText(graphics, "No screen is being shared", Theme.Body, new Rectangle(0, center + 37, Width, 24),
                Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && image != null) image.Dispose();
            base.Dispose(disposing);
        }
    }

}
