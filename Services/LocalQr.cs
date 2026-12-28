using System.IO;
using System.Net;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TodoApp.Services;

// One local URL, byte mode, QR version 2-L. No pairing code or transfer ticket is accepted.
internal static class LocalQr
{
    const int Size = 25;
    internal static BitmapSource Address(string address, int cell = 7)
    {
        if (cell is < 1 or > 20 || !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != "http" ||
            !IPAddress.TryParse(uri.Host, out var ip) || !PhoneBridge.Private(ip) && !ip.Equals(IPAddress.Loopback) ||
            address != $"http://{ip}:{uri.Port}/" || address.Length > 32) throw new InvalidDataException(Loc.Get("Box.Local"));
        var bytes = Codewords(Encoding.ASCII.GetBytes(address));
        var grid = Enumerable.Range(0, 8).Select(i => Matrix(bytes, i)).MinBy(Penalty)!;
        int width = (Size + 8) * cell;
        var pixels = new byte[width * width];
        Array.Fill(pixels, (byte)255);
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
                if (grid[x, y]) for (int r = 0; r < cell; r++) Array.Clear(pixels, ((y + 4) * cell + r) * width + (x + 4) * cell, cell);
        var bmp = BitmapSource.Create(width, width, 96, 96, PixelFormats.Gray8, null, pixels, width);
        bmp.Freeze(); return bmp;
    }

    static int Product(int a, int b)
    {
        int result = 0;
        while (b != 0)
        {
            if ((b & 1) != 0) result ^= a;
            b >>= 1; a <<= 1;
            if (a >= 256) a ^= 0x11d;
        }
        return result;
    }

    static byte[] Codewords(byte[] input)
    {
        var data = new byte[44];
        int bit = 0;
        void Write(int n, int size)
        {
            for (int i = size - 1; i >= 0; i--, bit++) data[bit / 8] |= (byte)(((n >> i) & 1) << (7 - bit % 8));
        }
        Write(4, 4); Write(input.Length, 8);
        foreach (var value in input) Write(value, 8);
        Write(0, 4);
        bool pad = false;
        while (bit < 272) { Write(pad ? 17 : 236, 8); pad = !pad; }
        var poly = new int[11]; poly[0] = 1;
        for (int power = 1, i = 0; i < 10; i++, power = Product(power, 2))
            for (int j = i + 1; j >= 1; j--) poly[j] ^= Product(poly[j - 1], power);
        var buffer = data.ToArray();
        for (int i = 0; i < 34; i++)
            for (int j = 1; j <= 10; j++) buffer[i + j] ^= (byte)Product(buffer[i], poly[j]);
        Array.Copy(buffer, 34, data, 34, 10);
        return data;
    }

    static bool[,] Matrix(byte[] data, int mask)
    {
        var cells = new bool[Size, Size]; var fixedCell = new bool[Size, Size];
        void Put(int x, int y, bool ink)
        {
            if (x < 0 || x >= Size || y < 0 || y >= Size) return;
            cells[x, y] = ink; fixedCell[x, y] = true;
        }
        void Marker(int x, int y, int size)
        {
            for (int dy = -size; dy <= size; dy++) for (int dx = -size; dx <= size; dx++)
            {
                int distance = Math.Max(Math.Abs(dx), Math.Abs(dy));
                Put(x + dx, y + dy, size == 4 ? distance is 0 or 1 or 3 : distance != 1);
            }
        }
        Marker(3, 3, 4); Marker(21, 3, 4); Marker(3, 21, 4); Marker(18, 18, 2);
        for (int i = 8; i <= 16; i++) { Put(i, 6, i % 2 == 0); Put(6, i, i % 2 == 0); }
        int[] codes = [0x77c4, 0x72f3, 0x7daa, 0x789d, 0x662f, 0x6318, 0x6c41, 0x6976];
        bool F(int i) => (codes[mask] & (1 << i)) != 0;
        for (int i = 0; i < 8; i++)
        {
            Put(8, i < 6 ? i : i + 1, F(i)); Put(Size - 1 - i, 8, F(i));
        }
        for (int i = 8; i < 15; i++)
        {
            Put(i == 8 ? 7 : 14 - i, 8, F(i)); Put(8, Size + i - 15, F(i));
        }
        Put(8, Size - 8, true);
        bool Mask(int x, int y) => mask switch
        {
            0 => (x + y) % 2 == 0,
            1 => y % 2 == 0,
            2 => x % 3 == 0,
            3 => (x + y) % 3 == 0,
            4 => (y / 2 + x / 3) % 2 == 0,
            5 => x * y % 2 + x * y % 3 == 0,
            6 => (x * y % 2 + x * y % 3) % 2 == 0,
            _ => ((x + y) % 2 + x * y % 3) % 2 == 0
        };
        int bit = 0; bool up = true;
        for (int col = Size - 1; col > 0; col -= 2)
        {
            if (col == 6) col--;
            for (int pos = 0; pos < Size; pos++)
            {
                int y = up ? Size - 1 - pos : pos;
                for (int x = col; x >= col - 1; x--)
                {
                    if (fixedCell[x, y]) continue;
                    bool value = bit < 352 && (data[bit / 8] & (128 >> (bit % 8))) != 0;
                    cells[x, y] = value ^ Mask(x, y); bit++;
                }
            }
            up = !up;
        }
        if (bit != 359) throw new InvalidOperationException();
        return cells;
    }

    static int Penalty(bool[,] cells)
    {
        int total = 0, dark = 0;
        for (int r = 0; r < Size; r++)
        {
            for (int c = 0; c < Size; c++)
            {
                var a = cells[c, r]; if (a) dark++;
                if (c > 0 && r > 0 && cells[c - 1, r] == a && cells[c, r - 1] == a && cells[c - 1, r - 1] == a) total += 3;
            }
            for (int transpose = 0; transpose < 2; transpose++)
            {
                int length = 0, pattern = 0;
                for (int i = 0; i < Size; i++)
                {
                    bool bit = transpose == 0 ? cells[r, i] : cells[i, r];
                    length = (pattern & 1) == (bit ? 1 : 0) ? length + 1 : 1;
                    if (length >= 5) total += length == 5 ? 3 : 1;
                    pattern = ((pattern << 1) | (bit ? 1 : 0)) & 2047;
                    if (i >= 10 && pattern is 0x05d or 0x5d0) total += 40;
                }
            }
        }
        return total + 10 * (Math.Abs(100 * dark / (Size * Size) - 50) / 5);
    }
}
