using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using WebView2Test.Helpers;
using WebView2Test.HostObjects;
using WebView2Test.Settings;

namespace WebView2Test
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        /// <summary>长按 ESC 退出全屏所需的时长（秒）。</summary>
        private const double EscHoldSeconds = 3;

        private AppSettings _appSettings;
        private WebViewSettings _webViewSettings;

        /// <summary>WebView2 默认桌面 UA，切回 PC 模式时用于还原。</summary>
        private string _defaultUserAgent = string.Empty;

        /// <summary>移动端特征伪装脚本 id，切回 PC 模式时移除。</summary>
        private string? _mobileScriptId;

        /// <summary>是否已挂上移动端 Client Hints 请求头覆写。</summary>
        private bool _mobileHeaderOverrideEnabled;

        /// <summary>是否已开启触摸模拟（鼠标拖动转成 touch 事件）。</summary>
        private bool _touchEmulationEnabled;

        /// <summary>移动端 UA 对应的 Chrome 主版本，用于生成 Sec-CH-UA。</summary>
        private string _mobileChromeMajor = "131";

        /// <summary>当前客户端形态（PC / Mobile）。</summary>
        private string _clientPlatform = UserAgentHelper.Pc;

        private NavigationToolWindow? _navTool;

        private readonly FullScreenHelper _fullScreen;
        private readonly DispatcherTimer _escTimer;
        private readonly Stopwatch _escHoldWatch = new();

        private KeyboardInputHook? _keyboardHook;
        private MouseInputHook? _mouseHook;
        private EscHintWindow? _escHintWindow;
        private bool _isEscHeld;

        /// <summary>内置 favicon，页面没有图标时回落使用。</summary>
        private readonly BitmapSource? _defaultIcon;

        /// <summary>请求序号，用于丢弃先发后至的过期图标。</summary>
        private int _iconRequest;

        /// <summary>本次导航是否已经同步过图标，避免重复刷新。</summary>
        private bool _iconAppliedForNavigation;

        /// <summary>任务栏 / 标题栏图标句柄，窗口关闭时统一释放。</summary>
        private readonly List<IntPtr> _iconHandles = new();

        /// <summary>是否处于无边框模式（F9 切换，同时隐藏导航栏）。</summary>
        private bool _isBorderHidden;

        private WindowState _prevWindowState;
        private WindowStyle _prevWindowStyle;
        private ResizeMode _prevResizeMode;

        public MainWindow()
        {
            _appSettings = ConfigHelper.GetSetting<AppSettings>();
            _webViewSettings = ConfigHelper.GetSetting<WebViewSettings>();

            InitializeComponent();

            _fullScreen = new FullScreenHelper(this);
            _escTimer = new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(40)
            };
            _escTimer.Tick += EscTimer_Tick;

            _defaultIcon = FaviconHelper.LoadDefault();
            if (_defaultIcon is not null)
            {
                Icon = _defaultIcon;
            }

            Closed += MainWindow_Closed;
            Deactivated += MainWindow_Deactivated;
            InitApp();
            Loaded += MainWindow_Loaded;
        }

        private void MainWindow_Closed(object? sender, EventArgs e)
        {
            _escTimer.Stop();
            _escHintWindow?.Close();
            _escHintWindow = null;
            _keyboardHook?.Dispose();
            _keyboardHook = null;
            _mouseHook?.Dispose();
            _mouseHook = null;
            WindowIconHelper.ReleaseAll(_iconHandles);
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            InstallKeyboardHook();
            InstallMouseHook();

            await InitWebViewAsync();

            if (_webViewSettings.DevelopmentMode)
            {
                _navTool = new NavigationToolWindow(this, webView);
                _navTool.Show();

                // F9 在导航栏创建前就按过的话，补上隐藏状态（必须放在 Show 之后，否则会被 Show 覆盖）
                if (_isBorderHidden)
                {
                    _navTool.SetHiddenByUser(true);
                }
            }
        }

        private void InitApp()
        {
            if (_appSettings.Width > 0)
            {
                this.Width = _appSettings.Width;
            }

            if (_appSettings.Height > 0)
            {
                this.Height = _appSettings.Height;
            }

            if (_appSettings.MinWidth > 0)
            {
                this.MinWidth = _appSettings.MinWidth;
            }

            if (_appSettings.MinHeight > 0)
            {
                this.MinHeight = _appSettings.MinHeight;
            }

            if (_appSettings.MaxWidth > 0)
            {
                this.MaxWidth = _appSettings.MaxWidth;
            }
            if (_appSettings.MaxHeight > 0)
            {
                this.MaxHeight = _appSettings.MaxHeight;
            }

            this.Title = _appSettings.Name;
        }

        private async Task InitWebViewAsync()
        {
            await webView.EnsureCoreWebView2Async(null);

            var core = webView.CoreWebView2;

            // 隐藏左下角链接地址预览（status bar）
            core.Settings.IsStatusBarEnabled = false;

            if (!_webViewSettings.DevelopmentMode)
            {
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            }

            // 先记下默认桌面 UA，供运行时切换 PC / 移动时还原
            _defaultUserAgent = core.Settings.UserAgent;
            _clientPlatform = UserAgentHelper.NormalizePlatform(_webViewSettings.Platform);

            var initialUserAgent = UserAgentHelper.Resolve(_webViewSettings, _defaultUserAgent);
            if (initialUserAgent is not null)
            {
                core.Settings.UserAgent = initialUserAgent;
            }

            if (UserAgentHelper.IsMobile(_clientPlatform))
            {
                // 注入脚本里的 UA 必须与请求头保持一致
                await EnableMobileEmulationAsync(
                    core,
                    initialUserAgent ?? UserAgentHelper.BuildMobile(_defaultUserAgent));
            }

            core.AddHostObjectToScript("FileApi", new FileApi());

            // 站点图标变化时同步到窗口 / 任务栏
            core.FaviconChanged += CoreWebView2_FaviconChanged;
            // 兜底：新页面没有 favicon 或未触发变化事件时，导航完成后同步（页面无图标则回落默认图标）
            core.NavigationStarting += CoreWebView2_NavigationStarting;
            core.NavigationCompleted += CoreWebView2_NavigationCompleted;
            // 拦截页面新开窗口（target=_blank / window.open），改为在当前 WebView 内导航
            core.NewWindowRequested += CoreWebView2_NewWindowRequested;

            core.Navigate(_webViewSettings.Domain);
        }

        // ===== PC / 移动端切换 =====

        /// <summary>当前客户端形态（PC / Mobile）。</summary>
        public string ClientPlatform => _clientPlatform;

        /// <summary>
        /// 切换客户端形态（开发模式联调用）。切换后重新加载页面，
        /// 使新 UA 与特征伪装生效。
        /// </summary>
        public async Task<string> SetClientPlatformAsync(string platform)
        {
            var core = webView.CoreWebView2;
            if (core is null)
            {
                return _clientPlatform;
            }

            platform = UserAgentHelper.NormalizePlatform(platform);

            if (UserAgentHelper.IsMobile(platform))
            {
                var mobileUserAgent = UserAgentHelper.BuildMobile(_defaultUserAgent);
                core.Settings.UserAgent = mobileUserAgent;
                await EnableMobileEmulationAsync(core, mobileUserAgent);
            }
            else
            {
                core.Settings.UserAgent = _defaultUserAgent;
                DisableMobileEmulation(core);
            }

            _clientPlatform = platform;
            core.Reload();
            return _clientPlatform;
        }

        /// <summary>在 PC / 移动之间切换。</summary>
        public Task<string> ToggleClientPlatformAsync()
        {
            var next = UserAgentHelper.IsMobile(_clientPlatform)
                ? UserAgentHelper.Pc
                : UserAgentHelper.Mobile;

            return SetClientPlatformAsync(next);
        }

        private async Task EnableMobileEmulationAsync(CoreWebView2 core, string userAgent)
        {
            await AddMobileEmulationScriptAsync(core, userAgent);
            AddMobileHeaderOverride(core, userAgent);
            await EnableTouchEmulationAsync(core);
        }

        /// <summary>
        /// 在文档创建阶段注入移动端特征脚本。
        /// 脚本里的 UA 必须和请求头 / Settings.UserAgent 保持一致。
        /// </summary>
        private async Task AddMobileEmulationScriptAsync(CoreWebView2 core, string userAgent)
        {
            if (_mobileScriptId is not null)
            {
                return;
            }

            var script = MobileEmulationScript.Build(userAgent);

            _mobileScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
        }

        private void DisableMobileEmulation(CoreWebView2 core)
        {
            RemoveMobileEmulationScript(core);
            RemoveMobileHeaderOverride(core);
            _ = DisableTouchEmulationAsync(core);
        }

        private void RemoveMobileEmulationScript(CoreWebView2 core)
        {
            if (_mobileScriptId is null)
            {
                return;
            }

            core.RemoveScriptToExecuteOnDocumentCreated(_mobileScriptId);
            _mobileScriptId = null;
        }

        // ===== 移动端触摸模拟 =====

        /// <summary>
        /// 开启触摸模拟：把鼠标拖动转换成 touch 事件，移动站点才能按触摸逻辑滚动和交互。
        /// 通过 DevTools Protocol 实现（等价于 Chrome DevTools 的设备模式）。
        /// </summary>
        private async Task EnableTouchEmulationAsync(CoreWebView2 core)
        {
            if (_touchEmulationEnabled)
            {
                return;
            }

            await ApplyTouchEmulationAsync(core);
        }

        /// <summary>
        /// 实际下发触摸模拟设置。导航后补一次可防止模拟被重置；
        /// 重复下发是幂等的，失败只降级为普通鼠标行为。
        /// </summary>
        private async Task ApplyTouchEmulationAsync(CoreWebView2 core)
        {
            try
            {
                await core.CallDevToolsProtocolMethodAsync(
                    "Emulation.setTouchEmulationEnabled",
                    """{"enabled":true,"maxTouchPoints":5}""");

                await core.CallDevToolsProtocolMethodAsync(
                    "Emulation.setEmitTouchEventsForMouse",
                    """{"enabled":true,"configuration":"mobile"}""");

                _touchEmulationEnabled = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"开启触摸模拟失败：{ex.Message}");
            }
        }

        private async Task DisableTouchEmulationAsync(CoreWebView2 core)
        {
            if (!_touchEmulationEnabled)
            {
                return;
            }

            _touchEmulationEnabled = false;

            try
            {
                await core.CallDevToolsProtocolMethodAsync(
                    "Emulation.setEmitTouchEventsForMouse",
                    """{"enabled":false}""");

                await core.CallDevToolsProtocolMethodAsync(
                    "Emulation.setTouchEmulationEnabled",
                    """{"enabled":false}""");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"关闭触摸模拟失败：{ex.Message}");
            }
        }

        // ===== 移动端 Client Hints 请求头覆写 =====

        /// <summary>
        /// 只改 UA 时，浏览器自动附加的 Client Hints（Sec-CH-UA-Mobile / Sec-CH-UA-Platform）
        /// 仍然报告桌面端，按 UA-CH 判断的服务端会继续返回 PC 页面。这里统一改成移动端。
        /// </summary>
        private void AddMobileHeaderOverride(CoreWebView2 core, string userAgent)
        {
            _mobileChromeMajor = UserAgentHelper.ChromeVersion(userAgent).Split('.')[0];

            if (_mobileHeaderOverrideEnabled)
            {
                return;
            }

            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += CoreWebView2_WebResourceRequested;
            _mobileHeaderOverrideEnabled = true;
        }

        private void RemoveMobileHeaderOverride(CoreWebView2 core)
        {
            if (!_mobileHeaderOverrideEnabled)
            {
                return;
            }

            core.WebResourceRequested -= CoreWebView2_WebResourceRequested;
            core.RemoveWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            _mobileHeaderOverrideEnabled = false;
        }

        private void CoreWebView2_WebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            if (!e.Request.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var headers = e.Request.Headers;
            var major = _mobileChromeMajor;

            headers.SetHeader("Sec-CH-UA",
                $"\"Chromium\";v=\"{major}\", \"Not_A Brand\";v=\"24\", \"Google Chrome\";v=\"{major}\"");
            headers.SetHeader("Sec-CH-UA-Mobile", "?1");
            headers.SetHeader("Sec-CH-UA-Platform", "\"Android\"");

            // 高熵提示只有站点显式声明 Accept-CH 时才会出现，仅在其存在时保持一致
            SetHeaderIfPresent(headers, "Sec-CH-UA-Platform-Version", "\"14.0.0\"");
            SetHeaderIfPresent(headers, "Sec-CH-UA-Model", "\"Pixel 8\"");
            SetHeaderIfPresent(headers, "Sec-CH-UA-Arch", "\"\"");
            SetHeaderIfPresent(headers, "Sec-CH-UA-Bitness", "\"\"");
        }

        private static void SetHeaderIfPresent(
            CoreWebView2HttpRequestHeaders headers,
            string name,
            string value)
        {
            if (headers.Contains(name))
            {
                headers.SetHeader(name, value);
            }
        }

        private void CoreWebView2_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
        {
            // 每次导航重新开始，允许本次导航再同步一次图标
            _iconAppliedForNavigation = false;
        }

        /// <summary>
        /// 拦截页面新开窗口（target=_blank / window.open），改为在当前 WebView 内导航，
        /// 避免弹出独立的 WebView2 窗口。
        /// </summary>
        private void CoreWebView2_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            e.Handled = true;

            var uri = e.Uri;
            if (string.IsNullOrEmpty(uri) ||
                uri.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
            {
                // 无地址的 window.open（about:blank）保持当前页面不动
                return;
            }

            webView.CoreWebView2.Navigate(uri);
        }

        // ===== F11 全屏 / 长按 ESC 3 秒退出 =====

        /// <summary>
        /// 安装低级键盘钩子。WebView2 获得焦点后 WPF 收不到键盘事件，钩子负责捕获 F11 / ESC；
        /// 安装失败时退化为窗口自身的键盘事件。
        /// </summary>
        private void InstallKeyboardHook()
        {
            var hook = new KeyboardInputHook
            {
                KeyDownFilter = HandleHotkeyDown,
                KeyUpFilter = HandleHotkeyUp
            };

            if (hook.TryInstall())
            {
                _keyboardHook = hook;
                return;
            }

            hook.Dispose();

            PreviewKeyDown += MainWindow_PreviewKeyDown;
            PreviewKeyUp += MainWindow_PreviewKeyUp;
        }

        /// <summary>
        /// 安装低级鼠标钩子。触摸模拟开启后 Chromium 会把侧键当触摸处理，
        /// 这里接管 XBUTTON1 / XBUTTON2 并转发为后退 / 前进。
        /// </summary>
        private void InstallMouseHook()
        {
            var hook = new MouseInputHook
            {
                XButtonFilter = HandleXButton
            };

            if (hook.TryInstall())
            {
                _mouseHook = hook;
                return;
            }

            hook.Dispose();
        }

        /// <summary>
        /// 鼠标侧键：返回 true 表示吞掉。仅触摸模拟开启（移动端）时接管，
        /// PC 模式保持 Chromium 原生行为。按下只吞掉不导航，抬起才执行一次，
        /// 避免按住期间连续后退两页。
        /// </summary>
        private bool HandleXButton(bool isForward, bool isDown)
        {
            if (!_touchEmulationEnabled)
            {
                return false;
            }

            if (isDown)
            {
                // 吞掉按下事件，避免 Chromium 再走触摸路径；导航留给抬起
                return true;
            }

            var core = webView.CoreWebView2;
            if (core is null)
            {
                return false;
            }

            if (isForward ? core.CanGoForward : core.CanGoBack)
            {
                // 不在钩子回调里直接导航，避免阻塞低级钩子
                Dispatcher.BeginInvoke(() =>
                {
                    if (isForward)
                    {
                        core.GoForward();
                    }
                    else
                    {
                        core.GoBack();
                    }
                });
            }

            return true;
        }

        private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (HandleHotkeyDown(e.Key))
            {
                e.Handled = true;
            }
        }

        private void MainWindow_PreviewKeyUp(object sender, KeyEventArgs e)
        {
            if (HandleHotkeyUp(e.Key))
            {
                e.Handled = true;
            }
        }

        /// <summary>
        /// 快捷键按下：F11 切换全屏；全屏中 ESC 开始 3 秒长按计时。
        /// 返回 true 表示吞掉按键，不再传给网页。
        /// </summary>
        private bool HandleHotkeyDown(Key key)
        {
            switch (key)
            {
                case Key.F11:
                    ToggleFullScreen();
                    return true;

                case Key.F9:
                    ToggleBorderlessMode();
                    return true;

                case Key.Escape when _fullScreen.IsFullScreen:
                    BeginEscHold();
                    return true;

                default:
                    return false;
            }
        }

        /// <summary>
        /// 快捷键抬起：长按 ESC 中途松手则取消退出全屏。
        /// </summary>
        private bool HandleHotkeyUp(Key key)
        {
            if (key != Key.Escape || !_isEscHeld)
            {
                return false;
            }

            EndEscHold();
            return true;
        }

        private void MainWindow_Deactivated(object? sender, EventArgs e)
        {
            // 窗口失焦时中断长按，避免切走后还在后台倒计时
            if (_isEscHeld)
            {
                EndEscHold();
            }
        }

        // ===== F9 无边框 + 隐藏导航栏 =====

        /// <summary>
        /// 切换无边框模式：隐藏窗口边框并隐藏导航栏 / 悬浮球。
        /// 全屏状态下只切换导航栏，不动全屏与边框状态。
        /// </summary>
        private void ToggleBorderlessMode()
        {
            // 最小化时不做处理，避免改样式把窗口弹回来
            if (WindowState == WindowState.Minimized)
            {
                return;
            }

            if (_fullScreen.IsFullScreen)
            {
                _navTool?.SetHiddenByUser(!(_navTool.IsHiddenByUser));
                return;
            }

            if (_isBorderHidden)
            {
                ExitBorderless();
            }
            else
            {
                EnterBorderless();
            }
        }

        private void EnterBorderless()
        {
            _prevWindowState = WindowState;
            _prevWindowStyle = WindowStyle;
            _prevResizeMode = ResizeMode;

            // 先回到普通状态，避免最大化状态下改样式导致位置偏移
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            _isBorderHidden = true;

            if (_prevWindowState == WindowState.Maximized)
            {
                WindowState = WindowState.Maximized;
            }

            // 重算非客户区，避免残留旧边框
            WindowStyleHelper.RefreshFrame(this);

            _navTool?.SetHiddenByUser(true);
        }

        private void ExitBorderless()
        {
            WindowStyle = _prevWindowStyle;
            ResizeMode = _prevResizeMode;
            _isBorderHidden = false;

            // 还原成普通状态再恢复最大化，让系统按新边框样式重算窗口区域
            WindowState = WindowState.Normal;
            if (_prevWindowState == WindowState.Maximized)
            {
                WindowState = WindowState.Maximized;
            }

            WindowStyleHelper.RefreshFrame(this);

            _navTool?.SetHiddenByUser(false);
        }

        private void ToggleFullScreen()
        {
            if (_fullScreen.IsFullScreen)
            {
                ExitFullScreen();
            }
            else
            {
                EnterFullScreen();
            }
        }

        private void EnterFullScreen()
        {
            if (_fullScreen.IsFullScreen)
            {
                return;
            }

            EndEscHold();
            _fullScreen.Enter();
        }

        private void ExitFullScreen()
        {
            EndEscHold();

            if (_fullScreen.IsFullScreen)
            {
                _fullScreen.Exit();
            }
        }

        private void BeginEscHold()
        {
            // 键盘自动重复会多次触发 KeyDown，只认第一次
            if (_isEscHeld)
            {
                return;
            }

            _isEscHeld = true;
            _escHoldWatch.Restart();

            _escHintWindow ??= new EscHintWindow();
            _escHintWindow.SetProgress(0);
            _escHintWindow.ShowFor(this);

            _escTimer.Start();
        }

        private void EndEscHold()
        {
            _escTimer.Stop();
            _escHoldWatch.Reset();
            _isEscHeld = false;
            _escHintWindow?.Hide();
        }

        private void EscTimer_Tick(object? sender, EventArgs e)
        {
            if (!_isEscHeld)
            {
                EndEscHold();
                return;
            }

            var progress = _escHoldWatch.Elapsed.TotalSeconds / EscHoldSeconds;
            _escHintWindow?.SetProgress(progress);

            if (progress >= 1)
            {
                ExitFullScreen();
            }
        }

        private async void CoreWebView2_FaviconChanged(object? sender, object e)
        {
            await UpdateWindowIconAsync();
        }

        private async void CoreWebView2_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {

            // 移动端导航后补一次触摸模拟，防止跨文档导航后模拟被重置
            if (UserAgentHelper.IsMobile(_clientPlatform))
            {
                var core = webView.CoreWebView2;
                if (core is not null)
                {
                    await ApplyTouchEmulationAsync(core);
                }
            }

            if (_iconAppliedForNavigation)
            {
                return;
            }

            await UpdateWindowIconAsync();
        }

        /// <summary>
        /// 读取当前页面 favicon 并应用到窗口图标（同时影响标题栏、任务栏、Alt+Tab）。
        /// </summary>
        private async Task UpdateWindowIconAsync()
        {
            var core = webView.CoreWebView2;
            if (core is null)
            {
                return;
            }

            var request = ++_iconRequest;
            Stream? stream = null;

            try
            {
                stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);

                // 期间又发生了新的导航 / 图标变化，丢弃这次结果
                if (request != _iconRequest)
                {
                    return;
                }

                ApplyIcon(FaviconHelper.FromStream(stream) ?? _defaultIcon);
                _iconAppliedForNavigation = true;
            }
            catch (Exception)
            {
                // WebView 已关闭或取不到图标，保持当前图标
            }
            finally
            {
                stream?.Dispose();
            }
        }

        /// <summary>
        /// 应用窗口图标：Window.Icon 负责标题栏，WM_SETICON 负责任务栏与 Alt+Tab。
        /// </summary>
        private void ApplyIcon(BitmapSource? image)
        {
            if (image is null)
            {
                return;
            }

            Icon = image;
            WindowIconHelper.Apply(this, image, _iconHandles);
        }
    }
}
