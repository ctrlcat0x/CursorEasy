using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace CursorEasy;

/// <summary>Uses the same Windows renderer that draws the original CUR and ANI files.</summary>
internal sealed class NativePreview : IDisposable
{
    public const int Size = 72;
    private readonly byte[] _black = new byte[Size * Size * 4];
    private readonly byte[] _white = new byte[Size * Size * 4];
    private readonly nint _dc = CreateCompatibleDC(0);
    private readonly nint _dib;
    private readonly nint _pixels;
    private readonly nint _previousBitmap;
    private nint _cursor;

    public NativePreview()
    {
        var info = new BitmapHeader
        {
            HeaderSize = 40, Width = Size, Height = -Size, Planes = 1, BitsPerPixel = 32
        };
        _dib = CreateDIBSection(_dc, ref info, 0, out _pixels, 0, 0);
        if (_dc == 0 || _dib == 0)
        {
            Dispose();
            throw new Win32Exception("Could not create the cursor preview surface.");
        }
        _previousBitmap = SelectObject(_dc, _dib);
    }

    public void Load(string path)
    {
        if (_cursor != 0)
            DestroyCursor(_cursor);
        _cursor = LoadCursorFromFile(path);
        if (_cursor == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Windows could not read {Path.GetFileName(path)}.");
    }

    public void ReadFrame(int step, byte[] destination)
    {
        // Drawing against two backgrounds reconstructs premultiplied alpha, including legacy AND masks.
        Array.Clear(_black);
        Array.Fill(_white, (byte)255);
        Draw(step, _black);
        Draw(step, _white);
        for (int i = 0; i < destination.Length; i += 4)
        {
            destination[i] = _black[i];
            destination[i + 1] = _black[i + 1];
            destination[i + 2] = _black[i + 2];
            int difference = Math.Clamp(_white[i] - _black[i], 0, 255);
            destination[i + 3] = (byte)(255 - difference);
        }
    }

    private void Draw(int step, byte[] background)
    {
        Marshal.Copy(background, 0, _pixels, background.Length);
        if (!DrawIconEx(_dc, 0, 0, _cursor, Size, Size, (uint)step, 0, 3))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not draw the cursor preview.");
        GdiFlush();
        Marshal.Copy(_pixels, background, 0, background.Length);
    }

    public static int[] ReadFrameDurations(CursorAsset asset)
    {
        if (!asset.Name.EndsWith(".ani", StringComparison.OrdinalIgnoreCase))
            return [1000];

        using var stream = Catalog.Open(asset.Resource);
        using var reader = new BinaryReader(stream);
        if (Encoding.ASCII.GetString(reader.ReadBytes(4)) != "RIFF")
            return [1000];

        reader.ReadUInt32();
        if (Encoding.ASCII.GetString(reader.ReadBytes(4)) != "ACON")
            return [1000];

        uint defaultRate = 6;
        int steps = 1;
        uint[] rates = [];
        while (stream.Position + 8 <= stream.Length)
        {
            string chunk = Encoding.ASCII.GetString(reader.ReadBytes(4));
            uint length = reader.ReadUInt32();
            long end = stream.Position + length;
            if (end > stream.Length)
                break;
            if (chunk == "anih" && length >= 36)
            {
                stream.Position += 8;
                steps = (int)Math.Clamp(reader.ReadUInt32(), 1u, 4096u);
                stream.Position += 16;
                defaultRate = reader.ReadUInt32();
            }
            if (chunk == "rate" && length / 4 <= 4096)
                rates = Enumerable.Range(0, (int)(length / 4)).Select(_ => reader.ReadUInt32()).ToArray();
            stream.Position = end + (length & 1);
        }

        return Enumerable.Range(0, steps)
            .Select(i => (int)(Math.Clamp(i < rates.Length && rates[i] > 0 ? rates[i] : defaultRate, 1u, 3600u) * 1000 / 60))
            .ToArray();
    }

    public void Dispose()
    {
        if (_cursor != 0)
            DestroyCursor(_cursor);
        if (_previousBitmap != 0)
            SelectObject(_dc, _previousBitmap);
        if (_dib != 0)
            DeleteObject(_dib);
        if (_dc != 0)
            DeleteDC(_dc);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public uint HeaderSize;
        public int Width, Height;
        public ushort Planes, BitsPerPixel;
        public uint Compression, ImageSize;
        public int XPixelsPerMeter, YPixelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint LoadCursorFromFile(string fileName);
    [DllImport("user32.dll")]
    private static extern bool DestroyCursor(nint cursor);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);
    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint dc, ref BitmapHeader info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")]
    private static extern bool GdiFlush();
}
