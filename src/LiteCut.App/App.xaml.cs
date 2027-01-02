using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using LiteCut.App.I18n;
using LiteCut.App.Themes;
using LiteCut.Core.Config;
using LiteCut.Core.Diagnostics;
using LiteCut.Core.I18n;
using LiteCut.Core.Logging;
using LiteCut.Core.Media;
using LiteCut.Core.Paths;
using LiteCut.Core.Skin;

namespace LiteCut.App;

public partial class App : Application
{
    public static AppPaths Paths { get; private set; } = null!;
    public static LogService Log { get; private set; } = null!;
    public static Preferences Prefs { get; private set; } = null!;
    public static LanguageService Languages { get; private set; } = null!;
    public static SkinService Skins { get; private set; } = null!;
    public static LocalizationSource Loc { get; private set; } = null!;
    public static SelfCheckService SelfCheck { get; private set; } = null!;
    public static MediaProbe? Probe { get; private set; }
    public static SelfCheckResult? LastSelfCheck { get; internal set; }
    public static List<string> StartupNotices { get; } = new();

    private static Mutex? _instanceMutex;
    private static readonly string InstanceSuffix = GetInstanceSuffix();
    private static string MutexName => "LiteCut.SingleInstance.v1" + InstanceSuffix;
    private static readonly string PipeName = "LiteCut.IPC" + InstanceSuffix;
    private readonly Stopwatch _watch = new();
    private bool _crashDialogVisible;

    /// <summary>自动化测试用：LITECUT_INSTANCE_SUFFIX 给单实例互斥体和命名管道加后缀，避免与用户正在运行的 LiteCut 冲突。</summary>
    private static string GetInstanceSuffix()
    {
        var raw = Environment.GetEnvironmentVariable("LITECUT_INSTANCE_SUFFIX");
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var clean = new string(raw.Where(char.IsLetterOrDigit).Take(24).ToArray());
        return clean.Length == 0 ? "" : "." + clean;
    }

    /// <summary>自动化测试用：LITECUT_WINDOW_X/Y/W/H 在首次 Show 前把窗口放到指定屏幕（DIP），且不抢焦点。</summary>
    private static bool TryReadTestWindowRect(out double x, out double y, out double w, out double h)
    {
        x = y = w = h = 0;
        var inv = CultureInfo.InvariantCulture;
        if (!double.TryParse(Environment.GetEnvironmentVariable("LITECUT_WINDOW_X"), NumberStyles.Float, inv, out x) ||
            !double.TryParse(Environment.GetEnvironmentVariable("LITECUT_WINDOW_Y"), NumberStyles.Float, inv, out y) ||
            !double.TryParse(Environment.GetEnvironmentVariable("LITECUT_WINDOW_W"), NumberStyles.Float, inv, out w) ||
            !double.TryParse(Environment.GetEnvironmentVariable("LITECUT_WINDOW_H"), NumberStyles.Float, inv, out h))
            return false;
        return w >= 640 && h >= 480;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        _watch.Start();
        _instanceMutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            TryForwardToExisting(e.Args);
            Shutdown();
            return;
        }

        var phases = new List<(string Name, long Ms)>();
        void Mark(string name) => phases.Add((name, _watch.ElapsedMilliseconds));

        base.OnStartup(e);
        Mark("base");
        var sessionId = "s" + Guid.NewGuid().ToString("N")[..8];
        Paths = new AppPaths(sessionId: sessionId);
        Log = new LogService(Paths);
        Mark("paths+log");
        Log.Info("app-paths",
            ("baseDir", Paths.BaseDir),
            ("userDir", Paths.UserDir),
            ("logsDir", Paths.LogsDir),
            ("languageDir", Paths.LanguageDir),
            ("skinDir", Paths.SkinDir),
            ("migratedLegacy", Paths.MigratedLegacy));
        DispatcherUnhandledException += OnDispatcherUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Fatal("appdomain-unhandled", ("exception", args.ExceptionObject as Exception),
                ("terminating", args.IsTerminating));
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("task-unobserved", ("exception", args.Exception));
            args.SetObserved();
        };

        Prefs = Preferences.Load(Paths.PreferencesFile, out var recovered, out var prefsError);
        Mark("prefs");
        if (recovered)
        {
            Log.Warn("preferences-recovered", ("error", prefsError));
        }

        // 日志目录可在设置里改（v0.2 UI-14）；改了就给日志/临时目录换一个新 AppPaths。
        if (!string.IsNullOrWhiteSpace(Prefs.LogDirectory) &&
            !string.Equals(Path.GetFullPath(Prefs.LogDirectory), Path.GetFullPath(Paths.LogsDir), StringComparison.OrdinalIgnoreCase))
        {
            var previous = Paths.LogsDir;
            Paths = new AppPaths(userDir: Paths.UserDir, sessionId: sessionId, logDir: Prefs.LogDirectory);
            Log = new LogService(Paths);
            Log.Info("log-dir-applied", ("from", previous), ("to", Paths.LogsDir));
        }

        Languages = new LanguageService(Paths.LanguageDirs);
        Languages.MissingKeyHandler = key =>
            Log.Warn("i18n-missing-key", ("key", key), ("locale", Languages.Current.Locale));
        if (!Languages.Set(Prefs.Language))
        {
            Log.Warn("language-unavailable", ("requested", Prefs.Language));
            Languages.Set("zh-CN");
            Prefs.Language = "zh-CN";
            StartupNotices.Add(Languages.Get("status.langFallback"));
        }

        Loc = new LocalizationSource(Languages);
        Mark("i18n");

        Skins = new SkinService(Paths.SkinDirs);
        foreach (var issue in Skins.Refresh())
            Log.Warn("skin-skipped", ("file", issue.File), ("reason", issue.Reason));
        Mark("skins");
        if (!Skins.Set(Prefs.Skin))
        {
            Log.Warn("skin-unavailable", ("requested", Prefs.Skin));
            Skins.Set("dark-pro");
            Prefs.Skin = "dark-pro";
            StartupNotices.Add(Languages.Get("status.skinFallback"));
        }

        ThemeManager.Apply(Skins.Current, Resources);
        Mark("theme");

        SelfCheck = new SelfCheckService(Paths);
        try
        {
            var ffmpeg = ToolLocator.FindExecutable("ffmpeg", new[] { Path.Combine(Paths.BaseDir, "tools", "ffmpeg") });
            if (ffmpeg is not null) Probe = new MediaProbe(ffmpeg);
        }
        catch (Exception ex)
        {
            Log.Warn("probe-init-failed", ("exception", ex));
        }
        var window = new MainWindow();
        if (TryReadTestWindowRect(out var testX, out var testY, out var testW, out var testH))
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = testX;
            window.Top = testY;
            window.Width = testW;
            window.Height = testH;
            window.ShowActivated = false;
        }
        Mark("window-ctor");
        MainWindow = window;
        window.Show();
        Mark("show");
        _watch.Stop();
        Log.Startup("startup",
            ("ms", _watch.ElapsedMilliseconds),
            ("skin", Skins.Current.Id),
            ("language", Languages.Current.Locale),
            ("baseDir", Paths.BaseDir));
        Log.Info("startup-phases", ("phases", string.Join(" ", phases.Select(p => $"{p.Name}={p.Ms}"))));

        var openArg = e.Args.FirstOrDefault(a => a.EndsWith(".lcproj", StringComparison.OrdinalIgnoreCase));
        if (openArg is not null && File.Exists(openArg))
        {
            try { window.OpenProjectFromPath(openArg); }
            catch (Exception ex) { Log.Error("cli-open-failed", ("path", openArg), ("exception", ex)); }
        }
        else
        {
            var mediaArgs = e.Args.Where(a => File.Exists(a) && !a.EndsWith(".lcproj", StringComparison.OrdinalIgnoreCase)).ToList();
            if (mediaArgs.Count > 0)
            {
                try { window.ImportFromShell(mediaArgs); }
                catch (Exception ex) { Log.Error("cli-import-failed", ("count", mediaArgs.Count), ("exception", ex)); }
            }
        }

        _ = RunSelfCheckAsync(window);
        StartPipeServer();
    }

    // ---------------- 单实例转发（v0.3 UI-4） ----------------

    private static void TryForwardToExisting(string[] args)
    {
        if (args.Length == 0) return;
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(800);
            using var writer = new StreamWriter(client);
            foreach (var arg in args) writer.WriteLine(arg);
            writer.WriteLine();
            writer.Flush();
        }
        catch
        {
            // 转发失败（旧版本实例/管道异常）时静默退出，避免卡住资源管理器。
        }
    }

    private void StartPipeServer()
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.None);
                    server.WaitForConnection();
                    using var reader = new StreamReader(server);
                    var files = new List<string>();
                    while (true)
                    {
                        var line = reader.ReadLine();
                        if (line is null || (line.Length == 0 && files.Count > 0)) break;
                        if (line.Length > 0 && File.Exists(line)) files.Add(line);
                    }

                    if (files.Count == 0) continue;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (MainWindow is MainWindow window)
                        {
                            window.ImportFromShell(files);
                            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                            window.Activate();
                        }
                    }));
                }
                catch
                {
                    Thread.Sleep(200);
                }
            }
        })
        {
            IsBackground = true,
            Name = "LiteCut.Ipc"
        };
        thread.Start();
    }

    private async Task RunSelfCheckAsync(MainWindow window)
    {
        try
        {
            var result = await Task.Run(() => SelfCheck.Run(checkEncoders: true)).ConfigureAwait(true);
            LastSelfCheck = result;
            Log.Info("selfcheck",
                ("ok", result.AllOk),
                ("ffmpeg", result.Ffmpeg.Found),
                ("ffprobe", result.Ffprobe.Found),
                ("writable", result.Writable),
                ("missingEncoders", string.Join(",", result.MissingEncoders)));
            window.OnSelfCheckReady(result);
        }
        catch (Exception ex)
        {
            Log.Error("selfcheck-failed", ("exception", ex));
        }
    }

    private void OnDispatcherUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            Log.Fatal("ui-unhandled", ("exception", e.Exception));
        }
        catch
        {
            // 日志不可用时也不能再抛
        }

        if (!_crashDialogVisible)
        {
            _crashDialogVisible = true;
            try
            {
                var title = Languages?.Get("dlg.error.title") ?? "Error";
                var body = Languages?.Get("dlg.error.body") ?? "Unexpected error.";
                MessageBox.Show($"{body}\n\n{Log.LogFilePath}", title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _crashDialogVisible = false;
            }
        }

        e.Handled = true;
    }

    public static event EventHandler<string>? SkinApplied;

    /// <summary>运行时换皮肤（SPEC §1.6）：只换令牌资源 + 记偏好，不重建窗口。</summary>
    public static bool ApplySkin(string id, out string? error)
    {
        error = null;
        if (!Skins.Set(id))
        {
            error = id;
            return false;
        }

        ThemeManager.Apply(Skins.Current, Current.Resources);
        Prefs.Skin = id;
        try
        {
            Prefs.Save(Paths.PreferencesFile);
        }
        catch (Exception ex)
        {
            Log.Warn("prefs-save-failed", ("exception", ex));
        }

        Log.Info("skin-switch", ("skin", id), ("builtin", Skins.Current.BuiltIn));
        SkinApplied?.Invoke(null, id);
        return true;
    }

    public static event EventHandler? PreviewSettingsChanged;

    /// <summary>
    /// 预览代理设置（来源 / 预设增删改序）变更后的统一出口：落盘（失败只记日志）+ 广播。
    /// 主窗快捷选择器与设置页列表都订阅 PreviewSettingsChanged，保证两处即时一致（Alpha_v0.9.2）。
    /// </summary>
    public static bool SavePreviewSettings()
    {
        var ok = true;
        try
        {
            Prefs.Save(Paths.PreferencesFile);
        }
        catch (Exception ex)
        {
            ok = false;
            Log.Warn("prefs-save-failed", ("exception", ex));
        }
        PreviewSettingsChanged?.Invoke(null, EventArgs.Empty);
        return ok;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            Prefs?.Save(Paths.PreferencesFile);
            Log?.Info("shutdown", ("code", e.ApplicationExitCode));
            Log?.Dispose();
        }
        catch
        {
            // 退出阶段忽略
        }

        base.OnExit(e);
    }
}
