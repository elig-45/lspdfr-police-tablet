using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace LSPDFRMobileCommandBridge
{
    // Small loopback-only HTTP transport hosted by the RPH plugin process.
    // It uses TcpListener so the player does not need an HTTP.sys URL ACL.
    internal sealed class NativeGameServer : IDisposable
    {
        private const int MaxHeaderBytes = 16 * 1024;
        private const int MaxCommandBytes = 16 * 1024;
        private readonly string source;
        private readonly Func<string> readState;
        private readonly Func<List<string>> readResults;
        private readonly Func<string, bool> enqueueCommand;
        private readonly Action<string> log;
        private readonly TcpListener listener;
        private Thread acceptThread;
        private volatile bool stopping;

        internal int Port { get; private set; }

        internal NativeGameServer(int port, string bridgeSource, Func<string> stateReader,
            Func<List<string>> resultsReader, Func<string, bool> commandEnqueuer, Action<string> logger)
        {
            source = bridgeSource;
            readState = stateReader;
            readResults = resultsReader;
            enqueueCommand = commandEnqueuer;
            log = logger;
            listener = new TcpListener(IPAddress.Loopback, port);
        }

        internal void Start()
        {
            listener.Start(16);
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "LSPDFR Tablet Native HTTP" };
            acceptThread.Start();
        }

        private void AcceptLoop()
        {
            while (!stopping)
            {
                try
                {
                    TcpClient client = listener.AcceptTcpClient();
                    client.ReceiveTimeout = 3000;
                    client.SendTimeout = 3000;
                    ThreadPool.QueueUserWorkItem(delegate(object state) { Handle(client); });
                }
                catch (SocketException)
                {
                    if (!stopping && log != null) log("Native bridge socket accept failed.");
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
                    byte[] headerBytes = ReadHeaders(stream);
                    if (headerBytes == null) { WriteJson(stream, 400, "{\"error\":\"invalid HTTP headers\"}"); return; }
                    string[] lines = Encoding.ASCII.GetString(headerBytes).Split(new[] { "\r\n" }, StringSplitOptions.None);
                    string[] requestLine = lines[0].Split(' ');
                    if (requestLine.Length != 3 || (!requestLine[2].StartsWith("HTTP/1.1", StringComparison.Ordinal) &&
                        !requestLine[2].StartsWith("HTTP/1.0", StringComparison.Ordinal)))
                    { WriteJson(stream, 400, "{\"error\":\"invalid HTTP request\"}"); return; }

                    Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 1; i < lines.Length; i++)
                    {
                        if (String.IsNullOrEmpty(lines[i])) break;
                        int colon = lines[i].IndexOf(':');
                        if (colon > 0) headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
                    }
                    string method = requestLine[0].ToUpperInvariant();
                    string route = requestLine[1].Split('?')[0];
                    string response;
                    if (method == "GET" && route == "/health")
                    {
                        response = "{\"service\":\"lspdfr-native-bridge\",\"source\":\"" + source + "\",\"port\":" + Port + "}";
                        WriteJson(stream, 200, response);
                        return;
                    }
                    if (method == "GET" && route == "/snapshot")
                    {
                        response = SnapshotJson();
                        WriteJson(stream, String.IsNullOrEmpty(response) ? 503 : 200,
                            String.IsNullOrEmpty(response) ? "{\"error\":\"state not ready\"}" : response);
                        return;
                    }
                    if (method != "POST" || route != "/command")
                    {
                        WriteJson(stream, method == "POST" ? 404 : 405, "{\"error\":\"unknown native bridge route\"}");
                        return;
                    }
                    string contentType;
                    if (!headers.TryGetValue("Content-Type", out contentType) ||
                        !contentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
                    { WriteJson(stream, 415, "{\"error\":\"JSON required\"}"); return; }
                    string lengthValue;
                    int contentLength;
                    if (!headers.TryGetValue("Content-Length", out lengthValue) || !Int32.TryParse(lengthValue, out contentLength) || contentLength < 0)
                    { WriteJson(stream, 411, "{\"error\":\"Content-Length required\"}"); return; }
                    if (contentLength > MaxCommandBytes)
                    { WriteJson(stream, 413, "{\"error\":\"command too large\"}"); return; }
                    string transferEncoding;
                    if (headers.TryGetValue("Transfer-Encoding", out transferEncoding))
                    { WriteJson(stream, 400, "{\"error\":\"chunked requests are not supported\"}"); return; }
                    byte[] body = ReadBody(stream, contentLength);
                    if (body == null) { WriteJson(stream, 400, "{\"error\":\"incomplete command body\"}"); return; }
                    bool accepted = enqueueCommand != null && enqueueCommand(Encoding.UTF8.GetString(body));
                    WriteJson(stream, accepted ? 202 : 422,
                        accepted ? "{\"accepted\":true}" : "{\"error\":\"command rejected\"}");
                }
                catch (Exception ex)
                {
                    if (log != null) log("Native bridge request failed: " + ex.Message);
                    try { WriteJson(client.GetStream(), 500, "{\"error\":\"native bridge error\"}"); } catch { }
                }
            }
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

        private string SnapshotJson()
        {
            string state = readState == null ? null : readState();
            if (String.IsNullOrEmpty(state)) return null;
            List<string> results = readResults == null ? new List<string>() : readResults();
            StringBuilder json = new StringBuilder(state.Length + 256);
            json.Append("{\"source\":\"").Append(source).Append("\",\"state\":").Append(state).Append(",\"results\":[");
            if (results != null)
            {
                for (int i = 0; i < results.Count; i++)
                {
                    if (i > 0) json.Append(',');
                    json.Append(results[i]);
                }
            }
            json.Append("]}");
            return json.ToString();
        }

        private static void WriteJson(NetworkStream stream, int status, string body)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(body ?? "{}");
            string reason = status == 200 ? "OK" : status == 202 ? "Accepted" : status == 400 ? "Bad Request" :
                status == 404 ? "Not Found" : status == 405 ? "Method Not Allowed" : status == 411 ? "Length Required" :
                status == 413 ? "Payload Too Large" : status == 415 ? "Unsupported Media Type" : status == 422 ? "Unprocessable Entity" : "Service Unavailable";
            string header = "HTTP/1.1 " + status + " " + reason + "\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                "Content-Length: " + bytes.Length + "\r\n" +
                "Cache-Control: no-store\r\n" +
                "X-Content-Type-Options: nosniff\r\n" +
                "Connection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(header);
            stream.Write(headerBytes, 0, headerBytes.Length);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }

        public void Dispose()
        {
            stopping = true;
            try { listener.Stop(); } catch { }
            if (acceptThread != null && acceptThread.IsAlive) acceptThread.Join(500);
        }
    }
}
