using System.Security.Cryptography;
using FlipnotePlayer.Core;
using FlipnotePlayer.Services;

string repositoryRoot = Directory.GetCurrentDirectory();
string sampleDirectory = Path.Combine(repositoryRoot, "sample");
if (!Directory.Exists(sampleDirectory))
    throw new DirectoryNotFoundException($"サンプルディレクトリが見つかりません: {sampleDirectory}");

string[] files = Directory.GetFiles(sampleDirectory, "*.ppm");
if (files.Length == 0)
    throw new InvalidOperationException("検証用PPMがありません。");

foreach (string file in files.Order())
{
    var started = DateTime.UtcNow;
    PpmFile note = PpmFile.Load(file);
    Assert(note.FrameCount == note.Frames.Count, "フレーム数が一致しません。");
    Assert(note.FrameCount is >= 1 and <= 999, "フレーム数が範囲外です。");
    Assert(note.FrameRate > 0, "フレームレートが不正です。");
    Assert(note.MasterAudio.Length == (int)Math.Ceiling(note.Duration.TotalSeconds * PpmFile.AudioSampleRate),
        "音声の長さが作品の長さと一致しません。");
    Assert(note.Frames.All(frame => frame.Length == PpmFile.Width * PpmFile.Height), "画像サイズが不正です。");
    Assert(note.Frames.All(frame => frame.All(pixel => pixel <= 3)), "パレット番号が不正です。");
    Assert(note.Metadata.CurrentAuthor.Id.Length == 16, "作者IDが不正です。");

    byte[] firstFrame = note.GetFrameBgra(0);
    PpmPreview preview = PpmFile.LoadPreview(file);
    Assert(preview.FirstFrameBgra.SequenceEqual(firstFrame), "サムネイルと先頭フレームが一致しません。");
    Assert(preview.AuthorName == note.Metadata.CurrentAuthor.Name, "プレビューの作者名が一致しません。");
    Assert(preview.LastModified == note.Metadata.LastModified, "プレビューの更新日時が一致しません。");
    byte[] lastFrame = note.GetFrameBgra(note.FrameCount - 1);
    string firstHash = Convert.ToHexString(SHA256.HashData(firstFrame))[..12];
    string lastHash = Convert.ToHexString(SHA256.HashData(lastFrame))[..12];
    Console.WriteLine($"OK  {Path.GetFileName(file)}");
    Console.WriteLine($"    {note.FrameCount} frames, {note.FrameRate:0.##} fps, {note.Duration.TotalSeconds:0.###} sec, audio={note.HasAudio}");
    Console.WriteLine($"    author={note.Metadata.CurrentAuthor.Name} ({note.Metadata.CurrentAuthor.Id}), frames={firstHash}/{lastHash}, decode={(DateTime.UtcNow - started).TotalMilliseconds:0} ms");

    if (args.Contains("--export", StringComparer.OrdinalIgnoreCase))
    {
        string outputDirectory = Path.Combine(repositoryRoot, "artifacts");
        Directory.CreateDirectory(outputDirectory);
        string output = Path.Combine(outputDirectory, Path.GetFileNameWithoutExtension(file) + ".mp4");
        await VideoExporter.ExportAsync(note, output);
        Assert(File.Exists(output) && new FileInfo(output).Length > 0, "MP4が生成されませんでした。");
        Console.WriteLine($"    MP4={output}");
    }
}

Console.WriteLine($"{files.Length} files passed.");

static void Assert(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}
