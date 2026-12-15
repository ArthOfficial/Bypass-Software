using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Niilit
{
    internal sealed partial class AlertPopup
    {
        private Label chatContext, chatStatus;
        private ChatPicker displays;
        private TextBox chatLog, prompt;
        private Button capture, send, viewRecentAttachment;
        private Panel chatFooter;
        private FlowLayoutPanel draftImages;
        private readonly List<ChatImage> attachments = new List<ChatImage>();
        private readonly Action<ChatImage> preview;
        private bool ready, busy, responding, focusComposerOnActivate;
        private int replyStart;
        private ChatImage recentAttachment;

        public AlertPopup(Action<string, ChatImage[]> submit, Action stop, Action openAccounts,
            Action<DisplayChoice> captureDisplay, Action<ChatImage> preview, Action openSettings) : this(true)
        {
            this.preview = preview;
            ClientSize = new Size(410, 386);
            KeyPreview = true;
            chatContext = Theme.Label("", Theme.Small, Theme.Muted);
            chatContext.AutoEllipsis = true;
            Theme.Place(this, chatContext, 68, 39, 322, 20);
            var dismiss = Theme.Button("×");
            dismiss.AccessibleName = "Close chat notification";
            Theme.Place(this, dismiss, 367, 12, 27, 25);
            displays = new ChatPicker("Display to capture");
            Theme.Place(this, displays, 16, 72, 286, 30);
            capture = Theme.Button("Capture");
            capture.AccessibleDescription = "Attach a screenshot of the selected display or all displays.";
            Theme.Place(this, capture, 310, 72, 84, 30);
            chatLog = CreateChatField("Notification conversation", true);
            Theme.Place(this, chatLog, 16, 113, 378, 122);
            prompt = new AttachmentTextBox(PasteAttachment);
            StyleChatField(prompt, "Message in notification", false);
            var promptLabel = Theme.Label("Message · Click to type", Theme.Small, Theme.Muted);
            promptLabel.Cursor = Cursors.IBeam;
            promptLabel.Click += (sender, args) => prompt.Focus();
            prompt.GotFocus += (sender, args) => promptLabel.Text = "Message";
            prompt.LostFocus += (sender, args) => promptLabel.Text = "Message · Click to type";
            Theme.Place(this, promptLabel, 16, 239, 378, 21);
            Theme.Place(this, prompt, 16, 266, 378, 45);
            draftImages = new FlowLayoutPanel
            {
                AutoScroll = true, WrapContents = false, Visible = false, AccessibleName = "Draft image attachments"
            };
            Theme.Place(this, draftImages, 16, 319, 378, 74);
            chatFooter = new Panel();
            Theme.Place(this, chatFooter, 16, 319, 378, 59);
            var accounts = Theme.Button("Accounts");
            Theme.Place(chatFooter, accounts, 0, 0, 84, 30);
            viewRecentAttachment = Theme.Button("Last image");
            viewRecentAttachment.AccessibleName = "Preview the last sent image";
            viewRecentAttachment.Visible = false;
            Theme.Place(chatFooter, viewRecentAttachment, 92, 0, 92, 30);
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
            viewRecentAttachment.Click += (sender, args) => ShowAttachmentPreview(recentAttachment);
            settings.Click += (sender, args) => { openSettings(); prompt.Focus(); };
            KeyDown += (sender, args) => { if (args.KeyCode == Keys.Escape) Dismiss(); };
            dismiss.Click += (sender, args) => Dismiss();
            accounts.Click += (sender, args) => { Dismiss(); openAccounts(); };
            UpdateChatButtons();
        }

        private static TextBox CreateChatField(string name, bool readOnly)
        {
            var box = new TextBox();
            StyleChatField(box, name, readOnly);
            return box;
        }

        private static void StyleChatField(TextBox box, string name, bool readOnly)
        {
            box.AccessibleName = name;
            box.ReadOnly = readOnly;
            box.Multiline = true;
            box.MaxLength = 0;
            box.BorderStyle = BorderStyle.FixedSingle;
            box.ScrollBars = ScrollBars.Vertical;
            box.BackColor = Theme.Field;
            box.ForeColor = Theme.Text;
        }

        public void PresentChat()
        {
            Rectangle area = Visible ? Screen.FromControl(this).WorkingArea : ForegroundWorkArea();
            ActiveControl = prompt;
            focusComposerOnActivate = true;
            OpenOnScreen(area);
            if (!PlaceAboveApps(area, Rectangle.Empty))
            {
                focusComposerOnActivate = false;
                Dismiss();
                return;
            }
            Activate();
            if (Form.ActiveForm == this) FocusComposerOnActivate();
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

        public void SetChatHistory(IEnumerable<ChatMessage> history)
        {
            chatLog.Text = String.Join("\r\n\r\n", history.Select(DisplayMessage));
            ScrollChatLog();
            recentAttachment = history.SelectMany(entry => entry.Images).LastOrDefault();
            viewRecentAttachment.Visible = recentAttachment != null;
        }

        public void BeginChatReply(ChatMessage user)
        {
            if (chatLog.TextLength > 0) chatLog.AppendText("\r\n\r\n");
            chatLog.AppendText(DisplayMessage(user) + "\r\n\r\nChatGPT\r\n");
            replyStart = chatLog.TextLength;
            SetChatReply("Thinking…");
        }

        public void SetChatReply(string text)
        {
            chatLog.Select(replyStart, chatLog.TextLength - replyStart);
            chatLog.SelectedText = WindowsLines(text);
            ScrollChatLog();
        }

        private void ScrollChatLog()
        {
            chatLog.SelectionStart = chatLog.TextLength;
            chatLog.SelectionLength = 0;
            chatLog.ScrollToCaret();
        }

        private static string DisplayMessage(ChatMessage entry)
        {
            string label = entry.Assistant ? "ChatGPT" : "You";
            string photos = entry.Images.Length == 0 ? "" : "\r\n" + String.Join(", ", entry.Images.Select(image => image.Name));
            return label + photos + (entry.Text.Length == 0 ? "" : "\r\n" + WindowsLines(entry.Text));
        }

        private static string WindowsLines(string value) { return value.Replace("\r\n", "\n").Replace("\n", "\r\n"); }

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

        private void UpdateChatButtons()
        {
            capture.Enabled = !busy && displays.SelectedItem != null;
            displays.Enabled = !busy && displays.ItemCount > 0;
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
