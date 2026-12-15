using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BypassSoftware
{
    internal sealed partial class ChatGptDialog
    {
        private static readonly Font IconFont = new Font("Segoe MDL2 Assets", 16f, FontStyle.Regular, GraphicsUnit.Pixel);
        private readonly Button gear = IconButton("\uE713", "Chat settings");
        private readonly Button pin = IconButton("\uE718", "Unpin chat window");
        private readonly Button newChat = IconButton("\uE710", "New chat");
        private readonly Button accountMenu = Theme.Button("Sign in");
        private readonly Panel accountCard = new Panel();
        private readonly Label composerPrompt = Theme.Label("Message ChatGPT", Theme.Body, Theme.Muted);
        private readonly FlowLayoutPanel draftImages = new FlowLayoutPanel { AutoScroll = true, WrapContents = false };
        private readonly ToolTip tips = new ToolTip();
        private RowStyle accountRow, composerRow;
        private Panel composerCard;
        private bool accountExpanded;

        internal static Button IconButton(string glyph, string label, bool primary = false)
        {
            var button = Theme.Button(glyph, primary);
            button.Font = IconFont;
            button.AccessibleName = label;
            return button;
        }

        private void BuildLayout()
        {
            Text = "Bypass Software ChatGPT";
            ClientSize = new Size(900, 728);
            MinimumSize = new Size(700, 610);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            TopMost = true;
            BackColor = Theme.Background;
            Font = Theme.Body;
            Theme.DarkTitleBar(this);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, Padding = new Padding(22, 12, 22, 10), ColumnCount = 1, RowCount = 6
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            accountRow = new RowStyle(SizeType.Absolute, 174);
            composerRow = new RowStyle(SizeType.Absolute, 118);
            foreach (var row in new[]
            {
                new RowStyle(SizeType.Absolute, 48), new RowStyle(SizeType.Absolute, 33), accountRow,
                new RowStyle(SizeType.Percent, 100), composerRow, new RowStyle(SizeType.Absolute, 26)
            }) layout.RowStyles.Add(row);
            layout.Controls.Add(BuildHeader(), 0, 0);
            layout.Controls.Add(BuildUsageRow(), 0, 1);
            BuildAccountCard();
            layout.Controls.Add(accountCard, 0, 2);
            transcript.Dock = DockStyle.Fill;
            transcript.Margin = new Padding(0, 4, 0, 6);
            layout.Controls.Add(transcript, 0, 3);
            layout.Controls.Add(BuildComposer(), 0, 4);
            status.Dock = DockStyle.Fill;
            status.Margin = new Padding(6, 0, 0, 0);
            status.AutoEllipsis = true;
            status.AccessibleName = "Chat status";
            layout.Controls.Add(status, 0, 5);
            Controls.Add(layout);
            SetAccountPanel(true);
        }

        private Control BuildHeader()
        {
            var header = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            var mark = new PictureBox { Image = ChatGptMark, SizeMode = PictureBoxSizeMode.StretchImage };
            Theme.Place(header, mark, 2, 12, 23, 23);
            Theme.Place(header, Theme.Label("ChatGPT", Theme.Title, Theme.Text), 34, 2, 119, 43);
            Theme.Place(header, models, 160, 9, 254, 32);
            var quick = Theme.Button("Chat alert");
            quick.Click += (sender, args) => PresentChatAlert();
            header.Resize += (sender, args) =>
            {
                gear.SetBounds(header.ClientSize.Width - 38, 6, 36, 36);
                accountMenu.SetBounds(gear.Left - 98, 6, 90, 36);
                newChat.SetBounds(accountMenu.Left - 44, 6, 36, 36);
                quick.SetBounds(newChat.Left - 105, 6, 97, 36);
                pin.SetBounds(quick.Left - 44, 6, 36, 36);
                models.Width = Math.Max(120, Math.Min(320, pin.Left - 176));
            };
            Theme.Place(header, pin);
            Theme.Place(header, quick);
            Theme.Place(header, newChat);
            Theme.Place(header, accountMenu);
            Theme.Place(header, gear);
            gear.Click += (sender, args) => OpenSettings(this);
            pin.Click += (sender, args) =>
            {
                TopMost = !TopMost;
                pin.Text = TopMost ? "\uE718" : "\uE77A";
                pin.AccessibleName = TopMost ? "Unpin chat window" : "Pin chat window above other apps";
                tips.SetToolTip(pin, pin.AccessibleName);
            };
            newChat.Click += (sender, args) => { ClearChat(true); status.Text = ""; composer.Focus(); };
            accountMenu.Click += (sender, args) =>
            {
                keepAccountsOpen = !accountExpanded;
                SetAccountPanel(keepAccountsOpen);
            };
            tips.SetToolTip(gear, "Chat settings");
            tips.SetToolTip(pin, pin.AccessibleName);
            tips.SetToolTip(newChat, "New chat");
            tips.SetToolTip(accountMenu, "Manage and switch accounts");
            return header;
        }

        private Control BuildUsageRow()
        {
            var strip = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            quota.AutoEllipsis = true;
            Theme.Place(strip, quota);
            Theme.Place(strip, refreshModels);
            strip.Resize += (sender, args) =>
            {
                refreshModels.SetBounds(strip.ClientSize.Width - 130, 0, 128, 27);
                quota.SetBounds(4, 0, Math.Max(1, refreshModels.Left - 10), 27);
            };
            return strip;
        }

        private void BuildAccountCard()
        {
            accountCard.Dock = DockStyle.Fill;
            accountCard.Margin = new Padding(0, 2, 0, 5);
            Theme.StyleCard(accountCard);
            account.AutoEllipsis = true;
            Theme.Place(accountCard, account, 15, 9, 400, 30);
            provider.AddRange(new object[] { "Codex account", "Direct plan access" });
            provider.SelectedIndex = 0;
            Theme.Place(accountCard, provider);
            Theme.Place(accountCard, accounts, 15, 47, 470, 27);
            accountIdentity.AutoEllipsis = true;
            Theme.Place(accountCard, accountIdentity, 15, 43, 470, 30);
            connectionBadge.TextAlign = ContentAlignment.MiddleCenter;
            Theme.Round(connectionBadge, 13);
            Theme.Place(accountCard, connectionBadge);
            connectionNotice.AccessibleName = "ChatGPT connection status";
            Theme.Place(accountCard, connectionNotice, 15, 77, 590, 34);

            var actions = new FlowLayoutPanel { WrapContents = false };
            Theme.Place(accountCard, actions, 15, 117, 590, 39);
            foreach (var action in new[] { connect, cancelSignIn, addAccount, disconnect, usage })
            {
                int width = action == connect ? 218 : action == cancelSignIn ? 133 : 105;
                action.Size = new Size(width, 35);
                action.Margin = new Padding(0, 0, 7, 0);
                actions.Controls.Add(action);
            }
            connect.BackColor = Color.FromArgb(13, 13, 13);
            connect.ForeColor = Color.White;
            connect.Image = ChatGptMark;
            connect.TextImageRelation = TextImageRelation.ImageBeforeText;
            connect.ImageAlign = ContentAlignment.MiddleCenter;
            usage.Click += (sender, args) => Run(token =>
            {
                string url = UsingCodex ? "https://chatgpt.com/codex/settings/usage" : "https://chatgpt.com/settings/usage";
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                return Task.CompletedTask;
            });
            accountCard.Resize += (sender, args) =>
            {
                int width = accountCard.ClientSize.Width;
                provider.SetBounds(width - 191, 14, 176, 26);
                connectionBadge.SetBounds(width - 161, 48, 146, 24);
                account.Width = Math.Max(1, provider.Left - 25);
                accounts.Width = accountIdentity.Width = Math.Max(1, connectionBadge.Left - 30);
                connectionNotice.Width = actions.Width = Math.Max(1, width - 30);
            };
        }

        private Control BuildComposer()
        {
            composerCard = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            Theme.StyleCard(composerCard);
            draftImages.Margin = Padding.Empty;
            Theme.Place(composerCard, draftImages);
            composer.Multiline = true;
            composer.MaxLength = 0;
            composer.BorderStyle = BorderStyle.None;
            composer.ScrollBars = ScrollBars.Vertical;
            composer.AccessibleName = "Message";
            composer.BackColor = Theme.Card;
            composer.ForeColor = Theme.Text;
            composer.Font = Theme.Body;
            composer.KeyDown += (sender, args) =>
            {
                if (args.KeyCode != Keys.Enter || args.Shift) return;
                args.SuppressKeyPress = true;
                if (ask.Enabled && !sending) Run(SendChat);
            };
            Theme.Place(composerCard, composer);
            Theme.Place(composerCard, composerPrompt);
            composerPrompt.Click += (sender, args) => composer.Focus();
            composer.GotFocus += (sender, args) => UpdateComposerPrompt();
            composer.LostFocus += (sender, args) => UpdateComposerPrompt();
            Theme.Place(composerCard, choose);
            Theme.Place(composerCard, capture);
            Theme.Place(composerCard, ask);
            composerCard.Resize += (sender, args) => ArrangeComposer();
            tips.SetToolTip(choose, "Attach images");
            tips.SetToolTip(capture, "Attach a screenshot");
            tips.SetToolTip(ask, "Send message");
            return composerCard;
        }

        private void ArrangeComposer()
        {
            int width = composerCard.ClientSize.Width;
            int bottom = composerCard.ClientSize.Height - ScalePixels(10);
            int top = ScalePixels(attachments.Count == 0 ? 12 : 81);
            draftImages.SetBounds(ScalePixels(12), ScalePixels(9), Math.Max(1, width - ScalePixels(24)), ScalePixels(67));
            composer.SetBounds(ScalePixels(14), top, Math.Max(1, width - ScalePixels(28)), Math.Max(1, bottom - top - ScalePixels(41)));
            composerPrompt.SetBounds(composer.Left, top, Math.Min(composer.Width, ScalePixels(161)), ScalePixels(22));
            choose.SetBounds(ScalePixels(12), bottom - ScalePixels(33), ScalePixels(34), ScalePixels(33));
            capture.SetBounds(ScalePixels(53), bottom - ScalePixels(33), ScalePixels(34), ScalePixels(33));
            ask.SetBounds(width - ScalePixels(49), bottom - ScalePixels(35), ScalePixels(37), ScalePixels(35));
        }

        private void UpdateComposerPrompt()
        {
            composerPrompt.Visible = composer.TextLength == 0 && !composer.Focused;
            if (composerPrompt.Visible) composerPrompt.BringToFront();
        }

        private void SetAccountPanel(bool expanded)
        {
            accountExpanded = expanded;
            accountCard.Visible = expanded;
            accountRow.Height = expanded ? ScalePixels(174) : 0;
        }

        private int ScalePixels(int value) { return (int)Math.Round(value * DeviceDpi / 96.0); }

        private void RenderAttachments()
        {
            while (draftImages.Controls.Count > 0) draftImages.Controls[0].Dispose();
            foreach (var image in attachments)
            {
                var tile = new Panel { Size = new Size(89, 52), Margin = new Padding(0, 0, 8, 0) };
                Theme.Place(tile, ChatThumbnail.Create(image, PreviewImage, 59, 49), 0, 1, 59, 49);
                var remove = IconButton("\uE711", "Remove " + image.Name);
                Theme.Place(tile, remove, 62, 1, 24, 24);
                tips.SetToolTip(remove, "Remove " + image.Name);
                remove.Click += (sender, args) => { attachments.Remove(image); RenderAttachments(); };
                draftImages.Controls.Add(tile);
            }
            draftImages.Visible = attachments.Count != 0;
            composerRow.Height = ScalePixels(attachments.Count == 0 ? 118 : 186);
            ArrangeComposer();
            RefreshControls();
        }

        private void PreviewImage(ChatImage attachment)
        {
            PreviewImage(attachment, this);
        }

        private static void PreviewImage(ChatImage attachment, Form owner, Size? maximum = null)
        {
            using (var image = attachment.Preview())
            using (var preview = new Form())
            {
                preview.Text = attachment.Name;
                Rectangle area = Screen.FromControl(owner).WorkingArea;
                int maxWidth = Math.Min(area.Width - 90, maximum.HasValue ? maximum.Value.Width : Int32.MaxValue);
                int maxHeight = Math.Min(area.Height - 120, maximum.HasValue ? maximum.Value.Height : Int32.MaxValue);
                preview.ClientSize = new Size(Math.Min(maxWidth, Math.Max(360, image.Width)),
                    Math.Min(maxHeight, Math.Max(270, image.Height)));
                preview.StartPosition = FormStartPosition.CenterParent;
                preview.BackColor = Theme.Stage;
                preview.KeyPreview = true;
                preview.KeyDown += (sender, args) => { if (args.KeyCode == Keys.Escape) preview.Close(); };
                Theme.DarkTitleBar(preview);
                preview.Controls.Add(new PictureBox { Dock = DockStyle.Fill, Image = image, SizeMode = PictureBoxSizeMode.Zoom });
                preview.ShowDialog(owner);
            }
        }

        private void OpenSettings(Form owner)
        {
            using (var dialog = new Form
            {
                Text = "Chat settings", ClientSize = new Size(534, 318), BackColor = Theme.Background,
                FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                Font = Theme.Body, MaximizeBox = false, MinimizeBox = false, TopMost = owner.TopMost
            })
            {
                Theme.DarkTitleBar(dialog);
                Theme.Place(dialog, Theme.Label("System instructions", Theme.Heading, Theme.Text), 20, 14, 494, 26);
                Theme.Place(dialog, Theme.Label("Saved guidance for how ChatGPT should respond in your chats.", Theme.Small, Theme.Muted), 20, 45, 494, 22);
                var editor = new TextBox
                {
                    Text = instructions, Multiline = true, MaxLength = 0, ScrollBars = ScrollBars.Vertical,
                    BackColor = Theme.Field, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle,
                    AccessibleName = "System instructions", AcceptsReturn = true
                };
                Theme.Place(dialog, editor, 20, 74, 494, 151);
                var notification = new CheckBox { Text = "Show replies in Windows notifications", Checked = notifyReplies, ForeColor = Theme.Text };
                Theme.Place(dialog, notification, 20, 237, 375, 24);
                var cancel = Theme.Button("Cancel");
                cancel.DialogResult = DialogResult.Cancel;
                Theme.Place(dialog, cancel, 326, 273, 89, 33);
                var save = Theme.Button("Save", true);
                save.DialogResult = DialogResult.OK;
                Theme.Place(dialog, save, 425, 273, 89, 33);
                dialog.CancelButton = cancel;
                dialog.ActiveControl = editor;
                if (dialog.ShowDialog(owner) != DialogResult.OK) return;
                instructions = editor.Text.Trim();
                notifyReplies = notification.Checked;
                try { ChatPreferences.Save(instructions, notifyReplies); status.Text = "Settings saved."; }
                catch (System.Security.SecurityException) { status.Text = "Settings applied for this session. Could not save them."; }
                catch (UnauthorizedAccessException) { status.Text = "Settings applied for this session. Could not save them."; }
                catch (System.IO.IOException) { status.Text = "Settings applied for this session. Could not save them."; }
            }
        }
    }
}
