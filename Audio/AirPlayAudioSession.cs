using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using AirPlay;
using AirPlay.Utils;
using Android.Media;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using TouShangLaiAirPlay.AirPlay;

namespace TouShangLaiAirPlay.Audio
{
    /// <summary>
    /// Per-device AirPlay Audio receiver for Android
    /// (UDP RTP -> Reorder/Jitter Buffer -> AES-128-CBC -> MediaCodec AAC -> AudioTrack).
    /// </summary>
    public sealed class AirPlayAudioSession : IDisposable
    {
        private const int JitterRingSize = 256;
        private const int PrebufferFrames = 7;
        private const int MaxGapSkipFrames = 8;

        private readonly AirPlaySession _session;
        private readonly AirPlayAudioCodec _codec;
        private readonly Action<string> _log;
        private readonly UdpClient _dataUdp;
        private readonly UdpClient _controlUdp;
        private readonly CancellationTokenSource _cts = new();

        private readonly byte[]?[] _ring = new byte[]?[JitterRingSize];
        private readonly ushort[] _ringSeq = new ushort[JitterRingSize];
        private readonly bool[] _ringValid = new bool[JitterRingSize];
        private bool _hasStartSeq;
        private ushort _nextSeq;
        private ushort _highestSeq;
        private int _queuedFrames;
        private bool _playbackStarted;

        private readonly object _audioLock = new();
        private AndroidAacDecoder? _decoder;
        private AudioTrack? _audioTrack;
        private byte[]? _eaesKey16;
        private byte[]? _aesIv16;
        private float _volume = 1.0f;
        private bool _muted;
        private int _disposed;

        public int DataPort { get; }
        public int ControlPort { get; }

        public bool IsMuted
        {
            get => _muted;
            set
            {
                _muted = value;
                ApplyVolume();
            }
        }

        public AirPlayAudioSession(
            AirPlaySession session,
            AirPlayAudioCodec codec,
            int preferredDataPort,
            int preferredControlPort,
            Action<string> log)
        {
            _session = session;
            _codec = codec;
            _log = log;

            _dataUdp = BindDualModeUdp(preferredDataPort) ?? BindDualModeUdp(0)!;
            _dataUdp.Client.ReceiveBufferSize = 512 * 1024;
            _controlUdp = BindDualModeUdp(preferredControlPort) ?? BindDualModeUdp(0)!;
            DataPort = ((IPEndPoint)_dataUdp.Client.LocalEndPoint!).Port;
            ControlPort = ((IPEndPoint)_controlUdp.Client.LocalEndPoint!).Port;
        }

        public void Start()
        {
            try
            {
                if (_session.KeyMsg != null && _session.AesKey != null && _session.EcdhShared != null)
                {
                    if (_session.DecryptedAesKey == null)
                    {
                        var omgHax = new OmgHax();
                        var decrypted = new byte[16];
                        omgHax.DecryptAesKey(_session.KeyMsg, _session.AesKey, decrypted);
                        _session.DecryptedAesKey = decrypted;
                    }

                    byte[] hash = Utilities.Sha512(_session.DecryptedAesKey, _session.EcdhShared);
                    _eaesKey16 = Utilities.CopyOfRange(hash, 0, 16);
                    _aesIv16 = _session.AesIv != null && _session.AesIv.Length >= 16
                        ? Utilities.CopyOfRange(_session.AesIv, 0, 16)
                        : new byte[16];
                }

                _decoder = new AndroidAacDecoder(_codec);

                int minBuf = AudioTrack.GetMinBufferSize(44100, ChannelOut.Stereo, Encoding.Pcm16bit);
                int bufferBytes = Math.Max(minBuf * 4, 44100 * 4 / 5); // >= 200ms buffer

                var attrs = new AudioAttributes.Builder()
                    .SetUsage(AudioUsageKind.Media)!
                    .SetContentType(AudioContentType.Music)!
                    .Build()!;

                var format = new AudioFormat.Builder()
                    .SetSampleRate(44100)!
                    .SetEncoding(Encoding.Pcm16bit)!
                    .SetChannelMask(ChannelOut.Stereo)!
                    .Build()!;

                _audioTrack = new AudioTrack.Builder()
                    .SetAudioAttributes(attrs)!
                    .SetAudioFormat(format)!
                    .SetBufferSizeInBytes(bufferBytes)!
                    .SetTransferMode(AudioTrackMode.Stream)!
                    .Build();

                ApplyVolume();

                _log($"[槽位 {_session.SlotIndex + 1}] Android 音訊接收已啟動 ({_codec}, Data={DataPort}, Ctrl={ControlPort})");
            }
            catch (Exception ex)
            {
                _log($"[槽位 {_session.SlotIndex + 1}] Android 音訊初始化失敗: {ex.Message}");
            }

            var ct = _cts.Token;
            _ = Task.Run(() => DataLoopAsync(ct));
            _ = Task.Run(() => ControlLoopAsync(ct));
        }

        public void SetVolumeDb(double volumeDb)
        {
            if (volumeDb <= -140.0)
            {
                _volume = 0f;
            }
            else
            {
                double clamped = Math.Clamp(volumeDb, -30.0, 0.0);
                _volume = (float)Math.Pow(10.0, clamped / 20.0);
            }
            ApplyVolume();
        }

        public void Flush()
        {
            lock (_audioLock)
            {
                Array.Clear(_ringValid);
                Array.Clear(_ring);
                _hasStartSeq = false;
                _queuedFrames = 0;
                try
                {
                    if (_disposed == 0)
                    {
                        _audioTrack?.Pause();
                        _audioTrack?.Flush();
                    }
                    _playbackStarted = false;
                }
                catch { }
            }
        }

        private void ApplyVolume()
        {
            lock (_audioLock)
            {
                if (_disposed != 0) return;
                try
                {
                    _audioTrack?.SetVolume(_muted ? 0f : Math.Clamp(_volume, 0f, 1f));
                }
                catch { }
            }
        }

        private static short SeqDiff(ushort a, ushort b) => unchecked((short)(a - b));

        private async Task DataLoopAsync(CancellationToken ct)
        {
            var cbc = new CbcBlockCipher(new AesEngine());
            bool loggedFirstPacket = false;

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var res = await _dataUdp.ReceiveAsync(ct).ConfigureAwait(false);
                    var data = res.Buffer;
                    if (data.Length < 12) continue;

                    int rtpType = data[1] & 0x7F;
                    if (rtpType != 0x60) continue;

                    // Skip 16-byte AirPlay silence keepalive packet
                    if (data.Length == 16 && data[12] == 0x00 && data[13] == 0x68 && data[14] == 0x34 && data[15] == 0x00)
                        continue;

                    int payloadLen = data.Length - 12;
                    if (payloadLen <= 0) continue;

                    ushort seq = (ushort)((data[2] << 8) | data[3]);

                    byte[] rawAudio = new byte[payloadLen];
                    if (_eaesKey16 != null && _aesIv16 != null)
                    {
                        int encLen = (payloadLen / 16) * 16;
                        if (encLen > 0)
                        {
                            cbc.Init(false, new ParametersWithIV(new KeyParameter(_eaesKey16, 0, 16), _aesIv16, 0, 16));
                            for (int off = 0; off < encLen; off += 16)
                            {
                                cbc.ProcessBlock(data, 12 + off, rawAudio, off);
                            }
                        }
                        int rem = payloadLen - encLen;
                        if (rem > 0)
                        {
                            Buffer.BlockCopy(data, 12 + encLen, rawAudio, encLen, rem);
                        }
                    }
                    else
                    {
                        Buffer.BlockCopy(data, 12, rawAudio, 0, payloadLen);
                    }

                    lock (_audioLock)
                    {
                        if (_disposed != 0) break;

                        if (!_hasStartSeq)
                        {
                            _hasStartSeq = true;
                            _nextSeq = seq;
                            _highestSeq = seq;
                        }
                        else
                        {
                            short diffFromNext = SeqDiff(seq, _nextSeq);
                            if (diffFromNext < -100 || diffFromNext > 200)
                            {
                                Flush();
                                _hasStartSeq = true;
                                _nextSeq = seq;
                                _highestSeq = seq;
                            }
                            else if (diffFromNext < 0)
                            {
                                continue;
                            }
                            if (SeqDiff(seq, _highestSeq) > 0)
                            {
                                _highestSeq = seq;
                            }
                        }

                        int slot = seq % JitterRingSize;
                        if (!_ringValid[slot] || _ringSeq[slot] != seq)
                        {
                            _ring[slot] = rawAudio;
                            _ringSeq[slot] = seq;
                            _ringValid[slot] = true;
                            _queuedFrames++;
                        }

                        if (!_playbackStarted && _queuedFrames < PrebufferFrames)
                        {
                            continue;
                        }

                        while (true)
                        {
                            int curSlot = _nextSeq % JitterRingSize;
                            if (_ringValid[curSlot] && _ringSeq[curSlot] == _nextSeq)
                            {
                                byte[] frame = _ring[curSlot]!;
                                _ringValid[curSlot] = false;
                                _ring[curSlot] = null;
                                _queuedFrames = Math.Max(0, _queuedFrames - 1);
                                _nextSeq++;

                                byte[]? pcm = _codec == AirPlayAudioCodec.Pcm
                                    ? frame
                                    : _decoder?.DecodeFrame(frame);

                                if (pcm != null && pcm.Length > 0 && _audioTrack != null)
                                {
                                    if (!_playbackStarted)
                                    {
                                        _playbackStarted = true;
                                        _audioTrack.Play();
                                    }
                                    _audioTrack.Write(pcm, 0, pcm.Length, WriteMode.NonBlocking);
                                    if (!loggedFirstPacket)
                                    {
                                        loggedFirstPacket = true;
                                        _log($"[槽位 {_session.SlotIndex + 1}] 音訊解碼播放中 ({_codec}, {pcm.Length}B/frame)");
                                    }
                                }
                            }
                            else if (SeqDiff(_highestSeq, _nextSeq) >= MaxGapSkipFrames)
                            {
                                _nextSeq++;
                            }
                            else
                            {
                                break;
                            }
                        }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch { }
            }
        }

        private async Task ControlLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await _controlUdp.ReceiveAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch { }
            }
        }

        private static UdpClient? BindDualModeUdp(int port)
        {
            try
            {
                var udp = new UdpClient(AddressFamily.InterNetworkV6);
                udp.Client.DualMode = true;
                udp.Client.Bind(new IPEndPoint(IPAddress.IPv6Any, port));
                return udp;
            }
            catch
            {
                try { return new UdpClient(port); } catch { return null; }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { _cts.Cancel(); } catch { }
            try { _dataUdp.Close(); _dataUdp.Dispose(); } catch { }
            try { _controlUdp.Close(); _controlUdp.Dispose(); } catch { }
            lock (_audioLock)
            {
                try { _audioTrack?.Stop(); _audioTrack?.Release(); _audioTrack?.Dispose(); } catch { }
                _audioTrack = null;
                try { _decoder?.Dispose(); } catch { }
                _decoder = null;
            }
            try { _cts.Dispose(); } catch { }
        }
    }
}
