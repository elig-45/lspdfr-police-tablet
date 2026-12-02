using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using LSPDFRMobileCommandBridge;

internal static class NativeTabletHttpServerHarness
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static int Request(int port, string method, string route, string origin, string body, out string responseBody)
    {
        HttpWebRequest request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + route);
        request.Method = method;
        request.Proxy = null;
        if (origin != null) request.Headers["Origin"] = origin;
        if (body != null)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            request.ContentType = "application/json; charset=utf-8";
            request.ContentLength = bytes.Length;
            using (Stream stream = request.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
        }
        try
        {
            using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
            using (StreamReader reader = new StreamReader(response.GetResponseStream()))
            { responseBody = reader.ReadToEnd(); return (int)response.StatusCode; }
        }
        catch (WebException ex)
        {
            using (HttpWebResponse response = (HttpWebResponse)ex.Response)
            using (StreamReader reader = new StreamReader(response.GetResponseStream()))
            { responseBody = reader.ReadToEnd(); return (int)response.StatusCode; }
        }
    }

    private static string ReadResponseHeaders(NetworkStream stream)
    {
        using (MemoryStream bytes = new MemoryStream())
        {
            while (bytes.Length < 8192)
            {
                int value = stream.ReadByte();
                if (value < 0) break;
                bytes.WriteByte((byte)value);
                byte[] current = bytes.ToArray();
                int count = current.Length;
                if (count >= 4 && current[count - 4] == 13 && current[count - 3] == 10 && current[count - 2] == 13 && current[count - 1] == 10)
                    return Encoding.ASCII.GetString(current);
            }
        }
        throw new IOException("WebSocket response headers were incomplete.");
    }

    private static string ReadServerFrame(NetworkStream stream)
    {
        int first = stream.ReadByte(), second = stream.ReadByte();
        if (first < 0 || second < 0 || (first & 0x80) == 0 || (first & 0x0f) != 1 || (second & 0x80) != 0)
            throw new InvalidDataException("Invalid WebSocket text frame header: " + first + "," + second);
        ulong length = (uint)(second & 0x7f);
        if (length == 126) length = (uint)((stream.ReadByte() << 8) | stream.ReadByte());
        else if (length == 127)
        {
            length = 0;
            for (int i = 0; i < 8; i++) length = (length << 8) | (byte)stream.ReadByte();
        }
        if (length > 8192) throw new InvalidDataException("WebSocket frame exceeded the test limit.");
        byte[] payload = new byte[(int)length];
        int offset = 0;
        while (offset < payload.Length)
        {
            int read = stream.Read(payload, offset, payload.Length - offset);
            if (read <= 0) throw new EndOfStreamException();
            offset += read;
        }
        return Encoding.UTF8.GetString(payload);
    }

    public static int Main()
    {
        NativeTabletHttpServer server = new NativeTabletHttpServer(0,
            delegate(TabletHttpRequest request)
            {
                if (request.Path == "/api/ping" && request.Method == "GET") return TabletHttpResponse.Json(200, "{\"service\":\"online\",\"gameConnected\":false}");
                if (request.Path == "/api/commands" && request.Method == "POST") return TabletHttpResponse.Json(202, "{\"queued\":true}");
                return TabletHttpResponse.Json(404, "{\"error\":\"unknown API route\"}");
            },
            delegate { return "{\"type\":\"snapshot\",\"data\":{\"gameConnected\":false}}"; },
            delegate(string message) { Console.Error.WriteLine("server log: " + message); });
        try
        {
            server.Start();
            string body;
            int status = Request(server.Port, "GET", "/api/ping", null, null, out body);
            Require(status == 200 && body.Contains("\"service\":\"online\""), "HTTP route did not return its JSON payload.");

            string origin = "http://127.0.0.1:" + server.Port;
            int rejected = Request(server.Port, "POST", "/api/commands", "http://attacker.invalid", "{}", out body);
            Require(rejected == 403, "Cross-origin API request was not rejected.");
            int accepted = Request(server.Port, "POST", "/api/commands", origin, "{}", out body);
            Require(accepted == 202 && body.Contains("queued"), "Same-origin API request failed.");

            TcpClient socket = new TcpClient();
            socket.Connect(IPAddress.Loopback, server.Port);
            NetworkStream ws = socket.GetStream();
            string key = "dGhlIHNhbXBsZSBub25jZQ==";
            byte[] handshake = Encoding.ASCII.GetBytes("GET /ws HTTP/1.1\r\nHost: 127.0.0.1:" + server.Port + "\r\n" +
                "Upgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: " + key + "\r\n" +
                "Origin: " + origin + "\r\n\r\n");
            ws.Write(handshake, 0, handshake.Length);
            string handshakeResponse = ReadResponseHeaders(ws);
            Require(handshakeResponse.StartsWith("HTTP/1.1 101", StringComparison.Ordinal), "WebSocket upgrade handshake failed: " + handshakeResponse);
            string initialFrame = ReadServerFrame(ws);
            Require(initialFrame.Contains("\"type\":\"snapshot\""), "WebSocket initial snapshot was not sent.");
            server.Broadcast("{\"type\":\"state\",\"data\":{\"gameConnected\":true}}");
            Require(ReadServerFrame(ws).Contains("\"type\":\"state\""), "WebSocket broadcast was not delivered.");
            byte[] mask = new byte[] { 0x12, 0x34, 0x56, 0x78 };
            byte[] closePayload = new byte[] { 0x03, 0xE8 };
            byte[] closeFrame = new byte[] { 0x88, 0x82, mask[0], mask[1], mask[2], mask[3],
                (byte)(closePayload[0] ^ mask[0]), (byte)(closePayload[1] ^ mask[1]) };
            ws.Write(closeFrame, 0, closeFrame.Length);
            ws.Flush();
            socket.Close();

            Console.WriteLine("Native tablet HTTP/WebSocket integration: PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Native tablet HTTP/WebSocket integration: FAIL - " + ex);
            return 1;
        }
        finally { server.Dispose(); }
    }
}
