using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BypassSoftware
{
    internal sealed class ShareSession : IDisposable
    {
        private readonly FrameStore frames = new FrameStore();
        private readonly ViewerServer server;

        public ShareSession(Rectangle area, bool localOnly)
        {
            OutputSize = ScreenCapture.Fit(area.Size, new Size(1920, 1080));
            server = new ViewerServer(frames, localOnly);
            try
            {
                LocalUrl = server.ViewerUrl(IPAddress.Loopback);
                ViewerUrl = localOnly ? LocalUrl : server.ViewerUrl(FindLanAddress());
                var capture = new Thread(() => Capture(area)) { IsBackground = true, Name = "Bypass Software screen capture" };
                capture.Start();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public string LocalUrl { get; private set; }
        public string ViewerUrl { get; private set; }
        public Size OutputSize { get; private set; }
        public int ViewerCount { get { return server.ViewerCount; } }
        public Frame LatestFrame { get { return frames.Latest; } }
        public Screenshot LatestScreenshot { get { return frames.LatestScreenshot; } }
        public string EndReason { get { return frames.EndReason; } }

        public Screenshot CaptureScreenshot() { return frames.CaptureScreenshot(); }

        private void Capture(Rectangle area)
        {
            const int frameInterval = 67;
            try
            {
                using (var capture = new ScreenCapture(area))
                {
                    var clock = Stopwatch.StartNew();
                    while (frames.EndReason == null)
                    {
                        long started = clock.ElapsedMilliseconds;
                        frames.Publish(capture.NextFrame());
                        int delay = frameInterval - (int)(clock.ElapsedMilliseconds - started);
                        if (delay > 0) Thread.Sleep(delay);
                    }
                }
            }
            catch (Exception error)
            {
                frames.End("Screen capture ended. " + error.Message);
            }
            finally { server.Dispose(); }
        }

        private static IPAddress FindLanAddress()
        {
            try
            {
                var addresses = from adapter in NetworkInterface.GetAllNetworkInterfaces()
                                let type = adapter.NetworkInterfaceType
                                where adapter.OperationalStatus == OperationalStatus.Up &&
                                    type != NetworkInterfaceType.Loopback && type != NetworkInterfaceType.Tunnel
                                let properties = adapter.GetIPProperties()
                                let hasGateway = properties.GatewayAddresses.Cast<GatewayIPAddressInformation>()
                                    .Any(gateway => gateway.Address.AddressFamily == AddressFamily.InterNetwork &&
                                        !gateway.Address.Equals(IPAddress.Any))
                                from unicast in properties.UnicastAddresses.Cast<UnicastIPAddressInformation>()
                                let address = unicast.Address
                                where address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address)
                                let bytes = address.GetAddressBytes()
                                let linkLocal = bytes[0] == 169 && bytes[1] == 254
                                orderby hasGateway descending, linkLocal ascending, type == NetworkInterfaceType.Wireless80211 descending
                                select address;
                return addresses.FirstOrDefault() ?? IPAddress.Loopback;
            }
            catch (NetworkInformationException) { return IPAddress.Loopback; }
        }

        public void Dispose() { server.Dispose(); }
    }

    internal sealed class Frame
    {
        public readonly byte[] Bytes;
        public Frame(byte[] bytes) { Bytes = bytes; }
    }

    internal sealed class Screenshot
    {
        public readonly int Number;
        public readonly Frame Frame;
        public Screenshot(int number, Frame frame)
        {
            Number = number;
            Frame = frame;
        }

        public string Version { get { return Number.ToString(CultureInfo.InvariantCulture); } }
    }

    internal sealed class FrameStore
    {
        private readonly object gate = new object();
        private Frame latest;
        private Screenshot screenshot;
        private string endReason;

        public Frame Latest { get { lock (gate) return latest; } }
        public Screenshot LatestScreenshot { get { lock (gate) return screenshot; } }
        public string EndReason { get { lock (gate) return endReason; } }

        public Screenshot CaptureScreenshot()
        {
            lock (gate)
            {
                if (latest == null || endReason != null) return null;
                screenshot = new Screenshot(screenshot == null ? 1 : screenshot.Number + 1, latest);
                return screenshot;
            }
        }


        public void Publish(byte[] bytes)
        {
            lock (gate)
            {
                if (endReason != null) return;
                latest = new Frame(bytes);
                Monitor.PulseAll(gate);
            }
        }

        public Frame WaitForNext(Frame previous)
        {
            lock (gate)
            {
                while (endReason == null && (latest == null || latest == previous)) Monitor.Wait(gate);
                return endReason == null ? latest : null;
            }
        }

        public void End(string reason)
        {
            lock (gate)
            {
                if (endReason != null) return;
                endReason = reason;
                latest = null;
                screenshot = null;
                Monitor.PulseAll(gate);
            }
        }
    }

    internal sealed class ViewerServer : IDisposable
    {
        private const int MaxViewers = 8;
        private const int MaxConnections = MaxViewers + 8;
        private const string CommonHeaders = "Connection: close\r\nCache-Control: no-store\r\n" +
            "Referrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\n" +
            "Content-Security-Policy: default-src 'none'; connect-src 'self'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src blob:\r\n";
        private static readonly byte[] ViewerPage = LoadViewerPage();
        private readonly FrameStore frames;
        private readonly TcpListener listener;
        private readonly string path;
        private readonly int port;
        private int connections;
        private int viewers;
        private int disposed;

        public ViewerServer(FrameStore frames, bool localOnly)
        {
            this.frames = frames;
            var token = new byte[18];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(token);
            path = "/" + Convert.ToBase64String(token).Replace('+', '-').Replace('/', '_') + "/";
            listener = new TcpListener(localOnly ? IPAddress.Loopback : IPAddress.Any, 0);
            listener.ExclusiveAddressUse = true;
            try
            {
                listener.Start(MaxConnections);
                port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var accept = new Thread(AcceptClients) { IsBackground = true, Name = "Bypass Software viewer listener" };
                accept.Start();
            }
            catch
            {
                listener.Stop();
                throw;
            }
        }

        public string ViewerUrl(IPAddress address) { return "http://" + address + ":" + port + path; }
        public int ViewerCount { get { return Interlocked.CompareExchange(ref viewers, 0, 0); } }

        private static byte[] LoadViewerPage()
        {
            using (Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream("BypassSoftware.Viewer.html"))
            using (var destination = new MemoryStream())
            {
                source.CopyTo(destination);
                return destination.ToArray();
            }
        }

        private void AcceptClients()
        {
            try
            {
                while (true)
                {
                    TcpClient client = listener.AcceptTcpClient();
                    if (Interlocked.Increment(ref connections) > MaxConnections)
                    {
                        Interlocked.Decrement(ref connections);
                        client.Close();
                        continue;
                    }
                    ThreadPool.QueueUserWorkItem(ServeClient, client);
                }
            }
            catch (SocketException)
            {
                if (Interlocked.CompareExchange(ref disposed, 0, 0) == 0)
                    frames.End("The viewer connection closed. Start a new share to reconnect.");
            }
            catch (InvalidOperationException) { }
        }

        private void ServeClient(object connection)
        {
            var client = (TcpClient)connection;
            try
            {
                using (client)
                {
                    client.NoDelay = true;
                    client.ReceiveTimeout = 1500;
                    client.SendTimeout = 1500;
                    client.SendBufferSize = 64 * 1024;
                    NetworkStream stream = client.GetStream();
                    string target = ReadTarget(stream);
                    if (target == null) return;
                    Screenshot screenshot = frames.LatestScreenshot;

                    if (target == path && frames.EndReason == null)
                        WriteResponse(stream, "200 OK", "text/html; charset=utf-8", ViewerPage);
                    else if (target == path + "stream" && frames.EndReason == null)
                        StreamFrames(stream);
                    else if (target == path + "screenshot-status" && frames.EndReason == null)
                        WriteResponse(stream, "200 OK", "text/plain; charset=utf-8", screenshot == null ? new byte[0] : Encoding.ASCII.GetBytes(screenshot.Version));
                    else if (screenshot != null && target == path + "screenshot/" + screenshot.Version + ".jpg" && frames.EndReason == null)
                        WriteResponse(stream, "200 OK", "image/jpeg", screenshot.Frame.Bytes);
                    else
                        WriteResponse(stream, "404 Not Found", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("This share link is unavailable."));
                }
            }
            catch (IOException) { }
            catch (SocketException) { }
            finally { Interlocked.Decrement(ref connections); }
        }

        private void StreamFrames(NetworkStream stream)
        {
            try
            {
                if (Interlocked.Increment(ref viewers) > MaxViewers)
                {
                    WriteResponse(stream, "503 Service Unavailable", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Viewer limit reached."));
                    return;
                }

                WriteHeaders(stream, "200 OK", "application/octet-stream", "");
                var length = new byte[4];
                Frame frame = null;
                while ((frame = frames.WaitForNext(frame)) != null)
                {
                    int size = frame.Bytes.Length;
                    length[0] = (byte)(size >> 24);
                    length[1] = (byte)(size >> 16);
                    length[2] = (byte)(size >> 8);
                    length[3] = (byte)size;
                    stream.Write(length, 0, length.Length);
                    stream.Write(frame.Bytes, 0, size);
                }

                Array.Clear(length, 0, length.Length);
                stream.Write(length, 0, length.Length);
            }
            finally { Interlocked.Decrement(ref viewers); }
        }

        private static string ReadTarget(NetworkStream stream)
        {
            var headers = new byte[8192];
            int bytes = 0;
            int firstLineEnd = -1;
            var clock = Stopwatch.StartNew();
            while (bytes < headers.Length && clock.ElapsedMilliseconds < 3500)
            {
                int read = stream.Read(headers, bytes, headers.Length - bytes);
                if (read == 0) return null;
                int start = bytes;
                bytes += read;

                for (int i = start; i < bytes; i++)
                {
                    if (i < 1 || headers[i] != 10 || headers[i - 1] != 13) continue;
                    if (firstLineEnd == -1) firstLineEnd = i - 1;
                    if (i < 3 || headers[i - 2] != 10 || headers[i - 3] != 13) continue;

                    string[] request = Encoding.ASCII.GetString(headers, 0, firstLineEnd).Split(' ');
                    return request.Length == 3 && request[0] == "GET" ? request[1] : "";
                }
            }
            return null;
        }

        private static void WriteResponse(NetworkStream stream, string status, string type, byte[] body)
        {
            WriteHeaders(stream, status, type, "Content-Length: " + body.Length + "\r\n");
            stream.Write(body, 0, body.Length);
        }

        private static void WriteHeaders(NetworkStream stream, string status, string type, string extra)
        {
            byte[] data = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: " + type +
                "\r\n" + CommonHeaders + extra + "\r\n");
            stream.Write(data, 0, data.Length);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            frames.End("Sharing stopped.");
            listener.Stop();
        }
    }
}
