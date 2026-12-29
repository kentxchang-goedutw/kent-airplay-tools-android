using System;
using System.Collections.Generic;
using Android.Media;
using Android.OS;
using Android.Views;
using Java.Nio;

namespace TouShangLaiAirPlay.Video
{
    /// <summary>
    /// Hardware-accelerated H.264 decoder using Android MediaCodec rendering directly to a Surface,
    /// with explicit SPS/PPS csd-0/csd-1 configuration and software decoder fallback.
    /// </summary>
    public sealed class AndroidH264Decoder : IDisposable
    {
        private readonly object _lock = new();
        private readonly Action<string>? _log;
        private MediaCodec? _codec;
        private Surface? _surface;
        private readonly MediaCodec.BufferInfo _bufferInfo = new();
        private int _width;
        private int _height;
        private readonly int _rotationDegrees;
        private long _ptsUs;
        private byte[]? _cachedSps;
        private byte[]? _cachedPps;
        private bool _forceSoftware;
        private int _consecutiveErrors;
        private int _framesWithoutOutput;
        private bool _stallNotified;
        private bool _loggedFirstFrame;
        private bool _disposed;

        public event Action<int, int>? VideoSizeChanged;
        public event Action? FrameRendered;
        public event Action? DecoderStalled;

        public bool IsSoftwareMode => _forceSoftware;

        public AndroidH264Decoder(Surface surface, int width = 1920, int height = 1080, bool preferSoftware = false, int rotationDegrees = 0, Action<string>? log = null)
        {
            _surface = surface;
            _width = width > 16 ? width : 1920;
            _height = height > 16 ? height : 1080;
            _forceSoftware = preferSoftware;
            _rotationDegrees = ((rotationDegrees % 360) + 360) % 360;
            _log = log;
        }

        private bool InitCodec(int width, int height)
        {
            ReleaseCodec();
            if (_surface == null || !_surface.IsValid) return false;

            int w = width > 16 ? width : 1920;
            int h = height > 16 ? height : 1080;

            var format = MediaFormat.CreateVideoFormat(MediaFormat.MimetypeVideoAvc, w, h);
            format.SetInteger(MediaFormat.KeyMaxInputSize, 4 * 1024 * 1024);
            // Enable adaptive playback headroom so portrait <-> landscape rotation never requires recreating the codec
            format.SetInteger(MediaFormat.KeyMaxWidth, Math.Max(w, 2048));
            format.SetInteger(MediaFormat.KeyMaxHeight, Math.Max(h, 2048));
            if (_rotationDegrees != 0)
            {
                format.SetInteger(MediaFormat.KeyRotation, _rotationDegrees);
            }

            if (_cachedSps != null && _cachedSps.Length > 0)
                format.SetByteBuffer("csd-0", ByteBuffer.Wrap(_cachedSps));
            if (_cachedPps != null && _cachedPps.Length > 0)
                format.SetByteBuffer("csd-1", ByteBuffer.Wrap(_cachedPps));

            if (!_forceSoftware && Build.VERSION.SdkInt >= BuildVersionCodes.R)
            {
                try { format.SetInteger("low-latency", 1); } catch { }
            }

            string? chosenName = null;
            try
            {
                if (!_forceSoftware)
                {
                    _codec = MediaCodec.CreateDecoderByType(MediaFormat.MimetypeVideoAvc);
                    chosenName = _codec.Name;
                    _codec.Configure(format, _surface, null, MediaCodecConfigFlags.None);
                    _codec.Start();
                }
                else
                {
                    _codec = CreateSoftwareAvcDecoder();
                    chosenName = _codec.Name;
                    _codec.Configure(format, _surface, null, MediaCodecConfigFlags.None);
                    _codec.Start();
                }
            }
            catch (Exception ex)
            {
                _log?.Invoke($"H.264 解碼器 ({chosenName ?? "default"}) 初始化失敗: {ex.Message}");
                ReleaseCodec();
                if (!_forceSoftware)
                {
                    _forceSoftware = true;
                    try
                    {
                        _codec = CreateSoftwareAvcDecoder();
                        chosenName = _codec.Name;
                        _codec.Configure(format, _surface, null, MediaCodecConfigFlags.None);
                        _codec.Start();
                        _log?.Invoke($"已切換為軟體 H.264 解碼器: {chosenName}");
                    }
                    catch (Exception swEx)
                    {
                        _log?.Invoke($"軟體 H.264 解碼器初始化失敗: {swEx.Message}");
                        ReleaseCodec();
                        return false;
                    }
                }
                else
                {
                    return false;
                }
            }

            _ptsUs = 0;
            _consecutiveErrors = 0;
            _framesWithoutOutput = 0;
            _stallNotified = false;
            _loggedFirstFrame = false;
            string modeTag = _forceSoftware ? "軟解" : "硬解";
            string rotTag = _rotationDegrees != 0 ? $", rot={_rotationDegrees}°" : string.Empty;
            _log?.Invoke($"H.264 解碼器已啟動: {chosenName} [{modeTag}] ({w}x{h}{rotTag}, SPS={_cachedSps?.Length ?? 0}B, PPS={_cachedPps?.Length ?? 0}B)");
            return true;
        }

        private static MediaCodec CreateSoftwareAvcDecoder()
        {
            string[] candidates = { "c2.android.avc.decoder", "OMX.google.h264.decoder" };
            foreach (var name in candidates)
            {
                try { return MediaCodec.CreateByCodecName(name); } catch { }
            }
            return MediaCodec.CreateDecoderByType(MediaFormat.MimetypeVideoAvc);
        }

        public void DecodeAndRender(byte[] annexBData, bool spsPpsChanged, int width, int height)
        {
            if (annexBData == null || annexBData.Length == 0) return;

            lock (_lock)
            {
                if (_disposed || _surface == null || !_surface.IsValid) return;

                bool extractedNewCsd = ExtractSpsPps(annexBData);

                if (width > 16) _width = width;
                if (height > 16) _height = height;

                if (_codec == null)
                {
                    // Wait until we have SPS/PPS so MediaCodec configures reliably across all SoCs
                    if (_cachedSps == null || _cachedPps == null)
                    {
                        if (!extractedNewCsd) return;
                    }

                    if (!InitCodec(_width, _height))
                        return;
                }
                else if (spsPpsChanged)
                {
                    // Feed new SPS/PPS/IDR inline into the existing MediaCodec (adaptive playback)
                    // instead of tearing down & re-configuring on the same Surface, which stalls Amlogic c2 decoders!
                    _log?.Invoke($"H.264 偵測到解析度/SPS 變更 ({_width}x{_height})，動態套用至現有解碼器");
                    _framesWithoutOutput = 0;
                    _stallNotified = false;
                }

                if (_codec == null) return;

                try
                {
                    int inIndex = _codec.DequeueInputBuffer(20_000);
                    if (inIndex >= 0)
                    {
                        var inBuf = _codec.GetInputBuffer(inIndex);
                        if (inBuf != null)
                        {
                            inBuf.Clear();
                            if (inBuf.Capacity() < annexBData.Length)
                            {
                                _log?.Invoke($"H.264 輸入緩衝不足: cap={inBuf.Capacity()}, frame={annexBData.Length}");
                                return;
                            }
                            inBuf.Put(annexBData);
                            _ptsUs += 16_666;
                            _codec.QueueInputBuffer(inIndex, 0, annexBData.Length, _ptsUs, MediaCodecBufferFlags.None);
                            _framesWithoutOutput++;
                        }
                    }

                    DrainOutput();
                    _consecutiveErrors = 0;

                    if (_framesWithoutOutput >= 45 && !_stallNotified)
                    {
                        _stallNotified = true;
                        _log?.Invoke($"H.264 解碼器連續 {_framesWithoutOutput} 幀無輸出，觸發自動重建 Surface 恢復");
                        DecoderStalled?.Invoke();
                    }
                }
                catch (Exception ex)
                {
                    _consecutiveErrors++;
                    _log?.Invoke($"H.264 解碼例外 (#{_consecutiveErrors})，重建解碼器: {ex.Message}");
                    if (!_forceSoftware && _consecutiveErrors >= 3)
                    {
                        _forceSoftware = true;
                        _log?.Invoke("硬體 H.264 解碼連續失敗，自動切換為軟體解碼器");
                    }
                    try { InitCodec(_width, _height); } catch { }
                }
            }
        }

        private bool ExtractSpsPps(byte[] data)
        {
            bool found = false;
            var starts = new List<int>();

            for (int i = 0; i <= data.Length - 4; i++)
            {
                if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 0 && data[i + 3] == 1)
                {
                    starts.Add(i);
                    i += 3;
                }
            }

            for (int s = 0; s < starts.Count; s++)
            {
                int start = starts[s];
                int end = (s + 1 < starts.Count) ? starts[s + 1] : data.Length;
                int len = end - start;
                if (len <= 4) continue;

                int nalType = data[start + 4] & 0x1F;
                if (nalType == 7) // SPS
                {
                    var sps = new byte[len];
                    System.Buffer.BlockCopy(data, start, sps, 0, len);
                    _cachedSps = sps;
                    found = true;
                }
                else if (nalType == 8) // PPS
                {
                    var pps = new byte[len];
                    System.Buffer.BlockCopy(data, start, pps, 0, len);
                    _cachedPps = pps;
                    found = true;
                }
            }

            return found;
        }

        private void DrainOutput()
        {
            if (_codec == null) return;

            for (int i = 0; i < 8; i++)
            {
                int outIndex = _codec.DequeueOutputBuffer(_bufferInfo, 5_000);
                if (outIndex == (int)MediaCodecInfoState.TryAgainLater)
                {
                    break;
                }
                else if (outIndex == (int)MediaCodecInfoState.OutputFormatChanged)
                {
                    try
                    {
                        var fmt = _codec.OutputFormat;
                        int w = fmt.GetInteger(MediaFormat.KeyWidth);
                        int h = fmt.GetInteger(MediaFormat.KeyHeight);
                        if (fmt.ContainsKey("crop-right") && fmt.ContainsKey("crop-left"))
                            w = fmt.GetInteger("crop-right") - fmt.GetInteger("crop-left") + 1;
                        if (fmt.ContainsKey("crop-bottom") && fmt.ContainsKey("crop-top"))
                            h = fmt.GetInteger("crop-bottom") - fmt.GetInteger("crop-top") + 1;

                        if (w > 0 && h > 0)
                        {
                            _width = w;
                            _height = h;
                            string colorDiag = DescribeOutputColorFormat(fmt);
                            _log?.Invoke($"H.264 輸出格式變更: {w}x{h} | {colorDiag}");
                            VideoSizeChanged?.Invoke(w, h);
                        }
                    }
                    catch { }
                }
                else if (outIndex >= 0)
                {
                    _codec.ReleaseOutputBuffer(outIndex, true);
                    _framesWithoutOutput = 0;
                    _stallNotified = false;
                    if (!_loggedFirstFrame)
                    {
                        _loggedFirstFrame = true;
                        _log?.Invoke($"H.264 首幀渲染成功 ({_width}x{_height})");
                    }
                    FrameRendered?.Invoke();
                }
                else
                {
                    break;
                }
            }
        }

        private static string DescribeOutputColorFormat(MediaFormat fmt)
        {
            var parts = new List<string>();

            if (fmt.ContainsKey(MediaFormat.KeyColorFormat))
            {
                int cf = fmt.GetInteger(MediaFormat.KeyColorFormat);
                string cfName = cf switch
                {
                    0x7F420888 => "YUV420Flexible",
                    19 => "YUV420Planar(I420)",
                    21 => "YUV420SemiPlanar(NV12)",
                    0x7F000789 => "Surface",
                    _ => "Vendor"
                };
                parts.Add($"fmt={cfName}(0x{cf:X})");
            }

            if (fmt.ContainsKey(MediaFormat.KeyColorStandard))
            {
                int cs = fmt.GetInteger(MediaFormat.KeyColorStandard);
                string csName = cs switch
                {
                    1 => "BT709",
                    2 => "BT601_PAL",
                    4 => "BT601_NTSC",
                    6 => "BT2020",
                    _ => cs.ToString()
                };
                parts.Add($"std={csName}");
            }

            if (fmt.ContainsKey(MediaFormat.KeyColorRange))
            {
                int cr = fmt.GetInteger(MediaFormat.KeyColorRange);
                string crName = cr switch
                {
                    1 => "Full",
                    2 => "Limited",
                    _ => cr.ToString()
                };
                parts.Add($"range={crName}");
            }

            if (fmt.ContainsKey(MediaFormat.KeyColorTransfer))
            {
                int ct = fmt.GetInteger(MediaFormat.KeyColorTransfer);
                string ctName = ct switch
                {
                    1 => "Linear",
                    3 => "SDR",
                    6 => "ST2084(PQ)",
                    7 => "HLG",
                    _ => ct.ToString()
                };
                parts.Add($"xfer={ctName}");
            }

            if (fmt.ContainsKey("stride"))
                parts.Add($"stride={fmt.GetInteger("stride")}");
            if (fmt.ContainsKey("slice-height"))
                parts.Add($"sliceH={fmt.GetInteger("slice-height")}");

            return parts.Count > 0 ? string.Join(", ", parts) : "color=default";
        }

        private void ReleaseCodec()
        {
            if (_codec != null)
            {
                try { _codec.Stop(); } catch { }
                try { _codec.Release(); } catch { }
                _codec = null;
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                ReleaseCodec();
                _surface = null;
            }
        }
    }
}
