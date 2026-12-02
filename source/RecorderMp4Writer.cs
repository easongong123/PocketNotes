using System;
using System.IO;
using System.Runtime.InteropServices;

namespace PocketNotes.Recorder
{
    /// <summary>
    /// Writes H.264 video into an MP4 container through the Windows Media Foundation sink writer.
    /// Frames are encoded as they arrive, so no intermediate PNG sequence is ever written to disk.
    /// </summary>
    internal sealed class Mp4Writer : IDisposable
    {
        private static readonly Guid Video = new Guid("73646976-0000-0010-8000-00AA00389B71");
        private static readonly Guid H264 = new Guid("34363248-0000-0010-8000-00AA00389B71");
        private static readonly Guid Rgb32 = new Guid("00000016-0000-0010-8000-00AA00389B71");
        private static readonly Guid MajorType = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static readonly Guid Subtype = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static readonly Guid FrameSize = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        private static readonly Guid FrameRate = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        private static readonly Guid PixelAspect = new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
        private static readonly Guid Interlace = new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        private static readonly Guid BitRate = new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e");

        private IMediaType output, input;
        private ISinkWriter writer;
        private int stream = -1;
        private bool writing, finished, disposed;
        private readonly int width, height;

        internal Mp4Writer(string path, int width, int height, int fps, int bitsPerSecond)
        {
            if (width < 16 || height < 16 || (width & 1) != 0 || (height & 1) != 0)
                throw new ArgumentException("H.264 输出需要大于 16 的偶数宽高。");
            this.width = width;
            this.height = height;
            int bitrate = Math.Max(600000, Math.Min(60000000, bitsPerSecond));
            Check(NativeMethods.MFStartup(0x00020070, 0), "初始化 Media Foundation");
            try
            {
                Check(NativeMethods.MFCreateSinkWriterFromURL(path, IntPtr.Zero, IntPtr.Zero, out writer), "创建 MP4 输出");
                Check(NativeMethods.MFCreateMediaType(out output), "创建输出媒体类型");
                Check(NativeMethods.MFCreateMediaType(out input), "创建输入媒体类型");
                Configure((IAttributes)output, H264, width, height, fps);
                SetUInt32((IAttributes)output, BitRate, bitrate);
                Configure((IAttributes)input, Rgb32, width, height, fps);
                Check(writer.AddStream(output, out stream), "添加视频流");
                Check(writer.SetInputMediaType(stream, input, IntPtr.Zero), "设置输入格式");
                Check(writer.BeginWriting(), "开始写入");
                writing = true;
            }
            catch
            {
                ReleaseAll();
                NativeMethods.MFShutdown();
                throw;
            }
        }

        internal void WriteFrame(IntPtr pixels, int stride, long timestampMilliseconds, long durationMilliseconds)
        {
            if (disposed) throw new ObjectDisposedException("Mp4Writer");
            if (!writing) throw new InvalidOperationException("编码器尚未开始写入。");
            if (pixels == IntPtr.Zero) throw new ArgumentNullException("pixels");
            if (durationMilliseconds < 1) durationMilliseconds = 1;
            int row = width * 4;
            int length = row * height;
            IMediaBuffer buffer = null;
            ISample sample = null;
            try
            {
                Check(NativeMethods.MFCreateMemoryBuffer(length, out buffer), "分配帧缓冲");
                IntPtr target;
                Check(buffer.Lock(out target, IntPtr.Zero, IntPtr.Zero), "锁定帧缓冲");
                try
                {
                    IntPtr bottomRow = new IntPtr(pixels.ToInt64() + (long)(height - 1) * stride);
                    Check(NativeMethods.MFCopyImage(target, row, bottomRow, -stride, row, height), "复制帧内容");
                }
                finally { Check(buffer.Unlock(), "解锁帧缓冲"); }
                Check(buffer.SetCurrentLength(length), "设置帧长度");
                Check(NativeMethods.MFCreateSample(out sample), "创建视频样本");
                Check(sample.AddBuffer(buffer), "附加帧到样本");
                Check(sample.SetSampleTime(TimeSpan.FromMilliseconds(timestampMilliseconds).Ticks), "设置帧时间");
                Check(sample.SetSampleDuration(TimeSpan.FromMilliseconds(durationMilliseconds).Ticks), "设置帧时长");
                Check(writer.WriteSample(stream, sample), "写入视频帧");
            }
            finally
            {
                ReleaseCom(sample);
                ReleaseCom(buffer);
            }
        }

        /// <summary>Finalizes the container. Throws when Media Foundation reports a failure.</summary>
        internal void Complete()
        {
            if (disposed || finished) return;
            if (!writing) throw new InvalidOperationException("编码器尚未开始写入。");
            try
            {
                Check(writer.FinalizeFile(), "完成 MP4 文件");
                finished = true;
                writing = false;
            }
            catch
            {
                writing = false;
                throw;
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            ReleaseAll();
            NativeMethods.MFShutdown();
        }

        private void ReleaseAll()
        {
            ReleaseCom(writer);
            writer = null;
            ReleaseCom(input);
            input = null;
            ReleaseCom(output);
            output = null;
            stream = -1;
        }

        private static void Configure(IAttributes media, Guid subtype, int width, int height, int fps)
        {
            SetGuid(media, MajorType, Video);
            SetGuid(media, Subtype, subtype);
            SetUInt32(media, Interlace, 2);
            SetPair(media, FrameSize, width, height);
            SetPair(media, FrameRate, fps, 1);
            SetPair(media, PixelAspect, 1, 1);
        }

        private static void SetGuid(IAttributes media, Guid key, Guid value)
        {
            Check(media.SetGuid(ref key, ref value), "设置媒体属性");
        }

        private static void SetUInt32(IAttributes media, Guid key, int value)
        {
            Check(media.SetUInt32(ref key, value), "设置媒体属性");
        }

        private static void SetPair(IAttributes media, Guid key, int first, int second)
        {
            Check(media.SetUInt64(ref key, ((ulong)(uint)first << 32) | (uint)second), "设置媒体尺寸");
        }

        private static void Check(int result, string operation)
        {
            if (result < 0) throw new IOException(operation + " 失败（0x" + result.ToString("X8") + "）", Marshal.GetExceptionForHR(result));
        }

        private static void ReleaseCom(object value)
        {
            if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
        }

        private static class NativeMethods
        {
            [DllImport("mfplat.dll", ExactSpelling = true)] internal static extern int MFStartup(int version, int flags);
            [DllImport("mfplat.dll", ExactSpelling = true)] internal static extern int MFShutdown();
            [DllImport("mfplat.dll", ExactSpelling = true)] internal static extern int MFCreateMediaType(out IMediaType type);
            [DllImport("mfplat.dll", ExactSpelling = true)] internal static extern int MFCreateMemoryBuffer(int size, out IMediaBuffer buffer);
            [DllImport("mfplat.dll", ExactSpelling = true)] internal static extern int MFCreateSample(out ISample sample);
            [DllImport("mfplat.dll", ExactSpelling = true)] internal static extern int MFCopyImage(IntPtr destination, int destinationStride, IntPtr source, int sourceStride, int width, int height);
            [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
            internal static extern int MFCreateSinkWriterFromURL(string path, IntPtr byteStream, IntPtr attributes, out ISinkWriter writer);
        }

        [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMediaType { }

        [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAttributes
        {
            void GetItem();
            void GetItemType();
            void CompareItem();
            void Compare();
            void GetUInt32();
            void GetUInt64();
            void GetDouble();
            void GetGuid();
            void GetStringLength();
            void GetString();
            void GetAllocatedString();
            void GetBlobSize();
            void GetBlob();
            void GetAllocatedBlob();
            void GetUnknown();
            void SetItem();
            void DeleteItem();
            void DeleteAllItems();
            [PreserveSig] int SetUInt32(ref Guid key, int value);
            [PreserveSig] int SetUInt64(ref Guid key, ulong value);
            void SetDouble();
            [PreserveSig] int SetGuid(ref Guid key, ref Guid value);
        }

        [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISample
        {
            void GetItem();
            void GetItemType();
            void CompareItem();
            void Compare();
            void GetUInt32();
            void GetUInt64();
            void GetDouble();
            void GetGuid();
            void GetStringLength();
            void GetString();
            void GetAllocatedString();
            void GetBlobSize();
            void GetBlob();
            void GetAllocatedBlob();
            void GetUnknown();
            void SetItem();
            void DeleteItem();
            void DeleteAllItems();
            void SetUInt32();
            void SetUInt64();
            void SetDouble();
            void SetGuid();
            void SetString();
            void SetBlob();
            void SetUnknown();
            void LockStore();
            void UnlockStore();
            void GetCount();
            void GetItemByIndex();
            void CopyAllItems();
            void GetSampleFlags();
            void SetSampleFlags();
            void GetSampleTime();
            [PreserveSig] int SetSampleTime(long time);
            void GetSampleDuration();
            [PreserveSig] int SetSampleDuration(long duration);
            void GetBufferCount();
            void GetBufferByIndex();
            void ConvertToContiguousBuffer();
            [PreserveSig] int AddBuffer(IMediaBuffer buffer);
        }

        [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMediaBuffer
        {
            [PreserveSig] int Lock(out IntPtr memory, IntPtr capacity, IntPtr length);
            [PreserveSig] int Unlock();
            void GetCurrentLength();
            [PreserveSig] int SetCurrentLength(int length);
        }

        [ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISinkWriter
        {
            [PreserveSig] int AddStream(IMediaType output, out int stream);
            [PreserveSig] int SetInputMediaType(int stream, IMediaType input, IntPtr parameters);
            [PreserveSig] int BeginWriting();
            [PreserveSig] int WriteSample(int stream, ISample sample);
            void SendStreamTick();
            void PlaceMarker();
            void NotifyEndOfSegment();
            void Flush();
            [PreserveSig] int FinalizeFile();
        }
    }
}
