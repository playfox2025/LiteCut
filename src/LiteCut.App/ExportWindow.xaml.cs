using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LiteCut.App.I18n;
using LiteCut.App.Preview;
using LiteCut.Core.Export;
using LiteCut.Core.Model;
namespace LiteCut.App;

public partial class ExportWindow : Window
{
    private readonly ProjectDocument _doc;
    private readonly ExportService _service;
    private readonly string _ffmpegPath;
    private readonly ExportHardwareReport _encoderReport;
    private readonly bool _hasInOut;
    private bool _fillingEncoders;
    private string _selectedEncoderId = "auto";
    private CancellationTokenSource? _cts;
    private bool _exporting;
    private string? _lastLogPath;
    private readonly Stopwatch _watch = new();

    public ExportWindow(ProjectDocument doc, string ffmpegPath, bool hasInOut)
    {
        InitializeComponent();
        _doc = doc;
        _hasInOut = hasInOut;
        _ffmpegPath = ffmpegPath;
        _service = new ExportService(ffmpegPath);
        _encoderReport = ExportHardware.Detect(ffmpegPath);
        Loc = LocalizationSource.Current;
        FillPresets();
        FillEncoders();
        try { HwDecodeCheck.IsChecked = App.Prefs.ExportHardwareDecode; } catch { HwDecodeCheck.IsChecked = true; }
        RangeInOut.IsEnabled = hasInOut;
        if (!hasInOut)
        {
            RangeSequence.IsChecked = true;
            RangeInOut.IsEnabled = false;
        }

        for (var i = 0; i < ExportPresets.All.Count; i++)
        {
            PresetCombo.Items.Add(new ComboBoxItem
            {
                Content = Loc[ExportPresets.All[i].NameKey],
                Tag = ExportPresets.All[i].Id,
            });
        }

        PresetCombo.SelectedIndex = 0;
        ApplyPreset(ExportPresets.All[0]);
    }

    private LocalizationSource Loc { get; }

    public string? ExportedPath { get; private set; }

    public bool Exported { get; private set; }

    private ExportPreset CurrentPreset =>
        PresetCombo.SelectedItem is ComboBoxItem item && item.Tag is string id
            ? ExportPresets.Get(id)
            : ExportPresets.All[0];

    private void FillPresets()
    {
        RateModeCombo.Items.Clear();
        RateModeCombo.Items.Add(new ComboBoxItem { Content = Loc["export.quality"], Tag = "crf" });
        RateModeCombo.Items.Add(new ComboBoxItem { Content = Loc["export.bitrate"], Tag = "bitrate" });
    }

    private void FillEncoders()
    {
        _fillingEncoders = true;
        EncoderCombo.Items.Clear();
        ComboBoxItem? preferred = null;
        ComboBoxItem? autoItem = null;
        foreach (var option in _encoderReport.Options)
        {
            var label = Loc[option.LabelKey];
            if (option.Id == "auto") label += "（" + Loc[_encoderReport.RecommendedLabelKey] + "）";
            if (!option.IsAvailable && option.Id != "auto") label += " — " + Loc["export.encoderUnavailable"];
            var item = new ComboBoxItem { Content = label, Tag = option.Id, IsEnabled = option.IsAvailable || option.Id == "auto" };
            EncoderCombo.Items.Add(item);
            if (option.Id == "auto") autoItem = item;
            string saved = "auto";
            try { saved = App.Prefs.ExportEncoder ?? "auto"; } catch { }
            if (option.Id == saved && item.IsEnabled) preferred = item;
        }
        EncoderCombo.SelectedItem = preferred ?? autoItem;
        _selectedEncoderId = (EncoderCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto";
        _fillingEncoders = false;
        UpdateAccelHint();
    }

    private bool EncoderApplicable(ExportPreset preset) =>
        preset.Kind == ExportKind.Video && !preset.IsStill && !preset.IsGif && preset.VideoCodec is "libx264" or "libx265";

    private void EncoderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingEncoders) return;
        if (EncoderCombo.SelectedItem is ComboBoxItem { Tag: string id }) _selectedEncoderId = id;
        UpdateAccelHint();
    }

    private void UpdateAccelHint()
    {
        var preset = CurrentPreset;
        if (!EncoderApplicable(preset))
        {
            AccelHint.Text = Loc["export.accelHintPlain"];
            return;
        }
        var resolved = ExportHardware.Resolve(_selectedEncoderId, _ffmpegPath, preset.VideoCodec);
        var labelKey = _encoderReport.Options.FirstOrDefault(o => o.Id == resolved)?.LabelKey ?? resolved;
        PresetHint.Text = Loc.Format("export.presetHint", preset.Extension.ToUpperInvariant(), resolved);
        var hwDecode = HwDecodeCheck.IsChecked == true ? Loc["export.hwDecodeOn"] : Loc["export.hwDecodeOff"];
        AccelHint.Text = Loc.Format("export.accelHint", Loc[labelKey], hwDecode);
    }

    private void PresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PresetCombo.SelectedItem is ComboBoxItem) ApplyPreset(CurrentPreset);
    }

    private void ApplyPreset(ExportPreset preset)
    {
        var settings = ExportSettings.Create(preset, _doc, DefaultPath(preset), _hasInOut && RangeInOut.IsChecked == true);
        WidthBox.Text = settings.Width.ToString(CultureInfo.InvariantCulture);
        HeightBox.Text = settings.Height.ToString(CultureInfo.InvariantCulture);
        FpsBox.Text = settings.FpsText;
        CrfBox.Text = settings.Crf.ToString(CultureInfo.InvariantCulture);
        VideoBitrateBox.Text = settings.VideoBitrateKbps.ToString(CultureInfo.InvariantCulture);
        AudioBitrateBox.Text = settings.AudioBitrateKbps.ToString(CultureInfo.InvariantCulture);
        OutputPathBox.Text = settings.OutputPath;
        PresetHint.Text = Loc.Format("export.presetHint", preset.Extension.ToUpperInvariant(),
            preset.Kind == ExportKind.Video ? preset.VideoCodec : preset.Kind == ExportKind.Audio ? preset.AudioCodec : preset.VideoCodec);
        var hasVideo = preset.Kind != ExportKind.Audio;
        var isStill = preset.IsStill;
        WidthBox.IsEnabled = hasVideo && !isStill;
        HeightBox.IsEnabled = hasVideo && !isStill;
        FpsBox.IsEnabled = hasVideo && !isStill;
        var encoderApplicable = EncoderApplicable(preset);
        EncoderCombo.IsEnabled = encoderApplicable;
        HwDecodeCheck.IsEnabled = hasVideo && !isStill;
        if (encoderApplicable)
        {
            ComboBoxItem? keep = null;
            foreach (var candidate in EncoderCombo.Items)
                if (candidate is ComboBoxItem item && item.Tag as string == _selectedEncoderId && item.IsEnabled) { keep = item; break; }
            _fillingEncoders = true;
            EncoderCombo.SelectedItem = keep ?? EncoderCombo.Items[0];
            _fillingEncoders = false;
        }
        RateModeCombo.IsEnabled = hasVideo && !isStill;
        VideoBitrateBox.IsEnabled = hasVideo && !isStill && preset.SupportsBitrate;
        AudioBitrateBox.IsEnabled = preset.AudioCodec is "aac" or "libmp3lame" or "libopus";
        RateModeCombo.SelectedIndex = 0;
        UpdateRateMode();
        UpdateAccelHint();
        ValidateInputs();
    }

    private string DefaultPath(ExportPreset preset)
    {
        var dir = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) dir = Environment.CurrentDirectory;
        var name = string.IsNullOrWhiteSpace(_doc.Project.Name) ? "LiteCut" : _doc.Project.Name;
        return Path.Combine(dir, name + "." + preset.Extension);
    }

    private void RateMode_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateRateMode();

    private void UpdateRateMode()
    {
        var bitrate = (RateModeCombo.SelectedItem as ComboBoxItem)?.Tag as string == "bitrate";
        var preset = CurrentPreset;
        CrfBox.IsEnabled = !bitrate && preset.DefaultCrf.HasValue;
        CrfLabel.Foreground = CrfBox.IsEnabled
            ? (Brush)FindResource("Skin.TextPrimary")
            : (Brush)FindResource("Skin.TextDisabled");
        VideoBitrateBox.IsEnabled = bitrate && preset.SupportsBitrate;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var preset = CurrentPreset;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = Path.GetFileName(OutputPathBox.Text),
            DefaultExt = "." + preset.Extension,
            Filter = preset.Extension.ToUpperInvariant() + "|*." + preset.Extension,
            InitialDirectory = SafeDir(OutputPathBox.Text),
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) == true) OutputPathBox.Text = dialog.FileName;
        ValidateInputs();
    }

    private static string SafeDir(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            return dir != null && Directory.Exists(dir) ? dir : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        }
        catch
        {
            return Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        }
    }

    private bool TryBuildSettings(out ExportSettings settings)
    {
        settings = new ExportSettings { Preset = CurrentPreset, OutputPath = OutputPathBox.Text.Trim() };
        settings.Width = ParseInt(WidthBox.Text, 1920);
        settings.Height = ParseInt(HeightBox.Text, 1080);
        settings.FpsNum = 30;
        settings.FpsDen = 1;
        var fpsText = FpsBox.Text.Trim();
        if (fpsText.Contains('/'))
        {
            var parts = fpsText.Split('/');
            settings.FpsNum = ParseInt(parts[0], 30);
            settings.FpsDen = ParseInt(parts[1], 1);
        }
        else
        {
            settings.FpsNum = ParseInt(fpsText, 30);
        }

        settings.Crf = ParseInt(CrfBox.Text, settings.Preset.DefaultCrf ?? 23);
        settings.UseBitrate = (RateModeCombo.SelectedItem as ComboBoxItem)?.Tag as string == "bitrate";
        settings.VideoBitrateKbps = ParseInt(VideoBitrateBox.Text, 0);
        settings.AudioBitrateKbps = ParseInt(AudioBitrateBox.Text, 192);
        if (EncoderApplicable(settings.Preset))
        {
            settings.VideoEncoder = ExportHardware.Resolve(_selectedEncoderId, _ffmpegPath, settings.Preset.VideoCodec);
            settings.HardwareDecode = HwDecodeCheck.IsChecked == true;
        }
        else
        {
            settings.VideoEncoder = "";
            settings.HardwareDecode = false;
        }
        var baseSettings = ExportSettings.Create(settings.Preset, _doc, settings.OutputPath,
            _hasInOut && RangeInOut.IsChecked == true);
        settings.StartUs = baseSettings.StartUs;
        settings.EndUs = baseSettings.EndUs;
        var notes = settings.Normalize();
        if (notes.Count > 0)
        {
            PresetHint.Text = Loc.Format("export.clamped", string.Join(", ", notes));
        }

        return true;
    }

    private static int ParseInt(string text, int fallback) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private void ValidateInputs()
    {
        if (_exporting) return;
        var missing = new List<string>();
        var path = OutputPathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(path))
        {
            missing.Add(Loc["export.invalidPath"]);
        }
        else
        {
            try
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (dir == null || !Directory.Exists(dir)) missing.Add(Loc["export.dirNotWritable"]);
                else if (!Path.GetExtension(path).TrimStart('.').Equals(CurrentPreset.Extension, StringComparison.OrdinalIgnoreCase))
                    missing.Add(Loc.Format("export.extMismatch", CurrentPreset.Extension));
            }
            catch
            {
                missing.Add(Loc["export.invalidPath"]);
            }
        }

        ValidationText.Text = missing.Count == 0 ? "" : string.Join("\n", missing);
        ValidationText.ToolTip = ValidationText.Text;
        StartButton.IsEnabled = missing.Count == 0;
    }

    private Dictionary<string, string> RenderTextLayers(ExportSettings settings, string dir)
    {
        var images = new Dictionary<string, string>();
        foreach (var clip in _doc.Tracks.SelectMany(t => t.Clips))
        {
            if (clip.Kind != ClipKind.Text) continue;
            try
            {
                Directory.CreateDirectory(dir);
                var file = Path.Combine(dir, clip.Id + ".png");
                File.WriteAllBytes(file, TextLayerRenderer.RenderPng(clip, _doc.Sequence, settings.Width, settings.Height));
                images[clip.Id] = file;
            }
            catch (Exception ex)
            {
                App.Log.Warn("text-render-failed", ("clip", clip.Id), ("exception", ex.Message));
            }
        }
        return images;
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_exporting) return;
        if (!TryBuildSettings(out var settings)) return;
        ValidateInputs();
        if (!StartButton.IsEnabled) return;

        _exporting = true;
        _cts = new CancellationTokenSource();
        StartButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        CloseButton.IsEnabled = false;
        Browse_ClickUpdate(false);
        ErrorText.Text = "";
        OpenLogButton.Visibility = Visibility.Collapsed;
        Progress.Value = 0;
        ProgressText.Text = Loc["export.exporting"];
        try
        {
            if (EncoderApplicable(settings.Preset)) App.Prefs.ExportEncoder = _selectedEncoderId;
            App.Prefs.ExportHardwareDecode = HwDecodeCheck.IsChecked == true;
            App.Prefs.Save(App.Paths.PreferencesFile);
        }
        catch (Exception ex)
        {
            App.Log.Warn("export-prefs-save-failed", ("exception", ex.Message));
        }
        _watch.Restart();
        // 剩余时间用“总耗时估计”做指数平滑：早期几帧的比值波动很大，直接外推会从几分钟跳到几十秒。
        var etaTotalMs = double.NaN;
        var etaLastUpdateMs = 0.0;
        var progress = new Progress<ExportProgress>(p =>
        {
            if (p.Finalizing)
            {
                Progress.Value = 0.99;
                ProgressText.Text = Loc["export.finalizing"];
                return;
            }
            // 成功之前进度条与数字都封顶 99%：最后一帧编码完到 ffmpeg 真正退出之间还有 trailer / faststart 收尾。
            Progress.Value = Math.Min(0.99, p.Fraction);
            var percent = Math.Min(99, (int)Math.Floor(p.Fraction * 100 + 1e-9));
            var percentText = percent.ToString(CultureInfo.InvariantCulture);
            // 前 2% 的样本太少，外推没有意义：只报百分比，等样本稳定后再给剩余时间。
            if (p.Fraction < 0.02)
            {
                ProgressText.Text = Loc.Format("export.estimating", percentText);
                return;
            }
            var elapsedMs = _watch.Elapsed.TotalMilliseconds;
            var instantTotalMs = elapsedMs / p.Fraction;
            if (double.IsNaN(etaTotalMs))
            {
                etaTotalMs = instantTotalMs;
                etaLastUpdateMs = elapsedMs;
            }
            else if (elapsedMs - etaLastUpdateMs >= 400)
            {
                etaTotalMs = etaTotalMs * 0.75 + instantTotalMs * 0.25;
                etaLastUpdateMs = elapsedMs;
            }
            var eta = TimeSpan.FromSeconds(Math.Max(0, etaTotalMs - elapsedMs) / 1000.0);
            ProgressText.Text = Loc.Format("export.progress", percentText, TimecodeText(eta));
        });

        // 每次导出用独立的文字层临时目录，导出结束（成功/取消/失败）后整目录删掉，不在 temp 里留 PNG。
        var textDir = Path.Combine(App.Paths.TempRoot, "text-layers-" + Guid.NewGuid().ToString("N")[..8]);
        ExportResult result;
        try
        {
            result = await Task.Run(() => _service.RunAsync(_doc, settings, App.Paths.TempRoot,
                App.Paths.LogsDir, progress, _cts.Token, RenderTextLayers(settings, textDir)));
        }
        finally
        {
            try
            {
                if (Directory.Exists(textDir)) Directory.Delete(textDir, recursive: true);
            }
            catch
            {
                App.Log.Warn("text-layers-cleanup-failed", ("dir", textDir));
            }
        }

        _exporting = false;
        _watch.Stop();
        CancelButton.IsEnabled = false;
        CloseButton.IsEnabled = true;
        StartButton.IsEnabled = true;
        Browse_ClickUpdate(true);
        _lastLogPath = result.LogPath;

        if (result.Ok)
        {
            Exported = true;
            ExportedPath = result.OutputPath;
            Progress.Value = 1;
            ProgressText.Text = Loc.Format("export.success", result.OutputPath);
        }
        else if (result.Canceled)
        {
            Progress.Value = 0;
            ProgressText.Text = Loc["export.cancelled"];
        }
        else
        {
            Progress.Value = 0;
            ProgressText.Text = Loc["export.failedState"];
            if (result.Error?.StartsWith("ffmpeg-missing:", StringComparison.Ordinal) == true)
            {
                var missing = result.Error["ffmpeg-missing:".Length..];
                ErrorText.Text = Loc.Format("export.ffmpegMissing", missing);
            }
            else
            {
                ErrorText.Text = string.Equals(result.Error, "export.noAudio", StringComparison.Ordinal)
                    ? Loc["export.noAudio"]
                    : Loc.Format("export.failed", result.LogPath ?? "-");
            }

            if (result.LogPath != null) OpenLogButton.Visibility = Visibility.Visible;
        }

        ValidateInputs();
    }

    private void Browse_ClickUpdate(bool enabled)
    {
        PresetCombo.IsEnabled = enabled;
        EncoderCombo.IsEnabled = enabled && EncoderApplicable(CurrentPreset);
        HwDecodeCheck.IsEnabled = enabled && CurrentPreset.Kind != ExportKind.Audio && !CurrentPreset.IsStill;
        OutputPathBox.IsEnabled = enabled;
        RangeSequence.IsEnabled = enabled;
        RangeInOut.IsEnabled = enabled && _hasInOut;
    }

    private static string TimecodeText(TimeSpan span) =>
        span.TotalSeconds >= 60
            ? string.Format(CultureInfo.InvariantCulture, "{0:0}:{1:00}", span.Minutes, span.Seconds)
            : string.Format(CultureInfo.InvariantCulture, "{0:0} s", span.TotalSeconds);

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        ProgressText.Text = Loc["export.cancelling"];
        CancelButton.IsEnabled = false;
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (_lastLogPath != null && File.Exists(_lastLogPath))
        {
            Process.Start(new ProcessStartInfo("notepad.exe", "\"" + _lastLogPath + "\"") { UseShellExecute = true });
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    // ---- 自绘标题栏（与主窗口统一） ----
    private void TitleMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void TitleMax_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void TitleClose_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_exporting)
        {
            e.Cancel = true;
            ProgressText.Text = Loc["export.busy"];
            return;
        }

        base.OnClosing(e);
    }
}
