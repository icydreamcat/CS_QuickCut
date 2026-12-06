using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CS_QuickCut;

/// <summary>
/// 最小的 TGA 解码器：支持 HLAE afxClassic 输出的 24/32-bit 未压缩或 RLE 真彩色。
/// WPF 本身不支持 TGA，所以这里手动转成 Bgra32。
/// </summary>
public static class TgaDecoder
{
    public static BitmapSource Load(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        if (data.Length < 18) throw new InvalidDataException("TGA 文件过短");

        int idLength = data[0];
        int colorMapType = data[1];
        int imageType = data[2];
        int width = data[12] | (data[13] << 8);
        int height = data[14] | (data[15] << 8);
        int bpp = data[16];
        int descriptor = data[17];

        if (colorMapType != 0 || width <= 0 || height <= 0)
            throw new InvalidDataException("不支持的 TGA（调色板/尺寸异常）");
        if (imageType != 2 && imageType != 10)
            throw new InvalidDataException($"不支持的 TGA 类型 {imageType}");
        if (bpp != 24 && bpp != 32)
            throw new InvalidDataException($"不支持的 TGA 位深 {bpp}");

        int bytesPerPixel = bpp / 8;
        int pixelCount = width * height;
        byte[] bgra = new byte[pixelCount * 4];

        int offset = 18 + idLength;
        bool topOrigin = (descriptor & 0x20) != 0;

        if (imageType == 2)
        {
            int needed = pixelCount * bytesPerPixel;
            if (offset + needed > data.Length) throw new InvalidDataException("TGA 数据不完整");

            for (int i = 0; i < pixelCount; i++)
            {
                int src = offset + i * bytesPerPixel;
                int dst = i * 4;
                bgra[dst + 0] = data[src + 0];
                bgra[dst + 1] = data[src + 1];
                bgra[dst + 2] = data[src + 2];
                bgra[dst + 3] = bytesPerPixel == 4 ? data[src + 3] : (byte)255;
            }
        }
        else
        {
            int i = 0;
            while (i < pixelCount)
            {
                if (offset >= data.Length) throw new InvalidDataException("TGA RLE 数据不完整");
                byte header = data[offset++];
                int count = (header & 0x7F) + 1;
                bool rle = (header & 0x80) != 0;

                if (rle)
                {
                    if (offset + bytesPerPixel > data.Length) throw new InvalidDataException("TGA RLE 数据不完整");
                    byte b = data[offset + 0];
                    byte g = data[offset + 1];
                    byte r = data[offset + 2];
                    byte a = bytesPerPixel == 4 ? data[offset + 3] : (byte)255;
                    offset += bytesPerPixel;

                    for (int n = 0; n < count && i < pixelCount; n++, i++)
                    {
                        int dst = i * 4;
                        bgra[dst + 0] = b;
                        bgra[dst + 1] = g;
                        bgra[dst + 2] = r;
                        bgra[dst + 3] = a;
                    }
                }
                else
                {
                    for (int n = 0; n < count && i < pixelCount; n++, i++)
                    {
                        if (offset + bytesPerPixel > data.Length) throw new InvalidDataException("TGA RLE 数据不完整");
                        int dst = i * 4;
                        bgra[dst + 0] = data[offset + 0];
                        bgra[dst + 1] = data[offset + 1];
                        bgra[dst + 2] = data[offset + 2];
                        bgra[dst + 3] = bytesPerPixel == 4 ? data[offset + 3] : (byte)255;
                        offset += bytesPerPixel;
                    }
                }
            }
        }

        if (!topOrigin)
        {
            var flipped = new byte[bgra.Length];
            int stride = width * 4;
            for (int y = 0; y < height; y++)
                Buffer.BlockCopy(bgra, y * stride, flipped, (height - 1 - y) * stride, stride);
            bgra = flipped;
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, width * 4);
        bitmap.Freeze();
        return bitmap;
    }
}
