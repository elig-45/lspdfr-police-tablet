using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace LSPDFRMobileCommandBridge
{
    internal sealed class TabletHttpRequest
    {
        internal string Method;
        internal string Target;
        internal string Path;
        internal string Version;
        internal Dictionary<string, string> Headers;
        internal byte[] Body;
        internal IPAddress RemoteAddress;
        internal IPAddress LocalAddress;
        internal int LocalPort;

        internal string Header(string name)
        {
            string value;
            return Headers != null && Headers.TryGetValue(name, out value) ? value : String.Empty;
        }
    }

    internal sealed class TabletHttpResponse
    {
        internal int Status = 200;
        internal string ContentType = "application/json; charset=utf-8";
        internal string CacheControl = "no-store";
        internal byte[] Body = Encoding.UTF8.GetBytes("{}");
        internal string FilePath;
        internal bool AddContentSecurityPolicy;
        internal readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        internal static TabletHttpResponse Json(int status, string json)
        {
            return new TabletHttpResponse { Status = status, Body = Encoding.UTF8.GetBytes(json ?? "{}") };
        }

        internal static TabletHttpResponse File(string path, string contentType, string cacheControl, bool html)
        {
            return new TabletHttpResponse
            {
                Status = 200,
                FilePath = path,
                ContentType = contentType,
                CacheControl = cacheControl ?? "no-store",
                AddContentSecurityPolicy = html
            };
        }
    }

    // Minimal HTTP/1.1 + WebSocket host. All socket work runs on background workers.
    // No HTTP.sys URL reservation or extra server package is required.
    internal sealed class NativeTabletHttpServer : IDisposable
    {
        private const int MaxHeaderBytes = 16 * 1024;
        private const int MaxBodyBytes = 6 * 1024 * 1024;
        private const int MaxConnections = 48;
        private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
        private const string ContentSecurityPolicy = "default-src 'self'; img-src 'self' data: blob:; media-src 'self' data:; style-src 'self' 'unsafe-inline'; script-src 'self'; connect-src 'self' ws:; object-src 'none'; base-uri 'self'; frame-ancestors 'none'";

        private readonly TcpListener listener;
        private readonly Func<TabletHttpRequest, TabletHttpResponse> handler;
        private readonly Func<string> initialSnapshot;
        private readonly Action<string> log;
        private readonly object clientsLock = new object();
        private readonly HashSet<WebSocketClient> clients = new HashSet<WebSocketClient>();
        private Thread acceptThread;
        private volatile bool stopping;
        private int activeConnections;

        internal int Port { get; private set; }

        internal NativeTabletHttpServer(int port, Func<TabletHttpRequest, TabletHttpResponse> requestHandler,
            Func<string> snapshotReader, Action<string> logger)
        {
            listener = new TcpListener(IPAddress.Any, port);
            handler = requestHandler;
            initialSnapshot = snapshotReader;
            log = logger;
        }

        internal void Start()
        {
            listener.Start(64);
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "LSPDFR Tablet HTTP/WebSocket" };
            acceptThread.Start();
        }

        private void AcceptLoop()
        {
            while (!stopping)
            {
                try
                {
                    TcpClient client = listener.AcceptTcpClient();
                    if (Interlocked.Increment(ref activeConnections) > MaxConnections)
                    {
                        Interlocked.Decrement(ref activeConnections);
                        client.Close();
                        continue;
                    }
                    ThreadPool.QueueUserWorkItem(delegate(object state)
                    {
                        try { Handle((TcpClient)state); }
                        finally { Interlocked.Decrement(ref activeConnections); }
                    }, client);
                }
                catch (SocketException)
                {
                    if (!stopping && log != null) log("Tablet listener socket accept failed.");
                }
                catch (ObjectDisposedException) { break; }
            }
        }

        private void Handle(TcpClient client)
        {
            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    stream.ReadTimeout = 5000;
                    stream.WriteTimeout = 5000;
                    TabletHttpRequest request = ReadRequest(client, stream);
                    if (request == null) { WriteResponse(stream, TabletHttpResponse.Json(400, "{\"error\":\"invalid HTTP request\"}")); return; }
                    if (!IsPrivateLan(request.RemoteAddress) || !AcceptsLocalHost(request))
                    { WriteResponse(stream, TabletHttpResponse.Json(403, "{\"error\":\"LAN access only\"}")); return; }

                    if (IsWebSocketUpgrade(request))
                    {
                        HandleWebSocket(request, client, stream);
                        return;
                    }

                    if (request.Method == "POST" && request.Path.StartsWith("/api/", StringComparison.Ordinal) && !OriginMatchesHost(request))
                    { WriteResponse(stream, TabletHttpResponse.Json(403, "{\"error\":\"origin rejected\"}")); return; }
                    TabletHttpResponse response = handler == null ? null : handler(request);
                    WriteResponse(stream, response ?? TabletHttpResponse.Json(404, "{\"error\":\"unknown route\"}"));
                }
                catch (Exception ex)
                {
                    if (log != null) log("Tablet HTTP request failed: " + ex.Message);
                    try { WriteResponse(client.GetStream(), TabletHttpResponse.Json(500, "{\"error\":\"internal error\"}")); } catch { }
                }
            }
        }

        private static TabletHttpRequest ReadRequest(TcpClient client, NetworkStream stream)
        {
            byte[] headerBytes = ReadHeaders(stream);
            if (headerBytes == null) return null;
            string[] lines = Encoding.ASCII.GetString(headerBytes).Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] requestLine = lines[0].Split(' ');
            if (requestLine.Length != 3 || (!String.Equals(requestLine[2], "HTTP/1.1", StringComparison.Ordinal) &&
                !String.Equals(requestLine[2], "HTTP/1.0", StringComparison.Ordinal))) return null;
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                if (String.IsNullOrEmpty(lines[i])) break;
                int colon = lines[i].IndexOf(':');
                if (colon > 0) headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
            }
            string target = requestLine[1];
            string path;
            try { path = new Uri(new Uri("http://localhost/"), target).AbsolutePath; }
            catch { return null; }
            string lengthText;
            int length = 0;
            if (headers.TryGetValue("Content-Length", out lengthText) && (!Int32.TryParse(lengthText, out length) || length < 0)) return null;
            if (headers.ContainsKey("Transfer-Encoding") || length > MaxBodyBytes) return null;
            byte[] body = ReadBody(stream, length);
            if (body == null) return null;
            IPEndPoint remote = client.Client.RemoteEndPoint as IPEndPoint;
            IPEndPoint local = client.Client.LocalEndPoint as IPEndPoint;
            return new TabletHttpRequest
            {
                Method = requestLine[0].ToUpperInvariant(), Target = target, Path = path, Version = requestLine[2],
                Headers = headers, Body = body,
                RemoteAddress = remote == null ? IPAddress.None : remote.Address,
                LocalAddress = local == null ? IPAddress.None : local.Address,
                LocalPort = local == null ? 0 : local.Port
            };
        }

        private static byte[] ReadHeaders(NetworkStream stream)
        {
            List<byte> bytes = new List<byte>();
            while (bytes.Count < MaxHeaderBytes)
            {
                int value = stream.ReadByte();
                if (value < 0) return null;
                bytes.Add((byte)value);
                int count = bytes.Count;
                if (count >= 4 && bytes[count - 4] == 13 && bytes[count - 3] == 10 && bytes[count - 2] == 13 && bytes[count - 1] == 10)
                    return bytes.ToArray();
            }
            return null;
        }

        private static byte[] ReadBody(NetworkStream stream, int length)
        {
            byte[] body = new byte[length];
            int offset = 0;
            while (offset < length)
            {
                int read = stream.Read(body, offset, length - offset);
                if (read <= 0) return null;
                offset += read;
            }
            return body;
        }

        private void HandleWebSocket(TabletHttpRequest request, TcpClient client, NetworkStream stream)
        {
            string key = request.Header("Sec-WebSocket-Key");
            byte[] keyBytes;
            try { keyBytes = Convert.FromBase64String(key); }
            catch { WriteResponse(stream, TabletHttpResponse.Json(400, "{\"error\":\"invalid websocket key\"}")); return; }
            if (request.Method != "GET" || request.Path != "/ws" || keyBytes.Length != 16 ||
                request.Header("Sec-WebSocket-Version") != "13" || !OriginMatchesHost(request))
            { WriteResponse(stream, TabletHttpResponse.Json(403, "{\"error\":\"websocket rejected\"}")); return; }

            string accept;
            using (SHA1 sha = SHA1.Create())
                accept = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key.Trim() + WebSocketGuid)));
            byte[] response = Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
            stream.Write(response, 0, response.Length);
            stream.Flush();
            stream.ReadTimeout = Timeout.Infinite;
            stream.WriteTimeout = 2000;

            WebSocketClient peer = new WebSocketClient(client, stream);
            lock (clientsLock) clients.Add(peer);
            try
            {
                string snapshot = initialSnapshot == null ? "{}" : initialSnapshot();
                peer.Send(snapshot);
                while (!stopping && peer.ReceiveControlOrClose()) { }
            }
            catch { }
            finally
            {
                lock (clientsLock) clients.Remove(peer);
                peer.Dispose();
            }
        }

        internal void Broadcast(string message)
        {
            WebSocketClient[] peers;
            lock (clientsLock) peers = new List<WebSocketClient>(clients).ToArray();
            foreach (WebSocketClient peer in peers)
            {
                try { peer.Send(message); }
                catch { lock (clientsLock) clients.Remove(peer); peer.Dispose(); }
            }
        }

        private static bool IsWebSocketUpgrade(TabletHttpRequest request)
        {
            return String.Equals(request.Header("Upgrade"), "websocket", StringComparison.OrdinalIgnoreCase) &&
                request.Header("Connection").IndexOf("upgrade", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool AcceptsLocalHost(TabletHttpRequest request)
        {
            string host = request.Header("Host");
            string local = request.LocalAddress + ":" + request.LocalPort;
            if (String.Equals(host, local, StringComparison.OrdinalIgnoreCase)) return true;
            return IPAddress.IsLoopback(request.LocalAddress) && String.Equals(host, "localhost:" + request.LocalPort, StringComparison.OrdinalIgnoreCase);
        }

        private static bool OriginMatchesHost(TabletHttpRequest request)
        {
            string origin = request.Header("Origin");
            if (String.IsNullOrEmpty(origin))
            {
                if (String.Equals(request.Header("Sec-Fetch-Site"), "same-origin", StringComparison.OrdinalIgnoreCase)) return true;
                try
                {
                    Uri referer = new Uri(request.Header("Referer"));
                    return String.Equals(referer.Authority, request.Header("Host"), StringComparison.OrdinalIgnoreCase) && referer.Scheme == "http";
                }
                catch { return false; }
            }
            try
            {
                Uri parsed = new Uri(origin);
                return parsed.Scheme == "http" && String.Equals(parsed.Authority, request.Header("Host"), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static bool IsPrivateLan(IPAddress address)
        {
            if (address == null) return false;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (IPAddress.IsLoopback(address)) return true;
            byte[] bytes = address.GetAddressBytes();
            if (address.AddressFamily == AddressFamily.InterNetwork)
                return bytes[0] == 10 || bytes[0] == 127 || bytes[0] == 169 && bytes[1] == 254 ||
                    bytes[0] == 192 && bytes[1] == 168 || bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31;
            return address.AddressFamily == AddressFamily.InterNetworkV6 &&
                (bytes[0] == 0xfc || bytes[0] == 0xfd || bytes[0] == 0xfe && (bytes[1] & 0xc0) == 0x80);
        }

        private static void WriteResponse(NetworkStream stream, TabletHttpResponse response)
        {
            byte[] body;
            if (!String.IsNullOrEmpty(response.FilePath))
            {
                if (!File.Exists(response.FilePath)) response = TabletHttpResponse.Json(404, "{\"error\":\"not found\"}");
                body = response.FilePath == null ? response.Body : null;
            }
            else body = response.Body ?? new byte[0];

            long length = body == null ? new FileInfo(response.FilePath).Length : body.Length;
            StringBuilder headers = new StringBuilder();
            headers.Append("HTTP/1.1 ").Append(response.Status).Append(' ').Append(Reason(response.Status)).Append("\r\n")
                .Append("Content-Type: ").Append(response.ContentType).Append("\r\n")
                .Append("Content-Length: ").Append(length).Append("\r\n")
                .Append("Cache-Control: ").Append(response.CacheControl ?? "no-store").Append("\r\n")
                .Append("X-Content-Type-Options: nosniff\r\n")
                .Append("Connection: close\r\n");
            if (response.AddContentSecurityPolicy) headers.Append("Content-Security-Policy: ").Append(ContentSecurityPolicy).Append("\r\n");
            foreach (KeyValuePair<string, string> pair in response.Headers) headers.Append(pair.Key).Append(": ").Append(pair.Value).Append("\r\n");
            headers.Append("\r\n");
            byte[] headerBytes = Encoding.ASCII.GetBytes(headers.ToString());
            stream.Write(headerBytes, 0, headerBytes.Length);
            if (body != null) stream.Write(body, 0, body.Length);
            else
            {
                using (FileStream file = File.OpenRead(response.FilePath))
                {
                    byte[] buffer = new byte[32 * 1024];
                    int read;
                    while ((read = file.Read(buffer, 0, buffer.Length)) > 0) stream.Write(buffer, 0, read);
                }
            }
            stream.Flush();
        }

        private static string Reason(int status)
        {
            switch (status)
            {
                case 200: return "OK"; case 201: return "Created"; case 202: return "Accepted";
                case 400: return "Bad Request"; case 403: return "Forbidden"; case 404: return "Not Found";
                case 405: return "Method Not Allowed"; case 409: return "Conflict"; case 411: return "Length Required";
                case 413: return "Payload Too Large"; case 415: return "Unsupported Media Type"; case 422: return "Unprocessable Entity";
                case 500: return "Internal Server Error"; case 503: return "Service Unavailable";
                default: return "OK";
            }
        }

        public void Dispose()
        {
            stopping = true;
            try { listener.Stop(); } catch { }
            if (acceptThread != null && acceptThread.IsAlive) acceptThread.Join(500);
            lock (clientsLock)
            {
                foreach (WebSocketClient peer in clients) peer.Dispose();
                clients.Clear();
            }
        }

        private sealed class WebSocketClient : IDisposable
        {
            private readonly TcpClient client;
            private readonly NetworkStream stream;
            private readonly object sendLock = new object();
            private volatile bool closed;
            internal WebSocketClient(TcpClient tcpClient, NetworkStream networkStream) { client = tcpClient; stream = networkStream; }
            internal void Send(string value)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(value ?? "{}");
                if (bytes.Length > 2 * 1024 * 1024) throw new InvalidOperationException("WebSocket message exceeds the server limit.");
                SendFrame(0x1, bytes);
            }

            internal bool ReceiveControlOrClose()
            {
                int first = stream.ReadByte();
                if (first < 0) return false;
                int second = stream.ReadByte();
                if (second < 0 || (first & 0x70) != 0 || (second & 0x80) == 0) return false;
                bool final = (first & 0x80) != 0;
                byte opcode = (byte)(first & 0x0f);
                ulong length = (uint)(second & 0x7f);
                if (length == 126)
                {
                    int high = stream.ReadByte(), low = stream.ReadByte();
                    if (high < 0 || low < 0) return false;
                    length = (uint)((high << 8) | low);
                }
                else if (length == 127)
                {
                    length = 0;
                    for (int i = 0; i < 8; i++)
                    {
                        int value = stream.ReadByte();
                        if (value < 0) return false;
                        length = (length << 8) | (byte)value;
                    }
                }
                bool control = opcode >= 0x8;
                if (length > 16 * 1024 || control && (!final || length > 125)) return false;
                byte[] mask = new byte[4];
                if (!ReadExactly(stream, mask, 4)) return false;
                byte[] payload = new byte[(int)length];
                if (!ReadExactly(stream, payload, payload.Length)) return false;
                for (int i = 0; i < payload.Length; i++) payload[i] ^= mask[i & 3];
                if (opcode == 0x8)
                {
                    try { SendFrame(0x8, payload); } catch { }
                    return false;
                }
                if (opcode == 0x9) { SendFrame(0xA, payload); return true; }
                if (opcode == 0xA) return true;
                // The browser protocol is server-push only. Reject unexpected data frames.
                try { SendFrame(0x8, new byte[] { 0x03, 0xF0 }); } catch { }
                return false;
            }

            private void SendFrame(byte opcode, byte[] payload)
            {
                if (closed) throw new IOException("WebSocket is closed.");
                payload = payload ?? new byte[0];
                byte[] header;
                if (payload.Length <= 125)
                    header = new byte[] { (byte)(0x80 | opcode), (byte)payload.Length };
                else if (payload.Length <= UInt16.MaxValue)
                    header = new byte[] { (byte)(0x80 | opcode), 126, (byte)(payload.Length >> 8), (byte)payload.Length };
                else
                {
                    long length = payload.Length;
                    header = new byte[10];
                    header[0] = (byte)(0x80 | opcode);
                    header[1] = 127;
                    for (int i = 0; i < 8; i++) header[9 - i] = (byte)(length >> (i * 8));
                }
                lock (sendLock)
                {
                    stream.Write(header, 0, header.Length);
                    if (payload.Length > 0) stream.Write(payload, 0, payload.Length);
                    stream.Flush();
                }
            }

            private static bool ReadExactly(NetworkStream input, byte[] buffer, int count)
            {
                int offset = 0;
                while (offset < count)
                {
                    int read = input.Read(buffer, offset, count - offset);
                    if (read <= 0) return false;
                    offset += read;
                }
                return true;
            }

            public void Dispose()
            {
                closed = true;
                try { client.Close(); } catch { }
            }
        }
    }
}
