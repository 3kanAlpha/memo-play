using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FlipnotePlayer.Core;
using FlipnotePlayer.Services;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using DataFormats = System.Windows.DataFormats;
using DragEventArgs = System.Windows.DragEventArgs;
using DragDropEffects = System.Windows.DragDropEffects;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;

namespace FlipnotePlayer;

public partial class MainWindow : Window
{
    private readonly MediaPlayer _mediaPlayer = new();
    private readonly DispatcherTimer _playbackTimer;
    private readonly ObservableCollection<PpmBrowserItem> _browserItems = new();
    private CancellationTokenSource? _browserLoadCancellation;
    private PpmFile? _note;
    private string? _audioTemporaryPath;
    private string? _browserFolderPath;
    private bool _isPlaying;
    private bool _mediaReady;
    private bool _suppressPositionChange;
    private bool _isBusy;
    private int _currentFrame = -1;

    public MainWindow()
    {
        InitializeComponent();
        WindowTheme.UseDarkTitleBar(this);
        BrowserList.ItemsSource = _browserItems;

        _mediaPlayer.ScrubbingEnabled = true;
        _mediaPlayer.Volume = VolumeSlider.Value;
        VolumeSlider.ValueChanged += VolumeSlider_ValueChanged;
        _mediaPlayer.MediaOpened += MediaPlayer_MediaOpened;
        _mediaPlayer.MediaEnded += MediaPlayer_MediaEnded;
        _mediaPlayer.MediaFailed += MediaPlayer_MediaFailed;
        _playbackTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(15)
        };
        _playbackTimer.Tick += PlaybackTimer_Tick;
        _playbackTimer.Start();

        ContentRendered += async (_, _) =>
        {
            string[] arguments = Environment.GetCommandLineArgs();
            if (arguments.Length > 1 && File.Exists(arguments[1]))
                await LoadPpmAsync(arguments[1]);
        };
    }

    private async Task LoadPpmAsync(string path)
    {
        if (_isBusy)
            return;
        if (!string.Equals(Path.GetExtension(path), ".ppm", StringComparison.OrdinalIgnoreCase))
        {
            ShowError("拡張子が .ppm のファイルを選択してください。");
            return;
        }

        SetBusy(true, "PPMを読み込んでいます…", indeterminate: true);
        StopPlayback();
        _mediaPlayer.Close();
        _mediaReady = false;
        DeleteTemporaryAudio();
        _note = null;
        _currentFrame = -1;
        EmptyHint.Visibility = Visibility.Visible;
        FrameImage.Source = null;

        try
        {
            (PpmFile note, string audioPath) = await Task.Run(() =>
            {
                PpmFile loaded = PpmFile.Load(path);
                string directory = Path.Combine(Path.GetTempPath(), "FlipnotePlayer");
                Directory.CreateDirectory(directory);
                string wavPath = Path.Combine(directory, $"playback-{Guid.NewGuid():N}.wav");
                WavWriter.WriteMono16(wavPath, loaded.MasterAudio, PpmFile.AudioSampleRate);
                return (loaded, wavPath);
            });

            _note = note;
            _audioTemporaryPath = audioPath;
            PopulateMetadata(note);
            PositionSlider.Maximum = note.Duration.TotalSeconds;
            PositionSlider.SmallChange = 1.0 / note.FrameRate;
            PositionSlider.LargeChange = Math.Max(1, 5.0 / note.FrameRate);
            DurationText.Text = FormatTime(note.Duration.TotalSeconds);
            SetPosition(0, updateMedia: false);
            EmptyHint.Visibility = Visibility.Collapsed;

            _mediaPlayer.Open(new Uri(audioPath, UriKind.Absolute));
            Title = $"{Path.GetFileName(path)} — MemoPlay";
            SetControlsEnabled(true);
            StatusText.Text = $"読み込み完了 — {note.FrameCount}フレーム / {note.FrameRate:0.##} fps";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
                                          or OverflowException or ArgumentException)
        {
            ResetUi();
            ShowError($"PPMファイルを開けませんでした。\n\n{exception.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void PopulateMetadata(PpmFile note)
    {
        PpmMetadata metadata = note.Metadata;
        var file = new FileInfo(note.SourcePath);
        FileNameText.Text = file.Name;
        FrameCountText.Text = $"{note.FrameCount:N0} 枚  /  {note.FrameRate:0.##} fps";
        LengthText.Text = FormatTime(note.Duration.TotalSeconds);
        CurrentAuthorText.Text = EmptyFallback(metadata.CurrentAuthor.Name);
        CurrentAuthorIdText.Text = metadata.CurrentAuthor.Id;
        RootAuthorText.Text = EmptyFallback(metadata.RootAuthor.Name);
        RootAuthorIdText.Text = metadata.RootAuthor.Id;
        ParentAuthorText.Text = $"{EmptyFallback(metadata.ParentAuthor.Name)}  ({metadata.ParentAuthor.Id})";
        FlipnoteIdText.Text = metadata.CurrentAuthor.Filename ?? "—";
        ModifiedText.Text = metadata.LastModified.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.CurrentCulture);

        var attributes = new List<string>
        {
            metadata.IsLooped ? "ループ再生" : "ループなし",
            metadata.IsLocked ? "ロック済み" : "ロックなし",
            metadata.IsSpinoff ? "二次創作" : "オリジナル",
            note.HasAudio ? "音声あり" : "音声なし"
        };
        AttributesText.Text = string.Join("  •  ", attributes);
        TechnicalText.Text = $"{FormatFileSize(file.Length)}  /  PPM v0x{note.Version:X2}";
    }

    private void SetControlsEnabled(bool enabled)
    {
        PlayButton.IsEnabled = enabled;
        PreviousButton.IsEnabled = enabled;
        NextButton.IsEnabled = enabled;
        PositionSlider.IsEnabled = enabled;
        ExportButton.IsEnabled = enabled;
    }

    private void SetBusy(bool busy, string? status = null, bool indeterminate = false)
    {
        _isBusy = busy;
        FolderButton.IsEnabled = !busy;
        OpenButton.IsEnabled = !busy;
        ExportButton.IsEnabled = !busy && _note is not null;
        OperationProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        OperationProgress.IsIndeterminate = busy && indeterminate;
        if (!busy)
        {
            OperationProgress.IsIndeterminate = false;
            OperationProgress.Value = 0;
        }
        if (status is not null)
            StatusText.Text = status;
    }

    private void ResetUi()
    {
        _note = null;
        _currentFrame = -1;
        SetControlsEnabled(false);
        FrameImage.Source = null;
        EmptyHint.Visibility = Visibility.Visible;
        FileNameText.Text = "PPMを開くと情報が表示されます";
        FrameCountText.Text = "—";
        LengthText.Text = "—";
        StatusText.Text = "PPMファイルを開いてください";
        Title = "MemoPlay";
    }

    private void TogglePlayback()
    {
        if (_note is null || _isBusy)
            return;
        if (_isPlaying)
        {
            PausePlayback();
            return;
        }

        if (PositionSlider.Value >= _note.Duration.TotalSeconds - 0.001)
            SetPosition(0, updateMedia: true);
        _isPlaying = true;
        SetPlaybackIcon(isPlaying: true);
        if (_mediaReady)
            _mediaPlayer.Play();
        StatusText.Text = "再生中";
    }

    private void PausePlayback()
    {
        if (!_isPlaying)
            return;
        _isPlaying = false;
        _mediaPlayer.Pause();
        SetPlaybackIcon(isPlaying: false);
        StatusText.Text = "一時停止";
    }

    private void StopPlayback()
    {
        _isPlaying = false;
        _mediaPlayer.Stop();
        SetPlaybackIcon(isPlaying: false);
    }

    private void SetPlaybackIcon(bool isPlaying)
    {
        PlayIcon.Visibility = isPlaying ? Visibility.Collapsed : Visibility.Visible;
        PauseIcon.Visibility = isPlaying ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PlaybackTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isPlaying || !_mediaReady || _note is null)
            return;
        double seconds = Math.Clamp(_mediaPlayer.Position.TotalSeconds, 0, _note.Duration.TotalSeconds);
        UpdatePositionUi(seconds);
    }

    private void SetPosition(double seconds, bool updateMedia)
    {
        if (_note is null)
            return;
        seconds = Math.Clamp(seconds, 0, _note.Duration.TotalSeconds);
        if (updateMedia && _mediaReady)
            _mediaPlayer.Position = TimeSpan.FromSeconds(seconds);
        UpdatePositionUi(seconds);
    }

    private void UpdatePositionUi(double seconds)
    {
        if (_note is null)
            return;
        int frame = Math.Min((int)Math.Floor(seconds * _note.FrameRate), _note.FrameCount - 1);
        ShowFrame(frame);
        _suppressPositionChange = true;
        PositionSlider.Value = seconds;
        _suppressPositionChange = false;
        CurrentTimeText.Text = FormatTime(seconds);
    }

    private void ShowFrame(int frameIndex)
    {
        if (_note is null || frameIndex == _currentFrame)
            return;
        FrameImage.Source = CreateFrameBitmap(_note.GetFrameBgra(frameIndex));
        _currentFrame = frameIndex;
        FrameCounterText.Text = $"{frameIndex + 1:N0} / {_note.FrameCount:N0}";
    }

    private static BitmapSource CreateFrameBitmap(byte[] pixels)
        => CreateBitmap(pixels, PpmFile.Width, PpmFile.Height);

    private static BitmapSource CreateBitmap(byte[] pixels, int width, int height)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96,
            PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private void StepFrame(int direction)
    {
        if (_note is null)
            return;
        PausePlayback();
        int frame = Math.Clamp(_currentFrame + direction, 0, _note.FrameCount - 1);
        SetPosition(frame / _note.FrameRate, updateMedia: true);
    }

    private void MediaPlayer_MediaOpened(object? sender, EventArgs e)
    {
        _mediaReady = true;
        if (_isPlaying)
            _mediaPlayer.Play();
    }

    private void MediaPlayer_MediaEnded(object? sender, EventArgs e)
    {
        if (_note is null)
            return;
        if (_note.Metadata.IsLooped && _isPlaying)
        {
            _mediaPlayer.Position = TimeSpan.Zero;
            _mediaPlayer.Play();
            UpdatePositionUi(0);
        }
        else
        {
            _isPlaying = false;
            SetPlaybackIcon(isPlaying: false);
            UpdatePositionUi(_note.Duration.TotalSeconds);
            StatusText.Text = "再生終了";
        }
    }

    private void MediaPlayer_MediaFailed(object? sender, ExceptionEventArgs e)
    {
        _mediaReady = false;
        StopPlayback();
        StatusText.Text = "音声再生を開始できませんでした";
        ShowError($"音声を再生できませんでした。\n\n{e.ErrorException.Message}");
    }

    private async Task ChooseAndBrowseFolderAsync()
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "PPMファイルが入っているフォルダーを選択",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
            AutoUpgradeEnabled = true
        };
        if (_browserFolderPath is not null && Directory.Exists(_browserFolderPath))
            dialog.SelectedPath = _browserFolderPath;

        var owner = new WindowsFormsWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        if (dialog.ShowDialog(owner) == System.Windows.Forms.DialogResult.OK)
            await BrowseFolderAsync(dialog.SelectedPath);
    }

    private async Task BrowseFolderAsync(string folderPath)
    {
        _browserLoadCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _browserLoadCancellation = cancellation;
        CancellationToken cancellationToken = cancellation.Token;

        string fullPath = Path.GetFullPath(folderPath);
        PausePlayback();
        _browserFolderPath = fullPath;
        BrowserOverlay.Visibility = Visibility.Visible;
        BrowserFolderText.Text = fullPath;
        BrowserEmptyHint.Visibility = Visibility.Collapsed;
        BrowserRefreshButton.IsEnabled = false;
        BrowserProgress.Visibility = Visibility.Visible;
        BrowserProgress.IsIndeterminate = true;
        BrowserSummaryText.Text = "PPMファイルを探しています…";
        _browserItems.Clear();

        try
        {
            string[] files = await Task.Run(() =>
                Directory.EnumerateFiles(fullPath, "*", SearchOption.TopDirectoryOnly)
                    .Where(path => string.Equals(Path.GetExtension(path), ".ppm", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(path => Path.GetFileName(path), StringComparer.CurrentCultureIgnoreCase)
                    .ToArray(), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            if (files.Length == 0)
            {
                BrowserProgress.Visibility = Visibility.Collapsed;
                BrowserEmptyTitle.Text = "PPMファイルがありません";
                BrowserEmptyDescription.Text = "選択したフォルダー直下に .ppm ファイルが見つかりませんでした";
                BrowserEmptyHint.Visibility = Visibility.Visible;
                BrowserSummaryText.Text = "0 件";
                return;
            }

            foreach (string path in files)
                _browserItems.Add(PpmBrowserItem.Loading(path));

            BrowserProgress.IsIndeterminate = false;
            BrowserProgress.Minimum = 0;
            BrowserProgress.Maximum = files.Length;
            BrowserProgress.Value = 0;

            int availableCount = 0;
            int failedCount = 0;
            for (int index = 0; index < files.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PpmBrowserItem item = await Task.Run(() => CreateBrowserItem(files[index]), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                _browserItems[index] = item;
                if (item.IsAvailable)
                    availableCount++;
                else
                    failedCount++;
                BrowserProgress.Value = index + 1;
                BrowserSummaryText.Text = $"{index + 1:N0} / {files.Length:N0} 件のサムネイルを読み込み中…";
            }

            BrowserProgress.Visibility = Visibility.Collapsed;
            BrowserSummaryText.Text = failedCount == 0
                ? $"{availableCount:N0} 件 — サムネイルをダブルクリックすると再生します"
                : $"{availableCount:N0} 件を表示（読み込み失敗 {failedCount:N0} 件）";

            PpmBrowserItem? currentItem = _note is null
                ? null
                : _browserItems.FirstOrDefault(item =>
                    string.Equals(item.FullPath, _note.SourcePath, StringComparison.OrdinalIgnoreCase));
            if (currentItem is not null)
            {
                BrowserList.SelectedItem = currentItem;
                BrowserList.ScrollIntoView(currentItem);
            }
            BrowserList.Focus();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                          or ArgumentException or NotSupportedException)
        {
            if (!ReferenceEquals(_browserLoadCancellation, cancellation))
                return;
            BrowserProgress.Visibility = Visibility.Collapsed;
            BrowserEmptyTitle.Text = "フォルダーを読み込めません";
            BrowserEmptyDescription.Text = exception.Message;
            BrowserEmptyHint.Visibility = Visibility.Visible;
            BrowserSummaryText.Text = "読み込みに失敗しました";
        }
        finally
        {
            cancellation.Dispose();
            if (ReferenceEquals(_browserLoadCancellation, cancellation))
            {
                _browserLoadCancellation = null;
                BrowserRefreshButton.IsEnabled = Directory.Exists(_browserFolderPath);
            }
        }
    }

    private static PpmBrowserItem CreateBrowserItem(string path)
    {
        var file = new FileInfo(path);
        try
        {
            PpmPreview preview = PpmFile.LoadPreview(path);
            BitmapSource thumbnail = CreateBitmap(
                preview.ThumbnailBgra,
                PpmFile.ThumbnailWidth,
                PpmFile.ThumbnailHeight);
            string authorName = EmptyFallback(preview.AuthorName);
            string modified = preview.LastModified.ToLocalTime()
                .ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.CurrentCulture);
            return new PpmBrowserItem(
                file.Name,
                file.FullName,
                thumbnail,
                $"作者：{authorName}\n更新日時：{modified}",
                $"{file.FullName}\n\nダブルクリックして再生",
                true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
                                          or OverflowException or ArgumentException)
        {
            return new PpmBrowserItem(
                file.Name,
                file.FullName,
                null,
                "サムネイルを読み込めません",
                $"{file.FullName}\n\n{exception.Message}",
                false);
        }
    }

    private async Task OpenBrowserItemAsync(PpmBrowserItem? item)
    {
        if (item is null || !item.IsAvailable)
            return;
        CloseBrowser();
        await LoadPpmAsync(item.FullPath);
    }

    private void CloseBrowser()
    {
        _browserLoadCancellation?.Cancel();
        BrowserOverlay.Visibility = Visibility.Collapsed;
    }

    private async void FolderButton_Click(object sender, RoutedEventArgs e) =>
        await ChooseAndBrowseFolderAsync();

    private async void BrowserChooseFolderButton_Click(object sender, RoutedEventArgs e) =>
        await ChooseAndBrowseFolderAsync();

    private async void BrowserRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_browserFolderPath is not null)
            await BrowseFolderAsync(_browserFolderPath);
    }

    private void BrowserCloseButton_Click(object sender, RoutedEventArgs e) => CloseBrowser();

    private async void BrowserList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        var listItem = System.Windows.Controls.ItemsControl.ContainerFromElement(
            BrowserList, e.OriginalSource as DependencyObject) as System.Windows.Controls.ListBoxItem;
        if (listItem is not null)
            await OpenBrowserItemAsync(listItem.DataContext as PpmBrowserItem);
    }

    private async void BrowserList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        await OpenBrowserItemAsync(BrowserList.SelectedItem as PpmBrowserItem);
    }

    private async void OpenButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "うごくメモ帳のPPMファイルを開く",
            Filter = "うごくメモ帳 PPM (*.ppm)|*.ppm|すべてのファイル (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true)
            await LoadPpmAsync(dialog.FileName);
    }

    private async void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_note is null || _isBusy)
            return;
        var dialog = new SaveFileDialog
        {
            Title = "MP4動画として保存",
            Filter = "MP4動画 (*.mp4)|*.mp4",
            AddExtension = true,
            DefaultExt = ".mp4",
            FileName = Path.GetFileNameWithoutExtension(_note.SourcePath) + ".mp4"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        PausePlayback();
        SetBusy(true, "MP4を書き出しています…");
        OperationProgress.Value = 0;
        var progress = new Progress<double>(value => OperationProgress.Value = value);
        try
        {
            await VideoExporter.ExportAsync(_note, dialog.FileName, progress);
            StatusText.Text = $"MP4を保存しました — {dialog.FileName}";
            MessageBox.Show(this, "MP4動画を保存しました。", "保存完了", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                          or InvalidOperationException or OperationCanceledException)
        {
            StatusText.Text = "MP4の保存に失敗しました";
            ShowError(exception.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void PlayButton_Click(object sender, RoutedEventArgs e) => TogglePlayback();

    private void PreviousButton_Click(object sender, RoutedEventArgs e) => StepFrame(-1);

    private void NextButton_Click(object sender, RoutedEventArgs e) => StepFrame(1);

    private void PositionSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressPositionChange || _note is null)
            return;
        SetPosition(e.NewValue, updateMedia: true);
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        double volume = Math.Clamp(e.NewValue, 0, 1);
        _mediaPlayer.Volume = volume;
        VolumePercentText.Text = $"{volume:P0}";
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;
        string[]? paths = e.Data.GetData(DataFormats.FileDrop) as string[];
        string? folderPath = paths?.FirstOrDefault(Directory.Exists);
        if (folderPath is not null)
        {
            await BrowseFolderAsync(folderPath);
            return;
        }
        string? ppmPath = paths?.FirstOrDefault(path =>
            string.Equals(Path.GetExtension(path), ".ppm", StringComparison.OrdinalIgnoreCase));
        if (ppmPath is null)
        {
            ShowError(".ppm ファイルまたはPPMが入ったフォルダーをドロップしてください。");
            return;
        }
        await LoadPpmAsync(ppmPath);
    }

    private void Window_DragEnter(object sender, DragEventArgs e)
    {
        bool hasSupportedPath = e.Data.GetDataPresent(DataFormats.FileDrop)
                                && e.Data.GetData(DataFormats.FileDrop) is string[] paths
                                && paths.Any(path => Directory.Exists(path)
                                                     || string.Equals(Path.GetExtension(path), ".ppm",
                                                         StringComparison.OrdinalIgnoreCase));
        e.Effects = hasSupportedPath && !_isBusy ? DragDropEffects.Copy : DragDropEffects.None;
        DropHint.Visibility = hasSupportedPath && !_isBusy && BrowserOverlay.Visibility != Visibility.Visible
            ? Visibility.Visible
            : Visibility.Collapsed;
        e.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs e) => DropHint.Visibility = Visibility.Collapsed;

    private async void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (BrowserOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape)
            {
                CloseBrowser();
                e.Handled = true;
            }
            else if (e.Key == Key.O && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                await ChooseAndBrowseFolderAsync();
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Space && e.OriginalSource is not Button)
        {
            TogglePlayback();
            e.Handled = true;
        }
        else if (e.Key == Key.Left)
        {
            StepFrame(-1);
            e.Handled = true;
        }
        else if (e.Key == Key.Right)
        {
            StepFrame(1);
            e.Handled = true;
        }
        else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
        {
            OpenButton_Click(OpenButton, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.O && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            await ChooseAndBrowseFolderAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.S && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            ExportButton_Click(ExportButton, new RoutedEventArgs());
            e.Handled = true;
        }
        await Task.CompletedTask;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _browserLoadCancellation?.Cancel();
        _playbackTimer.Stop();
        _mediaPlayer.Close();
        DeleteTemporaryAudio();
    }

    private void DeleteTemporaryAudio()
    {
        if (_audioTemporaryPath is null)
            return;
        try
        {
            File.Delete(_audioTemporaryPath);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        _audioTemporaryPath = null;
    }

    private void ShowError(string message) =>
        MessageBox.Show(this, message, "MemoPlay", MessageBoxButton.OK, MessageBoxImage.Error);

    private static string EmptyFallback(string value) => string.IsNullOrWhiteSpace(value) ? "（名前なし）" : value;

    private static string FormatTime(double totalSeconds)
    {
        totalSeconds = Math.Max(totalSeconds, 0);
        int minutes = (int)(totalSeconds / 60);
        double seconds = totalSeconds - minutes * 60;
        return $"{minutes}:{seconds:00.0}";
    }

    private static string FormatFileSize(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / 1024d / 1024d:0.00} MB",
        >= 1024 => $"{bytes / 1024d:0.0} KB",
        _ => $"{bytes} bytes"
    };

    private sealed record PpmBrowserItem(
        string FileName,
        string FullPath,
        BitmapSource? Thumbnail,
        string Subtitle,
        string ToolTip,
        bool IsAvailable)
    {
        public static PpmBrowserItem Loading(string path)
        {
            var file = new FileInfo(path);
            return new PpmBrowserItem(
                file.Name,
                file.FullName,
                null,
                "サムネイルを読み込み中…",
                file.FullName,
                false);
        }
    }

    private sealed class WindowsFormsWindow : System.Windows.Forms.IWin32Window
    {
        public WindowsFormsWindow(IntPtr handle) => Handle = handle;

        public IntPtr Handle { get; }
    }
}
