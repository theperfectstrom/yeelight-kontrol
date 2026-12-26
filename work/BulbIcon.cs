using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

static class BulbIcon
{
    static void Main(string[] args)
    {
        int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
        var images = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++) images[i] = Draw(sizes[i]);
        using (var writer = new BinaryWriter(File.Create(args[0])))
        {
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                writer.Write((byte)(sizes[i] % 256));
                writer.Write((byte)(sizes[i] % 256));
                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write(images[i].Length);
                writer.Write(offset);
                offset += images[i].Length;
            }
            foreach (var image in images) writer.Write(image);
        }
    }

    private static byte[] Draw(int size)
    {
        using (var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        using (var graphics = Graphics.FromImage(bitmap))
        using (var glass = new GraphicsPath())
        using (var body = new LinearGradientBrush(new Point(15, 12), new Point(44, 50),
            Color.FromArgb(255, 236, 148), Color.FromArgb(255, 168, 65)))
        using (var rays = new Pen(Color.FromArgb(255, 210, 100), 3.5f))
        using (var filament = new Pen(Color.FromArgb(118, 64, 33), 2.7f))
        using (var basePen = new Pen(Color.FromArgb(208, 222, 239), 4.5f))
        using (var output = new MemoryStream())
        {
            graphics.Clear(Color.Transparent);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.ScaleTransform(size / 64f, size / 64f);
            rays.StartCap = rays.EndCap = LineCap.Round;
            basePen.StartCap = basePen.EndCap = LineCap.Round;
            filament.StartCap = filament.EndCap = LineCap.Round;
            graphics.DrawLine(rays, 32, 3, 32, 8);
            graphics.DrawLine(rays, 10, 9, 14, 13);
            graphics.DrawLine(rays, 54, 9, 50, 13);
            graphics.DrawLine(rays, 3, 25, 8, 25);
            graphics.DrawLine(rays, 61, 25, 56, 25);
            glass.StartFigure();
            glass.AddBezier(23, 47, 23, 40, 14, 36, 14, 27);
            glass.AddBezier(14, 27, 14, 5, 50, 5, 50, 27);
            glass.AddBezier(50, 27, 50, 36, 41, 40, 41, 47);
            glass.CloseFigure();
            graphics.FillPath(body, glass);
            graphics.DrawLines(filament, new[] { new Point(27, 45), new Point(24, 29), new Point(32, 35),
                new Point(40, 29), new Point(37, 45) });
            graphics.DrawLine(basePen, 24, 52, 40, 52);
            graphics.DrawLine(basePen, 27, 58, 37, 58);
            bitmap.Save(output, ImageFormat.Png);
            return output.ToArray();
        }
    }
}
