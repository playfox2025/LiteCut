using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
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
        };
        Closed += (_, _) => App.Languages.Changed -= OnLanguageChanged;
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

    // ---------- 预览代理 ----------

    private void LoadProxySettings()
    {
        if (ProxyWidthBox is null) return;
        ReloadProxyPresets(null);
        FillProxyFieldsFromSelection();
        if (ProxyStatus is not null) ProxyStatus.Text = "";
    }

    private ProxyPreset? SelectedProxyPreset()
    {
        if (ProxyPresetCombo?.SelectedItem is ComboBoxItem { Tag: string id })
            return App.Prefs.ProxyPresets.FirstOrDefault(p => p.Id == id);
        return null;
    }

    private static string ProxyPresetLabel(ProxyPreset p) => $"{p.Name} · {p.Width}×{p.Height} @ {p.Fps} fps";

    private void ReloadProxyPresets(string? selectId)
    {
        if (ProxyPresetCombo is null) return;
        _syncing = true;
        try
        {
            ProxyPresetCombo.Items.Clear();
            foreach (var p in App.Prefs.ProxyPresets)
                ProxyPresetCombo.Items.Add(new ComboBoxItem { Content = ProxyPresetLabel(p), Tag = p.Id });
            var wanted = selectId ?? App.Prefs.ProxyPresetId;
            ProxyPresetCombo.SelectedItem = ProxyPresetCombo.Items.OfType<ComboBoxItem>()
                                                .FirstOrDefault(i => (string)i.Tag == wanted)
                                            ?? ProxyPresetCombo.Items[0];
        }
        finally { _syncing = false; }
    }

    private void FillProxyFieldsFromSelection()
    {
        var preset = SelectedProxyPreset();
        if (preset is null) return;
        ProxyNameBox.Text = preset.Name;
        ProxyWidthBox.Text = preset.Width.ToString(CultureInfo.InvariantCulture);
        ProxyHeightBox.Text = preset.Height.ToString(CultureInfo.InvariantCulture);
        ProxyFpsBox.Text = preset.Fps.ToString(CultureInfo.InvariantCulture);
    }

    private void ProxyPresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        FillProxyFieldsFromSelection();
        if (ProxyStatus is not null) ProxyStatus.Text = "";
    }

    private bool TryReadProxyFields(out int nw, out int nh, out int nf)
    {
        nw = nh = nf = 0;
        if (!int.TryParse(ProxyWidthBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) ||
            !int.TryParse(ProxyHeightBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) ||
            !int.TryParse(ProxyFpsBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var fps) ||
            w < ProxyService.MinWidth || w > ProxyService.MaxWidth ||
            h < ProxyService.MinHeight || h > ProxyService.MaxHeight ||
            fps < ProxyService.MinFps || fps > ProxyService.MaxFps)
        {
            return false;
        }
        nw = ProxyService.NormalizeDimension(w, ProxyService.DefaultWidth, ProxyService.MinWidth, ProxyService.MaxWidth);
        nh = ProxyService.NormalizeDimension(h, ProxyService.DefaultHeight, ProxyService.MinHeight, ProxyService.MaxHeight);
        nf = ProxyService.NormalizeFps(fps);
        return true;
    }

    private void SaveProxyPreferences()
    {
        var active = App.Prefs.ProxyPresets.FirstOrDefault(p => p.Id == App.Prefs.ProxyPresetId) ?? App.Prefs.ProxyPresets[0];
        App.Prefs.ProxyWidth = active.Width;
        App.Prefs.ProxyHeight = active.Height;
        App.Prefs.ProxyFps = active.Fps;
        try { App.Prefs.Save(App.Paths.PreferencesFile); }
        catch (Exception ex) { App.Log.Warn("prefs-save-failed", ("exception", ex.Message)); }
    }

    private void SaveProxy_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadProxyFields(out var nw, out var nh, out var nf))
        {
            ProxyStatus.Text = Loc["settings.proxy.invalid"];
            return;
        }
        var preset = SelectedProxyPreset();
        if (preset is null) return;
        var name = ProxyNameBox.Text.Trim();
        preset.Name = string.IsNullOrWhiteSpace(name) ? $"{nh}p" : name;
        preset.Width = nw;
        preset.Height = nh;
        preset.Fps = nf;
        App.Prefs.ProxyPresetId = preset.Id;
        SaveProxyPreferences();
        App.Log.Info("proxy-prefs-set", ("width", nw), ("height", nh), ("fps", nf));
        ReloadProxyPresets(preset.Id);
        FillProxyFieldsFromSelection();
        ProxyStatus.Text = string.Format(Loc["settings.proxy.applied"], nw, nh, nf);
    }

    private void AddProxyPreset_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadProxyFields(out var nw, out var nh, out var nf))
        {
            ProxyStatus.Text = Loc["settings.proxy.invalid"];
            return;
        }
        if (App.Prefs.ProxyPresets.Count >= 12)
        {
            ProxyStatus.Text = Loc["settings.proxy.max"];
            return;
        }
        var name = ProxyNameBox.Text.Trim();
        var preset = new ProxyPreset
        {
            Id = "custom-" + Guid.NewGuid().ToString("N")[..6],
            Name = string.IsNullOrWhiteSpace(name) ? $"{nh}p" : name,
            Width = nw,
            Height = nh,
            Fps = nf
        };
        App.Prefs.ProxyPresets.Add(preset);
        App.Prefs.ProxyPresetId = preset.Id;
        SaveProxyPreferences();
        App.Log.Info("proxy-preset-added", ("id", preset.Id), ("width", nw), ("height", nh), ("fps", nf));
        ReloadProxyPresets(preset.Id);
        FillProxyFieldsFromSelection();
        ProxyStatus.Text = string.Format(Loc["settings.proxy.added"], ProxyPresetLabel(preset));
    }

    private void DeleteProxyPreset_Click(object sender, RoutedEventArgs e)
    {
        var preset = SelectedProxyPreset();
        if (preset is null) return;
        if (App.Prefs.ProxyPresets.Count <= 1)
        {
            ProxyStatus.Text = Loc["settings.proxy.min"];
            return;
        }
        App.Prefs.ProxyPresets.Remove(preset);
        if (App.Prefs.ProxyPresets.All(p => p.Id != App.Prefs.ProxyPresetId))
            App.Prefs.ProxyPresetId = App.Prefs.ProxyPresets[0].Id;
        SaveProxyPreferences();
        App.Log.Info("proxy-preset-removed", ("id", preset.Id));
        ReloadProxyPresets(App.Prefs.ProxyPresetId);
        FillProxyFieldsFromSelection();
        ProxyStatus.Text = string.Format(Loc["settings.proxy.removed"], preset.Name);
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
