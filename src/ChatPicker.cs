using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace BypassSoftware
{
    internal sealed class ChatPicker : Button
    {
        private readonly List<object> items = new List<object>();
        private readonly Func<object, string> formatItem;
        private int index = -1;
        public string Placeholder { get; set; }
        public int ItemCount { get { return items.Count; } }
        public IEnumerable<object> Items { get { return items; } }
        public object SelectedItem { get { return index < 0 ? null : items[index]; } }
        public event EventHandler SelectedIndexChanged;
        public event EventHandler SelectionChangeCommitted;

        public ChatPicker(string accessibleName, Func<object, string> formatItem = null)
        {
            this.formatItem = formatItem ?? (item => item.ToString());
            AccessibleName = accessibleName;
            AccessibleRole = AccessibleRole.ComboBox;
            TextAlign = ContentAlignment.MiddleLeft;
            UseMnemonic = false;
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            BackColor = Theme.Field;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            Padding = new Padding(8, 0, 24, 0);
            FlatAppearance.BorderSize = 0;
            FlatAppearance.MouseOverBackColor = Theme.SecondaryHover;
            Theme.Round(this, 8);
        }

        public int SelectedIndex
        {
            get { return index; }
            set
            {
                if (index == value) return;
                index = value;
                UpdateLabel();
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        public int Add(object item) { items.Add(item); return items.Count - 1; }
        public void AddRange(IEnumerable<object> options) { items.AddRange(options); }
        public void Clear() { items.Clear(); SelectedIndex = -1; }
        public void UpdateLabel() { Text = SelectedItem == null ? Placeholder : formatItem(SelectedItem); }

        protected override void OnClick(EventArgs args)
        {
            base.OnClick(args);
            if (items.Count == 0) return;
            var menu = new ContextMenuStrip
            {
                Renderer = new ToolStripProfessionalRenderer(new MenuColors()),
                BackColor = Theme.Card, ForeColor = Theme.Text,
                ShowImageMargin = false, Font = Theme.Body, AutoSize = true
            };
            for (int i = 0; i < items.Count; i++)
            {
                int choice = i;
                object item = items[i];
                var option = new ToolStripMenuItem
                {
                    Text = formatItem(item).Replace("&", "&&"),
                    ForeColor = Theme.Text,
                    Checked = i == index,
                    Padding = new Padding(9, 4, 14, 4)
                };
                option.Click += (sender, click) =>
                {
                    if (choice == index || choice >= items.Count || !ReferenceEquals(items[choice], item)) return;
                    SelectedIndex = choice;
                    if (SelectionChangeCommitted != null) SelectionChangeCommitted(this, EventArgs.Empty);
                };
                menu.Items.Add(option);
            }
            var dropdownScope = TopmostGuardian.EnterDropdown(menu);
            menu.Closed += (sender, closed) =>
            {
                dropdownScope.Dispose();
                if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(menu.Dispose));
                else menu.Dispose();
            };
            try
            {
                menu.Show(this, new Point(0, Height + 5));
            }
            catch
            {
                dropdownScope.Dispose();
                menu.Dispose();
                throw;
            }
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            base.OnPaint(args);
            if (!Enabled)
            {
                args.Graphics.Clear(Theme.Field);
                TextRenderer.DrawText(args.Graphics, Text, Font, new Rectangle(9, 0, Math.Max(1, Width - 37), Height),
                    Theme.Muted, TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
            using (var line = new Pen(Theme.Muted, 1.3f))
            {
                int x = Width - 17;
                int y = Height / 2 - 2;
                args.Graphics.DrawLines(line, new[] { new Point(x - 4, y), new Point(x, y + 4), new Point(x + 4, y) });
            }
        }

        private sealed class MenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Theme.Card; } }
            public override Color MenuBorder { get { return Theme.Border; } }
            public override Color MenuItemSelected { get { return Theme.SecondaryHover; } }
            public override Color MenuItemBorder { get { return Theme.SecondaryHover; } }
        }
    }
}
