using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

// Image I/O for the Windows PowerShell build (System.Drawing). Compiled together with src/DotMapMaker.cs by build.ps1.
// C# 5 only, like the core.
public class DotMapImagesDrawing : DotMapMaker.IImages
{
    public int[] Load(string path, out int w, out int h)
    {
        using (var b = new Bitmap(path))
        {
            w = b.Width; h = b.Height; var p = new int[w * h];
            var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            for (int y = 0; y < h; y++) Marshal.Copy(d.Scan0 + y * d.Stride, p, y * w, w);
            b.UnlockBits(d);
            return p;
        }
    }

    public void SaveText(string path, string text)
    {
        string dir = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
        System.IO.File.WriteAllText(path, text, new System.Text.UTF8Encoding(false));
    }

    public void Save(string path, int w, int h, int[] argb)
    {
        string dir = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
        using (var b = new Bitmap(w, h, PixelFormat.Format32bppArgb))
        {
            var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            for (int y = 0; y < h; y++) Marshal.Copy(argb, y * w, d.Scan0 + y * d.Stride, w);
            b.UnlockBits(d);
            b.Save(path, ImageFormat.Png);
        }
    }
}
