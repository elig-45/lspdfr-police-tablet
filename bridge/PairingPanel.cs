#if !LSPDFR_PLUGIN
using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Web.Script.Serialization;
using Rage;

namespace LSPDFRMobileCommandBridge
{
    public static class PoliceTabletConsole
    {
        [Rage.Attributes.ConsoleCommand(Name = "PoliceTablet", Description = "Show or hide the Police Tablet connection QR code")]
        public static void Command_PoliceTablet()
        {
            PairingPanel.Toggle();
        }
    }

    internal static class PairingPanel
    {
        private sealed class State
        {
            internal string Message, Url;
            internal string[] Rows;
            internal int Devices;
            internal DateTime Until;
        }
        private static volatile State state;
        private static int generation;
        private static bool subscribed;

        internal static void Toggle()
        {
            int request = Interlocked.Increment(ref generation);
            State current = state;
            if (current != null && current.Until > DateTime.UtcNow)
            {
                state = null;
                return;
            }
            if (!subscribed)
            {
                Game.FrameRender += Render;
                subscribed = true;
            }
            state = new State { Message = "Connecting to the local server...", Until = DateTime.UtcNow.AddSeconds(10) };
            Game.Console.Print("Police Tablet: close the console to scan. Run PoliceTablet again to hide.");
            // No HTTP, disk IO, or GTA native calls in the render callback.
            var worker = new Thread(() => Fetch(request)) { IsBackground = true, Name = "Police Tablet pairing" };
            worker.Start();
        }

        internal static void Stop()
        {
            Interlocked.Increment(ref generation);
            state = null;
            if (subscribed) { Game.FrameRender -= Render; subscribed = false; }
        }

        private static void Fetch(int request)
        {
            State result;
            try
            {
                string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LSPDFRMobileCommand", "config.json");
                var serializer = new JavaScriptSerializer();
                var cfg = serializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(file));
                int port = Convert.ToInt32(cfg["bridgePort"], CultureInfo.InvariantCulture);
                if (port < 1024 || port > 65535) throw new InvalidOperationException("Invalid bridge port");
                var http = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + "/pairing");
                http.Proxy = null; http.Timeout = 1500; http.ReadWriteTimeout = 1500;
                http.Headers[HttpRequestHeader.Authorization] = "Bearer " + cfg["localBridgeSecret"];
                Dictionary<string, object> data;
                using (var response = http.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream()))
                    data = serializer.Deserialize<Dictionary<string, object>>(reader.ReadToEnd());
                string[] urls = ((IEnumerable)data["urls"]).Cast<object>().Select(x => Convert.ToString(x)).ToArray();
                string[] rows = ((IEnumerable)data["qr"]).Cast<object>().Select(x => Convert.ToString(x)).ToArray();
                if (urls.Length == 0 || rows.Length != 33 || rows.Any(row => row.Length != 33 || row.Any(c => c != '0' && c != '1')))
                    throw new InvalidOperationException("No eligible local IPv4 connection");
                result = new State { Message = "Scan on the same trusted Wi-Fi", Url = urls[0], Rows = rows,
                    Devices = Convert.ToInt32(data["connectedClients"], CultureInfo.InvariantCulture), Until = DateTime.UtcNow.AddSeconds(115) };
            }
            catch (Exception ex)
            {
                Bridge.Log("Pairing panel unavailable: " + ex.Message);
                result = new State { Message = "Server unavailable. Retry PoliceTablet or check bridge.log.", Until = DateTime.UtcNow.AddSeconds(15) };
            }
            if (request == Interlocked.CompareExchange(ref generation, 0, 0)) state = result;
        }

        private static void Render(object sender, GraphicsEventArgs args)
        {
            State panel = state;
            if (panel == null || panel.Until <= DateTime.UtcNow) return;
            try
            {
                Size resolution = Game.Resolution;
                int scale = Math.Max(3, Math.Min(8, (Math.Min(resolution.Width, resolution.Height) - 150) / 41));
                int qrSize = 41 * scale;
                int width = Math.Max(qrSize + 48, 390), height = qrSize + 136;
                float left = Math.Max(0, (resolution.Width - width) / 2f), top = Math.Max(0, (resolution.Height - height) / 2f);
                var graphics = args.Graphics;
                graphics.DrawRectangle(new RectangleF(left, top, width, height), Color.FromArgb(245, 16, 24, 32));
                graphics.DrawText("LSPDFR POLICE TABLET", "Arial", 19f, new PointF(left + 18, top + 12), Color.White);
                graphics.DrawText(panel.Message, "Arial", 13f, new PointF(left + 18, top + 42), Color.White);
                if (panel.Rows == null) return;
                float x0 = left + (width - qrSize) / 2f, y0 = top + 68;
                graphics.DrawRectangle(new RectangleF(x0, y0, qrSize, qrSize), Color.White);
                // Merge adjacent dark modules into horizontal runs to limit draw calls.
                for (int y = 0; y < 33; y++)
                {
                    int x = 0;
                    while (x < 33)
                    {
                        if (panel.Rows[y][x] == '0') { x++; continue; }
                        int from = x;
                        while (x < 33 && panel.Rows[y][x] == '1') x++;
                        graphics.DrawRectangle(new RectangleF(x0 + (from + 4) * scale, y0 + (y + 4) * scale, (x - from) * scale, scale), Color.Black);
                    }
                }
                string address = new Uri(panel.Url).Authority;
                graphics.DrawText(address + "  |  Connected tabs at issue: " + panel.Devices, "Arial", 13f, new PointF(left + 18, y0 + qrSize + 9), Color.White);
                graphics.DrawText("F4 > PoliceTablet to hide | Code expires in 2 minutes", "Arial", 12f, new PointF(left + 18, y0 + qrSize + 32), Color.LightGray);
            }
            catch (Exception ex) { state = null; Bridge.Log("Pairing render disabled: " + ex.Message); }
        }
    }
}
#endif
