using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace BigClockApp
{
    public static class Program
    {
        private static Mutex _mutex;

        [STAThread]
        public static void Main()
        {
            bool createdNew;
            _mutex = new Mutex(true, @"Local\BigClock_Floating_ZhuanZ_v1", out createdNew);
            if (!createdNew) return;

            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            var clock = new ClockWindow(app);
            app.Run(clock.Window);
            GC.KeepAlive(_mutex);
        }
    }

    public class ClockWindow
    {
        public Window Window;

        private TextBlock _time, _seconds, _date;
        private Border _card, _accent, _panel;
        private StackPanel _contentPanel;
        private Button _close;
        private DispatcherTimer _timer;
        private DispatcherTimer _hideTimer;
        private ContextMenu _menu;
        private MenuItem _miSeconds, _miDate, _miLock, _miTopmost, _miAuto, _miOpacity, _miReset;
        private Slider _opacitySlider;
        private TextBlock _opacityValue, _hint;
        private Border[] _grips;
        private bool _syncingUi;

        // 边 / 角拖动缩放的现场状态
        private bool _resizing;
        private string _resizeDir;
        private Border _resizeGrip;
        private Point _resizeStartMouse;
        private double _resizeStartScale, _resizeStartLeft, _resizeStartTop;
        private double _resizeStartW, _resizeStartH, _resizeStartRight, _resizeStartBottom;
        private double _resizeCardW, _resizeCardH;

        private const double BaseTime = 150;
        private const double BaseSeconds = 46;
        private const double BaseDate = 23;
        private const double MinScale = 0.6;
        private const double MaxScale = 1.8;
        private const double MinOpacity = 0.30;
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunName = "BigClock";

        private double _scale = 1.0;
        private bool _showSeconds = true;
        private bool _showDate = true;
        private bool _locked = false;
        private bool _topmost = true;
        private double _opacity = 1.0;

        private bool _hasPos = false;
        private double _left = 0, _top = 0;

        private readonly string _settingsPath;
        private readonly string _exePath;

        private static readonly double[] OpacitySteps = new double[] { 1.0, 0.92, 0.84, 0.76, 0.68, 0.60, 0.52, 0.44, 0.36 };
        private static readonly string[] WeekNames = new string[] { "日", "一", "二", "三", "四", "五", "六" };

        public ClockWindow(Application app)
        {
            _exePath = Assembly.GetExecutingAssembly().Location;
            _settingsPath = Path.Combine(Path.GetDirectoryName(_exePath), "settings.ini");
            LoadSettings();

            string xaml;
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ui.xaml"))
            using (var r = new StreamReader(s, Encoding.UTF8))
            {
                xaml = r.ReadToEnd();
            }

            Window = (Window)XamlReader.Parse(xaml);

            // 菜单不在窗口可视化树里，把隐式样式提升到应用级
            foreach (var key in Window.Resources.Keys)
            {
                app.Resources[key] = Window.Resources[key];
            }

            _time = (TextBlock)Window.FindName("TimeText");
            _seconds = (TextBlock)Window.FindName("SecondsText");
            _date = (TextBlock)Window.FindName("DateText");
            _card = (Border)Window.FindName("Card");
            _accent = (Border)Window.FindName("AccentLine");
            _close = (Button)Window.FindName("CloseBtn");
            _panel = (Border)Window.FindName("ControlPanel");
            _contentPanel = (StackPanel)Window.FindName("ContentPanel");
            _opacitySlider = (Slider)Window.FindName("OpacitySlider");
            _opacityValue = (TextBlock)Window.FindName("OpacityValue");
            _hint = (TextBlock)Window.FindName("HintText");

            _grips = new Border[]
            {
                (Border)Window.FindName("GripT"), (Border)Window.FindName("GripB"),
                (Border)Window.FindName("GripL"), (Border)Window.FindName("GripR"),
                (Border)Window.FindName("GripTL"), (Border)Window.FindName("GripTR"),
                (Border)Window.FindName("GripBL"), (Border)Window.FindName("GripBR")
            };
            foreach (Border g in _grips)
            {
                g.MouseLeftButtonDown += OnGripMouseDown;
                g.MouseMove += OnGripMouseMove;
                g.MouseLeftButtonUp += OnGripMouseUp;
                g.LostMouseCapture += OnGripLostCapture;
            }

            Window.Topmost = _topmost;
            _card.Opacity = _opacity;

            BuildMenu();
            _card.ContextMenu = _menu;

            _card.MouseLeftButtonDown += OnCardMouseDown;
            _card.MouseWheel += OnCardMouseWheel;
            _card.MouseEnter += OnCardMouseEnter;
            _card.MouseLeave += OnCardMouseLeave;
            _panel.MouseEnter += delegate { StopHideTimer(); };
            _panel.MouseLeave += delegate { ScheduleHideControls(); };
            _close.MouseEnter += delegate { UpdateCloseButton(); };
            _close.MouseLeave += delegate { UpdateCloseButton(); };
            _close.Click += delegate { Window.Close(); };

            _opacitySlider.ValueChanged += OnOpacitySliderChanged;

            _hideTimer = new DispatcherTimer(DispatcherPriority.Input);
            _hideTimer.Interval = TimeSpan.FromMilliseconds(320);
            _hideTimer.Tick += OnHideTimerTick;

            Window.Loaded += OnLoaded;
            Window.Closing += OnClosing;

            ApplyScale();
            ApplyVisibility();
            SyncMenu();
            SyncSliders();
            ApplyGripLock();

            UpdateClock();
            _timer = new DispatcherTimer(DispatcherPriority.Render);
            _timer.Interval = TimeSpan.FromMilliseconds(100);
            _timer.Tick += delegate { UpdateClock(); };
            _timer.Start();
        }

        // ------------------------------------------------------------------ 界面

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_hasPos && IsOnScreen(_left, _top))
            {
                Window.Left = _left;
                Window.Top = _top;
            }
            else
            {
                MoveToTopRight();
            }

#if DIAG_SHOW_CONTROLS
            // 仅界面自检用：展开控制条，可选自动设置滑杆值验证联动
            ShowControls();
            if (Environment.GetEnvironmentVariable("BIGCLOCK_DIAG_TEST") == "1")
            {
                _opacitySlider.Value = 60;
            }
            string diagResize = Environment.GetEnvironmentVariable("BIGCLOCK_DIAG_RESIZE");
            if (!string.IsNullOrEmpty(diagResize)) SimulateResize(diagResize);
#endif
        }

#if DIAG_SHOW_CONTROLS
        private void SimulateResize(string spec)
        {
            string[] parts = spec.Split(':');
            string dir = parts[0];
            double dx = double.Parse(parts[1], CultureInfo.InvariantCulture);
            double dy = double.Parse(parts[2], CultureInfo.InvariantCulture);
            Window.UpdateLayout();
            double w0 = Window.ActualWidth, h0 = Window.ActualHeight, l0 = Window.Left, t0 = Window.Top, s0 = _scale;
            _resizeDir = dir;
            _resizeStartScale = s0;
            _resizeStartLeft = l0;
            _resizeStartTop = t0;
            _resizeStartW = w0;
            _resizeStartH = h0;
            _resizeStartRight = l0 + w0;
            _resizeStartBottom = t0 + h0;
            _resizeCardW = _card.ActualWidth;
            _resizeCardH = _card.ActualHeight;
            ApplyResizeDelta(dx, dy);
            string report = string.Format(CultureInfo.InvariantCulture,
                "dir={0} dx={1} dy={2}\nbefore: scale={3} L={4} T={5} R={6} B={7} W={8} H={9} cardW={10} cardH={11}\nafter: scale={12} L={13} T={14} R={15} B={16} W={17} H={18} cardW={19} cardH={20}\n",
                dir, dx, dy, s0, l0, t0, l0 + w0, t0 + h0, w0, h0, _resizeCardW, _resizeCardH,
                _scale, Window.Left, Window.Top, Window.Left + Window.ActualWidth, Window.Top + Window.ActualHeight,
                Window.ActualWidth, Window.ActualHeight, _card.ActualWidth, _card.ActualHeight);
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "bigclock_diag.txt"), report, Encoding.UTF8);
            SaveSettings();
        }
#endif

        private bool IsOnScreen(double left, double top)
        {
            double vl = SystemParameters.VirtualScreenLeft;
            double vt = SystemParameters.VirtualScreenTop;
            double vw = SystemParameters.VirtualScreenWidth;
            double vh = SystemParameters.VirtualScreenHeight;
            return left > vl - 80 && left < vl + vw - 120 && top > vt - 20 && top < vt + vh - 100;
        }

        private void MoveToTopRight()
        {
            Rect wa = SystemParameters.WorkArea;
            double w = Window.ActualWidth > 0 ? Window.ActualWidth : Window.Width;
            Window.Left = wa.Right - w - 24;
            Window.Top = wa.Top + 12;
        }

        private void UpdateCloseButton()
        {
            if (_close == null) return;
            bool overClose = _close.IsMouseOver;
            bool visible = overClose || _card.IsMouseOver;
            _close.Opacity = overClose ? 1.0 : (visible ? 0.5 : 0.0);
        }

        private void UpdateClock()
        {
            DateTime now = DateTime.Now;
            string t = now.ToString("HH:mm", CultureInfo.InvariantCulture);
            string s = now.ToString("ss", CultureInfo.InvariantCulture);
            if (_time.Text != t) _time.Text = t;
            if (_seconds.Text != s) _seconds.Text = s;
            string d = now.ToString("yyyy年M月d日", CultureInfo.InvariantCulture) + " · 星期" + WeekNames[(int)now.DayOfWeek];
            if (_date.Text != d) _date.Text = d;
        }

        private void ApplyScale()
        {
            double p = _scale;
            _time.FontSize = BaseTime * p;
            _seconds.FontSize = BaseSeconds * p;
            _seconds.Margin = new Thickness(12 * p, 0, 0, 25 * p);
            _date.FontSize = BaseDate * Math.Max(0.72, p);
            _contentPanel.Margin = new Thickness(56 * p, 26 * p, 56 * p, 34 * p);
            _card.CornerRadius = new CornerRadius(34 * Math.Min(1.25, Math.Max(0.8, p)));
            _accent.Width = 64 * Math.Max(0.8, p);
            _accent.Margin = new Thickness(0, 2 * p, 0, 15 * p);
            _close.Margin = new Thickness(0, 31, 10, 0);
        }

        private void ApplyVisibility()
        {
            _seconds.Visibility = _showSeconds ? Visibility.Visible : Visibility.Collapsed;
            _date.Visibility = _showDate ? Visibility.Visible : Visibility.Collapsed;
        }

        // 放大后如果超出屏幕边界，自动把窗口推回屏幕内（贴右边缘时会向左扩展）
        private void EnsureVisibleAfterLayout()
        {
            Window.Dispatcher.BeginInvoke(new Action(delegate { ClampToScreen(true, true); }), DispatcherPriority.Background);
        }

        // 悬停面板展开只改变高度，只在垂直方向兜底，避免时钟无故横向跳动
        private void EnsurePanelVisibleAfterLayout()
        {
            Window.Dispatcher.BeginInvoke(new Action(delegate { ClampToScreen(false, true); }), DispatcherPriority.Background);
        }

        private void ClampToScreen(bool horizontal, bool vertical)
        {
            double w = Window.ActualWidth;
            double h = Window.ActualHeight;
            if (w <= 0 || h <= 0) return;
            double vl = SystemParameters.VirtualScreenLeft;
            double vt = SystemParameters.VirtualScreenTop;
            double vw = SystemParameters.VirtualScreenWidth;
            double vh = SystemParameters.VirtualScreenHeight;
            double nl = Window.Left;
            double nt = Window.Top;
            const double shadow = 28;
            double shadowBottom = _panel.Visibility == Visibility.Visible ? 22 : shadow;
            if (horizontal)
            {
                if (nl + w - shadow > vl + vw) nl -= (nl + w - shadow) - (vl + vw);
                if (nl + shadow < vl) nl += vl - (nl + shadow);
            }
            if (vertical)
            {
                if (nt + h - shadowBottom > vt + vh) nt -= (nt + h - shadowBottom) - (vt + vh);
                if (nt + shadow < vt) nt += vt - (nt + shadow);
            }
            bool moved = Math.Abs(nl - Window.Left) > 0.1 || Math.Abs(nt - Window.Top) > 0.1;
            if (Math.Abs(nl - Window.Left) > 0.1) Window.Left = nl;
            if (Math.Abs(nt - Window.Top) > 0.1) Window.Top = nt;
            _left = Window.Left;
            _top = Window.Top;
            _hasPos = true;
            if (moved) SaveSettings();
        }

        private void AdjustScale(double delta)
        {
            double ns = Math.Round((_scale + delta) * 10) / 10.0;
            if (ns < MinScale) ns = MinScale;
            if (ns > MaxScale) ns = MaxScale;
            if (Math.Abs(ns - _scale) < 0.001) return;
            _scale = ns;
            ApplyScale();
            SyncSliders();
            EnsureVisibleAfterLayout();
            SaveSettings();
        }

        private void CycleOpacity()
        {
            int idx = 0;
            double best = double.MaxValue;
            for (int i = 0; i < OpacitySteps.Length; i++)
            {
                double diff = Math.Abs(OpacitySteps[i] - _opacity);
                if (diff < best) { best = diff; idx = i; }
            }
            _opacity = OpacitySteps[(idx + 1) % OpacitySteps.Length];
            _card.Opacity = _opacity;
            UpdateOpacityLabel();
            SyncOpacitySlider();
            SaveSettings();
        }

        private void UpdateOpacityLabel()
        {
            int pct = (int)Math.Round(_opacity * 100);
            if (_miOpacity != null)
                _miOpacity.Header = "不透明度  " + pct + "%";
            if (_opacityValue != null)
                _opacityValue.Text = pct + "%";
        }

        private void SyncOpacitySlider()
        {
            if (_opacitySlider == null) return;
            _syncingUi = true;
            try
            {
                _opacitySlider.Value = Math.Round(_opacity * 100);
            }
            finally
            {
                _syncingUi = false;
            }
        }

        private void SyncSliders()
        {
            if (_opacitySlider == null) return;
            _syncingUi = true;
            try
            {
                _opacitySlider.Value = Math.Round(_opacity * 100);
            }
            finally
            {
                _syncingUi = false;
            }
            _opacityValue.Text = Math.Round(_opacity * 100) + "%";
        }

        // ------------------------------------------------------------------ 悬停滑杆

        private void OnCardMouseEnter(object sender, MouseEventArgs e)
        {
            UpdateCloseButton();
            ShowControls();
        }

        private void OnCardMouseLeave(object sender, MouseEventArgs e)
        {
            UpdateCloseButton();
            ScheduleHideControls();
        }

        private void ShowControls()
        {
            StopHideTimer();
            SetGripsVisible(true);
            if (_panel.Visibility != Visibility.Visible)
            {
                SyncSliders();
                _panel.Visibility = Visibility.Visible;
                if (Window.IsLoaded) EnsurePanelVisibleAfterLayout();
            }
        }

        private void StopHideTimer()
        {
            if (_hideTimer != null) _hideTimer.Stop();
        }

        private void ScheduleHideControls()
        {
            if (_hideTimer == null) return;
            _hideTimer.Stop();
            _hideTimer.Start();
        }

        private void OnHideTimerTick(object sender, EventArgs e)
        {
            _hideTimer.Stop();
            if (_card.IsMouseOver || _panel.IsMouseOver) return;
            // 调整大小 / 拖动滑杆期间不能收起
            if (_resizing || _opacitySlider.IsMouseCaptured)
            {
                _hideTimer.Start();
                return;
            }
            // 右键菜单打开期间保持显示，菜单关掉后再收起
            if (_menu != null && _menu.IsOpen)
            {
                _hideTimer.Start();
                return;
            }
            _panel.Visibility = Visibility.Collapsed;
            SetGripsVisible(false);
        }

        private void SetGripsVisible(bool visible)
        {
            if (_grips == null) return;
            double target = (visible && !_locked) ? 1.0 : 0.0;
            foreach (Border g in _grips) g.Opacity = target;
        }

        private void ApplyGripLock()
        {
            if (_grips == null) return;
            foreach (Border g in _grips) g.IsHitTestVisible = !_locked;
            if (_locked) SetGripsVisible(false);
            if (_hint != null)
                _hint.Text = _locked ? "已锁定 · 右键解锁后可拖边角缩放" : "拖动四角或四边可缩放";
        }

        private void OnOpacitySliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_syncingUi) return;
            double no = Math.Round(e.NewValue) / 100.0;
            if (no < MinOpacity) no = MinOpacity;
            if (no > 1.0) no = 1.0;
            if (Math.Abs(no - _opacity) > 0.0005)
            {
                _opacity = no;
                _card.Opacity = _opacity;
            }
            UpdateOpacityLabel();
            SaveSettings();
        }

        // ------------------------------------------------------------------ 交互

        // ------------------------------------------------------------------ 边 / 角拖动缩放

        private Point GetScreenDip(UIElement relativeTo, MouseEventArgs e)
        {
            Point px = relativeTo.PointToScreen(e.GetPosition(relativeTo));
            DpiScale dpi = VisualTreeHelper.GetDpi(Window);
            return new Point(px.X / dpi.DpiScaleX, px.Y / dpi.DpiScaleY);
        }

        private void OnGripMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || _locked || _resizing) return;
            Border grip = (Border)sender;
            e.Handled = true;
            _resizeGrip = grip;
            _resizeDir = grip.Tag as string;
            _resizing = true;
            _resizeStartScale = _scale;
            _resizeStartLeft = Window.Left;
            _resizeStartTop = Window.Top;
            _resizeStartW = Window.ActualWidth;
            _resizeStartH = Window.ActualHeight;
            _resizeStartRight = _resizeStartLeft + _resizeStartW;
            _resizeStartBottom = _resizeStartTop + _resizeStartH;
            _resizeCardW = _card.ActualWidth;
            _resizeCardH = _card.ActualHeight;
            _resizeStartMouse = GetScreenDip(grip, e);
            StopHideTimer();
            SetGripsVisible(true);
            grip.CaptureMouse();
        }

        private void OnGripMouseMove(object sender, MouseEventArgs e)
        {
            if (!_resizing || sender != _resizeGrip) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndResize();
                return;
            }

            Point cur = GetScreenDip(_resizeGrip, e);
            ApplyResizeDelta(cur.X - _resizeStartMouse.X, cur.Y - _resizeStartMouse.Y);
            e.Handled = true;
        }

        // 把屏幕上的拖动增量换算成缩放比例，并让拖动的对边 / 对角保持不动
        private void ApplyResizeDelta(double dx, double dy)
        {
            double w = Math.Max(1, _resizeCardW);
            double h = Math.Max(1, _resizeCardH);
            double rel = 0;
            switch (_resizeDir)
            {
                case "R": rel = dx / w; break;
                case "L": rel = -dx / w; break;
                case "B": rel = dy / h; break;
                case "T": rel = -dy / h; break;
                case "BR": rel = (dx * w + dy * h) / (w * w + h * h); break;
                case "BL": rel = (-dx * w + dy * h) / (w * w + h * h); break;
                case "TR": rel = (dx * w - dy * h) / (w * w + h * h); break;
                case "TL": rel = (-dx * w - dy * h) / (w * w + h * h); break;
            }

            double target = _resizeStartScale * (1.0 + rel);
            if (target < MinScale) target = MinScale;
            if (target > MaxScale) target = MaxScale;
            target = Math.Round(target * 100) / 100.0;
            if (Math.Abs(target - _scale) < 0.0005) return;

            _scale = target;
            ApplyScale();
            Window.UpdateLayout();
            bool anchorRight = _resizeDir == "L" || _resizeDir == "TL" || _resizeDir == "BL";
            bool anchorBottom = _resizeDir == "T" || _resizeDir == "TL" || _resizeDir == "TR";
            double nl = anchorRight ? _resizeStartRight - Window.ActualWidth : _resizeStartLeft;
            double nt = anchorBottom ? _resizeStartBottom - Window.ActualHeight : _resizeStartTop;
            Window.Left = nl;
            Window.Top = nt;
            _left = nl;
            _top = nt;
            _hasPos = true;
        }

        private void OnGripMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_resizing || sender != _resizeGrip) return;
            e.Handled = true;
            EndResize();
        }

        private void OnGripLostCapture(object sender, MouseEventArgs e)
        {
            if (_resizing && sender == _resizeGrip) EndResize();
        }

        private void EndResize()
        {
            if (!_resizing) return;
            _resizing = false;
            Border grip = _resizeGrip;
            _resizeGrip = null;
            if (grip != null && grip.IsMouseCaptured) grip.ReleaseMouseCapture();
            SaveSettings();
            EnsureVisibleAfterLayout();
            ScheduleHideControls();
        }

        private void OnCardMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (e.ButtonState != MouseButtonState.Pressed || _locked || _resizing) return;
            try
            {
                Window.DragMove();
            }
            catch (InvalidOperationException)
            {
            }
            _left = Window.Left;
            _top = Window.Top;
            _hasPos = true;
            SaveSettings();
        }

        private void OnCardMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control) return;
            AdjustScale(e.Delta > 0 ? 0.1 : -0.1);
            e.Handled = true;
        }

        // ------------------------------------------------------------------ 右键菜单

        private static MenuItem MakeItem(string header, bool checkable, string gesture)
        {
            var mi = new MenuItem();
            mi.Header = header;
            mi.IsCheckable = checkable;
            if (gesture != null) mi.InputGestureText = gesture;
            return mi;
        }

        private void BuildMenu()
        {
            _menu = new ContextMenu();
            _menu.Placement = PlacementMode.MousePoint;

            _miSeconds = MakeItem("显示秒", true, null);
            _miSeconds.Click += delegate
            {
                _showSeconds = _miSeconds.IsChecked == true;
                ApplyVisibility();
                SaveSettings();
            };

            _miDate = MakeItem("显示日期", true, null);
            _miDate.Click += delegate
            {
                _showDate = _miDate.IsChecked == true;
                ApplyVisibility();
                SaveSettings();
            };

            _miLock = MakeItem("锁定位置", true, null);
            _miLock.Click += delegate
            {
                _locked = _miLock.IsChecked == true;
                _card.Cursor = _locked ? Cursors.Arrow : Cursors.SizeAll;
                UpdateCloseButton();
                ApplyGripLock();
                if (!_locked && _card.IsMouseOver) SetGripsVisible(true);
                SaveSettings();
            };

            _miTopmost = MakeItem("始终置顶", true, null);
            _miTopmost.Click += delegate
            {
                _topmost = _miTopmost.IsChecked == true;
                Window.Topmost = _topmost;
                SaveSettings();
            };

            _miAuto = MakeItem("开机自启", true, null);
            _miAuto.Click += delegate
            {
                try
                {
                    SetAutoStart(_miAuto.IsChecked == true);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(Window, "写入开机自启设置失败：" + ex.Message, "大字时钟");
                }
                _miAuto.IsChecked = IsAutoStart();
            };

            MenuItem zoomIn = MakeItem("放大字号", false, "Ctrl + 滚轮上");
            zoomIn.Click += delegate { AdjustScale(0.1); };

            MenuItem zoomOut = MakeItem("缩小字号", false, "Ctrl + 滚轮下");
            zoomOut.Click += delegate { AdjustScale(-0.1); };

            _miOpacity = MakeItem("不透明度  100%", false, "点击切换");
            _miOpacity.Click += delegate { CycleOpacity(); };

            _miReset = MakeItem("移回屏幕右上角", false, null);
            _miReset.Click += delegate
            {
                MoveToTopRight();
                _left = Window.Left;
                _top = Window.Top;
                _hasPos = true;
                SaveSettings();
            };

            MenuItem quit = MakeItem("退出", false, null);
            quit.Click += delegate
            {
                Window.Close();
            };

            _menu.Items.Add(_miSeconds);
            _menu.Items.Add(_miDate);
            _menu.Items.Add(new Separator());
            _menu.Items.Add(_miLock);
            _menu.Items.Add(_miTopmost);
            _menu.Items.Add(_miAuto);
            _menu.Items.Add(new Separator());
            _menu.Items.Add(zoomIn);
            _menu.Items.Add(zoomOut);
            _menu.Items.Add(_miOpacity);
            _menu.Items.Add(_miReset);
            _menu.Items.Add(new Separator());
            _menu.Items.Add(quit);

            _menu.Opened += delegate { SyncMenu(); };
            UpdateOpacityLabel();
        }

        private void SyncMenu()
        {
            _miSeconds.IsChecked = _showSeconds;
            _miDate.IsChecked = _showDate;
            _miLock.IsChecked = _locked;
            _miTopmost.IsChecked = _topmost;
            _miAuto.IsChecked = IsAutoStart();
            UpdateOpacityLabel();
        }

        // ------------------------------------------------------------------ 开机自启

        private bool IsAutoStart()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    if (key == null) return false;
                    var v = key.GetValue(RunName) as string;
                    return !string.IsNullOrEmpty(v);
                }
            }
            catch
            {
                return false;
            }
        }

        private void SetAutoStart(bool on)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (key == null) throw new InvalidOperationException("无法打开注册表启动项");
                if (on) key.SetValue(RunName, "\"" + _exePath + "\"", RegistryValueKind.String);
                else key.DeleteValue(RunName, false);
            }
        }

        // ------------------------------------------------------------------ 设置持久化

        private void LoadSettings()
        {
            try
            {
                if (!File.Exists(_settingsPath)) return;
                foreach (string raw in File.ReadAllLines(_settingsPath, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = line.Substring(eq + 1).Trim();
                    double d;
                    switch (k)
                    {
                        case "left":
                            if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) { _left = d; _hasPos = true; }
                            break;
                        case "top":
                            if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) { _top = d; _hasPos = true; }
                            break;
                        case "scale":
                            if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                                _scale = Math.Min(MaxScale, Math.Max(MinScale, d));
                            break;
                        case "showseconds":
                            _showSeconds = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                            break;
                        case "showdate":
                            _showDate = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                            break;
                        case "locked":
                            _locked = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                            break;
                        case "topmost":
                            _topmost = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                            break;
                        case "opacity":
                            if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                                _opacity = Math.Min(1.0, Math.Max(MinOpacity, d));
                            break;
                    }
                }
            }
            catch
            {
                // 设置损坏时退回默认值
            }
        }

        private void SaveSettings()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("# 大字时钟设置（可删除本文件恢复默认）");
                sb.AppendLine("left=" + _left.ToString("0.##", CultureInfo.InvariantCulture));
                sb.AppendLine("top=" + _top.ToString("0.##", CultureInfo.InvariantCulture));
                sb.AppendLine("scale=" + _scale.ToString("0.##", CultureInfo.InvariantCulture));
                sb.AppendLine("showSeconds=" + (_showSeconds ? "1" : "0"));
                sb.AppendLine("showDate=" + (_showDate ? "1" : "0"));
                sb.AppendLine("locked=" + (_locked ? "1" : "0"));
                sb.AppendLine("topmost=" + (_topmost ? "1" : "0"));
                sb.AppendLine("opacity=" + _opacity.ToString("0.##", CultureInfo.InvariantCulture));
                File.WriteAllText(_settingsPath, sb.ToString(), new UTF8Encoding(false));
            }
            catch
            {
                // 无写入权限时忽略
            }
        }

        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_timer != null) _timer.Stop();
            if (_hideTimer != null) _hideTimer.Stop();
            if (!_hasPos && Window.IsLoaded)
            {
                _left = Window.Left;
                _top = Window.Top;
                _hasPos = true;
            }
            SaveSettings();
        }
    }
}
