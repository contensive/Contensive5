
using System;

namespace Contensive.Processor.Tests.Helpers;

/// <summary>
/// Reads an image file's format, pixel size and alpha channel from its header bytes.
/// Deliberately independent of any image library, so tests that use it keep the same
/// meaning when the library used by ImageController changes.
/// Supports PNG, JPEG, GIF, BMP and WebP (VP8, VP8L, VP8X).
/// </summary>
public sealed class ImageFileInfo {
    /// <summary>png, jpeg, gif, bmp, webp, or unknown</summary>
    public string format { get; private set; } = "unknown";
    public int width { get; private set; }
    public int height { get; private set; }
    /// <summary>True when the header declares an alpha channel (PNG color type 4/6 or a tRNS chunk, WebP alpha flag or VP8L).</summary>
    public bool hasAlpha { get; private set; }
    /// <summary>Number of frames. Counted for GIF; 1 for every other format.</summary>
    public int frameCount { get; private set; } = 1;
    //
    public override string ToString() => $"{format} {width}x{height}{(hasAlpha ? " alpha" : "")}{(frameCount > 1 ? $" frames={frameCount}" : "")}";
    //
    //====================================================================================================
    /// <summary>
    /// Parse the header of an image file. Returns format "unknown" when the bytes are not a supported image.
    /// </summary>
    public static ImageFileInfo read(byte[] bytes) {
        var info = new ImageFileInfo();
        if (bytes == null || bytes.Length < 12) { return info; }
        if (bytes[0] == 0x89 && bytes[1] == 'P' && bytes[2] == 'N' && bytes[3] == 'G') {
            return readPng(bytes, info);
        }
        if (bytes[0] == 0xFF && bytes[1] == 0xD8) {
            return readJpeg(bytes, info);
        }
        if (bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F') {
            info.format = "gif";
            info.width = bytes[6] | (bytes[7] << 8);
            info.height = bytes[8] | (bytes[9] << 8);
            info.frameCount = countGifFrames(bytes);
            return info;
        }
        if (bytes[0] == 'B' && bytes[1] == 'M' && bytes.Length >= 26) {
            info.format = "bmp";
            info.width = Math.Abs(BitConverter.ToInt32(bytes, 18));
            info.height = Math.Abs(BitConverter.ToInt32(bytes, 22));
            return info;
        }
        if (bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' && bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P') {
            return readWebp(bytes, info);
        }
        return info;
    }
    //
    //====================================================================================================
    //
    private static ImageFileInfo readPng(byte[] b, ImageFileInfo info) {
        if (b.Length < 33) { return info; }
        info.format = "png";
        info.width = bigEndian32(b, 16);
        info.height = bigEndian32(b, 20);
        int colorType = b[25];
        info.hasAlpha = colorType == 4 || colorType == 6;
        //
        // -- a tRNS chunk before IDAT also gives transparency
        int pos = 8;
        while (!info.hasAlpha && pos + 8 <= b.Length) {
            int length = bigEndian32(b, pos);
            string type = $"{(char)b[pos + 4]}{(char)b[pos + 5]}{(char)b[pos + 6]}{(char)b[pos + 7]}";
            if (type == "tRNS") { info.hasAlpha = true; }
            if (type == "IDAT" || type == "IEND" || length < 0) { break; }
            pos += 12 + length;
        }
        return info;
    }
    //
    private static ImageFileInfo readJpeg(byte[] b, ImageFileInfo info) {
        int pos = 2;
        while (pos + 9 < b.Length) {
            if (b[pos] != 0xFF) { pos++; continue; }
            int marker = b[pos + 1];
            if (marker == 0xFF) { pos++; continue; }
            int length = (b[pos + 2] << 8) | b[pos + 3];
            bool isStartOfFrame = marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
            if (isStartOfFrame) {
                info.format = "jpeg";
                info.height = (b[pos + 5] << 8) | b[pos + 6];
                info.width = (b[pos + 7] << 8) | b[pos + 8];
                return info;
            }
            pos += 2 + length;
        }
        return info;
    }
    //
    private static ImageFileInfo readWebp(byte[] b, ImageFileInfo info) {
        if (b.Length < 30) { return info; }
        string chunk = $"{(char)b[12]}{(char)b[13]}{(char)b[14]}{(char)b[15]}";
        switch (chunk) {
            case "VP8 ":
                info.format = "webp";
                info.width = (b[26] | (b[27] << 8)) & 0x3FFF;
                info.height = (b[28] | (b[29] << 8)) & 0x3FFF;
                return info;
            case "VP8L":
                info.format = "webp";
                int bits = b[21] | (b[22] << 8) | (b[23] << 16) | (b[24] << 24);
                info.width = (bits & 0x3FFF) + 1;
                info.height = ((bits >> 14) & 0x3FFF) + 1;
                info.hasAlpha = ((bits >> 28) & 1) == 1;
                return info;
            case "VP8X":
                info.format = "webp";
                info.hasAlpha = (b[20] & 0x10) != 0;
                info.width = (b[24] | (b[25] << 8) | (b[26] << 16)) + 1;
                info.height = (b[27] | (b[28] << 8) | (b[29] << 16)) + 1;
                return info;
        }
        return info;
    }
    //
    private static int countGifFrames(byte[] b) {
        int pos = 13;
        if ((b[10] & 0x80) != 0) { pos += 3 * (1 << ((b[10] & 0x07) + 1)); }
        int frames = 0;
        while (pos < b.Length) {
            int blockType = b[pos];
            if (blockType == 0x3B) { break; }
            if (blockType == 0x21) {
                pos += 2;
                pos = skipSubBlocks(b, pos);
            } else if (blockType == 0x2C) {
                frames++;
                if (pos + 10 > b.Length) { break; }
                int flags = b[pos + 9];
                pos += 10;
                if ((flags & 0x80) != 0) { pos += 3 * (1 << ((flags & 0x07) + 1)); }
                pos += 1;
                pos = skipSubBlocks(b, pos);
            } else {
                break;
            }
        }
        return frames;
    }
    //
    private static int skipSubBlocks(byte[] b, int pos) {
        while (pos < b.Length && b[pos] != 0) { pos += b[pos] + 1; }
        return pos + 1;
    }
    //
    private static int bigEndian32(byte[] b, int pos) => (b[pos] << 24) | (b[pos + 1] << 16) | (b[pos + 2] << 8) | b[pos + 3];
}
