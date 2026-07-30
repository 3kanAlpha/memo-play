using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace FlipnotePlayer.Core;

/// <summary>
/// Decoder for Flipnote Studio's PARA/PPM animation format.
/// </summary>
public sealed class PpmFile
{
    public const int Width = 256;
    public const int Height = 192;
    public const int ThumbnailWidth = 64;
    public const int ThumbnailHeight = 48;
    public const int AudioSampleRate = 32768;

    private static readonly double[] FrameRates = { 0.5, 0.5, 1, 2, 4, 6, 12, 20, 30 };
    private static readonly (byte R, byte G, byte B)[] Palette =
    {
        (0xFF, 0xFF, 0xFF),
        (0x0E, 0x0E, 0x0E),
        (0xFF, 0x2A, 0x2A),
        (0x0A, 0x39, 0xFF)
    };
    private static readonly (byte R, byte G, byte B)[] ThumbnailPalette =
    {
        (0xFF, 0xFF, 0xFF),
        (0x52, 0x52, 0x52),
        (0xFF, 0xFF, 0xFF),
        (0x9C, 0x9C, 0x9C),
        (0xFF, 0x48, 0x44),
        (0xC8, 0x51, 0x4F),
        (0xFF, 0xAD, 0xAC),
        (0x00, 0xFF, 0x00),
        (0x48, 0x40, 0xFF),
        (0x51, 0x4F, 0xB8),
        (0xAD, 0xAB, 0xFF),
        (0x00, 0xFF, 0x00),
        (0xB6, 0x57, 0xB7),
        (0x00, 0xFF, 0x00),
        (0x00, 0xFF, 0x00),
        (0x00, 0xFF, 0x00)
    };

    private readonly byte[] _data;
    private readonly uint[] _frameOffsets;
    private readonly TrackInfo[] _tracks;
    private readonly byte[] _soundEffectFlags;
    private readonly bool _layer1Visible;
    private readonly bool _layer2Visible;
    private readonly List<byte[]> _frames;

    public string SourcePath { get; }
    public int FrameCount { get; }
    public ushort Version { get; }
    public uint AnimationDataSize { get; }
    public uint SoundDataSize { get; }
    public int FrameSpeed { get; }
    public int BgmSpeed { get; }
    public double FrameRate { get; }
    public double BgmFrameRate { get; }
    public TimeSpan Duration => TimeSpan.FromSeconds(FrameCount / FrameRate);
    public PpmMetadata Metadata { get; }
    public IReadOnlyList<byte[]> Frames => _frames;
    public short[] MasterAudio { get; }
    public bool HasAudio => _tracks.Any(track => track.Length > 4);

    private PpmFile(string sourcePath, byte[] data)
    {
        SourcePath = sourcePath;
        _data = data;

        EnsureRange(0, 0x06A8, "ファイルがPPMヘッダーより短くなっています。");
        if (Encoding.ASCII.GetString(data, 0, 4) != "PARA")
            throw new InvalidDataException("うごくメモ帳のPPMファイルではありません（PARAヘッダーがありません）。");

        AnimationDataSize = ReadUInt32(0x04);
        SoundDataSize = ReadUInt32(0x08);
        FrameCount = ReadUInt16(0x0C) + 1;
        Version = ReadUInt16(0x0E);

        if (FrameCount is < 1 or > 999)
            throw new InvalidDataException($"フレーム数がPPMの範囲外です: {FrameCount}");

        ushort animationFlags = ReadUInt16(0x06A6);
        _layer1Visible = (animationFlags & 0x10) == 0;
        _layer2Visible = (animationFlags & 0x20) == 0;

        ushort offsetTableSize = ReadUInt16(0x06A0);
        if (offsetTableSize % 4 != 0 || offsetTableSize / 4 != FrameCount)
            throw new InvalidDataException("フレームオフセットテーブルが不正です。");

        int frameDataStart = checked(0x06A8 + offsetTableSize);
        EnsureRange(0x06A8, offsetTableSize, "フレームオフセットテーブルがファイル範囲外です。");
        _frameOffsets = new uint[FrameCount];
        for (int i = 0; i < FrameCount; i++)
        {
            uint relativeOffset = ReadUInt32(0x06A8 + i * 4);
            uint absoluteOffset = checked((uint)frameDataStart + relativeOffset);
            if (absoluteOffset >= data.Length)
                throw new InvalidDataException($"フレーム {i + 1} の位置がファイル範囲外です。");
            _frameOffsets[i] = absoluteOffset;
        }

        int effectFlagsOffset = checked(0x06A0 + (int)AnimationDataSize);
        EnsureRange(effectFlagsOffset, FrameCount, "効果音フラグがファイル範囲外です。");
        _soundEffectFlags = data.AsSpan(effectFlagsOffset, FrameCount).ToArray();

        int soundHeaderOffset = Align4(checked(effectFlagsOffset + FrameCount));
        EnsureRange(soundHeaderOffset, 32, "音声ヘッダーがファイル範囲外です。");
        uint bgmLength = ReadUInt32(soundHeaderOffset);
        uint se1Length = ReadUInt32(soundHeaderOffset + 4);
        uint se2Length = ReadUInt32(soundHeaderOffset + 8);
        uint se3Length = ReadUInt32(soundHeaderOffset + 12);
        FrameSpeed = 8 - data[soundHeaderOffset + 16];
        BgmSpeed = 8 - data[soundHeaderOffset + 17];
        if (FrameSpeed is < 0 or > 8 || BgmSpeed is < 0 or > 8)
            throw new InvalidDataException("PPMに不正な再生速度が記録されています。");
        FrameRate = FrameRates[FrameSpeed];
        BgmFrameRate = FrameRates[BgmSpeed];

        int trackOffset = soundHeaderOffset + 32;
        _tracks = new TrackInfo[4];
        uint[] lengths = { bgmLength, se1Length, se2Length, se3Length };
        for (int i = 0; i < lengths.Length; i++)
        {
            int length = checked((int)lengths[i]);
            EnsureRange(trackOffset, length, $"音声トラック {i + 1} がファイル範囲外です。");
            _tracks[i] = new TrackInfo(trackOffset, length);
            trackOffset = checked(trackOffset + length);
        }

        Metadata = DecodeMetadata(animationFlags);
        _frames = DecodeFrames();
        MasterAudio = DecodeMasterAudio();
    }

    public static PpmFile Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("ファイルのパスが指定されていません。", nameof(path));
        return new PpmFile(Path.GetFullPath(path), File.ReadAllBytes(path));
    }

    /// <summary>
    /// Decodes only the first frame for use in file-browser thumbnails.
    /// Audio and the remaining animation frames are not decoded.
    /// </summary>
    public static byte[] LoadFirstFrameBgra(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("ファイルのパスが指定されていません。", nameof(path));
        return new FirstFrameDecoder(File.ReadAllBytes(path)).Decode();
    }

    /// <summary>
    /// Decodes the embedded 64 x 48 thumbnail.
    /// Animation frames and audio are not decoded.
    /// </summary>
    public static byte[] LoadThumbnailBgra(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("ファイルのパスが指定されていません。", nameof(path));
        return new ThumbnailDecoder(File.ReadAllBytes(path)).Decode();
    }

    /// <summary>
    /// Decodes the embedded thumbnail and reads the metadata used by file-browser cards.
    /// Animation frames and audio are not decoded.
    /// </summary>
    public static PpmPreview LoadPreview(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("ファイルのパスが指定されていません。", nameof(path));
        var decoder = new ThumbnailDecoder(File.ReadAllBytes(path));
        return new PpmPreview(decoder.Decode(), decoder.AuthorName, decoder.LastModified);
    }

    /// <summary>Expands a palette-indexed frame to WPF-compatible BGRA32 pixels.</summary>
    public byte[] GetFrameBgra(int frameIndex)
    {
        if ((uint)frameIndex >= FrameCount)
            throw new ArgumentOutOfRangeException(nameof(frameIndex));

        return ExpandFrameBgra(_frames[frameIndex]);
    }

    private static byte[] ExpandFrameBgra(byte[] indices)
    {
        byte[] pixels = new byte[Width * Height * 4];
        for (int source = 0, destination = 0; source < indices.Length; source++, destination += 4)
        {
            var color = Palette[indices[source]];
            pixels[destination] = color.B;
            pixels[destination + 1] = color.G;
            pixels[destination + 2] = color.R;
            pixels[destination + 3] = 0xFF;
        }
        return pixels;
    }

    private PpmMetadata DecodeMetadata(ushort animationFlags)
    {
        bool isLocked = ReadUInt16(0x10) == 1;
        int thumbnailFrame = ReadUInt16(0x12);
        string rootName = ReadWideString(0x14, 11);
        string parentName = ReadWideString(0x2A, 11);
        string currentName = ReadWideString(0x40, 11);
        string parentId = ReadReversedHex(0x56, 8);
        string currentId = ReadReversedHex(0x5E, 8);
        string parentFilename = ReadFilename(0x66);
        string currentFilename = ReadFilename(0x78);
        string rootId = ReadReversedHex(0x8A, 8);
        uint timestamp = ReadUInt32(0x9A);
        var modified = DateTimeOffset.FromUnixTimeSeconds(946684800L + timestamp);
        bool isSpinoff = currentId != parentId || currentId != rootId;

        return new PpmMetadata(
            isLocked,
            (animationFlags & 0x02) != 0,
            isSpinoff,
            Math.Clamp(thumbnailFrame, 0, FrameCount - 1),
            modified,
            new PpmAuthor(rootName, rootId, null),
            new PpmAuthor(parentName, parentId, parentFilename),
            new PpmAuthor(currentName, currentId, currentFilename));
    }

    private List<byte[]> DecodeFrames()
    {
        var result = new List<byte[]>(FrameCount);
        byte[] previousLayer1 = new byte[Width * Height];
        byte[] previousLayer2 = new byte[Width * Height];

        for (int frameIndex = 0; frameIndex < FrameCount; frameIndex++)
        {
            int cursor = checked((int)_frameOffsets[frameIndex]);
            EnsureRange(cursor, 1, $"フレーム {frameIndex + 1} のヘッダーを読み取れません。");
            byte header = _data[cursor++];
            bool isKeyFrame = (header & 0x80) != 0;
            bool isTranslated = ((header >> 5) & 0x03) != 0;
            int translateX = 0;
            int translateY = 0;
            if (isTranslated)
            {
                EnsureRange(cursor, 2, $"フレーム {frameIndex + 1} の移動量を読み取れません。");
                translateX = unchecked((sbyte)_data[cursor++]);
                translateY = unchecked((sbyte)_data[cursor++]);
            }

            byte[][] lineTypes = { new byte[Height], new byte[Height] };
            for (int layer = 0; layer < 2; layer++)
            {
                EnsureRange(cursor, 48, $"フレーム {frameIndex + 1} のライン情報を読み取れません。");
                for (int packed = 0; packed < 48; packed++)
                {
                    byte value = _data[cursor++];
                    int y = packed * 4;
                    lineTypes[layer][y] = (byte)(value & 0x03);
                    lineTypes[layer][y + 1] = (byte)((value >> 2) & 0x03);
                    lineTypes[layer][y + 2] = (byte)((value >> 4) & 0x03);
                    lineTypes[layer][y + 3] = (byte)((value >> 6) & 0x03);
                }
            }

            byte[] layer1 = new byte[Width * Height];
            byte[] layer2 = new byte[Width * Height];
            byte[][] layers = { layer1, layer2 };
            for (int layer = 0; layer < 2; layer++)
            {
                for (int y = 0; y < Height; y++)
                    DecodeLine(layers[layer], y, lineTypes[layer][y], ref cursor, frameIndex);
            }

            if (!isKeyFrame)
            {
                ApplyFrameDifference(layer1, previousLayer1, translateX, translateY);
                ApplyFrameDifference(layer2, previousLayer2, translateX, translateY);
            }

            previousLayer1 = layer1;
            previousLayer2 = layer2;
            result.Add(RenderFrame(header, layer1, layer2));
        }
        return result;
    }

    private void DecodeLine(byte[] destination, int y, byte lineType, ref int cursor, int frameIndex)
    {
        int lineStart = y * Width;
        switch (lineType)
        {
            case 0:
                return;
            case 1:
            case 2:
                if (lineType == 2)
                    Array.Fill(destination, (byte)1, lineStart, Width);
                EnsureRange(cursor, 4, $"フレーム {frameIndex + 1} の圧縮ラインが途中で終了しています。");
                uint chunkFlags = BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(cursor, 4));
                cursor += 4;
                for (int chunkIndex = 0; chunkIndex < 32; chunkIndex++)
                {
                    if ((chunkFlags & (0x80000000u >> chunkIndex)) == 0)
                        continue;
                    EnsureRange(cursor, 1, $"フレーム {frameIndex + 1} のピクセルデータが途中で終了しています。");
                    byte chunk = _data[cursor++];
                    int chunkStart = lineStart + chunkIndex * 8;
                    for (int bit = 0; bit < 8; bit++)
                        destination[chunkStart + bit] = (byte)((chunk >> bit) & 1);
                }
                return;
            case 3:
                EnsureRange(cursor, 32, $"フレーム {frameIndex + 1} の非圧縮ラインが途中で終了しています。");
                for (int chunkIndex = 0; chunkIndex < 32; chunkIndex++)
                {
                    byte chunk = _data[cursor++];
                    int chunkStart = lineStart + chunkIndex * 8;
                    for (int bit = 0; bit < 8; bit++)
                        destination[chunkStart + bit] = (byte)((chunk >> bit) & 1);
                }
                return;
            default:
                throw new InvalidDataException("未知のPPMライン形式です。");
        }
    }

    private static void ApplyFrameDifference(byte[] current, byte[] previous, int translateX, int translateY)
    {
        if (translateX == 0 && translateY == 0)
        {
            for (int i = 0; i < current.Length; i++)
                current[i] ^= previous[i];
            return;
        }

        int startX = Math.Max(translateX, 0);
        int startY = Math.Max(translateY, 0);
        int endX = Math.Min(Width + translateX, Width);
        int endY = Math.Min(Height + translateY, Height);
        for (int y = startY; y < endY; y++)
        {
            for (int x = startX; x < endX; x++)
            {
                int destination = y * Width + x;
                int source = (y - translateY) * Width + (x - translateX);
                current[destination] ^= previous[source];
            }
        }
    }

    private byte[] RenderFrame(byte header, byte[] layer1, byte[] layer2)
    {
        bool blackPaper = (header & 0x01) == 0;
        byte paper = blackPaper ? (byte)1 : (byte)0;
        byte inversePaper = blackPaper ? (byte)0 : (byte)1;
        byte[] penMap = { inversePaper, inversePaper, 2, 3 };
        byte layer1Color = penMap[(header >> 1) & 0x03];
        byte layer2Color = penMap[(header >> 3) & 0x03];

        byte[] rendered = new byte[Width * Height];
        Array.Fill(rendered, paper);
        for (int i = 0; i < rendered.Length; i++)
        {
            // Layer 2 is underneath layer 1 in the PPM format.
            if (_layer2Visible && layer2[i] != 0)
                rendered[i] = layer2Color;
            if (_layer1Visible && layer1[i] != 0)
                rendered[i] = layer1Color;
        }
        return rendered;
    }

    private short[] DecodeMasterAudio()
    {
        int destinationLength = checked((int)Math.Ceiling(Duration.TotalSeconds * AudioSampleRate));
        short[] master = new short[destinationLength];

        if (_tracks[0].Length > 4)
        {
            short[] bgm = Resample(DecodeAdpcm(_tracks[0]), 8180.0 * FrameRate / BgmFrameRate, AudioSampleRate);
            Mix(master, bgm, 0);
        }

        short[][] effects = new short[3][];
        for (int i = 0; i < effects.Length; i++)
        {
            effects[i] = _tracks[i + 1].Length > 4
                ? Resample(DecodeAdpcm(_tracks[i + 1]), 8180.0, AudioSampleRate)
                : Array.Empty<short>();
        }

        double samplesPerFrame = AudioSampleRate / FrameRate;
        for (int frame = 0; frame < FrameCount; frame++)
        {
            int destinationOffset = (int)Math.Ceiling(frame * samplesPerFrame);
            byte flags = _soundEffectFlags[frame];
            for (int effect = 0; effect < effects.Length; effect++)
            {
                if ((flags & (1 << effect)) != 0 && effects[effect].Length > 0)
                    Mix(master, effects[effect], destinationOffset);
            }
        }
        return master;
    }

    private short[] DecodeAdpcm(TrackInfo track)
    {
        EnsureRange(track.Offset, track.Length, "音声トラックがファイル範囲外です。");
        if (track.Length <= 4)
            return Array.Empty<short>();

        int predictor = ReadInt16(track.Offset);
        int stepIndex = _data[track.Offset + 2];
        stepIndex = Math.Clamp(stepIndex, 0, 88);
        byte[] encoded = _data.AsSpan(track.Offset + 4, track.Length - 4).ToArray();
        short[] decoded = new short[encoded.Length * 2];
        int destination = 0;
        foreach (byte packed in encoded)
        {
            DecodeNibble(packed & 0x0F);
            DecodeNibble(packed >> 4);
        }
        return decoded;

        void DecodeNibble(int nibble)
        {
            int step = Adpcm.StepTable[stepIndex];
            int difference = step >> 3;
            if ((nibble & 1) != 0) difference += step >> 2;
            if ((nibble & 2) != 0) difference += step >> 1;
            if ((nibble & 4) != 0) difference += step;
            if ((nibble & 8) != 0) difference = -difference;
            predictor = Math.Clamp(predictor + difference, short.MinValue, short.MaxValue);
            stepIndex = Math.Clamp(stepIndex + Adpcm.IndexTable[nibble], 0, 88);
            decoded[destination++] = (short)predictor;
        }
    }

    private static short[] Resample(short[] source, double sourceRate, int destinationRate)
    {
        if (source.Length == 0)
            return source;
        int length = checked((int)Math.Ceiling(source.Length * (double)destinationRate / sourceRate));
        short[] result = new short[length];
        for (int i = 0; i < result.Length; i++)
        {
            int sourceIndex = Math.Min((int)(i * sourceRate / destinationRate), source.Length - 1);
            result[i] = source[sourceIndex];
        }
        return result;
    }

    private static void Mix(short[] destination, short[] source, int destinationOffset)
    {
        int count = Math.Min(source.Length, destination.Length - destinationOffset);
        if (count <= 0)
            return;
        for (int i = 0; i < count; i++)
        {
            int mixed = destination[destinationOffset + i] + source[i] / 2;
            destination[destinationOffset + i] = (short)Math.Clamp(mixed, short.MinValue, short.MaxValue);
        }
    }

    private string ReadFilename(int offset)
    {
        string mac = Convert.ToHexString(_data.AsSpan(offset, 3));
        string random = Encoding.ASCII.GetString(_data, offset + 3, 13).TrimEnd('\0');
        ushort edits = ReadUInt16(offset + 16);
        return $"{mac}_{random}_{edits:000}";
    }

    private string ReadWideString(int offset, int characters)
    {
        EnsureRange(offset, characters * 2, "作者名がファイル範囲外です。");
        return Encoding.Unicode.GetString(_data, offset, characters * 2).TrimEnd('\0');
    }

    private string ReadReversedHex(int offset, int length)
    {
        EnsureRange(offset, length, "作者IDがファイル範囲外です。");
        byte[] value = _data.AsSpan(offset, length).ToArray();
        Array.Reverse(value);
        return Convert.ToHexString(value);
    }

    private ushort ReadUInt16(int offset)
    {
        EnsureRange(offset, 2, "16ビット値がファイル範囲外です。");
        return BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(offset, 2));
    }

    private short ReadInt16(int offset)
    {
        EnsureRange(offset, 2, "16ビット値がファイル範囲外です。");
        return BinaryPrimitives.ReadInt16LittleEndian(_data.AsSpan(offset, 2));
    }

    private uint ReadUInt32(int offset)
    {
        EnsureRange(offset, 4, "32ビット値がファイル範囲外です。");
        return BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(offset, 4));
    }

    private void EnsureRange(int offset, int length, string message)
    {
        if (offset < 0 || length < 0 || offset > _data.Length - length)
            throw new InvalidDataException(message);
    }

    private static int Align4(int value) => (value + 3) & ~3;

    private readonly record struct TrackInfo(int Offset, int Length);

    private sealed class ThumbnailDecoder
    {
        private const int ThumbnailOffset = 0xA0;
        private const int ThumbnailDataLength = ThumbnailWidth * ThumbnailHeight / 2;
        private readonly byte[] _data;

        public string AuthorName { get; }
        public DateTimeOffset LastModified { get; }

        public ThumbnailDecoder(byte[] data)
        {
            _data = data;
            EnsureRange(0, 0x06A0, "ファイルがPPMサムネイル領域より短くなっています。");
            if (Encoding.ASCII.GetString(data, 0, 4) != "PARA")
                throw new InvalidDataException("うごくメモ帳のPPMファイルではありません（PARAヘッダーがありません）。");

            AuthorName = ReadWideString(0x40, 11);
            uint timestamp = ReadUInt32(0x9A);
            LastModified = DateTimeOffset.FromUnixTimeSeconds(946684800L + timestamp);
        }

        public byte[] Decode()
        {
            EnsureRange(ThumbnailOffset, ThumbnailDataLength, "PPMサムネイルがファイル範囲外です。");
            byte[] pixels = new byte[ThumbnailWidth * ThumbnailHeight * 4];
            int source = ThumbnailOffset;

            for (int tileY = 0; tileY < ThumbnailHeight; tileY += 8)
            {
                for (int tileX = 0; tileX < ThumbnailWidth; tileX += 8)
                {
                    for (int line = 0; line < 8; line++)
                    {
                        for (int pixel = 0; pixel < 8; pixel += 2)
                        {
                            byte packed = _data[source++];
                            WritePixel(tileX + pixel, tileY + line, packed & 0x0F);
                            WritePixel(tileX + pixel + 1, tileY + line, packed >> 4);
                        }
                    }
                }
            }

            return pixels;

            void WritePixel(int x, int y, int paletteIndex)
            {
                var color = ThumbnailPalette[paletteIndex];
                int destination = (y * ThumbnailWidth + x) * 4;
                pixels[destination] = color.B;
                pixels[destination + 1] = color.G;
                pixels[destination + 2] = color.R;
                pixels[destination + 3] = 0xFF;
            }
        }

        private uint ReadUInt32(int offset)
        {
            EnsureRange(offset, 4, "32ビット値がファイル範囲外です。");
            return BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(offset, 4));
        }

        private string ReadWideString(int offset, int characters)
        {
            EnsureRange(offset, characters * 2, "作者名がファイル範囲外です。");
            return Encoding.Unicode.GetString(_data, offset, characters * 2).TrimEnd('\0');
        }

        private void EnsureRange(int offset, int length, string message)
        {
            if (offset < 0 || length < 0 || offset > _data.Length - length)
                throw new InvalidDataException(message);
        }
    }

    private sealed class FirstFrameDecoder
    {
        private readonly byte[] _data;
        private readonly bool _layer1Visible;
        private readonly bool _layer2Visible;
        private int _cursor;

        public FirstFrameDecoder(byte[] data)
        {
            _data = data;
            EnsureRange(0, 0x06A8, "ファイルがPPMヘッダーより短くなっています。");
            if (Encoding.ASCII.GetString(data, 0, 4) != "PARA")
                throw new InvalidDataException("うごくメモ帳のPPMファイルではありません（PARAヘッダーがありません）。");

            int frameCount = ReadUInt16(0x0C) + 1;
            if (frameCount is < 1 or > 999)
                throw new InvalidDataException($"フレーム数がPPMの範囲外です: {frameCount}");

            ushort animationFlags = ReadUInt16(0x06A6);
            _layer1Visible = (animationFlags & 0x10) == 0;
            _layer2Visible = (animationFlags & 0x20) == 0;

            ushort offsetTableSize = ReadUInt16(0x06A0);
            if (offsetTableSize % 4 != 0 || offsetTableSize / 4 != frameCount)
                throw new InvalidDataException("フレームオフセットテーブルが不正です。");

            EnsureRange(0x06A8, offsetTableSize, "フレームオフセットテーブルがファイル範囲外です。");
            int frameDataStart = checked(0x06A8 + offsetTableSize);
            uint relativeOffset = ReadUInt32(0x06A8);
            uint absoluteOffset = checked((uint)frameDataStart + relativeOffset);
            if (absoluteOffset >= data.Length)
                throw new InvalidDataException("先頭フレームの位置がファイル範囲外です。");
            _cursor = checked((int)absoluteOffset);
        }

        public byte[] Decode()
        {
            EnsureRange(_cursor, 1, "先頭フレームのヘッダーを読み取れません。");
            byte header = _data[_cursor++];
            bool isTranslated = ((header >> 5) & 0x03) != 0;
            if (isTranslated)
            {
                EnsureRange(_cursor, 2, "先頭フレームの移動量を読み取れません。");
                _cursor += 2;
            }

            byte[][] lineTypes = { new byte[Height], new byte[Height] };
            for (int layer = 0; layer < 2; layer++)
            {
                EnsureRange(_cursor, 48, "先頭フレームのライン情報を読み取れません。");
                for (int packed = 0; packed < 48; packed++)
                {
                    byte value = _data[_cursor++];
                    int y = packed * 4;
                    lineTypes[layer][y] = (byte)(value & 0x03);
                    lineTypes[layer][y + 1] = (byte)((value >> 2) & 0x03);
                    lineTypes[layer][y + 2] = (byte)((value >> 4) & 0x03);
                    lineTypes[layer][y + 3] = (byte)((value >> 6) & 0x03);
                }
            }

            byte[] layer1 = new byte[Width * Height];
            byte[] layer2 = new byte[Width * Height];
            byte[][] layers = { layer1, layer2 };
            for (int layer = 0; layer < layers.Length; layer++)
            {
                for (int y = 0; y < Height; y++)
                    DecodeLine(layers[layer], y, lineTypes[layer][y]);
            }

            return ExpandFrameBgra(RenderFrame(header, layer1, layer2));
        }

        private void DecodeLine(byte[] destination, int y, byte lineType)
        {
            int lineStart = y * Width;
            switch (lineType)
            {
                case 0:
                    return;
                case 1:
                case 2:
                    if (lineType == 2)
                        Array.Fill(destination, (byte)1, lineStart, Width);
                    EnsureRange(_cursor, 4, "先頭フレームの圧縮ラインが途中で終了しています。");
                    uint chunkFlags = BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(_cursor, 4));
                    _cursor += 4;
                    for (int chunkIndex = 0; chunkIndex < 32; chunkIndex++)
                    {
                        if ((chunkFlags & (0x80000000u >> chunkIndex)) == 0)
                            continue;
                        EnsureRange(_cursor, 1, "先頭フレームのピクセルデータが途中で終了しています。");
                        byte chunk = _data[_cursor++];
                        int chunkStart = lineStart + chunkIndex * 8;
                        for (int bit = 0; bit < 8; bit++)
                            destination[chunkStart + bit] = (byte)((chunk >> bit) & 1);
                    }
                    return;
                case 3:
                    EnsureRange(_cursor, 32, "先頭フレームの非圧縮ラインが途中で終了しています。");
                    for (int chunkIndex = 0; chunkIndex < 32; chunkIndex++)
                    {
                        byte chunk = _data[_cursor++];
                        int chunkStart = lineStart + chunkIndex * 8;
                        for (int bit = 0; bit < 8; bit++)
                            destination[chunkStart + bit] = (byte)((chunk >> bit) & 1);
                    }
                    return;
                default:
                    throw new InvalidDataException("未知のPPMライン形式です。");
            }
        }

        private byte[] RenderFrame(byte header, byte[] layer1, byte[] layer2)
        {
            bool blackPaper = (header & 0x01) == 0;
            byte paper = blackPaper ? (byte)1 : (byte)0;
            byte inversePaper = blackPaper ? (byte)0 : (byte)1;
            byte[] penMap = { inversePaper, inversePaper, 2, 3 };
            byte layer1Color = penMap[(header >> 1) & 0x03];
            byte layer2Color = penMap[(header >> 3) & 0x03];

            byte[] rendered = new byte[Width * Height];
            Array.Fill(rendered, paper);
            for (int i = 0; i < rendered.Length; i++)
            {
                if (_layer2Visible && layer2[i] != 0)
                    rendered[i] = layer2Color;
                if (_layer1Visible && layer1[i] != 0)
                    rendered[i] = layer1Color;
            }
            return rendered;
        }

        private ushort ReadUInt16(int offset)
        {
            EnsureRange(offset, 2, "16ビット値がファイル範囲外です。");
            return BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(offset, 2));
        }

        private uint ReadUInt32(int offset)
        {
            EnsureRange(offset, 4, "32ビット値がファイル範囲外です。");
            return BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(offset, 4));
        }

        private void EnsureRange(int offset, int length, string message)
        {
            if (offset < 0 || length < 0 || offset > _data.Length - length)
                throw new InvalidDataException(message);
        }
    }

    private static class Adpcm
    {
        public static readonly int[] IndexTable =
        {
            -1, -1, -1, -1, 2, 4, 6, 8,
            -1, -1, -1, -1, 2, 4, 6, 8
        };

        public static readonly int[] StepTable =
        {
            7, 8, 9, 10, 11, 12, 13, 14, 16, 17,
            19, 21, 23, 25, 28, 31, 34, 37, 41, 45,
            50, 55, 60, 66, 73, 80, 88, 97, 107, 118,
            130, 143, 157, 173, 190, 209, 230, 253, 279, 307,
            337, 371, 408, 449, 494, 544, 598, 658, 724, 796,
            876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066,
            2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358,
            5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899,
            15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767
        };
    }
}
