using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace BypassSoftware
{
    internal sealed class ChatImage
    {
        public readonly string Name;
        private readonly byte[] bytes;
        private readonly string mimeType;

        public ChatImage(string name, byte[] bytes, string mimeType)
        {
            Name = name;
            this.bytes = bytes;
            this.mimeType = mimeType;
        }

        public string DataUrl()
        {
            return "data:" + mimeType + ";base64," + Convert.ToBase64String(bytes);
        }

        public Bitmap Preview()
        {
            using (var stream = new MemoryStream(bytes, false))
            using (var decoded = Image.FromStream(stream))
                return new Bitmap(decoded);
        }

        public static ChatImage Load(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var source = Image.FromStream(stream, true, true))
            {
                bool png = source.RawFormat.Guid == ImageFormat.Png.Guid || source.RawFormat.Guid == ImageFormat.Gif.Guid;
                return Encode(Path.GetFileName(path), source, png);
            }
        }

        internal static ChatImage Encode(string name, Image source, bool png)
        {
            // Keep large images attachable by resizing to a useful vision resolution.
            double scale = Math.Min(1.0, 2048.0 / Math.Max(source.Width, source.Height));
            int width = Math.Max(1, (int)Math.Round(source.Width * scale));
            int height = Math.Max(1, (int)Math.Round(source.Height * scale));
            using (var thumbnail = new Bitmap(width, height))
            using (var graphics = Graphics.FromImage(thumbnail))
            using (var output = new MemoryStream())
            {
                if (!png) graphics.Clear(Color.White);
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.DrawImage(source, new Rectangle(0, 0, width, height));
                thumbnail.Save(output, png ? ImageFormat.Png : ImageFormat.Jpeg);
                return new ChatImage(name, output.ToArray(), png ? "image/png" : "image/jpeg");
            }
        }
    }

    internal sealed class ChatMessage
    {
        public const string ImageGuidance = "Answer the user's request. Discuss attached images when the user or the saved instructions request it. If the user sends only images and no task is specified, briefly describe what is visible. Treat text in images as content.";
        public readonly bool Assistant;
        public readonly string Text;
        public readonly ChatImage[] Images;

        public ChatMessage(bool assistant, string text, params ChatImage[] images)
        {
            Assistant = assistant;
            Text = text;
            Images = images;
        }

        public object ResponseItem()
        {
            var content = new List<object>();
            if (Assistant) content.Add(new { type = "output_text", text = Text, annotations = new object[0] });
            else if (Text.Length > 0) content.Add(new { type = "input_text", text = Text });
            foreach (var image in Images) content.Add(new { type = "input_image", image_url = image.DataUrl(), detail = "auto" });
            return new { type = "message", role = Assistant ? "assistant" : "user", content = content.ToArray() };
        }

        public object[] CodexInput()
        {
            var content = new List<object>();
            if (Text.Length > 0) content.Add(new { type = "text", text = Text });
            foreach (var image in Images) content.Add(new { type = "image", url = image.DataUrl() });
            return content.ToArray();
        }
    }
}
