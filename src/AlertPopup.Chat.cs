using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BypassSoftware
{
    internal sealed partial class AlertPopup
    {
        private Label chatContext, chatStatus, fiveHourLimit;
        private ChatPicker displays, accountPicker;
        private TextBox prompt;
        private ChatTranscript chatLog;
        private ChatTranscript.MessageRow pendingUserRow, pendingReplyRow;
        private Button capture, send, resetUsage, hideButton;
        private Panel chatFooter;
        private FlowLayoutPanel draftImages;
        private ToolTip headerTips;
        private readonly List<ChatImage> attachments = new List<ChatImage>();
        private readonly Action<ChatImage> preview;
        private bool ready, busy, responding, focusComposerOnActivate;
        private int activeAccountIndex;

        public AlertPopup(Action<string, ChatImage[]> submit, Action stop, Action openAccounts,
            Action<ChatGptDialog.AccountOption> switchAccount,
            Action<DisplayChoice> captureDisplay, Action<ChatImage> preview, Action openSettings, Action redeemReset) : this(true)
        {
            this.preview = preview;
            ClientSize = new Size(410, 416);
            KeyPreview = true;
            chatContext = Theme.Label("", Theme.Small, Theme.Muted);
            chatContext.AutoEllipsis = true;
            Theme.Place(this, chatContext, 260, 39, 134, 26);
            accountPicker = new ChatPicker("Switch ChatGPT account", item =>
            {
                var account = item as ChatGptDialog.AccountOption;
                return account == null ? item.ToString() : account.AlertLabel;
            }) { Placeholder = "Accounts", AutoEllipsis = true, Font = Theme.Small };
            Theme.Place(this, accountPicker, 68, 39, 184, 26);
            accountPicker.SelectionChangeCommitted += (sender, args) =>
            {
                var selected = accountPicker.SelectedItem as ChatGptDialog.AccountOption;
                if (selected != null)
                {
                    switchAccount(selected);
                    prompt.Focus();
                    return;
                }
                accountPicker.SelectedIndex = activeAccountIndex;
                Dismiss();
                openAccounts();
            };
            hideButton = Theme.Button("Hide");
            hideButton.AccessibleName = "Hide chat notification";
            hideButton.AccessibleDescription = "Hide this notification. Press F9 or use the bottom-right eye button to bring it back on top.";
            Theme.Place(this, hideButton, 307, 12, 54, 25);
            var dismiss = Theme.Button("×");
            dismiss.AccessibleName = "Close chat notification";
            Theme.Place(this, dismiss, 367, 12, 27, 25);
            headerTips = new ToolTip();
            headerTips.SetToolTip(hideButton, "Hide notification (F9 or eye button to show again)");
            headerTips.SetToolTip(dismiss, "Hide notification (F9 or eye button to show again)");
            displays = new ChatPicker("Display to capture");
            Theme.Place(this, displays, 16, 72, 286, 30);
            capture = Theme.Button("Capture");
            capture.AccessibleDescription = "Attach a screenshot of the selected display or all displays.";
            Theme.Place(this, capture, 310, 72, 84, 30);
            chatLog = new ChatTranscript(compact: true) { AccessibleName = "Notification conversation" };
            Theme.Place(this, chatLog, 16, 113, 378, 152);
            prompt = new AttachmentTextBox(PasteAttachment)
            {
                AccessibleName = "Message in notification", Multiline = true, MaxLength = 0,
                BorderStyle = BorderStyle.FixedSingle, ScrollBars = ScrollBars.Vertical,
                BackColor = Theme.Field, ForeColor = Theme.Text
            };
            var promptLabel = Theme.Label("Message · Click to type", Theme.Small, Theme.Muted);
            promptLabel.Cursor = Cursors.IBeam;
            promptLabel.Click += (sender, args) => prompt.Focus();
            prompt.GotFocus += (sender, args) => promptLabel.Text = "Message";
            prompt.LostFocus += (sender, args) => promptLabel.Text = "Message · Click to type";
            Theme.Place(this, promptLabel, 16, 269, 378, 21);
            Theme.Place(this, prompt, 16, 296, 378, 45);
            draftImages = new FlowLayoutPanel
            {
                AutoScroll = true, WrapContents = false, Visible = false, AccessibleName = "Draft image attachments"
            };
            Theme.Place(this, draftImages, 16, 349, 378, 74);
            chatFooter = new Panel();
            Theme.Place(this, chatFooter, 16, 349, 378, 59);
            fiveHourLimit = Theme.Label("5hr limit: —", Theme.Small, Theme.Muted);
            Theme.Place(chatFooter, fiveHourLimit, 79, 0, 96, 30);
            resetUsage = Theme.Button("Reset (—)");
            resetUsage.AccessibleName = "Use a banked Codex reset";
            resetUsage.Enabled = false;
            resetUsage.Click += (sender, args) => redeemReset();
            Theme.Place(chatFooter, resetUsage, 179, 0, 74, 30);
            var settings = ChatGptDialog.IconButton("\uE713", "System instructions");
            Theme.Place(chatFooter, settings, 260, 0, 30, 30);
            send = Theme.Button("Send", true);
            Theme.Place(chatFooter, send, 298, 0, 80, 30);
            chatStatus = Theme.Label("", Theme.Small, Theme.Muted);
            chatStatus.AccessibleName = "Notification chat status";
            chatStatus.AutoEllipsis = true;
            Theme.Place(chatFooter, chatStatus, 0, 33, 378, 26);

            Action dispatch = () =>
            {
                if (responding) stop();
                else if (send.Enabled) submit(prompt.Text, attachments.ToArray());
            };
            send.Click += (sender, args) => { prompt.Focus(); dispatch(); };
            prompt.TextChanged += (sender, args) => UpdateChatButtons();
            prompt.KeyDown += (sender, args) =>
            {
                if (args.KeyCode != Keys.Enter || args.Shift) return;
                args.SuppressKeyPress = true;
                if (!responding) dispatch();
            };
            capture.Click += (sender, args) =>
            {
                var chosen = displays.SelectedItem as DisplayChoice;
                if (chosen == null) return;
                prompt.Focus();
                captureDisplay(chosen);
            };
            settings.Click += (sender, args) => { openSettings(); prompt.Focus(); };
            KeyDown += (sender, args) => { if (args.KeyCode == Keys.Escape) Dismiss(); };
            hideButton.Click += (sender, args) => Dismiss();
            dismiss.Click += (sender, args) => Dismiss();
            UpdateChatButtons();
        }

        partial void DisposeChatExtras()
        {
            if (headerTips != null) headerTips.Dispose();
        }

        public void PresentChat()
        {
            Rectangle area = Visible ? Screen.FromControl(this).WorkingArea : ForegroundWorkArea();
            keepOnTop = true;
            ActiveControl = prompt;
            focusComposerOnActivate = true;
            OpenOnScreen(area);
            PlaceAboveApps(area, Rectangle.Empty);
            TopmostGuardian.ForceBringToFront(this, prompt);
            if (Form.ActiveForm == this) FocusComposerOnActivate();
            TopmostGuardian.RequestCheck();
        }

        protected override void OnActivated(EventArgs args)
        {
            base.OnActivated(args);
            FocusComposerOnActivate();
        }

        private void FocusComposerOnActivate()
        {
            if (!focusComposerOnActivate) return;
            focusComposerOnActivate = false;
            prompt.Focus();
        }

        public void SetDisplays(DisplayChoice[] available, Rectangle initialArea)
        {
            var previous = displays.SelectedItem as DisplayChoice;
            int index = previous == null ? -1 : Array.FindIndex(available, item => item.DeviceName == previous.DeviceName);
            if (index < 0) index = Array.FindIndex(available, item => item.Area == initialArea);
            displays.Clear();
            displays.AddRange(available);
            if (available.Length > 0) displays.SelectedIndex = Math.Max(0, index);
            UpdateChatButtons();
        }

        public void SetAccounts(IEnumerable<object> options, int selectedIndex)
        {
            activeAccountIndex = selectedIndex;
            accountPicker.Clear();
            accountPicker.AddRange(options);
            accountPicker.Add("Manage accounts…");
            accountPicker.SelectedIndex = selectedIndex;
            accountPicker.UpdateLabel();
        }

        public void SetChatHistory(IEnumerable<ChatMessage> history)
        {
            pendingUserRow = pendingReplyRow = null;
            chatLog.ClearMessages();
            foreach (var message in history) chatLog.Add(message, ShowAttachmentPreview);
        }

        public void BeginChatReply(ChatMessage user)
        {
            pendingUserRow = chatLog.Add(user, ShowAttachmentPreview);
            pendingReplyRow = chatLog.Add(new ChatMessage(true, "Thinking…"), ShowAttachmentPreview);
        }

        public void SetChatReply(string text)
        {
            if (pendingReplyRow == null) return;
            bool follow = chatLog.AtEnd;
            pendingReplyRow.SetText(text);
            if (follow) chatLog.ScrollToEnd();
        }

        public void CompleteChatReply(string text)
        {
            SetChatReply(text);
            pendingUserRow = pendingReplyRow = null;
        }

        public void RemovePendingChatReply()
        {
            if (pendingReplyRow != null) chatLog.Remove(pendingReplyRow);
            if (pendingUserRow != null) chatLog.Remove(pendingUserRow);
            pendingUserRow = pendingReplyRow = null;
        }

        public void SetDraft(string text) { prompt.Text = text; }

        public void RestoreDraft(string text, ChatImage[] images)
        {
            if (!String.IsNullOrWhiteSpace(text))
            {
                prompt.Text = String.IsNullOrWhiteSpace(prompt.Text) ? text : text.TrimEnd() + "\r\n" + prompt.Text;
                prompt.SelectionStart = prompt.TextLength;
            }
            foreach (var image in images) AddAttachment(image);
        }

        public void AddAttachment(ChatImage image)
        {
            var tile = new Panel { Size = new Size(89, 52), Margin = new Padding(0, 0, 8, 0) };
            Theme.Place(tile, ChatThumbnail.Create(image, ShowAttachmentPreview, 59, 49), 0, 1, 59, 49);
            var remove = ChatGptDialog.IconButton("\uE711", "Remove " + image.Name);
            Theme.Place(tile, remove, 62, 1, 24, 24);
            remove.Click += (sender, args) =>
            {
                attachments.Remove(image);
                tile.Dispose();
                ArrangeAttachments();
                prompt.Focus();
            };
            attachments.Add(image);
            draftImages.Controls.Add(tile);
            ArrangeAttachments();
            draftImages.ScrollControlIntoView(tile);
        }

        public void ClearAttachments()
        {
            attachments.Clear();
            while (draftImages.Controls.Count > 0) draftImages.Controls[0].Dispose();
            ArrangeAttachments();
        }

        private void ArrangeAttachments()
        {
            bool hasImages = attachments.Count > 0;
            draftImages.Visible = hasImages;
            chatFooter.Top = hasImages ? draftImages.Bottom : draftImages.Top;
            ClientSize = new Size(ClientSize.Width, chatFooter.Bottom + (int)Math.Round(8 * DeviceDpi / 96.0));
            UpdateChatButtons();
        }

        private void ShowAttachmentPreview(ChatImage image)
        {
            preview(image);
            if (Form.ActiveForm == this) prompt.Focus();
        }

        private bool PasteAttachment()
        {
            try
            {
                return PasteAttachment(Clipboard.GetDataObject());
            }
            catch (ExternalException) { chatStatus.Text = "The clipboard is busy or the image could not be opened."; }
            catch (ArgumentException) { chatStatus.Text = "The clipboard image could not be opened."; }
            return true;
        }

        private bool PasteAttachment(IDataObject data)
        {
            if (data == null) return false;
            if (data.GetDataPresent("PNG", false))
            {
                object png = data.GetData("PNG", false);
                using (var stream = png as Stream ?? (png is byte[] ? new MemoryStream((byte[])png, false) : null))
                {
                    if (stream != null)
                    {
                        if (stream.CanSeek) stream.Position = 0;
                        using (var image = Image.FromStream(stream, true, true)) return PasteImage(image);
                    }
                }
            }
            using (var bitmap = data.GetData(DataFormats.Bitmap, true) as Image)
                return bitmap != null && PasteImage(bitmap);
        }

        private bool PasteImage(Image image)
        {
            if (busy) chatStatus.Text = "Paste an image after the current action finishes.";
            else
            {
                AddAttachment(ChatImage.Encode("Pasted image", image, true));
                chatStatus.Text = "Image attached.";
            }
            return true;
        }

        public void SetChatState(string account, string status, bool connected, bool working, bool sending)
        {
            bool restoreFocus = responding && !sending && ContainsFocus;
            chatContext.Text = account;
            chatStatus.Text = status;
            ready = connected;
            busy = working;
            responding = sending;
            UpdateChatButtons();
            if (restoreFocus) prompt.Focus();
        }

        public void SetUsage(int? remaining, int? resets)
        {
            fiveHourLimit.Text = "5hr limit: " + (remaining.HasValue ? remaining.Value + "%" : "—");
            resetUsage.Text = "Reset (" + (resets.HasValue ? resets.Value.ToString() : "—") + ")";
            resetUsage.Enabled = !busy && resets.GetValueOrDefault() > 0;
            resetUsage.AccessibleDescription = !resets.HasValue ? "Reset availability is unavailable." :
                resets == 1 ? "1 banked reset available." : resets.Value + " banked resets available.";
        }

        private void UpdateChatButtons()
        {
            capture.Enabled = !busy && displays.SelectedItem != null;
            displays.Enabled = !busy && displays.ItemCount > 0;
            accountPicker.Enabled = !busy;
            draftImages.Enabled = !busy;
            send.Text = responding ? "Stop" : "Send";
            send.Enabled = responding || (ready && !busy && (attachments.Count > 0 || !String.IsNullOrWhiteSpace(prompt.Text)));
        }

        private sealed class AttachmentTextBox : TextBox
        {
            private readonly Func<bool> pasteAttachment;

            public AttachmentTextBox(Func<bool> pasteAttachment) { this.pasteAttachment = pasteAttachment; }

            protected override bool ProcessCmdKey(ref Message message, Keys keyData)
            {
                if ((keyData == (Keys.Control | Keys.V) || keyData == (Keys.Shift | Keys.Insert)) && pasteAttachment()) return true;
                return base.ProcessCmdKey(ref message, keyData);
            }

            protected override void WndProc(ref Message message)
            {
                const int Paste = 0x0302;
                if (message.Msg != Paste || !pasteAttachment()) base.WndProc(ref message);
            }
        }
    }
}
