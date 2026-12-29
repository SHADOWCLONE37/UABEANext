using AssetsTools.NET.Texture;
using StbImageSharp;

namespace TexturePlugin.Helpers;

public static class TextureImport
{
    public static void Load(TextureFile texture, string path, int requestedMips)
    {
        // Avoid the native ANSI filename API and the native TGA loader. Feed
        // straight RGBA (including alpha) to the encoder, which flips vertically.
        if (Path.GetExtension(path).Equals(".tga", StringComparison.OrdinalIgnoreCase)
            || texture.m_TextureFormat == (int)TextureFormat.ETC2_RGBA8)
        {
            using var input = File.OpenRead(path);
            var info = ImageInfo.FromStream(input) ?? throw new InvalidDataException("无法识别图像头。");
            int bytes = checked(info.Width * info.Height * 4);
            if (bytes <= 0 || bytes > 512 * 1024 * 1024)
                throw new InvalidDataException("图像尺寸无效或解码内存超过 512 MB。");
            input.Position = 0;
            var image = ImageResult.FromStream(input, ColorComponents.RedGreenBlueAlpha);
            if (image.Data.Length != bytes) throw new InvalidDataException("像素数据不完整。");
            Encode(texture, image.Data, image.Width, image.Height, requestedMips);
        }
        else
        {
            texture.EncodeTextureImage(path, mipCount: Math.Clamp(requestedMips, 1, 32));
        }
    }

    public static void Encode(TextureFile texture, byte[] rgba, int width, int height, int requestedMips)
    {
        if (width <= 0 || height <= 0 || checked(width * height * 4) != rgba.Length)
            throw new InvalidDataException("像素缓冲区与图像尺寸不匹配。");
        int levels = Math.Clamp(requestedMips, 1, TextureHelper.GetMaxMipCount(width, height));
        // The shipped Windows LoadTextureFromBuffer consumes BGRA even though
        // its managed parameter is called rgbaData. The native encoder flips Y.
        if (OperatingSystem.IsWindows() && TextureEncoderWrapper.NativeLibrariesSupported()
            && !(texture.m_TextureFormat == (int)TextureFormat.RGBA32 && levels == 1))
        {
            TextureOperations.SwapRBComponentsInplace(rgba);
            texture.EncodeTextureRaw(rgba, width, height, mipCount: levels, quality: 3, useBgra: true);
        }
        else
            texture.EncodeTextureRaw(rgba, width, height, mipCount: levels, quality: 3, useBgra: false);
        if (texture.m_TextureFormat != (int)TextureFormat.ETC2_RGBA8 || texture.m_PlatformBlob is {Length: >0}) return;
        int expected = 0;
        for (int i = 0; i < levels; i++)
        {
            int w = Math.Max(1, width >> i), h = Math.Max(1, height >> i);
            expected = checked(expected + ((w+3)/4) * ((h+3)/4) * 16);
        }
        if (texture.m_MipCount != levels || texture.pictureData.Length != expected)
            throw new InvalidDataException("ETC2_RGBA8 数据长度或层级异常，已取消导入。");
        // Color and EAC alpha occupy separate 8-byte halves of each block.
        // Cuttlefish drops RGB under zero alpha, which destroys packed masks.
        // Re-encode the color half without alpha weighting when needed.
        for (int a = 3; a < rgba.Length; a += 4)
        {
            if (rgba[a] != 0) continue;
            var opaque = (byte[])rgba.Clone();
            for (int i = 3; i < opaque.Length; i += 4) opaque[i] = 255;
            var colors = TextureEncoderWrapper.ConvertImageFlat(opaque, levels, TextureFormat.ETC2_RGBA8, width, height);
            if (colors?.Length != expected) throw new InvalidDataException("贴图颜色通道编码失败。");
            for (int block = 8; block < expected; block += 16)
                Buffer.BlockCopy(colors, block, texture.pictureData, block, 8);
            break;
        }
        // Edge blocks are padded; the texture's visible dimensions are not.
        texture.m_Width = width;
        texture.m_Height = height;
    }
}
