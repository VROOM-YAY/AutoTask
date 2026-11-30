using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace AutoTask
{
    /// <summary>Colours sampled from the AutoTask icon.</summary>
    static class Theme
    {
        public static readonly Color Navy = ColorTranslator.FromHtml("#1F2937");
        public static readonly Color NavyDeep = ColorTranslator.FromHtml("#172130");
        public static readonly Color Card = ColorTranslator.FromHtml("#283446");
        public static readonly Color CardHover = ColorTranslator.FromHtml("#334256");
        public static readonly Color Line = ColorTranslator.FromHtml("#42526A");
        public static readonly Color Green = ColorTranslator.FromHtml("#55BE4B");
        public static readonly Color GreenHover = ColorTranslator.FromHtml("#6CCB62");
        public static readonly Color GreenDeep = ColorTranslator.FromHtml("#378E5D");
        public static readonly Color White = Color.White;
        public static readonly Color Muted = ColorTranslator.FromHtml("#AEB9C7");

        public static float Scale = 1f;
        static readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();

        public static int S(int v) { return (int)Math.Round(v * Scale); }

        public static Font Ui(float px, bool bold = false) { return Get(bold ? "Segoe UI Semibold" : "Segoe UI", px); }
        public static Font Mono(float px) { return Get("Consolas", px); }

        static Font Get(string family, float px)
        {
            string key = family + px.ToString(CultureInfo.InvariantCulture);
            Font f;
            if (!fonts.TryGetValue(key, out f))
            {
                f = new Font(family, px * Scale, FontStyle.Regular, GraphicsUnit.Pixel);
                fonts[key] = f;
            }
            return f;
        }

        public static GraphicsPath Rounded(RectangleF r, float radius)
        {
            float d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Prepare(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        }

        public static StringFormat Center()
        {
            return new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        }

        public static Image LoadLogo()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("AutoTask.logo.png"))
            using (var temp = new Bitmap(s))
                return new Bitmap(temp);
        }

        public static void DarkTitleBar(IntPtr handle)
        {
            int on = 1;
            Native.DwmSetWindowAttribute(handle, 20, ref on, sizeof(int));
            int caption = ColorTranslator.ToWin32(Navy);
            Native.DwmSetWindowAttribute(handle, 35, ref caption, sizeof(int));
            int text = ColorTranslator.ToWin32(White);
            Native.DwmSetWindowAttribute(handle, 36, ref text, sizeof(int));
        }
    }

    abstract class UiControl : Control
    {
        protected bool Hover, Pressed;
        bool focusRing, focusFromMouse;

        protected UiControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
        }

        protected Color Backdrop { get { return Parent != null ? Parent.BackColor : Theme.Navy; } }

        protected override void OnMouseEnter(EventArgs e) { Hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Hover = false; Pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                Pressed = true;
                focusFromMouse = true;
                focusRing = false;
                Focus();
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e) { Pressed = false; focusFromMouse = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnGotFocus(EventArgs e) { focusRing = !focusFromMouse; Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { focusRing = false; Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        // The ring is for keyboard users: it appears when tabbing to a control, not when clicking one.
        protected void DrawFocus(Graphics g, RectangleF r, float radius)
        {
            if (!Focused || !focusRing) return;
            r.Inflate(-1.5f, -1.5f);
            using (var path = Theme.Rounded(r, radius))
            using (var pen = new Pen(Theme.White, 1.5f))
                g.DrawPath(pen, path);
        }
    }

    enum Glyph { None, Record, Play, Stop }
    enum ButtonKind { Primary, Secondary, Ghost }

    sealed class UiButton : UiControl
    {
        Glyph glyph;
        string chip;
        ButtonKind kind;

        public UiButton(string text, ButtonKind kind)
        {
            Text = text;
            this.kind = kind;
            Font = Theme.Ui(13.5f, true);
        }

        public Glyph Glyph { get { return glyph; } set { glyph = value; Invalidate(); } }
        public string Chip { get { return chip; } set { chip = value; Invalidate(); } }
        public ButtonKind Kind { get { return kind; } set { kind = value; Invalidate(); } }

        protected override bool IsInputKey(Keys keyData) { return keyData == Keys.Return || keyData == Keys.Space || base.IsInputKey(keyData); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Return || e.KeyCode == Keys.Space) { OnClick(EventArgs.Empty); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Backdrop);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            float radius = Theme.S(9);

            Color fill, text;
            switch (kind)
            {
                case ButtonKind.Primary:
                    fill = Pressed ? Theme.GreenDeep : Hover ? Theme.GreenHover : Theme.Green;
                    text = Theme.Navy;
                    break;
                case ButtonKind.Secondary:
                    fill = Pressed ? Theme.Card : Hover ? Theme.White : Color.FromArgb(235, 240, 245);
                    text = Theme.Navy;
                    break;
                default:
                    bool onCard = Backdrop.ToArgb() == Theme.Card.ToArgb();
                    Color rest = onCard ? Theme.NavyDeep : Theme.Card;
                    fill = Pressed ? rest : Hover ? (onCard ? Theme.Line : Theme.CardHover) : rest;
                    text = Theme.White;
                    break;
            }
            if (!Enabled) { fill = Theme.Card; text = Theme.Muted; }

            using (var path = Theme.Rounded(r, radius))
            using (var brush = new SolidBrush(fill))
                g.FillPath(brush, path);

            float glyphSize = glyph == Glyph.None ? 0 : Height * 0.30f;
            float gap = glyph == Glyph.None ? 0 : Theme.S(10);
            SizeF textSize = g.MeasureString(Text, Font);
            float total = glyphSize + gap + textSize.Width;
            float chipWidth = 0;
            if (!string.IsNullOrEmpty(chip)) chipWidth = g.MeasureString(chip, Theme.Mono(12f)).Width + Theme.S(10);
            float startX = (Width - total) / 2f;
            if (chipWidth > 0) startX = Math.Max(Theme.S(14), (Width - chipWidth - Theme.S(10) - total) / 2f);

            using (var b = new SolidBrush(text))
            {
                if (glyph != Glyph.None) DrawGlyph(g, b, glyph, startX, (Height - glyphSize) / 2f, glyphSize);
                using (var f = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                    g.DrawString(Text, Font, b, new RectangleF(startX + glyphSize + gap, 0, Width - startX - glyphSize - gap, Height), f);
            }

            if (chipWidth > 0)
            {
                float h = Theme.S(22);
                var chipRect = new RectangleF(Width - chipWidth - Theme.S(10), (Height - h) / 2f, chipWidth, h);
                Color chipFill = kind == ButtonKind.Ghost ? Theme.NavyDeep : Color.FromArgb(50, Theme.Navy);
                using (var path = Theme.Rounded(chipRect, Theme.S(5)))
                using (var brush = new SolidBrush(chipFill))
                    g.FillPath(brush, path);
                using (var brush = new SolidBrush(text))
                using (var f = Theme.Center())
                    g.DrawString(chip, Theme.Mono(12f), brush, chipRect, f);
            }
            DrawFocus(g, r, radius);
        }

        public static void DrawGlyph(Graphics g, Brush b, Glyph glyph, float x, float y, float s)
        {
            switch (glyph)
            {
                case Glyph.Record:
                    g.FillEllipse(b, x, y, s, s);
                    break;
                case Glyph.Stop:
                    using (var p = Theme.Rounded(new RectangleF(x, y, s, s), s * 0.18f)) g.FillPath(b, p);
                    break;
                case Glyph.Play:
                    using (var p = new GraphicsPath())
                    {
                        p.AddPolygon(new[] { new PointF(x + s * 0.08f, y), new PointF(x + s, y + s / 2f), new PointF(x + s * 0.08f, y + s) });
                        g.FillPath(b, p);
                    }
                    break;
            }
        }
    }

    sealed class UiSegmented : UiControl
    {
        readonly string[] items;
        int selected;
        int hoverIndex = -1;

        public event EventHandler Changed;

        public UiSegmented(params string[] items)
        {
            this.items = items;
            Font = Theme.Ui(13f, true);
        }

        public int Selected
        {
            get { return selected; }
            set
            {
                int v = Math.Max(0, Math.Min(items.Length - 1, value));
                if (v == selected) return;
                selected = v;
                Invalidate();
                if (Changed != null) Changed(this, EventArgs.Empty);
            }
        }

        int IndexAt(int x) { return Math.Max(0, Math.Min(items.Length - 1, x * items.Length / Math.Max(1, Width))); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int i = IndexAt(e.X);
            if (i != hoverIndex) { hoverIndex = i; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hoverIndex = -1; base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Selected = IndexAt(e.X); base.OnMouseDown(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left) { Selected = selected - 1; e.Handled = true; }
            else if (e.KeyCode == Keys.Right) { Selected = selected + 1; e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Backdrop);
            var r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            float radius = Theme.S(8);
            using (var path = Theme.Rounded(r, radius))
            using (var brush = new SolidBrush(Theme.NavyDeep))
                g.FillPath(brush, path);

            float w = (float)Width / items.Length;
            float inset = Theme.S(3);
            using (var f = Theme.Center())
            {
                for (int i = 0; i < items.Length; i++)
                {
                    var cell = new RectangleF(i * w + inset, inset, w - inset * 2, Height - inset * 2);
                    bool isSelected = i == selected;
                    if (isSelected)
                    {
                        using (var path = Theme.Rounded(cell, Theme.S(6)))
                        using (var brush = new SolidBrush(Enabled ? Theme.Green : Theme.Line))
                            g.FillPath(brush, path);
                    }
                    Color c = isSelected ? Theme.Navy : (i == hoverIndex && Enabled ? Theme.White : Theme.Muted);
                    using (var brush = new SolidBrush(c))
                        g.DrawString(items[i], Font, brush, cell, f);
                }
            }
            DrawFocus(g, r, radius);
        }
    }

    sealed class UiTabs : UiControl
    {
        readonly string[] items;
        int selected;
        int hoverIndex = -1;

        public event EventHandler Changed;

        public UiTabs(params string[] items)
        {
            this.items = items;
            Font = Theme.Ui(14f, true);
        }

        public int Selected
        {
            get { return selected; }
            set
            {
                if (value == selected) return;
                selected = value;
                Invalidate();
                if (Changed != null) Changed(this, EventArgs.Empty);
            }
        }

        int IndexAt(int x) { return Math.Max(0, Math.Min(items.Length - 1, x * items.Length / Math.Max(1, Width))); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int i = IndexAt(e.X);
            if (i != hoverIndex) { hoverIndex = i; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hoverIndex = -1; base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Selected = IndexAt(e.X); base.OnMouseDown(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left && selected > 0) Selected = selected - 1;
            else if (e.KeyCode == Keys.Right && selected < items.Length - 1) Selected = selected + 1;
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Backdrop);
            float w = (float)Width / items.Length;
            using (var line = new Pen(Theme.Card, Theme.S(1)))
                g.DrawLine(line, 0, Height - Theme.S(1), Width, Height - Theme.S(1));
            using (var f = Theme.Center())
            {
                for (int i = 0; i < items.Length; i++)
                {
                    var cell = new RectangleF(i * w, 0, w, Height - Theme.S(3));
                    Color c = i == selected ? Theme.White : (i == hoverIndex ? Theme.White : Theme.Muted);
                    using (var brush = new SolidBrush(c))
                        g.DrawString(items[i], Font, brush, cell, f);
                    if (i == selected)
                    {
                        using (var brush = new SolidBrush(Theme.Green))
                            g.FillRectangle(brush, i * w + w * 0.2f, Height - Theme.S(3), w * 0.6f, Theme.S(3));
                    }
                }
            }
            DrawFocus(g, new RectangleF(selected * w, 0, w, Height), Theme.S(4));
        }
    }

    sealed class UiToggle : UiControl
    {
        bool isOn;
        public event EventHandler Changed;

        public UiToggle(string text)
        {
            Text = text;
            Font = Theme.Ui(13.5f);
        }

        public bool On
        {
            get { return isOn; }
            set
            {
                if (isOn == value) return;
                isOn = value;
                Invalidate();
                if (Changed != null) Changed(this, EventArgs.Empty);
            }
        }

        protected override void OnClick(EventArgs e) { On = !On; base.OnClick(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Space || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space) On = !On; base.OnKeyDown(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Backdrop);
            float h = Theme.S(22), w = Theme.S(40);
            var track = new RectangleF(Width - w - 1, (Height - h) / 2f, w, h);
            using (var path = Theme.Rounded(track, h / 2f))
            using (var b = new SolidBrush(isOn ? Theme.Green : Theme.Line))
                g.FillPath(b, path);
            float k = h - Theme.S(6);
            float kx = isOn ? track.Right - k - Theme.S(3) : track.X + Theme.S(3);
            using (var b = new SolidBrush(Theme.White))
                g.FillEllipse(b, kx, track.Y + Theme.S(3), k, k);
            using (var b = new SolidBrush(Theme.White))
            using (var f = new StringFormat { LineAlignment = StringAlignment.Center })
                g.DrawString(Text, Font, b, new RectangleF(0, 0, Width - w - Theme.S(8), Height), f);
            DrawFocus(g, track, h / 2f);
        }
    }

    sealed class UiCard : Panel
    {
        public UiCard()
        {
            BackColor = Theme.Card;
            DoubleBuffered = true;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Navy);
            using (var path = Theme.Rounded(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), Theme.S(12)))
            using (var b = new SolidBrush(Theme.Card))
                g.FillPath(b, path);
        }
    }

    /// <summary>A number field. No spin buttons: type a value or use the mouse wheel.</summary>
    sealed class UiNumber : UserControl
    {
        readonly TextBox box;
        readonly string suffix;
        readonly bool allowDecimal;
        double min, max, value;

        public event EventHandler ValueChanged;

        public UiNumber(double min, double max, double initial, string suffix = null, bool allowDecimal = false)
        {
            this.min = min; this.max = max; this.suffix = suffix; this.allowDecimal = allowDecimal;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            box = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.NavyDeep, ForeColor = Theme.White, Font = Theme.Ui(14f) };
            box.KeyPress += OnBoxKeyPress;
            box.Leave += (s, e) => Commit();
            box.GotFocus += (s, e) => { Invalidate(); box.SelectAll(); };
            box.LostFocus += (s, e) => Invalidate();
            box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Return) { Commit(); e.SuppressKeyPress = true; } };
            box.MouseWheel += (s, e) => { Value = value + (e.Delta > 0 ? 1 : -1); };
            Controls.Add(box);
            value = Clamp(initial);
            box.Text = Format(value);
        }

        double Clamp(double v) { return Math.Max(min, Math.Min(max, v)); }
        string Format(double v) { return v.ToString("0.##", CultureInfo.InvariantCulture); }

        void OnBoxKeyPress(object s, KeyPressEventArgs e)
        {
            if (char.IsControl(e.KeyChar) || char.IsDigit(e.KeyChar)) return;
            if (allowDecimal && e.KeyChar == '.' && box.Text.IndexOf('.') < 0) return;
            e.Handled = true;
        }

        void Commit()
        {
            double v;
            if (!double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) v = value;
            Value = v;
            box.Text = Format(value);
        }

        public double Value
        {
            get
            {
                double v;
                if (double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return Clamp(v);
                return value;
            }
            set
            {
                double v = Clamp(value);
                bool changed = v != this.value;
                this.value = v;
                if (box.Text != Format(v)) box.Text = Format(v);
                if (changed && ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        public int IntValue { get { return (int)Math.Round(Value); } set { Value = value; } }

        protected override void OnEnabledChanged(EventArgs e) { box.Enabled = Enabled; Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int pad = Theme.S(10);
            int right = pad;
            if (!string.IsNullOrEmpty(suffix))
            {
                using (var g = CreateGraphics()) right += (int)g.MeasureString(suffix, Theme.Ui(12.5f)).Width;
            }
            box.SetBounds(pad, (Height - box.PreferredHeight) / 2, Width - pad - right, box.PreferredHeight);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Navy);
            var r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            using (var path = Theme.Rounded(r, Theme.S(8)))
            using (var fill = new SolidBrush(Theme.NavyDeep))
            using (var pen = new Pen(box.Focused ? Theme.Green : Theme.Line, Theme.S(1)))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }
            if (!string.IsNullOrEmpty(suffix))
            {
                using (var b = new SolidBrush(Theme.Muted))
                using (var f = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
                    g.DrawString(suffix, Theme.Ui(12.5f), b, new RectangleF(0, 0, Width - Theme.S(9), Height), f);
            }
        }
    }

    /// <summary>A small themed dialog used instead of the system message box.</summary>
    sealed class UiDialog : Form
    {
        public int Result = -1;

        UiDialog(string title, string message, string[] buttons)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Navy;
            ClientSize = new Size(Theme.S(420), Theme.S(100));
            TopMost = true;

            var label = new Label { Text = message, ForeColor = Theme.White, Font = Theme.Ui(14f), BackColor = Color.Transparent, AutoSize = false };
            int textWidth = ClientSize.Width - Theme.S(48);
            int textHeight = TextRenderer.MeasureText(message, label.Font, new Size(textWidth, 0), TextFormatFlags.WordBreak).Height + Theme.S(4);
            label.SetBounds(Theme.S(24), Theme.S(22), textWidth, textHeight);
            Controls.Add(label);

            int y = label.Bottom + Theme.S(20);
            int x = ClientSize.Width - Theme.S(24);
            for (int i = buttons.Length - 1; i >= 0; i--)
            {
                int index = i;
                var b = new UiButton(buttons[i], i == 0 ? ButtonKind.Primary : ButtonKind.Ghost);
                int w = Math.Max(Theme.S(88), TextRenderer.MeasureText(buttons[i], b.Font).Width + Theme.S(32));
                x -= w;
                b.SetBounds(x, y, w, Theme.S(38));
                b.Click += (s, e) => { Result = index; Close(); };
                Controls.Add(b);
                x -= Theme.S(8);
                if (i == 0) ActiveControl = b;
            }
            ClientSize = new Size(ClientSize.Width, y + Theme.S(38) + Theme.S(20));
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkTitleBar(Handle);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        public static int Ask(IWin32Window owner, string title, string message, params string[] buttons)
        {
            using (var d = new UiDialog(title, message, buttons))
            {
                d.ShowDialog(owner);
                return d.Result;
            }
        }
    }

    static class Ui
    {
        public static Label Text(Control parent, string text, int x, int y, int w, int h, float px = 13f, Color? color = null, bool bold = false)
        {
            var l = new Label
            {
                Text = text,
                ForeColor = color ?? Theme.Muted,
                BackColor = Color.Transparent,
                Font = Theme.Ui(px, bold),
                AutoEllipsis = true,
                UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft
            };
            Place(parent, l, x, y, w, h);
            return l;
        }

        public static T Place<T>(Control parent, T c, int x, int y, int w, int h) where T : Control
        {
            c.SetBounds(Theme.S(x), Theme.S(y), Theme.S(w), Theme.S(h));
            parent.Controls.Add(c);
            return c;
        }
    }

    static class KeyNames
    {
        public static string Of(int vk)
        {
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
            if ((vk >= 0x30 && vk <= 0x39) || (vk >= 0x41 && vk <= 0x5A)) return ((char)vk).ToString();
            if (vk >= 0x60 && vk <= 0x69) return "Num " + (vk - 0x60);
            switch (vk)
            {
                case 0x08: return "Backspace";
                case 0x09: return "Tab";
                case 0x0D: return "Enter";
                case 0x13: return "Pause";
                case 0x14: return "Caps Lock";
                case 0x1B: return "Esc";
                case 0x20: return "Space";
                case 0x21: return "Page Up";
                case 0x22: return "Page Down";
                case 0x23: return "End";
                case 0x24: return "Home";
                case 0x25: return "Left";
                case 0x26: return "Up";
                case 0x27: return "Right";
                case 0x28: return "Down";
                case 0x2C: return "Print Screen";
                case 0x2D: return "Insert";
                case 0x2E: return "Delete";
                case 0x91: return "Scroll Lock";
            }
            return "Key " + vk.ToString("X2");
        }

        public static string Of(Hotkey h)
        {
            string s = "";
            if ((h.Mods & 1) != 0) s += "Ctrl+";
            if ((h.Mods & 2) != 0) s += "Shift+";
            if ((h.Mods & 4) != 0) s += "Alt+";
            if ((h.Mods & 8) != 0) s += "Win+";
            return s + Of(h.Vk);
        }
    }

    /// <summary>Simple key=value settings in %AppData%\AutoTask.</summary>
    sealed class Settings
    {
        readonly Dictionary<string, string> map = new Dictionary<string, string>();
        readonly string path;

        public Settings()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AutoTask");
            path = Path.Combine(dir, "settings.ini");
            try
            {
                if (!File.Exists(path)) return;
                foreach (string line in File.ReadAllLines(path))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) map[line.Substring(0, i)] = line.Substring(i + 1);
                }
            }
            catch (IOException) { }
        }

        public string Get(string key, string fallback = "")
        {
            string v;
            return map.TryGetValue(key, out v) ? v : fallback;
        }

        public double Num(string key, double fallback)
        {
            double v;
            return map.ContainsKey(key) && double.TryParse(map[key], NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        public void Set(string key, string value) { map[key] = value; }
        public void Set(string key, double value) { map[key] = value.ToString(CultureInfo.InvariantCulture); }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var lines = new List<string>();
                foreach (var kv in map) lines.Add(kv.Key + "=" + kv.Value);
                File.WriteAllLines(path, lines);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
