using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Text;
using LSPDFRMobileCommandBridge;

internal static class NativeGameServerHarness
{
    private static readonly ConcurrentQueue<string> Results = new ConcurrentQueue<string>();
    private static string acceptedCommand;

    private static string Request(int port, string method, string route, string body)
    {
        HttpWebRequest request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + route);
        request.Method = method;
        request.Proxy = null;
        if (body != null)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            request.ContentType = "application/json; charset=utf-8";
            request.ContentLength = bytes.Length;
            using (Stream stream = request.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
        }
        using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
        using (StreamReader reader = new StreamReader(response.GetResponseStream())) return reader.ReadToEnd();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static int Main()
    {
        Results.Enqueue("{\"id\":\"done-1\",\"action\":\"vehicle.repair\",\"ok\":true}");
        NativeGameServer server = new NativeGameServer(0, "rage",
            delegate { return "{\"gameSession\":\"test-session\",\"readyForCommands\":true}"; },
            delegate
            {
                string result;
                System.Collections.Generic.List<string> rows = new System.Collections.Generic.List<string>();
                while (Results.TryDequeue(out result)) rows.Add(result);
                return rows;
            },
            delegate(string command) { acceptedCommand = command; return true; },
            delegate(string message) { });
        try
        {
            server.Start();
            string health = Request(server.Port, "GET", "/health", null);
            Require(health.Contains("\"source\":\"rage\""), "health must identify the RPH source");

            string snapshot = Request(server.Port, "GET", "/snapshot", null);
            Require(snapshot.Contains("\"gameSession\":\"test-session\""), "snapshot must contain game state");
            Require(snapshot.Contains("\"results\":[{\"id\":\"done-1\""), "snapshot must deliver queued results");

            string command = "{\"id\":\"cmd-1\",\"action\":\"vehicle.repair\",\"payload\":{}}";
            string accepted = Request(server.Port, "POST", "/command", command);
            Require(accepted.Contains("\"accepted\":true"), "command endpoint must accept a valid local command");
            Require(acceptedCommand == command, "command body must reach the game queue callback intact");

            Console.WriteLine("NativeGameServer HTTP integration: PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("NativeGameServer HTTP integration: FAIL - " + ex.Message);
            return 1;
        }
        finally { server.Dispose(); }
    }
}
