using System.ComponentModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteCut.App.I18n;
using LiteCut.Core.Media;
using LiteCut.Core.Model;
using LiteCut.Core.Time;

namespace LiteCut.App.ViewModels;

/// <summary>素材箱一行：文案随语言切换即时刷新（SPEC §1.3）；缩略图异步加载一次。</summary>
public sealed class AssetRow : INotifyPropertyChanged
{
    private static readonly HashSet<string> ThumbPending = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object ThumbLock = new();
    private static readonly SemaphoreSlim ThumbGate = new(1, 1);

    private readonly MediaProbe? _probe;
    private readonly string? _error;
    private ImageSource? _thumbnail;
    private bool _thumbnailRequested;

    public Asset Asset { get; }

    public AssetRow(Asset asset, MediaProbe? probe = null, string? error = null)
    {
        Asset = asset;
        _probe = probe;
        _error = error;
    }

    public string Name => string.IsNullOrWhiteSpace(Asset.Name) ? Path.GetFileName(Asset.Path) : Asset.Name;

    public string KindText => Asset.Kind switch
    {
        AssetKind.Video => LocalizationSource.Current["bin.kind.video"],
        AssetKind.Audio => LocalizationSource.Current["bin.kind.audio"],
        _ => LocalizationSource.Current["bin.kind.image"]
    };

    public string Meta
    {
        get
        {
            if (!string.IsNullOrEmpty(_error)) return _error;
            var ext = Path.GetExtension(Asset.Path).TrimStart('.').ToUpperInvariant();
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(ext)) parts.Add(ext);
            if (Asset.DurationUs > 0) parts.Add(Timecode.FormatDuration(Asset.DurationUs));
            else if (Asset.Kind == AssetKind.Image) parts.Add(LocalizationSource.Current["bin.still"]);
            if (Asset.Width is > 0 && Asset.Height is > 0) parts.Add($"{Asset.Width}×{Asset.Height}");
            if (Asset.Status == AssetStatus.Offline) parts.Add(LocalizationSource.Current["bin.offline"]);
            return string.Join(" · ", parts);
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_error) || Asset.Status == AssetStatus.Offline;

    public ImageSource? Thumbnail
    {
        get
        {
            EnsureThumbnail();
            return _thumbnail;
        }
    }

    private void EnsureThumbnail()
    {
        if (_thumbnailRequested) return;
        _thumbnailRequested = true;
        if (_probe is null || Asset.Kind == AssetKind.Audio || !File.Exists(Asset.Path)) return;

        lock (ThumbLock)
        {
            if (!ThumbPending.Add(Asset.Path)) return;
        }

        var probe = _probe;
        var path = Asset.Path;
        _ = Task.Run(() =>
        {
            byte[]? bytes = null;
            ThumbGate.Wait();
            try { bytes = probe.ExtractThumbnail(path); } catch { }
            finally { ThumbGate.Release(); }
            if (bytes is null || bytes.Length == 0) return;
            try
            {
                using var ms = new MemoryStream(bytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    _thumbnail = bmp;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
                });
            }
            catch { }
        });
    }

    public void RefreshLanguage()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(KindText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Meta)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
