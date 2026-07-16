using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FlipnotePlayer.Core;

namespace FlipnotePlayer.Services;

public static class VideoExporter
{
    public static Task ExportAsync(PpmFile note, string outputPath, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(async () =>
        {
            string? ffmpeg = FindFfmpeg();
            if (ffmpeg is null)
                throw new FileNotFoundException(
                    "MP4の保存にはffmpegが必要です。ffmpeg.exeをアプリと同じフォルダーに置くか、PATHを設定してください。");

            string temporaryDirectory = Path.Combine(Path.GetTempPath(), "FlipnotePlayer", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temporaryDirectory);
            try
            {
                for (int frame = 0; frame < note.FrameCount; frame++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string framePath = Path.Combine(temporaryDirectory, $"frame{frame:0000}.png");
                    WritePng(framePath, note.GetFrameBgra(frame));
                    progress?.Report((frame + 1.0) / note.FrameCount * 0.8);
                }

                string audioPath = Path.Combine(temporaryDirectory, "audio.wav");
                WavWriter.WriteMono16(audioPath, note.MasterAudio, PpmFile.AudioSampleRate);
                progress?.Report(0.85);

                var startInfo = new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                AddArguments(startInfo, note, temporaryDirectory, audioPath, outputPath);

                using var process = new Process { StartInfo = startInfo };
                if (!process.Start())
                    throw new InvalidOperationException("ffmpegを起動できませんでした。");
                Task<string> errorTask = process.StandardError.ReadToEndAsync();
                Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                string error = await errorTask.ConfigureAwait(false);
                await outputTask.ConfigureAwait(false);
                if (process.ExitCode != 0)
                    throw new InvalidOperationException($"ffmpegによるMP4変換に失敗しました。\n{error.Trim()}");

                progress?.Report(1);
            }
            finally
            {
                try
                {
                    Directory.Delete(temporaryDirectory, true);
                }
                catch (IOException)
                {
                    // Temporary files can be cleaned up by Windows if an encoder still has a handle briefly.
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }, cancellationToken);
    }

    private static void AddArguments(ProcessStartInfo startInfo, PpmFile note, string temporaryDirectory,
        string audioPath, string outputPath)
    {
        string inputPattern = Path.Combine(temporaryDirectory, "frame%04d.png");
        string thumbnailPath = Path.Combine(temporaryDirectory, "frame0000.png");
        string frameRate = note.FrameRate.ToString("0.###", CultureInfo.InvariantCulture);
        string[] arguments =
        {
            "-hide_banner", "-loglevel", "error", "-y",
            "-framerate", frameRate, "-i", inputPattern,
            "-i", audioPath,
            "-i", thumbnailPath,
            "-map", "0:v:0", "-map", "1:a:0", "-map", "2:v:0",
            "-filter:v:0", "scale=768:576:flags=neighbor",
            "-c:v:0", "libx264", "-preset:v:0", "medium", "-crf:v:0", "18",
            "-pix_fmt:v:0", "yuv420p",
            "-c:a:0", "aac", "-b:a:0", "128k",
            "-c:v:1", "png",
            "-disposition:v:1", "attached_pic",
            "-metadata:s:v:1", "title=PPM first frame",
            "-metadata:s:v:1", "comment=Cover (front)",
            "-movflags", "+faststart",
            outputPath
        };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);
    }

    private static void WritePng(string path, byte[] bgraPixels)
    {
        BitmapSource bitmap = BitmapSource.Create(PpmFile.Width, PpmFile.Height, 96, 96,
            PixelFormats.Bgra32, null, bgraPixels, PpmFile.Width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        encoder.Save(stream);
    }

    private static string? FindFfmpeg()
    {
        string localPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        if (File.Exists(localPath))
            return localPath;

        string? path = Environment.GetEnvironmentVariable("PATH");
        if (path is null)
            return null;
        foreach (string directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(directory.Trim(), "ffmpeg.exe");
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (ArgumentException)
            {
            }
        }
        return null;
    }
}
