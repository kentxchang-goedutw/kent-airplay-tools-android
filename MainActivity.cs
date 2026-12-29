using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Net.Wifi;
using Android.OS;
using Android.Provider;
using Android.Util;
using Android.Views;
using Android.Widget;
using TouShangLaiAirPlay.AirPlay;
using TouShangLaiAirPlay.UI;

namespace TouShangLaiAirPlay
{
    [Activity(
        Label = "投上來 AirPlay",
        MainLauncher = true,
        ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden | ConfigChanges.ScreenLayout,
        ScreenOrientation = ScreenOrientation.UserLandscape,
        LaunchMode = LaunchMode.SingleTask)]
    public sealed class MainActivity : Activity
    {
        private enum LayoutMode { Auto, Quad, Single }

        private AirPlayServer? _server;
        private WifiManager.MulticastLock? _multicastLock;
        private readonly DeviceSlotView[] _slotViews = new DeviceSlotView[4];
        private readonly Button[] _slotButtons = new Button[4];

        private LinearLayout _rootLayout = null!;
        private LinearLayout _topToolbar = null!;
        private LinearLayout _footerBar = null!;
        private LinearLayout _videoGridRoot = null!;
        private LinearLayout _row0 = null!;
        private LinearLayout _row1 = null!;
        private DrawingOverlayView _drawingOverlay = null!;
        private LinearLayout _drawPanel = null!;
        private LinearLayout _fullscreenFloatingBar = null!;
        private Button _fullscreenDrawBtn = null!;
        private Button _exitFullscreenBtn = null!;

        private View _serviceDot = null!;
        private TextView _networkInfoText = null!;
        private EditText _serverNameBox = null!;
        private TextView _statusFooterText = null!;
        private Button _autoViewBtn = null!;
        private Button _quadViewBtn = null!;
        private Button _stretchBtn = null!;
        private Button _decoderModeBtn = null!;
        private Button _renderModeBtn = null!;
        private Button _drawToggleBtn = null!;
        private Button _pinToggleBtn = null!;
        private Button _pinRefreshBtn = null!;
        private TextView _pinBannerText = null!;

        private readonly Dictionary<DrawToolMode, Button> _drawToolBtns = new();
        private readonly List<(View Dot, Color Color)> _drawColorDots = new();
        private readonly List<(Button Btn, float WidthPx)> _drawSizeBtns = new();

        private LayoutMode _layoutMode = LayoutMode.Auto;
        private int _maximizedSlot = -1;
        private bool _isFullscreen;
        private bool _stretchFill;
        private bool _useSoftwareDecoder;
        private bool _useSurfaceView;
        private bool _drawPanelOpen;

        private const string VideoPrefsName = "TouShangLaiVideoPrefs";
        private const string PrefKeySoftwareDecoder = "use_sw_decoder";
        private const string PrefKeySurfaceView = "use_surface_view";

        private readonly object _logLock = new();
        private readonly Queue<string> _logLines = new();
        private const int MaxLogLines = 300;

        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);
            Window?.AddFlags(WindowManagerFlags.KeepScreenOn);

            _stretchFill = AppSettings.Current.StretchFill;
            LoadVideoModePrefs();
            LogDeviceDiagnostics();
            BuildUi();
            AcquireMulticastLock();
            StartAirPlayServer();
            ApplyLayout();
            UpdateConnectedSummary();
        }

        private void BuildUi()
        {
            var outerFrame = new FrameLayout(this);
            outerFrame.SetBackgroundColor(Color.Rgb(255, 251, 247));

            _rootLayout = new LinearLayout(this)
            {
                Orientation = Orientation.Vertical
            };
            outerFrame.AddView(_rootLayout, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

            // ===== Top Toolbar =====
            var toolbarScroll = new HorizontalScrollView(this)
            {
                HorizontalScrollBarEnabled = false
            };
            toolbarScroll.SetBackgroundColor(Color.Rgb(248, 243, 252));

            _topToolbar = new LinearLayout(this)
            {
                Orientation = Orientation.Horizontal
            };
            _topToolbar.SetGravity(GravityFlags.CenterVertical);
            _topToolbar.SetPadding(Dp(10), Dp(6), Dp(10), Dp(6));

            _serviceDot = new View(this);
            var dotBg = new GradientDrawable();
            dotBg.SetShape(ShapeType.Oval);
            dotBg.SetColor(Color.Rgb(34, 197, 94));
            _serviceDot.Background = dotBg;
            _topToolbar.AddView(_serviceDot, new LinearLayout.LayoutParams(Dp(10), Dp(10)) { RightMargin = Dp(6) });

            var titleCol = new LinearLayout(this) { Orientation = Orientation.Vertical };
            var appTitle = new TextView(this) { Text = "投上來 AirPlay" };
            appTitle.SetTextSize(ComplexUnitType.Sp, 14);
            appTitle.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
            appTitle.SetTextColor(Color.Rgb(58, 49, 71));
            titleCol.AddView(appTitle);

            _networkInfoText = new TextView(this) { Text = "啟動中…" };
            _networkInfoText.SetTextSize(ComplexUnitType.Sp, 10);
            _networkInfoText.SetTextColor(Color.Rgb(120, 110, 138));
            titleCol.AddView(_networkInfoText);
            _topToolbar.AddView(titleCol, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { RightMargin = Dp(10) });

            string defaultName = $"投上來-{Build.Model ?? "Android"}";
            if (defaultName.Length > 24) defaultName = "投上來 AirPlay";

            _serverNameBox = new EditText(this)
            {
                Text = defaultName,
                Hint = "AirPlay 名稱"
            };
            _serverNameBox.SetSingleLine(true);
            _serverNameBox.SetTextSize(ComplexUnitType.Sp, 12);
            _serverNameBox.SetPadding(Dp(8), Dp(4), Dp(8), Dp(4));
            var editBg = new GradientDrawable();
            editBg.SetCornerRadius(Dp(8));
            editBg.SetColor(Color.White);
            editBg.SetStroke(Dp(1), Color.Rgb(218, 206, 230));
            _serverNameBox.Background = editBg;
            _topToolbar.AddView(_serverNameBox, new LinearLayout.LayoutParams(Dp(130), Dp(34)) { RightMargin = Dp(4) });

            var applyBtn = CreateToolbarButton("套用", accent: true);
            applyBtn.Click += (_, _) =>
            {
                string name = _serverNameBox.Text?.Trim() ?? "投上來 AirPlay";
                if (string.IsNullOrEmpty(name)) name = "投上來 AirPlay";
                _server?.RestartWithName(name);
                RefreshNetworkInfo();
                Toast.MakeText(this, $"已套用名稱：{name}", ToastLength.Short)?.Show();
            };
            _topToolbar.AddView(applyBtn);

            _autoViewBtn = CreateToolbarButton("✨ 自動");
            _autoViewBtn.Click += (_, _) => { _layoutMode = LayoutMode.Auto; _maximizedSlot = -1; ApplyLayout(); };
            _topToolbar.AddView(_autoViewBtn);

            _quadViewBtn = CreateToolbarButton("⊞ 四格");
            _quadViewBtn.Click += (_, _) => { _layoutMode = LayoutMode.Quad; _maximizedSlot = -1; ApplyLayout(); };
            _topToolbar.AddView(_quadViewBtn);

            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                var sb = CreateToolbarButton($"○ {i + 1}");
                sb.Click += (_, _) =>
                {
                    if (_layoutMode == LayoutMode.Single && _maximizedSlot == idx)
                    {
                        _layoutMode = LayoutMode.Auto;
                        _maximizedSlot = -1;
                    }
                    else
                    {
                        _layoutMode = LayoutMode.Single;
                        _maximizedSlot = idx;
                    }
                    ApplyLayout();
                };
                _slotButtons[i] = sb;
                _topToolbar.AddView(sb);
            }

            _stretchBtn = CreateToolbarButton(_stretchFill ? "↔ 填滿" : "↔ 比例");
            _stretchBtn.Click += (_, _) => ToggleStretchFill();
            _topToolbar.AddView(_stretchBtn);

            _decoderModeBtn = CreateToolbarButton(_useSoftwareDecoder ? "🧩 軟解" : "⚡ 硬解", accent: _useSoftwareDecoder);
            _decoderModeBtn.Click += (_, _) => ToggleDecoderMode();
            _topToolbar.AddView(_decoderModeBtn);

            _renderModeBtn = CreateToolbarButton(_useSurfaceView ? "📺 Surface" : "🖼 Texture", accent: _useSurfaceView);
            _renderModeBtn.Click += (_, _) => ToggleRenderMode();
            _topToolbar.AddView(_renderModeBtn);

            _drawToggleBtn = CreateToolbarButton("✏️ 畫筆");
            _drawToggleBtn.Click += (_, _) => ToggleDrawPanel();
            _topToolbar.AddView(_drawToggleBtn);

            _pinToggleBtn = CreateToolbarButton("🔓 密碼：關");
            _pinToggleBtn.Click += (_, _) => TogglePinMode();
            _topToolbar.AddView(_pinToggleBtn);

            _pinRefreshBtn = CreateToolbarButton("🔄 換碼");
            _pinRefreshBtn.Visibility = ViewStates.Gone;
            _pinRefreshBtn.Click += (_, _) => RegeneratePinCode();
            _topToolbar.AddView(_pinRefreshBtn);

            var fsBtn = CreateToolbarButton("⛶ 全螢幕");
            fsBtn.Click += (_, _) => ToggleFullscreen();
            _topToolbar.AddView(fsBtn);

            var logBtn = CreateToolbarButton("📄 記錄");
            logBtn.Click += (_, _) => ShowLogDialog();
            _topToolbar.AddView(logBtn);

            toolbarScroll.AddView(_topToolbar);
            _rootLayout.AddView(toolbarScroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

            // ===== Center Video Stage + Drawing Overlay =====
            var stageFrame = new FrameLayout(this);

            _videoGridRoot = new LinearLayout(this)
            {
                Orientation = Orientation.Vertical
            };
            _videoGridRoot.SetPadding(Dp(6), Dp(6), Dp(6), Dp(6));

            _row0 = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            _row1 = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            _videoGridRoot.AddView(_row0, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f));
            _videoGridRoot.AddView(_row1, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f));

            for (int i = 0; i < 4; i++)
            {
                var slot = new DeviceSlotView(this, i);
                slot.LogCallback = AppendLog;
                slot.SetStretchFill(_stretchFill);
                slot.SetVideoModes(_useSoftwareDecoder, _useSurfaceView);
                slot.MaximizeRequested += (_, slotIdx) =>
                {
                    if (_layoutMode == LayoutMode.Single && _maximizedSlot == slotIdx)
                    {
                        _layoutMode = LayoutMode.Auto;
                        _maximizedSlot = -1;
                    }
                    else
                    {
                        _layoutMode = LayoutMode.Single;
                        _maximizedSlot = slotIdx;
                    }
                    ApplyLayout();
                };
                slot.DisconnectRequested += (_, slotIdx) => _server?.DisconnectSlot(slotIdx);
                slot.MuteToggled += (_, e) => _server?.SetSlotMuted(e.SlotIndex, e.Muted);
                _slotViews[i] = slot;
            }

            // Permanently attach all 4 slot views to _row0 / _row1 so TextureView Surfaces
            // are NEVER detached/destroyed when toggling fullscreen or changing layout!
            var initMargin = Dp(4);
            for (int i = 0; i < 4; i++)
            {
                var lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1f)
                {
                    LeftMargin = initMargin,
                    RightMargin = initMargin,
                    TopMargin = initMargin,
                    BottomMargin = initMargin
                };
                if (i < 2) _row0.AddView(_slotViews[i], lp);
                else _row1.AddView(_slotViews[i], lp);
            }

            stageFrame.AddView(_videoGridRoot, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

            _drawingOverlay = new DrawingOverlayView(this);
            stageFrame.AddView(_drawingOverlay, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

            // Floating Draw Panel (right side)
            _drawPanel = BuildDrawPanel();
            _drawPanel.Visibility = ViewStates.Gone;
            var drawPanelLp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, GravityFlags.End | GravityFlags.CenterVertical)
            {
                RightMargin = Dp(8)
            };
            stageFrame.AddView(_drawPanel, drawPanelLp);

            // Floating Fullscreen Controls (Draw + Exit Fullscreen)
            _fullscreenFloatingBar = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            _fullscreenFloatingBar.SetGravity(GravityFlags.CenterVertical);
            _fullscreenFloatingBar.Visibility = ViewStates.Gone;

            Button CreateFloatingPillButton(string label)
            {
                var b = new Button(this) { Text = label };
                b.SetAllCaps(false);
                b.SetTextSize(ComplexUnitType.Sp, 12);
                b.SetTextColor(Color.White);
                b.SetMinWidth(0);
                b.SetMinimumWidth(0);
                b.SetMinHeight(0);
                b.SetMinimumHeight(Dp(34));
                var bg = new GradientDrawable();
                bg.SetCornerRadius(Dp(18));
                bg.SetColor(Color.Argb(175, 30, 30, 42));
                b.Background = bg;
                b.SetPadding(Dp(12), Dp(6), Dp(12), Dp(6));
                return b;
            }

            _fullscreenDrawBtn = CreateFloatingPillButton("✏️ 畫筆");
            _fullscreenDrawBtn.Click += (_, _) => ToggleDrawPanel();
            _fullscreenFloatingBar.AddView(_fullscreenDrawBtn, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            {
                RightMargin = Dp(8)
            });

            _exitFullscreenBtn = CreateFloatingPillButton("❐ 退出全螢幕");
            _exitFullscreenBtn.Click += (_, _) => ToggleFullscreen();
            _fullscreenFloatingBar.AddView(_exitFullscreenBtn);

            var floatBarLp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Top | GravityFlags.End)
            {
                TopMargin = Dp(10),
                RightMargin = Dp(10)
            };
            stageFrame.AddView(_fullscreenFloatingBar, floatBarLp);

            // Floating Large PIN Code Banner (visible whenever random PIN is enabled, works in both normal and fullscreen)
            _pinBannerText = new TextView(this)
            {
                Text = "🔑 投影密碼：0000",
                Gravity = GravityFlags.Center,
                Visibility = ViewStates.Gone
            };
            _pinBannerText.SetTextSize(ComplexUnitType.Sp, 18);
            _pinBannerText.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
            _pinBannerText.SetTextColor(Color.White);
            _pinBannerText.SetPadding(Dp(18), Dp(7), Dp(18), Dp(7));
            var pinBannerBg = new GradientDrawable();
            pinBannerBg.SetCornerRadius(Dp(22));
            pinBannerBg.SetColor(Color.Argb(215, 79, 70, 229));
            pinBannerBg.SetStroke(Dp(2), Color.Argb(220, 255, 255, 255));
            _pinBannerText.Background = pinBannerBg;
            _pinBannerText.Click += (_, _) => RegeneratePinCode();
            var pinBannerLp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Top | GravityFlags.CenterHorizontal)
            {
                TopMargin = Dp(10)
            };
            stageFrame.AddView(_pinBannerText, pinBannerLp);

            _rootLayout.AddView(stageFrame, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f));

            // ===== Footer Bar =====
            _footerBar = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            _footerBar.SetGravity(GravityFlags.CenterVertical);
            _footerBar.SetPadding(Dp(12), Dp(4), Dp(12), Dp(4));
            _footerBar.SetBackgroundColor(Color.Rgb(248, 243, 252));

            _statusFooterText = new TextView(this) { Text = "已連線：0 / 4" };
            _statusFooterText.SetTextSize(ComplexUnitType.Sp, 11);
            _statusFooterText.SetTextColor(Color.Rgb(92, 82, 108));
            _footerBar.AddView(_statusFooterText, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));

            var creditText = new TextView(this) { Text = "Made by 阿剛老師 · Android 版" };
            creditText.SetTextSize(ComplexUnitType.Sp, 11);
            creditText.SetTextColor(Color.Rgb(140, 130, 156));
            _footerBar.AddView(creditText);

            _rootLayout.AddView(_footerBar, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

            SetContentView(outerFrame);
        }

        private LinearLayout BuildDrawPanel()
        {
            var panel = new LinearLayout(this) { Orientation = Orientation.Vertical };
            panel.SetGravity(GravityFlags.CenterHorizontal);
            panel.SetPadding(Dp(8), Dp(8), Dp(8), Dp(8));
            var bg = new GradientDrawable();
            bg.SetCornerRadius(Dp(14));
            bg.SetColor(Color.Argb(235, 255, 252, 250));
            bg.SetStroke(Dp(1), Color.Rgb(220, 208, 232));
            panel.Background = bg;

            Button AddTool(string label, Action onClick)
            {
                var b = CreateToolbarButton(label);
                var lp = new LinearLayout.LayoutParams(Dp(88), Dp(34)) { BottomMargin = Dp(4) };
                b.LayoutParameters = lp;
                b.Click += (_, _) => onClick();
                panel.AddView(b);
                return b;
            }

            void SetMode(DrawToolMode mode)
            {
                _drawingOverlay.Mode = mode;
                UpdateDrawUiState();
            }

            _drawToolBtns.Clear();
            _drawToolBtns[DrawToolMode.Pointer] = AddTool("👆 游標", () => SetMode(DrawToolMode.Pointer));
            _drawToolBtns[DrawToolMode.Pen] = AddTool("✏️ 畫筆", () => SetMode(DrawToolMode.Pen));
            _drawToolBtns[DrawToolMode.Highlighter] = AddTool("🖍 螢光", () => SetMode(DrawToolMode.Highlighter));
            _drawToolBtns[DrawToolMode.Eraser] = AddTool("🧹 橡皮", () => SetMode(DrawToolMode.Eraser));

            // 6 Colors in 2 rows x 3 columns so all 6 colors fit neatly inside the panel
            Color[] colors =
            {
                Color.Rgb(255, 77, 109),  // Strawberry Red
                Color.Rgb(255, 159, 67),  // Peach Orange
                Color.Rgb(254, 202, 87),  // Lemon Yellow
                Color.Rgb(29, 209, 161),  // Mint Green
                Color.Rgb(72, 219, 251),  // Sky Blue
                Color.White               // Pure White
            };
            _drawColorDots.Clear();
            for (int row = 0; row < 2; row++)
            {
                var colorRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
                colorRow.SetGravity(GravityFlags.Center);
                for (int col = 0; col < 3; col++)
                {
                    var c = colors[row * 3 + col];
                    var dot = new View(this);
                    dot.Click += (_, _) =>
                    {
                        _drawingOverlay.StrokeColor = c;
                        if (_drawingOverlay.Mode == DrawToolMode.Pointer || _drawingOverlay.Mode == DrawToolMode.Eraser)
                            _drawingOverlay.Mode = DrawToolMode.Pen;
                        UpdateDrawUiState();
                    };
                    var lp = new LinearLayout.LayoutParams(Dp(22), Dp(22))
                    {
                        LeftMargin = Dp(3),
                        RightMargin = Dp(3),
                        TopMargin = Dp(3),
                        BottomMargin = Dp(3)
                    };
                    colorRow.AddView(dot, lp);
                    _drawColorDots.Add((dot, c));
                }
                panel.AddView(colorRow);
            }

            // Thickness row (3 buttons fitting 88dp)
            var sizeRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            sizeRow.SetGravity(GravityFlags.Center);
            var sizeRowLp = new LinearLayout.LayoutParams(Dp(88), ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(4),
                BottomMargin = Dp(4)
            };
            (string lbl, float px)[] sizes = { ("細", 6f), ("中", 12f), ("粗", 22f) };
            _drawSizeBtns.Clear();
            foreach (var (lbl, px) in sizes)
            {
                var sb = CreateToolbarButton(lbl);
                sb.LayoutParameters = new LinearLayout.LayoutParams(0, Dp(28), 1f) { LeftMargin = Dp(1), RightMargin = Dp(1) };
                sb.SetPadding(0, 0, 0, 0);
                sb.Click += (_, _) =>
                {
                    _drawingOverlay.StrokeWidthPx = px;
                    UpdateDrawUiState();
                };
                sizeRow.AddView(sb);
                _drawSizeBtns.Add((sb, px));
            }
            panel.AddView(sizeRow, sizeRowLp);

            AddTool("↩ 復原", () => _drawingOverlay.Undo());
            AddTool("🗑 清除", () => _drawingOverlay.Clear());
            AddTool("✕ 收合", ToggleDrawPanel);

            UpdateDrawUiState();
            return panel;
        }

        private void UpdateDrawUiState()
        {
            var mode = _drawingOverlay.Mode;
            foreach (var kv in _drawToolBtns)
            {
                StyleButton(kv.Value, kv.Key == mode);
            }

            foreach (var (dot, c) in _drawColorDots)
            {
                bool selected = c.ToArgb() == _drawingOverlay.StrokeColor.ToArgb();
                var d = new GradientDrawable();
                d.SetShape(ShapeType.Oval);
                d.SetColor(c);
                d.SetStroke(selected ? Dp(3) : Dp(1), selected ? Color.Rgb(79, 70, 229) : Color.Rgb(150, 140, 160));
                dot.Background = d;
            }

            foreach (var (btn, px) in _drawSizeBtns)
            {
                StyleButton(btn, Math.Abs(px - _drawingOverlay.StrokeWidthPx) < 0.5f);
            }

            string modeLabel = mode switch
            {
                DrawToolMode.Pen => "✏️ 畫筆",
                DrawToolMode.Highlighter => "🖍 螢光",
                DrawToolMode.Eraser => "🧹 橡皮",
                _ => "✏️ 畫筆"
            };
            bool isDrawingActive = _drawPanelOpen || mode != DrawToolMode.Pointer;

            if (_drawToggleBtn != null)
            {
                _drawToggleBtn.Text = modeLabel;
                StyleButton(_drawToggleBtn, isDrawingActive);
            }

            if (_fullscreenDrawBtn != null)
            {
                _fullscreenDrawBtn.Text = modeLabel;
                var fsDrawBg = new GradientDrawable();
                fsDrawBg.SetCornerRadius(Dp(18));
                fsDrawBg.SetColor(isDrawingActive ? Color.Argb(220, 99, 102, 241) : Color.Argb(175, 30, 30, 42));
                _fullscreenDrawBtn.Background = fsDrawBg;
            }
        }

        private Button CreateToolbarButton(string text, bool accent = false)
        {
            var btn = new Button(this) { Text = text };
            btn.SetAllCaps(false);
            btn.SetTextSize(ComplexUnitType.Sp, 12);
            btn.SetMinWidth(0);
            btn.SetMinimumWidth(0);
            btn.SetMinHeight(0);
            btn.SetMinimumHeight(Dp(32));
            btn.SetPadding(Dp(10), Dp(4), Dp(10), Dp(4));
            StyleButton(btn, accent);
            btn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(34))
            {
                RightMargin = Dp(5)
            };
            return btn;
        }

        private void StyleButton(Button btn, bool accent)
        {
            var bg = new GradientDrawable();
            bg.SetCornerRadius(Dp(8));
            if (accent)
            {
                bg.SetColor(Color.Rgb(99, 102, 241));
                btn.SetTextColor(Color.White);
            }
            else
            {
                bg.SetColor(Color.White);
                bg.SetStroke(Dp(1), Color.Rgb(224, 214, 236));
                btn.SetTextColor(Color.Rgb(68, 59, 86));
            }
            btn.Background = bg;
        }

        private void AcquireMulticastLock()
        {
            try
            {
                var wifi = (WifiManager?)GetSystemService(WifiService);
                _multicastLock = wifi?.CreateMulticastLock("TouShangLaiAirPlayMdns");
                _multicastLock?.SetReferenceCounted(false);
                _multicastLock?.Acquire();
                AppendLog("已取得 Android Wi-Fi MulticastLock");
            }
            catch (Exception ex)
            {
                AppendLog($"取得 MulticastLock 失敗: {ex.Message}");
            }
        }

        private void StartAirPlayServer()
        {
            string name = _serverNameBox.Text?.Trim() ?? "投上來 AirPlay";
            _server = new AirPlayServer(name);
            _server.SlotConnected += (_, e) =>
            {
                if (e.SlotIndex < 0 || e.SlotIndex >= 4) return;
                _slotViews[e.SlotIndex].SetConnected(e.DeviceName, e.ClientIp);
                RunOnUiThread(() =>
                {
                    UpdateConnectedSummary();
                    if (_layoutMode == LayoutMode.Auto) ApplyLayout();
                });
            };
            _server.SlotDisconnected += (_, slotIndex) =>
            {
                if (slotIndex < 0 || slotIndex >= 4) return;
                _slotViews[slotIndex].SetDisconnected();
                RunOnUiThread(() =>
                {
                    if (_layoutMode == LayoutMode.Single && _maximizedSlot == slotIndex)
                    {
                        _layoutMode = LayoutMode.Auto;
                        _maximizedSlot = -1;
                    }
                    UpdateConnectedSummary();
                    ApplyLayout();
                });
            };
            _server.SlotStatusChanged += (_, e) =>
            {
                if (e.SlotIndex < 0 || e.SlotIndex >= 4) return;
                _slotViews[e.SlotIndex].SetStatus(e.Status);
            };
            _server.H264FrameReceived += (_, e) =>
            {
                if (e.SlotIndex < 0 || e.SlotIndex >= 4) return;
                _slotViews[e.SlotIndex].PushH264Frame(e.AnnexBData, e.IsSpsPpsChanged, e.Width, e.Height, e.IsKeyFrame);
            };
            _server.LogMessage += (_, msg) => AppendLog(msg);
            _server.PinPromptRequested += (_, pin) =>
            {
                RunOnUiThread(() =>
                {
                    Toast.MakeText(this, $"有裝置請求連線，請輸入投影密碼：{pin}", ToastLength.Long)?.Show();
                });
            };

            try
            {
                _server.Start();
                RefreshNetworkInfo();
            }
            catch (Exception ex)
            {
                var dotBg = new GradientDrawable();
                dotBg.SetShape(ShapeType.Oval);
                dotBg.SetColor(Color.Rgb(239, 68, 68));
                _serviceDot.Background = dotBg;
                _networkInfoText.Text = $"啟動失敗：{ex.Message}";
                AppendLog($"AirPlay 啟動失敗：{ex}");
            }
        }

        private void RefreshNetworkInfo()
        {
            var ips = AirPlayServer.GetLocalIPv4Addresses();
            string ipText = ips.Count > 0 ? string.Join(" / ", ips.Take(2)) : "請確認已連上 Wi-Fi";
            _networkInfoText.Text = $"運作中 · IP：{ipText}";
            var dotBg = new GradientDrawable();
            dotBg.SetShape(ShapeType.Oval);
            dotBg.SetColor(Color.Rgb(34, 197, 94));
            _serviceDot.Background = dotBg;
        }

        private void UpdateConnectedSummary()
        {
            int count = 0;
            for (int i = 0; i < 4; i++)
            {
                bool active = _slotViews[i].IsConnected;
                if (active) count++;
                _slotButtons[i].Text = active ? $"● {i + 1}" : $"○ {i + 1}";
            }
            _statusFooterText.Text = $"已連線：{count} / 4";
        }

        private void ApplyLayout()
        {
            StyleButton(_autoViewBtn, _layoutMode == LayoutMode.Auto);
            StyleButton(_quadViewBtn, _layoutMode == LayoutMode.Quad);
            for (int i = 0; i < 4; i++)
            {
                bool sel = _layoutMode == LayoutMode.Single && _maximizedSlot == i;
                StyleButton(_slotButtons[i], sel);
                _slotViews[i].SetMaximizedState(sel);
            }

            bool[] visible = new bool[4];

            if (_layoutMode == LayoutMode.Single && _maximizedSlot >= 0 && _maximizedSlot < 4)
            {
                visible[_maximizedSlot] = true;
            }
            else if (_layoutMode == LayoutMode.Quad)
            {
                visible[0] = visible[1] = visible[2] = visible[3] = true;
            }
            else
            {
                // Auto layout
                var active = Enumerable.Range(0, 4).Where(i => _slotViews[i].IsConnected).ToList();
                if (active.Count == 0)
                {
                    visible[0] = true;
                }
                else if (active.Count <= 2)
                {
                    foreach (var idx in active) visible[idx] = true;
                }
                else
                {
                    visible[0] = visible[1] = visible[2] = visible[3] = true;
                }
            }

            int margin = _isFullscreen ? 0 : Dp(4);
            for (int i = 0; i < 4; i++)
            {
                _slotViews[i].Visibility = visible[i] ? ViewStates.Visible : ViewStates.Gone;
                if (_slotViews[i].LayoutParameters is LinearLayout.LayoutParams lp)
                {
                    if (lp.LeftMargin != margin || lp.RightMargin != margin || lp.TopMargin != margin || lp.BottomMargin != margin)
                    {
                        lp.LeftMargin = margin;
                        lp.RightMargin = margin;
                        lp.TopMargin = margin;
                        lp.BottomMargin = margin;
                        _slotViews[i].LayoutParameters = lp;
                    }
                }
            }

            _row0.Visibility = (visible[0] || visible[1]) ? ViewStates.Visible : ViewStates.Gone;
            _row1.Visibility = (visible[2] || visible[3]) ? ViewStates.Visible : ViewStates.Gone;
        }

        private void ToggleStretchFill()
        {
            _stretchFill = !_stretchFill;
            AppSettings.Current.StretchFill = _stretchFill;
            AppSettings.Current.Save();
            _stretchBtn.Text = _stretchFill ? "↔ 填滿" : "↔ 比例";
            foreach (var s in _slotViews) s.SetStretchFill(_stretchFill);
        }

        private void LoadVideoModePrefs()
        {
            try
            {
                var prefs = GetSharedPreferences(VideoPrefsName, FileCreationMode.Private);
                _useSoftwareDecoder = prefs?.GetBoolean(PrefKeySoftwareDecoder, false) ?? false;
                _useSurfaceView = prefs?.GetBoolean(PrefKeySurfaceView, false) ?? false;
            }
            catch { }
        }

        private void SaveVideoModePrefs()
        {
            try
            {
                var editor = GetSharedPreferences(VideoPrefsName, FileCreationMode.Private)?.Edit();
                editor?.PutBoolean(PrefKeySoftwareDecoder, _useSoftwareDecoder);
                editor?.PutBoolean(PrefKeySurfaceView, _useSurfaceView);
                editor?.Apply();
            }
            catch { }
        }

        private void LogDeviceDiagnostics()
        {
            string abi = Build.SupportedAbis != null && Build.SupportedAbis.Count > 0 ? Build.SupportedAbis[0] : "unknown";
            AppendLog($"裝置資訊: {Build.Manufacturer} {Build.Model} | Android {Build.VERSION.Release} (API {(int)Build.VERSION.SdkInt}) | 硬體={Build.Hardware} | 主板={Build.Board} | ABI={abi}");
            AppendLog($"影像設定: 解碼={(_useSoftwareDecoder ? "軟解" : "硬解")}, 渲染={(_useSurfaceView ? "SurfaceView" : "TextureView")}");
        }

        private void ToggleDecoderMode()
        {
            _useSoftwareDecoder = !_useSoftwareDecoder;
            SaveVideoModePrefs();
            _decoderModeBtn.Text = _useSoftwareDecoder ? "🧩 軟解" : "⚡ 硬解";
            StyleButton(_decoderModeBtn, _useSoftwareDecoder);
            foreach (var s in _slotViews) s.SetVideoModes(_useSoftwareDecoder, _useSurfaceView);
            Toast.MakeText(
                this,
                _useSoftwareDecoder
                    ? "已切換為「軟體解碼」：可解決大屏硬解變色問題"
                    : "已切換為「硬體解碼」：效能最佳",
                ToastLength.Short)?.Show();
        }

        private void ToggleRenderMode()
        {
            _useSurfaceView = !_useSurfaceView;
            SaveVideoModePrefs();
            _renderModeBtn.Text = _useSurfaceView ? "📺 Surface" : "🖼 Texture";
            StyleButton(_renderModeBtn, _useSurfaceView);
            foreach (var s in _slotViews) s.SetVideoModes(_useSoftwareDecoder, _useSurfaceView);
            Toast.MakeText(
                this,
                _useSurfaceView
                    ? "已切換為「SurfaceView 大屏相容模式」：避開硬解變色並支援旋轉"
                    : "已切換為「TextureView 模式」",
                ToastLength.Short)?.Show();
        }

        private void TogglePinMode()
        {
            if (_server == null) return;
            bool nextEnabled = !_server.PinEnabled;
            string pin = _server.SetPinEnabled(nextEnabled);
            UpdatePinUi();
            if (nextEnabled)
            {
                Toast.MakeText(this, $"已啟用隨機投影密碼：{pin}\n（點上方密碼膠囊可重新換碼）", ToastLength.Long)?.Show();
            }
            else
            {
                Toast.MakeText(this, "已關閉投影密碼", ToastLength.Short)?.Show();
            }
        }

        private void RegeneratePinCode()
        {
            if (_server == null) return;
            string pin = _server.RegeneratePin();
            UpdatePinUi();
            Toast.MakeText(this, $"已更換新投影密碼：{pin}", ToastLength.Short)?.Show();
        }

        private void UpdatePinUi()
        {
            bool enabled = _server?.PinEnabled == true;
            string pin = _server?.CurrentPin ?? string.Empty;

            _pinToggleBtn.Text = enabled ? $"🔒 密碼：{pin}" : "🔓 密碼：關";
            StyleButton(_pinToggleBtn, enabled);
            _pinRefreshBtn.Visibility = enabled ? ViewStates.Visible : ViewStates.Gone;
            _pinBannerText.Visibility = enabled ? ViewStates.Visible : ViewStates.Gone;
            if (enabled)
            {
                _pinBannerText.Text = $"🔑 投影密碼：{pin}  🔄";
            }
        }

        private void ToggleDrawPanel()
        {
            _drawPanelOpen = !_drawPanelOpen;
            _drawPanel.Visibility = _drawPanelOpen ? ViewStates.Visible : ViewStates.Gone;
            // Keep the currently selected tool mode (Pointer / Pen / Highlighter / Eraser) intact when collapsing or expanding
            UpdateDrawUiState();
        }

        private void ToggleFullscreen()
        {
            _isFullscreen = !_isFullscreen;
            ((View)_topToolbar.Parent!).Visibility = _isFullscreen ? ViewStates.Gone : ViewStates.Visible;
            _footerBar.Visibility = _isFullscreen ? ViewStates.Gone : ViewStates.Visible;
            _fullscreenFloatingBar.Visibility = _isFullscreen ? ViewStates.Visible : ViewStates.Gone;
            _videoGridRoot.SetPadding(_isFullscreen ? 0 : Dp(6), _isFullscreen ? 0 : Dp(6), _isFullscreen ? 0 : Dp(6), _isFullscreen ? 0 : Dp(6));
            _videoGridRoot.SetBackgroundColor(_isFullscreen ? Color.Black : Color.Transparent);

            foreach (var s in _slotViews) s.SetFullscreenMode(_isFullscreen);
            ApplyLayout();

            if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
            {
                if (_isFullscreen)
                    Window?.InsetsController?.Hide(WindowInsets.Type.StatusBars() | WindowInsets.Type.NavigationBars());
                else
                    Window?.InsetsController?.Show(WindowInsets.Type.StatusBars() | WindowInsets.Type.NavigationBars());
            }
        }

        private void AppendLog(string msg)
        {
            lock (_logLock)
            {
                _logLines.Enqueue($"{DateTime.Now:HH:mm:ss} {msg}");
                while (_logLines.Count > MaxLogLines)
                    _logLines.Dequeue();
            }
        }

        private void ShowLogDialog()
        {
            string text;
            lock (_logLock)
            {
                text = _logLines.Count > 0 ? string.Join("\n", _logLines) : "尚無連線記錄。";
            }

            var scroll = new ScrollView(this);
            var tv = new TextView(this) { Text = text };
            tv.SetTextSize(ComplexUnitType.Sp, 11);
            tv.SetPadding(Dp(14), Dp(10), Dp(14), Dp(10));
            scroll.AddView(tv);

            new AlertDialog.Builder(this)
                .SetTitle("AirPlay 連線記錄")!
                .SetView(scroll)!
                .SetNeutralButton("💾 存成 TXT", (_, _) => SaveLogToTxt(text))!
                .SetPositiveButton("關閉", (_, _) => { })!
                .Show();
        }

        private void SaveLogToTxt(string logText)
        {
            string fileName = $"AirPlay記錄_{DateTime.Now:yyyyMMdd_HHmmss}.txt";
            string content = $"=== 投上來 AirPlay 連線記錄 ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ===\r\n{logText}\r\n";
            byte[] bytes = Encoding.UTF8.GetBytes(content);

            try
            {
                if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
                {
                    var values = new ContentValues();
                    values.Put(MediaStore.IMediaColumns.DisplayName, fileName);
                    values.Put(MediaStore.IMediaColumns.MimeType, "text/plain");
                    values.Put(MediaStore.IMediaColumns.RelativePath, Android.OS.Environment.DirectoryDownloads);

                    var uri = ContentResolver?.Insert(MediaStore.Downloads.ExternalContentUri, values);
                    if (uri != null)
                    {
                        using var stream = ContentResolver?.OpenOutputStream(uri);
                        if (stream != null)
                        {
                            stream.Write(bytes, 0, bytes.Length);
                            stream.Flush();
                            Toast.MakeText(this, $"已儲存至「下載」資料夾：\n{fileName}", ToastLength.Long)?.Show();
                            return;
                        }
                    }
                }

                // Fallback for Android 9 and below
                var dir = GetExternalFilesDir(Android.OS.Environment.DirectoryDownloads) ?? FilesDir;
                string fullPath = System.IO.Path.Combine(dir!.AbsolutePath, fileName);
                System.IO.File.WriteAllBytes(fullPath, bytes);
                Toast.MakeText(this, $"已儲存記錄檔：\n{fullPath}", ToastLength.Long)?.Show();
            }
            catch (Exception ex)
            {
                Toast.MakeText(this, $"儲存記錄失敗：{ex.Message}", ToastLength.Long)?.Show();
            }
        }

        protected override void OnDestroy()
        {
            try { _server?.Dispose(); } catch { }
            foreach (var s in _slotViews)
            {
                try { s?.Cleanup(); } catch { }
            }
            try { _multicastLock?.Release(); } catch { }
            base.OnDestroy();
        }

        private int Dp(int dp) => (int)(dp * Resources!.DisplayMetrics!.Density);
    }
}
