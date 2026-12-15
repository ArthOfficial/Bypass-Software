using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace BypassSoftware
{
    internal sealed class ScreenRecording : IDisposable
    {
        public const string FilePrefix = "Bypass-Software-";
        private const int FramesPerSecond = 15;
        private const long SegmentLimit = 1024L * 1024 * 1024;
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private readonly Stopwatch clock = new Stopwatch();
        private readonly Thread writer;
        private readonly string fileBase;
        private readonly Size size;
        private readonly Func<Frame> latest;
        private readonly ActivityLog log;

        public ScreenRecording(string directory, Size size, Func<Frame> latest, Frame firstFrame, ActivityLog log)
        {
            this.size = size;
            this.latest = latest;
            this.log = log;
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            fileBase = Path.Combine(directory, FilePrefix + stamp + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            writer = new Thread(() => Record(firstFrame)) { IsBackground = true, Name = "Bypass Software recording" };
            writer.Start();
        }

        public bool Finished { get { return !writer.IsAlive; } }
        public bool Stopping { get { return stop.WaitOne(0); } }
        public TimeSpan Elapsed { get { return clock.Elapsed; } }
        public string LastSavedFile { get; private set; }
        public string Error { get; private set; }

        public void RequestStop() { stop.Set(); }

        private void Record(Frame frame)
        {
            AviFile part = null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(fileBase));
                int segment = 1;
                part = new AviFile(fileBase + ".avi", size, FramesPerSecond);
                log.Write("Recording started.");
                clock.Start();
                long sample = 0;
                do
                {
                    frame = latest() ?? frame;
                    if (part.Length + frame.Bytes.Length > SegmentLimit)
                    {
                        SavePart(part);
                        segment++;
                        part = new AviFile(fileBase + "-part-" + segment.ToString("D2", CultureInfo.InvariantCulture) + ".avi", size, FramesPerSecond);
                    }
                    part.WriteFrame(frame.Bytes);
                    sample++;
                    long wait = sample * 1000 / FramesPerSecond - clock.ElapsedMilliseconds;
                    if (wait < -2000) sample = clock.ElapsedMilliseconds * FramesPerSecond / 1000;
                    if (stop.WaitOne((int)Math.Max(0, wait))) break;
                } while (true);
                SavePart(part);
            }
            catch (Exception error)
            {
                Error = error.Message;
                log.Write("Recording error: " + Error);
            }
            finally
            {
                clock.Stop();
                if (part != null)
                {
                    try { part.Dispose(); }
                    catch (IOException error)
                    {
                        Error = error.Message;
                        log.Write("Recording close error: " + Error);
                    }
                }
                log.Write("Recording ended.");
            }
        }

        private void SavePart(AviFile part)
        {
            part.Save();
            LastSavedFile = part.Path;
            log.Write("Recording saved: " + System.IO.Path.GetFileName(part.Path));
        }

        public void Dispose()
        {
            RequestStop();
            writer.Join();
            stop.Dispose();
        }
    }

    internal sealed class AviFile : IDisposable
    {
        private readonly BinaryWriter writer;
        private readonly string partialPath;
        private readonly uint rate;
        private readonly List<IndexEntry> frames = new List<IndexEntry>();
        private long mainHeader;
        private long streamHeader;
        private long movieList;
        private uint largestFrame;

        public AviFile(string path, Size size, int rate)
        {
            Path = path;
            this.rate = (uint)rate;
            partialPath = path + ".partial";
            writer = new BinaryWriter(new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 128 * 1024));
            try { WriteHeader(size, rate); }
            catch { writer.Dispose(); throw; }
        }

        public string Path { get; private set; }
        public long Length { get { return writer.BaseStream.Position; } }

        private void WriteHeader(Size size, int rate)
        {
            BeginChunk("RIFF", "AVI ");
            long headers = BeginChunk("LIST", "hdrl");
            mainHeader = BeginChunk("avih");
            writer.Write(1000000 / rate);
            writer.Write(0); // Maximum bytes per second, filled when saving.
            writer.Write(0);
            writer.Write(0x10); // AVIF_HASINDEX.
            writer.Write(0); // Total frames.
            writer.Write(0);
            writer.Write(1);
            writer.Write(0); // Suggested buffer size.
            writer.Write(size.Width);
            writer.Write(size.Height);
            writer.Write(new byte[16]);
            EndChunk(mainHeader);

            long stream = BeginChunk("LIST", "strl");
            streamHeader = BeginChunk("strh");
            FourCC("vids");
            FourCC("MJPG");
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(1); // Time scale.
            writer.Write(rate);
            writer.Write(0);
            writer.Write(0); // Stream length in frames.
            writer.Write(0); // Suggested buffer size.
            writer.Write(uint.MaxValue);
            writer.Write(0);
            writer.Write(0);
            writer.Write((short)size.Width);
            writer.Write((short)size.Height);
            EndChunk(streamHeader);

            long format = BeginChunk("strf");
            writer.Write(40);
            writer.Write(size.Width);
            writer.Write(size.Height);
            writer.Write((short)1);
            writer.Write((short)24);
            FourCC("MJPG");
            writer.Write(size.Width * size.Height * 3);
            writer.Write(new byte[16]);
            EndChunk(format);
            EndChunk(stream);
            EndChunk(headers);
            movieList = BeginChunk("LIST", "movi");
        }

        public void WriteFrame(byte[] jpeg)
        {
            uint offset = checked((uint)(Length - movieList - 4));
            FourCC("00dc");
            writer.Write(jpeg.Length);
            writer.Write(jpeg);
            if ((jpeg.Length & 1) != 0) writer.Write((byte)0);
            frames.Add(new IndexEntry(offset, jpeg.Length));
            largestFrame = Math.Max(largestFrame, (uint)jpeg.Length);
        }

        public void Save()
        {
            EndChunk(movieList);
            long index = BeginChunk("idx1");
            foreach (IndexEntry frame in frames)
            {
                FourCC("00dc");
                writer.Write(0x10); // AVIIF_KEYFRAME.
                writer.Write(frame.Offset);
                writer.Write(frame.Length);
            }
            EndChunk(index);
            EndChunk(4);
            Patch(mainHeader + 8, largestFrame * rate);
            Patch(mainHeader + 20, (uint)frames.Count);
            Patch(mainHeader + 32, largestFrame);
            Patch(streamHeader + 36, (uint)frames.Count);
            Patch(streamHeader + 40, largestFrame);
            writer.Flush();
            ((FileStream)writer.BaseStream).Flush(true);
            writer.Dispose();
            File.Move(partialPath, Path);
        }

        private long BeginChunk(string name, string type = null)
        {
            FourCC(name);
            long size = Length;
            writer.Write(0);
            if (type != null) FourCC(type);
            return size;
        }

        private void EndChunk(long size) { Patch(size, checked((uint)(Length - size - 4))); }

        private void Patch(long position, uint value)
        {
            long end = Length;
            writer.BaseStream.Position = position;
            writer.Write(value);
            writer.BaseStream.Position = end;
        }

        private void FourCC(string value) { writer.Write(Encoding.ASCII.GetBytes(value)); }

        public void Dispose() { writer.Dispose(); }

        private struct IndexEntry
        {
            public readonly uint Offset;
            public readonly int Length;
            public IndexEntry(uint offset, int length) { Offset = offset; Length = length; }
        }
    }
}
