using System;
using System.Diagnostics;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Util;
using Android.Views;
using Android.Widget;
using TouShangLaiAirPlay.Video;

namespace TouShangLaiAirPlay.UI
{
    public sealed class DeviceSlotView : FrameLayout, TextureView.ISurfaceTextureListener
    {
        private static readonly Color[] SlotBorderColors =
        {
            Color.Rgb(137, 207, 240), // Macaron Sky
            Color.Rgb(195, 166, 255), // Macaron Lavender
            Color.Rgb(128, 222, 196), // Macaron Mint
            Color.Rgb(255, 182, 149)  // Macaron Peach
        };

        private static readonly Color[] SlotBadgeBgColors =
        {
            Color.Rgb(234, 246, 253), // Soft Sky
            Color.Rgb(243, 238, 255), // Soft Lavender
            Color.Rgb(233, 250, 244), // Soft Mint
            Color.Rgb(255, 241, 234)  // Soft Peach
        };

        private static readonly Color[] SlotTextColors =
        {
            Color.Rgb(42, 111, 151),  // Deep Sky
            Color.Rgb(94, 67, 150),   // Deep Lavender
            Color.Rgb(30, 117, 94),   // Deep Mint
            Color.Rgb(158, 75, 36)    // Deep Peach
        };

        private readonly Handler _uiHandler = new(Looper.MainLooper!);
        private readonly object _decoderLock = new();
        private AndroidH264Decoder? _decoder;
        private Surface? _surface;
        private byte[]? _lastKeyFrame;
        private int _lastKeyW;
        private int _lastKeyH;

        private readonly TextureView _textureView;
        private readonly LinearLayout _idlePanel;
        private readonly TextView _idleBadgeText;
        private readonly TextView _idleTitleText;
        private readonly LinearLayout _topOverlay;
        private readonly View _statusDot;
        private readonly TextView _slotLabelText;
        private readonly TextView _deviceNameText;
        private readonly TextView _statsText;
        private readonly Button _muteBtn;
        private readonly Button _rotateBtn;
        private readonly Button _maximizeBtn;
        private readonly Button _disconnectBtn;
        private readonly GestureDetector _gestureDetector;

        private int _slotIndex;
        private bool _isConnected;
        private bool _hasVideoFrame;
        private bool _isMaximized;
        private bool _isFullscreen;
        private bool _stretchFill;
        private bool _isMuted;
        private int _rotationAngle;
        private int _videoWidth = 1920;
        private int _videoHeight = 1080;
        private string _deviceName = string.Empty;

        private int _fpsFrameCount;
        private readonly Stopwatch _fpsWatch = Stopwatch.StartNew();
        private double _currentFps;

        public event EventHandler<int>? MaximizeRequested;
        public event EventHandler<int>? DisconnectRequested;
        public event EventHandler<(int SlotIndex, bool Muted)>? MuteToggled;
        public Action<string>? LogCallback { get; set; }

        public int SlotIndex => _slotIndex;
        public bool IsConnected => _isConnected;

        public DeviceSlotView(Context context, int slotIndex) : base(context)
        {
            _slotIndex = Math.Clamp(slotIndex, 0, 3);
            ClipToOutline = true;
            SetPadding(Dp(2), Dp(2), Dp(2), Dp(2));
            UpdateCardBackground();

            // Video TextureView — MUST stay Visible from creation so Android triggers OnSurfaceTextureAvailable!
            _textureView = new TextureView(context)
            {
                SurfaceTextureListener = this,
                Visibility = ViewStates.Visible
            };
            AddView(_textureView, new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

            // Idle Panel (opaque cover over TextureView until first frame is rendered)
            _idlePanel = new LinearLayout(context)
            {
                Orientation = Orientation.Vertical
            };
            _idlePanel.SetBackgroundColor(Color.Rgb(255, 253, 251));
            _idlePanel.SetGravity(GravityFlags.Center);
            _idlePanel.SetPadding(Dp(12), Dp(44), Dp(12), Dp(12));

            _idleBadgeText = new TextView(context)
            {
                Text = (_slotIndex + 1).ToString(),
                Gravity = GravityFlags.Center
            };
            _idleBadgeText.SetTextSize(ComplexUnitType.Sp, 24);
            _idleBadgeText.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
            _idleBadgeText.SetTextColor(SlotTextColors[_slotIndex]);
            var circle = new GradientDrawable();
            circle.SetShape(ShapeType.Oval);
            circle.SetColor(SlotBadgeBgColors[_slotIndex]);
            circle.SetStroke(Dp(2), SlotBorderColors[_slotIndex]);
            _idleBadgeText.Background = circle;
            _idlePanel.AddView(_idleBadgeText, new LinearLayout.LayoutParams(Dp(56), Dp(56)));

            _idleTitleText = new TextView(context)
            {
                Text = $"等待裝置 {_slotIndex + 1} 連線",
                Gravity = GravityFlags.Center
            };
            _idleTitleText.SetTextSize(ComplexUnitType.Sp, 15);
            _idleTitleText.SetTextColor(Color.Rgb(92, 82, 108));
            var titleLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(10)
            };
            _idlePanel.AddView(_idleTitleText, titleLp);

            var hintText = new TextView(context)
            {
                Text = "在 iPhone / iPad 開啟「螢幕鏡像輸出」連線",
                Gravity = GravityFlags.Center
            };
            hintText.SetTextSize(ComplexUnitType.Sp, 12);
            hintText.SetTextColor(Color.Rgb(150, 140, 166));
            var hintLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(4)
            };
            _idlePanel.AddView(hintText, hintLp);

            AddView(_idlePanel, new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

            // Top Overlay Header Bar
            _topOverlay = new LinearLayout(context)
            {
                Orientation = Orientation.Horizontal
            };
            _topOverlay.SetGravity(GravityFlags.CenterVertical);
            _topOverlay.SetPadding(Dp(8), Dp(4), Dp(8), Dp(4));
            _topOverlay.SetBackgroundColor(Color.Argb(215, 255, 252, 250));

            _slotLabelText = new TextView(context)
            {
                Text = $"裝置 {_slotIndex + 1}"
            };
            _slotLabelText.SetTextSize(ComplexUnitType.Sp, 11);
            _slotLabelText.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
            _slotLabelText.SetTextColor(SlotTextColors[_slotIndex]);
            _slotLabelText.SetPadding(Dp(7), Dp(2), Dp(7), Dp(2));
            var badgeBg = new GradientDrawable();
            badgeBg.SetCornerRadius(Dp(10));
            badgeBg.SetColor(SlotBadgeBgColors[_slotIndex]);
            _slotLabelText.Background = badgeBg;
            _topOverlay.AddView(_slotLabelText);

            _statusDot = new View(context);
            var dotLp = new LinearLayout.LayoutParams(Dp(8), Dp(8)) { LeftMargin = Dp(6), RightMargin = Dp(5) };
            SetDotColor(Color.Rgb(208, 196, 216));
            _topOverlay.AddView(_statusDot, dotLp);

            _deviceNameText = new TextView(context)
            {
                Text = "尚未連線"
            };
            _deviceNameText.SetSingleLine(true);
            _deviceNameText.SetTextSize(ComplexUnitType.Sp, 12);
            _deviceNameText.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
            _deviceNameText.SetTextColor(Color.Rgb(58, 49, 71));
            _topOverlay.AddView(_deviceNameText);

            _statsText = new TextView(context)
            {
                Text = string.Empty
            };
            _statsText.SetSingleLine(true);
            _statsText.SetTextSize(ComplexUnitType.Sp, 11);
            _statsText.SetTextColor(Color.Rgb(126, 116, 142));
            var statsLp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
            {
                LeftMargin = Dp(6)
            };
            _topOverlay.AddView(_statsText, statsLp);

            _muteBtn = CreateMiniButton("🔊");
            _muteBtn.Click += (_, _) =>
            {
                _isMuted = !_isMuted;
                _muteBtn.Text = _isMuted ? "🔇" : "🔊";
                MuteToggled?.Invoke(this, (_slotIndex, _isMuted));
            };
            _topOverlay.AddView(_muteBtn);

            _rotateBtn = CreateMiniButton("⟳");
            _rotateBtn.Click += (_, _) => ApplyRotation(_rotationAngle + 90, save: true);
            _topOverlay.AddView(_rotateBtn);

            _maximizeBtn = CreateMiniButton("⛶");
            _maximizeBtn.Click += (_, _) => MaximizeRequested?.Invoke(this, _slotIndex);
            _topOverlay.AddView(_maximizeBtn);

            _disconnectBtn = CreateMiniButton("✕");
            _disconnectBtn.SetTextColor(Color.Rgb(220, 38, 38));
            _disconnectBtn.Visibility = ViewStates.Gone;
            _disconnectBtn.Click += (_, _) => DisconnectRequested?.Invoke(this, _slotIndex);
            _topOverlay.AddView(_disconnectBtn);

            AddView(_topOverlay, new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Top));

            _gestureDetector = new GestureDetector(context, new DoubleTapListener(() =>
            {
                MaximizeRequested?.Invoke(this, _slotIndex);
            }));
        }

        public override bool OnTouchEvent(MotionEvent? e)
        {
            if (e != null)
                _gestureDetector.OnTouchEvent(e);
            return true;
        }

        private Button CreateMiniButton(string text)
        {
            var btn = new Button(Context!)
            {
                Text = text
            };
            btn.SetAllCaps(false);
            btn.SetTextSize(ComplexUnitType.Sp, 11);
            btn.SetTextColor(Color.Rgb(68, 59, 86));
            btn.SetPadding(Dp(6), Dp(2), Dp(6), Dp(2));
            btn.SetMinWidth(0);
            btn.SetMinimumWidth(0);
            btn.SetMinHeight(0);
            btn.SetMinimumHeight(Dp(26));
            var bg = new GradientDrawable();
            bg.SetCornerRadius(Dp(6));
            bg.SetColor(Color.Rgb(245, 240, 248));
            btn.Background = bg;
            var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(28))
            {
                LeftMargin = Dp(4)
            };
            btn.LayoutParameters = lp;
            return btn;
        }

        private void SetDotColor(Color color)
        {
            var d = new GradientDrawable();
            d.SetShape(ShapeType.Oval);
            d.SetColor(color);
            _statusDot.Background = d;
        }

        private void UpdateCardBackground()
        {
            var bg = new GradientDrawable();
            if (_isFullscreen)
            {
                bg.SetCornerRadius(0);
                bg.SetColor(Color.Black);
                SetPadding(0, 0, 0, 0);
            }
            else
            {
                bg.SetCornerRadius(Dp(12));
                bg.SetColor(_isConnected && _hasVideoFrame ? Color.Rgb(24, 22, 30) : Color.Rgb(255, 253, 251));
                bg.SetStroke(Dp(2), _isConnected ? SlotBorderColors[_slotIndex] : Color.Rgb(234, 220, 232));
                SetPadding(Dp(2), Dp(2), Dp(2), Dp(2));
            }
            Background = bg;
        }

        public void SetStretchFill(bool stretchFill)
        {
            _stretchFill = stretchFill;
            _uiHandler.Post(UpdateTextureTransform);
        }

        public void SetFullscreenMode(bool isFullscreen)
        {
            _isFullscreen = isFullscreen;
            _uiHandler.Post(() =>
            {
                _topOverlay.Visibility = isFullscreen ? ViewStates.Gone : ViewStates.Visible;
                UpdateCardBackground();
                UpdateTextureTransform();
            });
        }

        public void SetMaximizedState(bool isMaximized)
        {
            _isMaximized = isMaximized;
            _uiHandler.Post(() =>
            {
                _maximizeBtn.Text = isMaximized ? "⊞" : "⛶";
            });
        }

        public void SetConnected(string deviceName, string clientIp)
        {
            _uiHandler.Post(() =>
            {
                _isConnected = true;
                _hasVideoFrame = false;
                _deviceName = string.IsNullOrWhiteSpace(deviceName) ? clientIp : deviceName;
                SetDotColor(Color.Rgb(77, 201, 162));
                _deviceNameText.Text = _deviceName;
                _statsText.Text = "連線中…";
                _disconnectBtn.Visibility = ViewStates.Visible;
                _idleTitleText.Text = $"{_deviceName} 已連線，等待畫面…";
                ApplyRotation(AppSettings.Current.GetRotation(_deviceName), save: false);
                UpdateCardBackground();
            });
        }

        public void SetStatus(string status)
        {
            _uiHandler.Post(() =>
            {
                if (!_isConnected || _hasVideoFrame) return;
                _statsText.Text = status;
                _idleTitleText.Text = $"{_deviceName}：{status}";
            });
        }

        public void SetDisconnected()
        {
            lock (_decoderLock)
            {
                _decoder?.Dispose();
                _decoder = null;
                _lastKeyFrame = null;
            }

            _uiHandler.Post(() =>
            {
                _isConnected = false;
                _hasVideoFrame = false;
                _deviceName = string.Empty;
                _idlePanel.Visibility = ViewStates.Visible;
                _idleTitleText.Text = $"等待裝置 {_slotIndex + 1} 連線";
                SetDotColor(Color.Rgb(208, 196, 216));
                _deviceNameText.Text = "尚未連線";
                _statsText.Text = string.Empty;
                _disconnectBtn.Visibility = ViewStates.Gone;
                ApplyRotation(0, save: false);
                UpdateCardBackground();
            });
        }

        public void ApplyRotation(int degrees, bool save = true)
        {
            _rotationAngle = ((degrees % 360) + 360) % 360;
            _uiHandler.Post(() =>
            {
                _rotateBtn.Text = _rotationAngle == 0 ? "⟳" : $"⟳{_rotationAngle}°";
                UpdateTextureTransform();
            });
            if (save && _isConnected && !string.IsNullOrWhiteSpace(_deviceName))
            {
                AppSettings.Current.SetRotation(_deviceName, _rotationAngle);
            }
        }

        public void PushH264Frame(byte[] annexBData, bool spsPpsChanged, int width = 0, int height = 0)
        {
            lock (_decoderLock)
            {
                if (spsPpsChanged || _lastKeyFrame == null || ContainsSps(annexBData))
                {
                    _lastKeyFrame = annexBData;
                    _lastKeyW = width;
                    _lastKeyH = height;
                }

                if (_surface == null || !_surface.IsValid)
                {
                    return;
                }

                if (_decoder == null)
                {
                    _decoder = CreateDecoder(_surface, width, height);
                }

                _decoder.DecodeAndRender(annexBData, spsPpsChanged, width, height);
            }
        }

        private static bool ContainsSps(byte[] data)
        {
            int limit = Math.Min(data.Length - 5, 64);
            for (int i = 0; i <= limit; i++)
            {
                if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 0 && data[i + 3] == 1 && (data[i + 4] & 0x1F) == 7)
                    return true;
            }
            return false;
        }

        private AndroidH264Decoder CreateDecoder(Surface surface, int width, int height)
        {
            var dec = new AndroidH264Decoder(surface, width, height, msg => LogCallback?.Invoke($"[槽位 {_slotIndex + 1}] {msg}"));
            dec.VideoSizeChanged += (w, h) =>
            {
                _videoWidth = w;
                _videoHeight = h;
                _uiHandler.Post(UpdateTextureTransform);
            };
            dec.FrameRendered += OnFrameRendered;
            return dec;
        }

        private void OnFrameRendered()
        {
            _fpsFrameCount++;
            bool updateStats = false;
            if (_fpsWatch.ElapsedMilliseconds >= 1000)
            {
                _currentFps = _fpsFrameCount * 1000.0 / _fpsWatch.ElapsedMilliseconds;
                _fpsFrameCount = 0;
                _fpsWatch.Restart();
                updateStats = true;
            }

            if (!_hasVideoFrame || updateStats)
            {
                double fps = _currentFps;
                int w = _videoWidth;
                int h = _videoHeight;
                _uiHandler.Post(() =>
                {
                    if (!_isConnected) return;
                    if (!_hasVideoFrame)
                    {
                        _hasVideoFrame = true;
                        _idlePanel.Visibility = ViewStates.Gone;
                        _textureView.Visibility = ViewStates.Visible;
                        UpdateCardBackground();
                        UpdateTextureTransform();
                    }
                    _statsText.Text = $"{w}×{h} · {fps:0} FPS";
                });
            }
        }

        private void UpdateTextureTransform()
        {
            int viewW = _textureView.Width;
            int viewH = _textureView.Height;
            if (viewW <= 0 || viewH <= 0 || _videoWidth <= 0 || _videoHeight <= 0)
                return;

            var matrix = new Matrix();
            float cx = viewW * 0.5f;
            float cy = viewH * 0.5f;

            bool swapped = (_rotationAngle == 90 || _rotationAngle == 270);
            float contentW = swapped ? _videoHeight : _videoWidth;
            float contentH = swapped ? _videoWidth : _videoHeight;

            float scaleX;
            float scaleY;
            if (_stretchFill)
            {
                scaleX = 1f;
                scaleY = 1f;
            }
            else
            {
                float viewRatio = (float)viewW / viewH;
                float contentRatio = contentW / contentH;
                if (contentRatio > viewRatio)
                {
                    scaleX = 1f;
                    scaleY = viewRatio / contentRatio;
                }
                else
                {
                    scaleX = contentRatio / viewRatio;
                    scaleY = 1f;
                }
            }

            if (swapped)
            {
                // Compensate for TextureView's aspect ratio before rotating 90/270 deg
                float preScaleX = (float)viewH / viewW;
                float preScaleY = (float)viewW / viewH;
                matrix.PostScale(preScaleX * scaleY, preScaleY * scaleX, cx, cy);
                matrix.PostRotate(_rotationAngle, cx, cy);
            }
            else
            {
                matrix.PostScale(scaleX, scaleY, cx, cy);
                if (_rotationAngle != 0)
                    matrix.PostRotate(_rotationAngle, cx, cy);
            }

            _textureView.SetTransform(matrix);
        }

        public void OnSurfaceTextureAvailable(SurfaceTexture surface, int width, int height)
        {
            LogCallback?.Invoke($"[槽位 {_slotIndex + 1}] TextureView Surface 就緒 ({width}x{height})");
            lock (_decoderLock)
            {
                _surface?.Release();
                _surface = new Surface(surface);
                if (_lastKeyFrame != null)
                {
                    var frame = _lastKeyFrame;
                    _decoder?.Dispose();
                    _decoder = CreateDecoder(_surface, _lastKeyW, _lastKeyH);
                    _decoder.DecodeAndRender(frame, true, _lastKeyW, _lastKeyH);
                }
            }
            UpdateTextureTransform();
        }

        public void OnSurfaceTextureSizeChanged(SurfaceTexture surface, int width, int height)
        {
            UpdateTextureTransform();
        }

        public bool OnSurfaceTextureDestroyed(SurfaceTexture surface)
        {
            lock (_decoderLock)
            {
                _decoder?.Dispose();
                _decoder = null;
                _surface?.Release();
                _surface = null;
            }
            return true;
        }

        public void OnSurfaceTextureUpdated(SurfaceTexture surface) { }

        public void Cleanup()
        {
            lock (_decoderLock)
            {
                _decoder?.Dispose();
                _decoder = null;
                _surface?.Release();
                _surface = null;
            }
        }

        private int Dp(int dp) => (int)(dp * Resources!.DisplayMetrics!.Density);

        private sealed class DoubleTapListener : GestureDetector.SimpleOnGestureListener
        {
            private readonly Action _onDoubleTap;
            public DoubleTapListener(Action onDoubleTap) => _onDoubleTap = onDoubleTap;
            public override bool OnDoubleTap(MotionEvent e)
            {
                _onDoubleTap();
                return true;
            }
        }
    }
}
