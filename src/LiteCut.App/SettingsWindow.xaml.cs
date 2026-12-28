using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LiteCut.App.I18n;
using LiteCut.Core;
using LiteCut.Core.Config;
using LiteCut.Core.Diagnostics;
using LiteCut.Core.I18n;
using LiteCut.App.Integration;
using LiteCut.Core.Media;
using LiteCut.Core.Skin;
using System.Globalization;

namespace LiteCut.App;

public partial class SettingsWindow : Window
{
    private readonly int _initialCategory;
    private bool _syncing;

    private static LocalizationSource Loc => LocalizationSource.Current;

    public SettingsWindow(int initialCategory = 0)
    {
        InitializeComponent();
        Title = Loc["settings.title"];
        _initialCategory = Math.Clamp(initialCategory, 0, 3);
        Loaded += (_, _) =>
        {
            BuildCategories();
            ReloadLanguageList();
            ReloadSkinList();
            RefreshEnvironment();
            UpdateAbout();
            LoadProxySettings();
            UpdateShellStatus(null);
            UpdateCategorySelection();
            App.Languages.Changed += OnLanguageChanged;
            App.PreviewSettingsChanged += OnPreviewSettingsChanged;
        };
        Closed += (_, _) =>
        {
            App.Languages.Changed -= OnLanguageChanged;
            App.PreviewSettingsChanged -= OnPreviewSettingsChanged;
        };
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Title = Loc["settings.title"];
        UpdateShellStatus(null);
        BuildCategories();
        UpdateCategorySelection();
        ReloadLanguageList();
        ReloadSkinList();
        RefreshEnvironment();
        UpdateAbout();
        LoadProxySettings();
    }

    // ---------- 预览代理（Alpha_v0.9.2：默认原画；列表点选即生效；按住拖动排序） ----------

    /// <summary>设置列表的一行：第一行是原画（不可拖、不可删、不可改），其后是代理预设。</summary>
    private sealed class ProxyRow
    {
        public required string Id { get; init; }
        public required string Label { get; init; }
        public bool IsOriginal => Id == Preferences.SourceOriginal;
        public override string ToString() => Label;
    }

    private Point _proxyDragStart;
    private ProxyRow? _proxyDragRow;

    private static string ProxyDir => ProxyService.ProxiesDir(App.Paths.UserDir);

    private string ActiveProxySourceId => App.Prefs.ActivePreset?.Id ?? Preferences.SourceOriginal;

    private void LoadProxySettings()
    {
        if (ProxySourceList is null) return;
        ReloadProxyList();
        ProxyStatus.Text = "";
    }

    /// <summary>按偏好里的预设顺序重建设置页列表，选中当前预览来源（原画或某个预设）。</summary>
    private void ReloadProxyList()
    {
        if (ProxySourceList is null) return;
        _syncing = true;
        try
        {
            var active = ActiveProxySourceId;
            var inUse = Loc["settings.proxy.inUse"];
            var rows = new List<ProxyRow>
            {
                new() { Id = Preferences.SourceOriginal, Label = Loc["settings.proxy.original"] }
            };
            foreach (var p in App.Prefs.ProxyPresets)
            {
                var label = $"{p.Name} · {p.Width}×{p.Height} @ {p.Fps} fps";
                if (string.Equals(p.Id, active, StringComparison.OrdinalIgnoreCase)) label += " · " + inUse;
                rows.Add(new ProxyRow { Id = p.Id, Label = label });
            }
            ProxySourceList.ItemsSource = null;
            ProxySourceList.ItemsSource = rows;
            ProxySourceList.DisplayMemberPath = nameof(ProxyRow.Label);
            ProxySourceList.SelectedItem = rows.FirstOrDefault(r => string.Equals(r.Id, active, StringComparison.OrdinalIgnoreCase)) ?? rows[0];
        }
        finally { _syncing = false; }
        RefreshProxyEditor();
        UpdateProxyUsage();
    }

    private ProxyRow? SelectedProxyRow => ProxySourceList?.SelectedItem as ProxyRow;

    private ProxyPreset? SelectedProxyPreset()
    {
        var row = SelectedProxyRow;
        if (row is null || row.IsOriginal) return null;
        return App.Prefs.ProxyPresets.FirstOrDefault(p => string.Equals(p.Id, row.Id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>把选中预设的名称/规格填进编辑框；原画行时禁用编辑框。</summary>
    private void RefreshProxyEditor()
    {
        if (ProxyNameBox is null) return;
        var preset = SelectedProxyPreset();
        var has = preset is not null;
        ProxyNameBox.IsEnabled = ProxyWidthBox.IsEnabled = ProxyHeightBox.IsEnabled = ProxyFpsBox.IsEnabled = has;
        if (preset is null)
        {
            ProxyNameBox.Text = "";
            ProxyWidthBox.Text = "";
            ProxyHeightBox.Text = "";
            ProxyFpsBox.Text = "";
            return;
        }
        ProxyNameBox.Text = preset.Name;
        ProxyWidthBox.Text = preset.Width.ToString(CultureInfo.InvariantCulture);
        ProxyHeightBox.Text = preset.Height.ToString(CultureInfo.InvariantCulture);
        ProxyFpsBox.Text = preset.Fps.ToString(CultureInfo.InvariantCulture);
    }

    private void ProxySourceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || ProxySourceList.SelectedItem is not ProxyRow row) return;
        if (string.Equals(ActiveProxySourceId, row.Id, StringComparison.OrdinalIgnoreCase)) return;
        App.Prefs.PreviewSource = row.Id;
        App.Log.Info("preview-source", ("source", row.Id), ("from", "settings"));
        if (!SaveProxyPrefs()) return;
        RefreshProxyEditor();
    }

    private bool SaveProxyPrefs()
    {
        if (App.SavePreviewSettings()) return true;
        if (ProxyStatus is not null) ProxyStatus.Text = Loc["settings.proxy.saveFailed"];
        return false;
    }

    /// <summary>
    /// 主窗快捷选择器或本窗口改了预览设置后的统一刷新。用 BeginInvoke 延后到当前输入事件之后，
    /// 这样在编辑框失焦提交后紧接着点击另一行时，列表重建不会吞掉这次点击的选中。
    /// </summary>
    private void OnPreviewSettingsChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(ReloadProxyList), DispatcherPriority.Background); return; }
        Dispatcher.BeginInvoke(new Action(ReloadProxyList), DispatcherPriority.Background);
    }

    private static bool IsValidProxyFields(int w, int h, int fps) =>
        w >= ProxyService.MinWidth && w <= ProxyService.MaxWidth &&
        h >= ProxyService.MinHeight && h <= ProxyService.MaxHeight &&
        fps >= ProxyService.MinFps && fps <= ProxyService.MaxFps;

    private bool TryReadProxyFields(out int nw, out int nh, out int nf)
    {
        nw = nh = nf = 0;
        if (!int.TryParse(ProxyWidthBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) ||
            !int.TryParse(ProxyHeightBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) ||
            !int.TryParse(ProxyFpsBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var fps) ||
            !IsValidProxyFields(w, h, fps))
        {
            return false;
        }
        nw = ProxyService.NormalizeDimension(w, ProxyService.DefaultWidth, ProxyService.MinWidth, ProxyService.MaxWidth);
        nh = ProxyService.NormalizeDimension(h, ProxyService.DefaultHeight, ProxyService.MinHeight, ProxyService.MaxHeight);
        nf = ProxyService.NormalizeFps(fps);
        return true;
    }

    private void ProxyEdit_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        CommitProxyEdit();
    }

    private void ProxyEdit_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitProxyEdit();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            RefreshProxyEditor();
            e.Handled = true;
        }
    }

    /// <summary>回车或失焦提交：改名校验不重复；改尺寸/帧率后旧规格代理作废（文件名带规格键）。</summary>
    private void CommitProxyEdit()
    {
        if (_syncing) return;
        var preset = SelectedProxyPreset();
        if (preset is null) return;
        if (!TryReadProxyFields(out var nw, out var nh, out var nf))
        {
            ProxyStatus.Text = Loc["settings.proxy.invalid"];
            RefreshProxyEditor();
            return;
        }
        var name = (ProxyNameBox.Text ?? "").Trim();
        if (name.Length == 0)
        {
            ProxyStatus.Text = Loc["settings.proxy.emptyName"];
            RefreshProxyEditor();
            return;
        }
        if (App.Prefs.ProxyPresets.Any(p => !ReferenceEquals(p, preset) &&
                                            string.Equals((p.Name ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase)))
        {
            ProxyStatus.Text = string.Format(Loc["settings.proxy.dup"], name);
            RefreshProxyEditor();
            return;
        }
        var specChanged = preset.Width != nw || preset.Height != nh || preset.Fps != nf;
        if (!specChanged && string.Equals(preset.Name, name, StringComparison.Ordinal))
        {
            RefreshProxyEditor();
            return;
        }
        preset.Name = name;
        preset.Width = nw;
        preset.Height = nh;
        preset.Fps = nf;
        App.Log.Info("proxy-preset-updated", ("id", preset.Id), ("name", name), ("width", nw), ("height", nh), ("fps", nf));
        var ok = SaveProxyPrefs();
        ReloadProxyList();
        if (ok) ProxyStatus.Text = specChanged ? string.Format(Loc["settings.proxy.rebuild"], name) : Loc["settings.proxy.saved"];
    }

    private string UniqueProxyName(string baseName)
    {
        var stem = string.IsNullOrWhiteSpace(baseName) ? "proxy" : baseName.Trim();
        var candidate = stem;
        var n = 2;
        while (App.Prefs.ProxyPresets.Any(p => string.Equals((p.Name ?? "").Trim(), candidate, StringComparison.OrdinalIgnoreCase)))
            candidate = $"{stem} {n++}";
        return candidate;
    }

    private static string NewProxyPresetId() => "custom-" + Guid.NewGuid().ToString("N")[..6];

    private void FocusProxyName()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (ProxyNameBox is { IsEnabled: true })
            {
                ProxyNameBox.Focus();
                ProxyNameBox.SelectAll();
            }
        }), DispatcherPriority.Input);
    }

    private void AddProxyPreset_Click(object sender, RoutedEventArgs e)
    {
        if (App.Prefs.ProxyPresets.Count >= 12)
        {
            ProxyStatus.Text = Loc["settings.proxy.max"];
            return;
        }
        var w = 1280;
        var h = 720;
        var fps = 30;
        if (TryReadProxyFields(out var fw, out var fh, out var ff))
        {
            w = fw;
            h = fh;
            fps = ff;
        }
        var preset = new ProxyPreset
        {
            Id = NewProxyPresetId(),
            Name = UniqueProxyName($"{h}p"),
            Width = w,
            Height = h,
            Fps = fps
        };
        App.Prefs.ProxyPresets.Add(preset);
        App.Prefs.PreviewSource = preset.Id;
        App.Log.Info("proxy-preset-added", ("id", preset.Id), ("name", preset.Name), ("width", w), ("height", h), ("fps", fps));
        var ok = SaveProxyPrefs();
        ReloadProxyList();
        if (ok) ProxyStatus.Text = string.Format(Loc["settings.proxy.added"], preset.Name);
        FocusProxyName();
    }

    private void CopyProxyPreset_Click(object sender, RoutedEventArgs e)
    {
        var src = SelectedProxyPreset();
        if (src is null)
        {
            ProxyStatus.Text = Loc["settings.proxy.selectPreset"];
            return;
        }
        if (App.Prefs.ProxyPresets.Count >= 12)
        {
            ProxyStatus.Text = Loc["settings.proxy.max"];
            return;
        }
        var copy = new ProxyPreset
        {
            Id = NewProxyPresetId(),
            Name = UniqueProxyName(src.Name + " " + Loc["settings.proxy.copySuffix"]),
            Width = src.Width,
            Height = src.Height,
            Fps = src.Fps
        };
        var idx = App.Prefs.ProxyPresets.IndexOf(src);
        App.Prefs.ProxyPresets.Insert(Math.Min(idx + 1, App.Prefs.ProxyPresets.Count), copy);
        App.Prefs.PreviewSource = copy.Id;
        App.Log.Info("proxy-preset-copied", ("from", src.Id), ("id", copy.Id), ("name", copy.Name));
        var ok = SaveProxyPrefs();
        ReloadProxyList();
        if (ok) ProxyStatus.Text = string.Format(Loc["settings.proxy.copied"], copy.Name);
        FocusProxyName();
    }

    private void DeleteProxyPreset_Click(object sender, RoutedEventArgs e)
    {
        var preset = SelectedProxyPreset();
        if (preset is null)
        {
            ProxyStatus.Text = Loc["settings.proxy.selectPreset"];
            return;
        }
        var wasActive = string.Equals(ActiveProxySourceId, preset.Id, StringComparison.OrdinalIgnoreCase);
        App.Prefs.ProxyPresets.Remove(preset);
        if (wasActive) App.Prefs.PreviewSource = Preferences.SourceOriginal;
        App.Log.Info("proxy-preset-removed", ("id", preset.Id), ("name", preset.Name), ("wasActive", wasActive));
        var ok = SaveProxyPrefs();
        ReloadProxyList();
        if (ok) ProxyStatus.Text = string.Format(Loc["settings.proxy.removed"], preset.Name);
    }

    private void ResetProxyPresets_Click(object sender, RoutedEventArgs e)
    {
        App.Prefs.ProxyPresets = new List<ProxyPreset>
        {
            new() { Id = "1080p", Name = "1080p", Width = 1920, Height = 1080, Fps = 30 },
            new() { Id = "720p", Name = "720p", Width = 1280, Height = 720, Fps = 30 },
            new() { Id = "540p", Name = "540p", Width = 854, Height = 480, Fps = 30 }
        };
        if (App.Prefs.ActivePreset is null)
            App.Prefs.PreviewSource = Preferences.SourceOriginal;
        App.Log.Info("proxy-presets-reset", ("count", App.Prefs.ProxyPresets.Count));
        var ok = SaveProxyPrefs();
        ReloadProxyList();
        if (ok) ProxyStatus.Text = Loc["settings.proxy.restored"];
    }

    private void OpenProxyFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(ProxyDir);
            Process.Start(new ProcessStartInfo { FileName = ProxyDir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Log.Warn("open-proxy-dir-failed", ("exception", ex.Message));
        }
    }

    private static string FormatMb(long bytes) => (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture);

    private void UpdateProxyUsage()
    {
        if (ProxyUsageText is null) return;
        var (files, bytes) = ProxyService.GetDirectoryUsage(ProxyDir);
        ProxyUsageText.Text = string.Format(Loc["settings.proxy.usage"], FormatMb(bytes), files);
    }

    private void CleanupProxies_Click(object sender, RoutedEventArgs e)
    {
        var (removed, bytes) = ProxyService.CleanupUnused(ProxyDir, App.Prefs.ProxyPresets);
        App.Log.Info("proxy-cleanup", ("removed", removed), ("bytes", bytes));
        UpdateProxyUsage();
        ProxyStatus.Text = string.Format(Loc["settings.proxy.cleanupDone"], removed, FormatMb(bytes));
    }

    // ----- 鼠标拖动排序（原画行不可拖；落点在目标行上半→之前，下半→之后；落在原画行之前/末尾） -----

    private static ListBoxItem? FindListBoxItem(DependencyObject? source)
    {
        while (source is not null and not ListBoxItem)
        {
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return source as ListBoxItem;
    }

    private void ProxySourceList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _proxyDragStart = e.GetPosition(ProxySourceList);
        _proxyDragRow = null;
        if (e.OriginalSource is DependencyObject d && FindListBoxItem(d)?.DataContext is ProxyRow row && !row.IsOriginal)
            _proxyDragRow = row;
    }

    private void ProxySourceList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _proxyDragRow is null) return;
        var pos = e.GetPosition(ProxySourceList);
        if (Math.Abs(pos.Y - _proxyDragStart.Y) < SystemParameters.MinimumVerticalDragDistance &&
            Math.Abs(pos.X - _proxyDragStart.X) < SystemParameters.MinimumHorizontalDragDistance) return;
        var row = _proxyDragRow;
        _proxyDragRow = null;
        DragDrop.DoDragDrop(ProxySourceList, new DataObject(typeof(ProxyRow), row), DragDropEffects.Move);
    }

    private void ProxySourceList_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(ProxyRow)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void ProxySourceList_Drop(object sender, DragEventArgs e)
    {
        _proxyDragRow = null;
        if (e.Data.GetData(typeof(ProxyRow)) is not ProxyRow dragged || dragged.IsOriginal) return;
        var list = App.Prefs.ProxyPresets;
        var from = list.FindIndex(p => string.Equals(p.Id, dragged.Id, StringComparison.OrdinalIgnoreCase));
        if (from < 0) return;
        var pos = e.GetPosition(ProxySourceList);
        var item = FindListBoxItem(ProxySourceList.InputHitTest(pos) as DependencyObject);
        int to;
        if (item is null)
        {
            double firstTop = 0;
            if (ProxySourceList.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem first)
            {
                try { firstTop = first.TransformToAncestor(ProxySourceList).Transform(new Point(0, 0)).Y; } catch { }
            }
            to = pos.Y < firstTop ? 0 : list.Count - 1;
        }
        else if (item.DataContext is ProxyRow row && row.IsOriginal)
        {
            to = 0;
        }
        else if (item.DataContext is ProxyRow target)
        {
            var t = list.FindIndex(p => string.Equals(p.Id, target.Id, StringComparison.OrdinalIgnoreCase));
            if (t < 0) return;
            double top = 0;
            try { top = item.TransformToAncestor(ProxySourceList).Transform(new Point(0, 0)).Y; } catch { }
            var before = pos.Y < top + item.ActualHeight / 2;
            to = before ? (t > from ? t - 1 : t) : (t > from ? t : t + 1);
        }
        else return;
        to = Math.Clamp(to, 0, list.Count - 1);
        if (to == from) return;
        if (!Preferences.MovePreset(list, from, to)) return;
        App.Log.Info("proxy-preset-moved", ("id", dragged.Id), ("from", from), ("to", to), ("by", "drag"));
        var ok = SaveProxyPrefs();
        ReloadProxyList();
        if (ok) ProxyStatus.Text = Loc["settings.proxy.moved"];
    }

    private void ProxySourceList_KeyDown(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Alt) == 0) return;
        if (e.Key != Key.Up && e.Key != Key.Down) return;
        var preset = SelectedProxyPreset();
        if (preset is null) return;
        var list = App.Prefs.ProxyPresets;
        var from = list.IndexOf(preset);
        var to = e.Key == Key.Up ? from - 1 : from + 1;
        e.Handled = true;
        if (to < 0 || to >= list.Count) return;
        if (!Preferences.MovePreset(list, from, to)) return;
        App.Log.Info("proxy-preset-moved", ("id", preset.Id), ("from", from), ("to", to), ("by", "keys"));
        var ok = SaveProxyPrefs();
        ReloadProxyList();
        if (ok) ProxyStatus.Text = Loc["settings.proxy.moved"];
    }


    // ---------- 标题栏 ----------

    private void TitleMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void TitleMax_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void TitleClose_Click(object sender, RoutedEventArgs e) => Close();

    private void BuildCategories()
    {
        var selected = CategoryList.SelectedIndex;
        CategoryList.Items.Clear();
        CategoryList.Items.Add(Loc["settings.general"]);
        CategoryList.Items.Add(Loc["settings.appearance"]);
        CategoryList.Items.Add(Loc["settings.environment"]);
        CategoryList.Items.Add(Loc["settings.about"]);
        CategoryList.SelectedIndex = selected >= 0 ? selected : _initialCategory;
    }

    private void UpdateCategorySelection()
    {
        CategoryList.SelectedIndex = _initialCategory;
        ShowPanel(_initialCategory);
    }

    private void CategoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CategoryList.SelectedIndex >= 0) ShowPanel(CategoryList.SelectedIndex);
    }

    private void ShowPanel(int index)
    {
        if (GeneralPanel is null) return;
        GeneralPanel.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        AppearancePanel.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        EnvironmentPanel.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        AboutPanel.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- 语言 ----------

    private void ReloadLanguageList()
    {
        _syncing = true;
        try
        {
            LanguageList.ItemsSource = null;
            LanguageList.ItemsSource = App.Languages.Packs;
            LanguageList.DisplayMemberPath = nameof(LanguagePack.DisplayName);
            LanguageList.SelectedItem = App.Languages.Current;
            LanguageIssues.Text = App.Languages.Issues.Count == 0
                ? ""
                : string.Join("\n", App.Languages.Issues.Select(i => $"{Path.GetFileName(i.File)}: {i.Reason}"));
        }
        finally
        {
            _syncing = false;
        }
    }

    private void LanguageList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || LanguageList.SelectedItem is not LanguagePack pack) return;
        if (pack.Locale == App.Languages.Current.Locale) return;
        if (App.Languages.Set(pack.Locale))
        {
            App.Prefs.Language = pack.Locale;
            App.Prefs.Save(App.Paths.PreferencesFile);
            App.Log.Info("language-switch", ("locale", pack.Locale), ("builtin", pack.BuiltIn));
        }
    }

    private void RefreshLanguages_Click(object sender, RoutedEventArgs e)
    {
        App.Languages.Refresh();
        var stillThere = App.Languages.Packs.Any(p => p.Locale == App.Languages.Current.Locale);
        if (!stillThere) App.Languages.Set("zh-CN");
        App.Prefs.Language = App.Languages.Current.Locale;
        App.Prefs.Save(App.Paths.PreferencesFile);
        App.Log.Info("language-refresh", ("count", App.Languages.Packs.Count), ("issues", App.Languages.Issues.Count));
        ReloadLanguageList();
    }

    // ---------- 皮肤 ----------

    /// <summary>列表行：按当前界面语言显示皮肤名（I-103：英文界面显示英文名）。</summary>
    private sealed class SkinRow
    {
        public required SkinDefinition Pack { get; init; }
        public string Label => Pack.DisplayName(App.Languages.Current.Locale);
        public override string ToString() => Label;
    }

    private void ReloadSkinList()
    {
        _syncing = true;
        try
        {
            var rows = App.Skins.Packs.Select(p => new SkinRow { Pack = p }).ToList();
            SkinList.ItemsSource = null;
            SkinList.ItemsSource = rows;
            SkinList.DisplayMemberPath = nameof(SkinRow.Label);
            SkinList.SelectedItem = rows.FirstOrDefault(r => r.Pack.Id == App.Skins.Current.Id);
            SkinIssues.Text = App.Skins.Issues.Count == 0
                ? ""
                : string.Join("\n", App.Skins.Issues.Select(i => $"{Path.GetFileName(i.File)}: {i.Reason}"));
            var warn = App.Skins.Current.Warnings;
            SkinWarn.Text = warn.Count == 0
                ? ""
                : string.Join("\n", warn.Select(w => w));
        }
        finally
        {
            _syncing = false;
        }
    }

    private void SkinList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || SkinList.SelectedItem is not SkinRow row) return;
        var pack = row.Pack;
        if (pack.Id == App.Skins.Current.Id) return;
        if (App.ApplySkin(pack.Id, out var error))
        {
            ReloadSkinList();
        }
        else if (!string.IsNullOrEmpty(error))
        {
            MessageBox.Show(string.Format(Loc["err.skin"], error), Loc["dlg.error.title"],
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RefreshSkins_Click(object sender, RoutedEventArgs e)
    {
        App.Skins.Refresh();
        if (!App.Skins.Packs.Any(p => p.Id == App.Skins.Current.Id)) App.Skins.Set("dark-pro");
        App.ApplySkin(App.Skins.Current.Id, out _);
        App.Log.Info("skin-refresh", ("count", App.Skins.Packs.Count), ("issues", App.Skins.Issues.Count));
        ReloadSkinList();
    }

    // ---------- 语言 / 皮肤文件夹 ----------

    private void OpenLanguageFolder_Click(object sender, RoutedEventArgs e) => OpenUserFolder(App.Paths.LanguageDirs, "open-lang-dir-failed");

    private void OpenSkinFolder_Click(object sender, RoutedEventArgs e) => OpenUserFolder(App.Paths.SkinDirs, "open-skin-dir-failed");

    private void OpenUserFolder(IReadOnlyList<string> dirs, string logEvent)
    {
        try
        {
            var dir = dirs.Count > 0 ? dirs[^1] : App.Paths.UserDir;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Log.Warn(logEvent, ("exception", ex.Message));
        }
    }

    // ---------- 环境 ----------

    private void RefreshEnvironment()
    {
        UpdateLogDirText();
        var sc = App.LastSelfCheck;
        if (sc is null)
        {
            EnvText.Text = Loc["settings.scanning"];
            return;
        }

        var lines = new List<string>();
        foreach (var item in sc.Items)
        {
            var state = item.Ok ? Loc["settings.env.ok"] : Loc["settings.env.missing"];
            lines.Add($"{item.Name}: {state} — {item.Detail}");
        }

        if (sc.Ffmpeg.Version is not null) lines.Add($"{Loc["settings.env.version"]}: {sc.Ffmpeg.Version}");
        if (sc.MissingEncoders.Count > 0)
            lines.Add(string.Format(Loc["settings.env.encodersMissing"], string.Join(", ", sc.MissingEncoders)));
        EnvText.Text = string.Join("\n", lines);
        UpdateLogDirText();
    }

    private void UpdateLogDirText()
    {
        if (LogDirText is null) return;
        LogDirText.Text = App.Paths.LogsDir;
    }

    private void ChangeLogDir_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = Loc["settings.storage.logDir"],
            InitialDirectory = Directory.Exists(App.Paths.LogsDir) ? App.Paths.LogsDir : App.Paths.BaseDir
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            Directory.CreateDirectory(dialog.FolderName);
            var probe = Path.Combine(dialog.FolderName, ".write-test");
            File.WriteAllText(probe, "1");
            File.Delete(probe);
        }
        catch
        {
            MessageBox.Show(this, Loc["settings.storage.invalid"], Loc["settings.title"]);
            return;
        }

        App.Prefs.LogDirectory = dialog.FolderName;
        try { App.Prefs.Save(App.Paths.PreferencesFile); App.Log.Info("log-dir-set", ("path", dialog.FolderName)); }
        catch (Exception ex) { App.Log.Warn("prefs-save-failed", ("exception", ex.Message)); }
        UpdateLogDirText();
    }

    private void OpenLogDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(App.Paths.LogsDir);
            Process.Start(new ProcessStartInfo { FileName = App.Paths.LogsDir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Log.Warn("open-log-dir-failed", ("exception", ex.Message));
        }
    }

    private async void RefreshEnv_Click(object sender, RoutedEventArgs e)
    {
        EnvText.Text = Loc["settings.scanning"];
        try
        {
            var result = await Task.Run(() => App.SelfCheck.Run(checkEncoders: true));
            App.LastSelfCheck = result;
            RefreshEnvironment();
            (Owner as MainWindow)?.OnSelfCheckReady(result);
            App.Log.Info("selfcheck-manual", ("ok", result.AllOk), ("missing", string.Join(",", result.MissingEncoders)));
        }
        catch (Exception ex)
        {
            App.Log.Error("selfcheck-manual-failed", ("exception", ex));
        }
    }

    // ---------- 关于 / 关闭 ----------

    private void UpdateAbout()
    {
        AboutVersion.Text = string.Format(Loc["settings.about.version"], AppInfo.Version);
        AboutBaseDir.Text = string.Format(Loc["settings.about.baseDir"], App.Paths.BaseDir);
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{App.Log.LogFilePath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Log.Error("open-logs-failed", ("exception", ex));
        }
    }

    private void RegisterShell_Click(object sender, RoutedEventArgs e)
    {
        var exe = Environment.ProcessPath ?? Path.Combine(App.Paths.BaseDir, "LiteCut.exe");
        var label = App.Languages["shell.openWith"];
        if (ShellIntegration.Register(exe, label, out var error))
        {
            App.Log.Info("shell-register", ("exe", exe));
            UpdateShellStatus(null);
        }
        else
        {
            App.Log.Error("shell-register-failed", ("exception", error));
            UpdateShellStatus(string.Format(App.Languages["settings.integrationFailed"], error));
        }
    }

    private void UnregisterShell_Click(object sender, RoutedEventArgs e)
    {
        if (ShellIntegration.Unregister(out var error))
        {
            App.Log.Info("shell-unregister");
            UpdateShellStatus(null);
        }
        else
        {
            App.Log.Error("shell-unregister-failed", ("exception", error));
            UpdateShellStatus(string.Format(App.Languages["settings.integrationFailed"], error));
        }
    }

    private void UpdateShellStatus(string? message)
    {
        var state = ShellIntegration.IsRegistered()
            ? App.Languages["settings.integrationOn"]
            : App.Languages["settings.integrationOff"];
        ShellStatusText.Text = message is null ? state : state + " · " + message;
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
