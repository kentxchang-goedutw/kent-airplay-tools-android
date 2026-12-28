using System;
using Android.Media;
using Java.Nio;

namespace TouShangLaiAirPlay.Audio
{
    public enum AirPlayAudioCodec
    {
        AacEld = 0x1000000,
        AacLc = 0x400000,
        Alac = 0x40000,
        Pcm = 0
    }

    /// <summary>
    /// Android MediaCodec AAC decoder (supports AAC-ELD and AAC-LC via Android's built-in FDK-AAC codec).
    /// </summary>
    public sealed class AndroidAacDecoder : IDisposable
    {
        // AirPlay AAC-ELD: AOT 39, 44100Hz (index 4), 2ch, 480 samples/frame
        private static readonly byte[] AacEldConfig = { 0xF8, 0xE8, 0x50, 0x00 };
        // AirPlay AAC-LC: AOT 2, 44100Hz (index 4), 2ch, 1024 samples/frame
        private static readonly byte[] AacLcConfig = { 0x12, 0x10 };

        private readonly object _lock = new();
        private MediaCodec? _codec;
        private readonly MediaCodec.BufferInfo _bufferInfo = new();
        private bool _disposed;

        public AndroidAacDecoder(AirPlayAudioCodec codec)
        {
            if (codec == AirPlayAudioCodec.Pcm)
                return;

            var format = MediaFormat.CreateAudioFormat(MediaFormat.MimetypeAudioAac, 44100, 2);
            format.SetInteger(MediaFormat.KeyIsAdts, 0);
            format.SetInteger(MediaFormat.KeyAacProfile,
                codec == AirPlayAudioCodec.AacLc
                    ? (int)MediaCodecProfileType.Aacobjectlc
                    : (int)MediaCodecProfileType.Aacobjecteld);

            byte[] asc = codec == AirPlayAudioCodec.AacLc ? AacLcConfig : AacEldConfig;
            format.SetByteBuffer("csd-0", ByteBuffer.Wrap(asc));

            _codec = MediaCodec.CreateDecoderByType(MediaFormat.MimetypeAudioAac);
            _codec.Configure(format, null, null, MediaCodecConfigFlags.None);
            _codec.Start();
        }

        public byte[]? DecodeFrame(byte[] rawAacFrame)
        {
            if (_disposed || rawAacFrame.Length == 0)
                return null;

            lock (_lock)
            {
                if (_disposed || _codec == null)
                    return null;

                try
                {
                    int inIndex = _codec.DequeueInputBuffer(10_000);
                    if (inIndex >= 0)
                    {
                        var inBuf = _codec.GetInputBuffer(inIndex);
                        if (inBuf != null)
                        {
                            inBuf.Clear();
                            inBuf.Put(rawAacFrame);
                            _codec.QueueInputBuffer(inIndex, 0, rawAacFrame.Length, 0, MediaCodecBufferFlags.None);
                        }
                    }

                    int outIndex = _codec.DequeueOutputBuffer(_bufferInfo, 10_000);
                    while (outIndex == (int)MediaCodecInfoState.OutputFormatChanged ||
                           outIndex == (int)MediaCodecInfoState.OutputBuffersChanged)
                    {
                        outIndex = _codec.DequeueOutputBuffer(_bufferInfo, 5_000);
                    }

                    if (outIndex >= 0)
                    {
                        try
                        {
                            if (_bufferInfo.Size > 0)
                            {
                                var outBuf = _codec.GetOutputBuffer(outIndex);
                                if (outBuf != null)
                                {
                                    outBuf.Position(_bufferInfo.Offset);
                                    outBuf.Limit(_bufferInfo.Offset + _bufferInfo.Size);
                                    byte[] pcm = new byte[_bufferInfo.Size];
                                    outBuf.Get(pcm);
                                    return pcm;
                                }
                            }
                        }
                        finally
                        {
                            _codec.ReleaseOutputBuffer(outIndex, false);
                        }
                    }
                }
                catch
                {
                    // Drop corrupted frame safely
                }

                return null;
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                if (_codec != null)
                {
                    try { _codec.Stop(); } catch { }
                    try { _codec.Release(); } catch { }
                    _codec = null;
                }
            }
        }
    }
}
