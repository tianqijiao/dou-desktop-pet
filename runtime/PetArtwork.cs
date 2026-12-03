using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace DouDesktopPet
{
    internal sealed class PetArtwork : IDisposable
    {
        internal const int TargetSize = 256;

        internal readonly Size SourceSize;
        internal readonly Bitmap Sprite;
        internal readonly AlphaPixels Alpha;

        private PetArtwork(Size sourceSize, Bitmap sprite, AlphaPixels alpha)
        {
            SourceSize = sourceSize;
            Sprite = sprite;
            Alpha = alpha;
        }

        internal static PetArtwork Load(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var image = Image.FromStream(stream, true, true))
            {
                if (image.RawFormat.Guid != ImageFormat.Png.Guid)
                    throw new InvalidDataException("The pet image must be a PNG.");

                double scale = (double)TargetSize / Math.Max(image.Width, image.Height);
                int width = Math.Max(1, (int)Math.Round(image.Width * scale));
                int height = Math.Max(1, (int)Math.Round(image.Height * scale));
                var sprite = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
                try
                {
                    using (var graphics = Graphics.FromImage(sprite))
                    using (var attributes = new ImageAttributes())
                    {
                        attributes.SetWrapMode(WrapMode.TileFlipXY);
                        graphics.CompositingMode = CompositingMode.SourceCopy;
                        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        graphics.DrawImage(image, new Rectangle(0, 0, width, height),
                            0, 0, image.Width, image.Height, GraphicsUnit.Pixel, attributes);
                    }

                    AlphaPixels alpha = AlphaPixels.Measure(sprite);
                    if (alpha.Partial + alpha.Clear == 0 || alpha.Partial + alpha.Opaque == 0 || alpha.InvalidPremultiply != 0)
                        throw new InvalidDataException("The PNG must contain visible pixels and alpha transparency.");

                    return new PetArtwork(image.Size, sprite, alpha);
                }
                catch
                {
                    sprite.Dispose();
                    throw;
                }
            }
        }

        internal static void DrawSprite(Graphics graphics, Bitmap sprite, Rectangle bounds)
        {
            if (bounds.Size == sprite.Size)
            {
                graphics.DrawImageUnscaled(sprite, bounds.Location);
                return;
            }
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var attributes = new ImageAttributes())
            {
                attributes.SetWrapMode(WrapMode.TileFlipXY);
                graphics.DrawImage(sprite, bounds, 0, 0, sprite.Width, sprite.Height, GraphicsUnit.Pixel, attributes);
            }
        }

        public void Dispose()
        {
            Sprite.Dispose();
        }
    }

    internal struct AlphaPixels
    {
        internal int Clear;
        internal int Partial;
        internal int Opaque;
        internal int InvalidPremultiply;

        internal static AlphaPixels Measure(Bitmap image)
        {
            var pixels = new AlphaPixels();
            BitmapData data = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadOnly,
                PixelFormat.Format32bppPArgb);
            try
            {
                var row = new byte[image.Width * 4];
                for (int y = 0; y < image.Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                    for (int x = 0; x < row.Length; x += 4)
                    {
                        int alpha = row[x + 3];
                        if (alpha == 0)
                            pixels.Clear++;
                        else if (alpha == 255)
                            pixels.Opaque++;
                        else
                            pixels.Partial++;
                        if (row[x] > alpha || row[x + 1] > alpha || row[x + 2] > alpha)
                            pixels.InvalidPremultiply++;
                    }
                }
            }
            finally
            {
                image.UnlockBits(data);
            }
            return pixels;
        }
    }
}
