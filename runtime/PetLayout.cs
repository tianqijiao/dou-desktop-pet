using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace DouDesktopPet
{
    internal sealed class PetLayout
    {
        internal const int MenuRows = 6;
        internal readonly int DisplaySize;
        internal readonly Size WindowSize;
        internal readonly Rectangle Sprite;
        internal readonly int RowHeight;
        internal int MenuFontSize { get { return DisplaySize == 128 ? 12 : 15; } }
        private readonly Rectangle bubble;
        private readonly int tail;
        private static readonly Color Ink = Color.FromArgb(63, 42, 33);
        private static readonly Color SecondaryInk = Color.FromArgb(91, 61, 47);

        internal PetLayout(int displaySize, Size source)
        {
            DisplaySize = displaySize;
            int width = Math.Max(176, displaySize + 24);
            int spriteWidth = Math.Max(1, (int)Math.Round((double)source.Width * displaySize / PetArtwork.TargetSize));
            int spriteHeight = Math.Max(1, (int)Math.Round((double)source.Height * displaySize / PetArtwork.TargetSize));
            bubble = new Rectangle(5, 4, width - 10, 50 + displaySize / 16);
            tail = 5 + displaySize / 64;
            Sprite = new Rectangle((width - spriteWidth) / 2, bubble.Bottom + tail + 3, spriteWidth, spriteHeight);
            RowHeight = 12 + displaySize / 12;
            // Even a wide, short static image needs room for the entire menu.
            WindowSize = new Size(width, Math.Max(Sprite.Bottom + 6, RowHeight * MenuRows + 8));
        }

        internal Point AnchorTo(Point origin, PetLayout next)
        {
            return new Point(origin.X + Sprite.X + Sprite.Width / 2 - next.Sprite.X - next.Sprite.Width / 2,
                origin.Y + Sprite.Bottom - next.Sprite.Bottom);
        }

        internal Point Clamp(Point origin, Rectangle area)
        {
            return new Point(Math.Max(area.Left, Math.Min(origin.X, area.Right - WindowSize.Width)),
                Math.Max(area.Top, Math.Min(origin.Y, area.Bottom - WindowSize.Height)));
        }

        internal Rectangle MenuAt(Point cursor)
        {
            int width = Math.Min(208, WindowSize.Width - 8);
            int height = RowHeight * MenuRows;
            return new Rectangle(Math.Max(4, Math.Min(cursor.X - 8, WindowSize.Width - width - 4)),
                Math.Max(4, Math.Min(cursor.Y - 8, WindowSize.Height - height - 4)), width, height);
        }

        internal void DrawBubble(Graphics graphics, string title, string message)
        {
            DrawCard(graphics, bubble, 10, tail);
            int pad = DisplaySize == 128 ? 5 : 10;
            int heading = 12 + DisplaySize / 32;
            int textSize = 9 + DisplaySize / 40;
            DrawLabel(graphics, title, new Rectangle(bubble.X + pad, bubble.Y + 2, bubble.Width - 2 * pad,
                heading + 4), heading - 1, FontStyle.Bold, Ink, false);
            DrawLabel(graphics, message, new Rectangle(bubble.X + pad, bubble.Y + heading + 5,
                bubble.Width - 2 * pad, bubble.Height - heading - 7), textSize, FontStyle.Regular, SecondaryInk, true);
        }

        internal void DrawMenu(Graphics graphics, Rectangle bounds, int hover, string[] labels, bool motionAvailable)
        {
            DrawCard(graphics, bounds, 7, 0);
            using (var highlight = new SolidBrush(Color.FromArgb(239, 220, 200)))
            using (var divider = new Pen(Color.FromArgb(219, 195, 173)))
            {
                for (int i = 0; i < labels.Length; i++)
                {
                    int y = bounds.Top + i * RowHeight;
                    if (i == hover)
                        graphics.FillRectangle(highlight, bounds.X + 3, y + 2, bounds.Width - 6, RowHeight - 4);
                    if (i > 0)
                        graphics.DrawLine(divider, bounds.X + 7, y, bounds.Right - 7, y);
                    DrawLabel(graphics, labels[i], new Rectangle(bounds.X + 7, y, bounds.Width - 14, RowHeight),
                        MenuFontSize, FontStyle.Regular,
                        motionAvailable || i >= 3 ? Ink : Color.DimGray, false);
                }
            }
        }

        private static void DrawCard(Graphics graphics, Rectangle bounds, int radius, int tailHeight)
        {
            int diameter = 2 * radius;
            using (var shape = new GraphicsPath())
            using (var fill = new SolidBrush(Color.FromArgb(254, 255, 248, 235)))
            using (var stroke = new Pen(Color.FromArgb(100, 67, 52), 1.4f))
            {
                shape.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
                shape.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
                shape.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
                if (tailHeight > 0)
                {
                    int x = bounds.Left + bounds.Width / 2;
                    shape.AddLine(x + tailHeight, bounds.Bottom, x, bounds.Bottom + tailHeight);
                    shape.AddLine(x, bounds.Bottom + tailHeight, x - tailHeight, bounds.Bottom);
                }
                shape.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
                shape.CloseFigure();
                graphics.FillPath(fill, shape);
                graphics.DrawPath(stroke, shape);
            }
        }

        private static void DrawLabel(Graphics graphics, string text, Rectangle bounds, int pixels, FontStyle style,
            Color color, bool wrap)
        {
            using (var font = new Font("Microsoft YaHei UI", pixels, style, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(color))
            using (var format = new StringFormat(wrap ? StringFormatFlags.LineLimit : StringFormatFlags.NoWrap))
            {
                format.LineAlignment = StringAlignment.Center;
                format.Trimming = StringTrimming.EllipsisCharacter;
                graphics.DrawString(text, font, brush, bounds, format);
            }
        }
    }
}
