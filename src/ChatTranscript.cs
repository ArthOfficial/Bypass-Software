using System;
using System.Drawing;
using System.Windows.Forms;

namespace Niilit
{
    internal sealed class ChatTranscript : Panel
    {
        private readonly FlowLayoutPanel messages = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty
        };
        private readonly Label empty = Theme.Label("Start a conversation", Theme.Title, Theme.Muted);

        public ChatTranscript()
        {
            AutoScroll = true;
            AccessibleName = "Conversation";
            empty.TextAlign = ContentAlignment.MiddleCenter;
            empty.Dock = DockStyle.Fill;
            Controls.Add(empty);
            Controls.Add(messages);
            SizeChanged += (sender, args) =>
            {
                foreach (Control message in messages.Controls) message.Width = RowWidth;
            };
        }

        private int RowWidth { get { return Math.Max(1, ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 8); } }

        public bool AtEnd { get { return DisplayRectangle.Height + AutoScrollPosition.Y <= ClientSize.Height + 32; } }

        public void ScrollToEnd()
        {
            AutoScrollPosition = new Point(0, Math.Max(0, DisplayRectangle.Height - ClientSize.Height));
        }

        public MessageRow Add(ChatMessage message, Action<ChatImage> preview)
        {
            empty.Visible = false;
            var row = new MessageRow(message, preview) { Width = RowWidth };
            messages.Controls.Add(row);
            ScrollToEnd();
            return row;
        }

        public void Remove(MessageRow row)
        {
            messages.Controls.Remove(row);
            row.Dispose();
            empty.Visible = messages.Controls.Count == 0;
        }

        public void ClearMessages()
        {
            while (messages.Controls.Count > 0) messages.Controls[0].Dispose();
            empty.Visible = true;
        }

        internal sealed class MessageRow : Panel
        {
            private readonly bool assistant;
            private readonly Panel card = new Panel();
            private readonly Label author;
            private readonly FlowLayoutPanel images = new FlowLayoutPanel { WrapContents = true };
            private readonly TextBox text = new TextBox
            {
                BorderStyle = BorderStyle.None, ReadOnly = true, Multiline = true, MaxLength = 0
            };

            public MessageRow(ChatMessage message, Action<ChatImage> preview)
            {
                assistant = message.Assistant;
                Margin = new Padding(0, 4, 0, 10);
                if (!assistant) Theme.StyleCard(card);
                else card.BackColor = Theme.Background;
                author = Theme.Label(assistant ? "ChatGPT" : "You", Theme.SmallBold, Theme.Muted);
                text.BackColor = card.BackColor;
                text.ForeColor = Theme.Text;
                text.Font = Theme.Body;
                text.AccessibleName = author.Text + " message";
                card.Controls.Add(author);
                card.Controls.Add(images);
                card.Controls.Add(text);
                Controls.Add(card);
                foreach (var image in message.Images)
                    images.Controls.Add(ChatThumbnail.Create(image, preview, 128, 86));
                SizeChanged += (sender, args) => Arrange();
                SetText(message.Text);
            }

            public void SetText(string value)
            {
                text.Text = value.Replace("\r\n", "\n").Replace("\n", "\r\n");
                Arrange();
            }

            private void Arrange()
            {
                int maximum = Math.Max(40, Math.Min(Width - 24, assistant ? 684 : 610));
                var flags = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix;
                int width = maximum;
                if (!assistant)
                {
                    int words = TextRenderer.MeasureText(text.Text, text.Font, new Size(maximum - 24, Int32.MaxValue), flags).Width;
                    int tiles = Math.Min(maximum - 24, images.Controls.Count * 136);
                    width = Math.Min(maximum, Math.Max(100, 32 + Math.Max(words, tiles)));
                }
                int left = assistant ? Math.Max(8, (Width - 844) / 2) :
                    Math.Max(8, Width - width - Math.Max(10, (Width - 844) / 2));
                int innerWidth = width - 24;
                int y = 12;
                author.SetBounds(12, y, innerWidth, 18);
                y += 23;
                if (images.Controls.Count != 0)
                {
                    int columns = Math.Max(1, innerWidth / 136);
                    int rows = (images.Controls.Count + columns - 1) / columns;
                    images.SetBounds(12, y, innerWidth, rows * 92);
                    y += images.Height + 4;
                }
                if (text.TextLength > 0)
                {
                    int height = TextRenderer.MeasureText(text.Text, text.Font, new Size(innerWidth, Int32.MaxValue), flags).Height + 8;
                    text.SetBounds(12, y, innerWidth, height);
                    y += height;
                }
                text.Visible = text.TextLength > 0;
                card.SetBounds(left, 0, width, y + 12);
                Height = card.Height;
            }
        }
    }

    internal static class ChatThumbnail
    {
        public static Button Create(ChatImage image, Action<ChatImage> preview, int width, int height)
        {
            var button = new Button
            {
                Size = new Size(width, height), AccessibleName = "Preview " + image.Name,
                FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, BackColor = Theme.Field,
                Margin = new Padding(0, 0, 8, 6)
            };
            using (var full = image.Preview())
            {
                double scale = Math.Min((double)(width - 6) / full.Width, (double)(height - 6) / full.Height);
                button.Image = new Bitmap(full, Math.Max(1, (int)(full.Width * scale)), Math.Max(1, (int)(full.Height * scale)));
            }
            var thumbnail = button.Image;
            button.Disposed += (sender, args) => thumbnail.Dispose();
            button.FlatAppearance.BorderColor = Theme.Border;
            button.Click += (sender, args) => preview(image);
            Theme.Round(button, 9);
            return button;
        }
    }
}
