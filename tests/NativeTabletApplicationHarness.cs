using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using LSPDFRMobileCommandBridge;

internal static class NativeTabletApplicationHarness
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string Request(int port, string method, string route, string contentType, byte[] body, out int status)
    {
        HttpWebRequest request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + route);
        request.Method = method;
        request.Proxy = null;
        if (method == "POST") request.Headers["Origin"] = "http://127.0.0.1:" + port;
        if (body != null)
        {
            request.ContentType = contentType;
            request.ContentLength = body.Length;
            using (Stream output = request.GetRequestStream()) output.Write(body, 0, body.Length);
        }
        try
        {
            using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
            using (StreamReader reader = new StreamReader(response.GetResponseStream()))
            { status = (int)response.StatusCode; return reader.ReadToEnd(); }
        }
        catch (WebException exception)
        {
            using (HttpWebResponse response = (HttpWebResponse)exception.Response)
            using (StreamReader reader = new StreamReader(response.GetResponseStream()))
            { status = (int)response.StatusCode; return reader.ReadToEnd(); }
        }
    }

    private static byte[] Json(string text) { return Encoding.UTF8.GetBytes(text); }

    private static int FreePort()
    {
        TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public static int Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "LSPDFRTabletApi-" + Guid.NewGuid().ToString("N"));
        string game = Path.Combine(root, "game");
        string content = Path.Combine(root, "content");
        string localData = Path.Combine(root, "local", "data");
        NativeBridgeCoordinator coordinator = null;
        try
        {
            Directory.CreateDirectory(Path.Combine(game, "lspdfr", "data"));
            Directory.CreateDirectory(Path.Combine(content, "data", "garage-emblems"));
            Directory.CreateDirectory(Path.Combine(content, "web", "tablet"));
            Directory.CreateDirectory(Path.Combine(content, "web", "vendor"));
            Directory.CreateDirectory(Path.Combine(localData, "map-tiles", "game", "0"));
            Directory.CreateDirectory(Path.Combine(localData, "garage-emblems"));
            Directory.CreateDirectory(Path.Combine(localData, "map"));
            Directory.CreateDirectory(localData);
            File.WriteAllText(Path.Combine(content, "data", "garage-sources.json"), "{\"packs\":{},\"photoCandidates\":{},\"agencyCandidates\":{\"lspd\":{\"image\":\"lspd-review.webp\",\"source\":\"Fixture\",\"credit\":\"Source\"}}}", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(content, "web", "index.html"), "tablet home", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(content, "web", "tablet", "index.html"), "tablet ui", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(content, "web", "vendor", "leaflet.js"), "leaflet", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(localData, "map", "map.json"), "{\"source\":\"fixture\",\"styles\":[\"game\"],\"maxZoom\":2,\"tileMatrixScale\":1,\"tileExtension\":\"jpg\",\"bounds\":{\"minX\":0,\"maxX\":1,\"minY\":0,\"maxY\":1}}", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(localData, "map-tiles", "game", "0", "0-0.jpg"), "tile", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(game, "lspdfr", "data", "agency.xml"),
                "<Agencies><Agency><Name>Los Santos Police Department</Name><ShortName>LSPD</ShortName><ScriptName>lspd</ScriptName><TextureDictionary>police_logo</TextureDictionary><TextureName>lspd_badge</TextureName><Loadouts><Loadout><Name>Patrol</Name><Vehicle livery=\"1,2\" extras=\"3\">police</Vehicle></Loadout></Loadouts></Agency></Agencies>", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(game, "lspdfr", "data", "stations.xml"),
                "<Stations><Station><ScriptName>missionrow</ScriptName><Name>Mission Row Police Station</Name><Agency>LSPD</Agency><Position>425.1, -979.5, 30.7</Position></Station></Stations>", new UTF8Encoding(false));

            coordinator = new NativeBridgeCoordinator(0, FreePort(), game, localData, content, null);
            coordinator.Start();
            int port = coordinator.WebPort;
            int status;
            string response = Request(port, "GET", "/", null, null, out status);
            Require(status == 200 && response.Contains("tablet home"), "The static UI root did not load from the plugin package.");
            response = Request(port, "GET", "/vendor/leaflet.js", null, null, out status);
            Require(status == 200 && response == "leaflet", "Vendored Leaflet was not served.");
            response = Request(port, "GET", "/tiles/game/0/0/0.jpg", null, null, out status);
            Require(status == 200 && response == "tile", "Local map tiles were not served through the public host.");
            response = Request(port, "GET", "/api/map/stations", null, null, out status);
            Require(status == 200 && response.Contains("missionrow") && response.Contains("425.1"), "LSPDFR station data was not exposed.");
            response = Request(port, "GET", "/api/catalog", null, null, out status);
            Require(status == 200 && response.Contains("Los Santos Police Department") && response.Contains("police"), "The live catalog route did not return the configured vehicle inventory.");

            MethodInfo ingest = typeof(NativeBridgeCoordinator).GetMethod("OnSnapshot", BindingFlags.Instance | BindingFlags.NonPublic);
            Dictionary<string, object> rphState = new Dictionary<string, object>
            {
                { "gameSession", "fixture-session" }, { "readyForCommands", true }, { "pluginLoaded", true },
                { "onDuty", false }, { "forceDutyReady", true }, { "manualVehicleSpawn", true }
            };
            ingest.Invoke(coordinator, new object[] { "rage", rphState, null });
            response = Request(port, "POST", "/api/commands", "application/json", Json("{\"action\":\"duty.start\"}"), out status);
            Require(status == 202 && response.Contains("queued"), "Force Duty was not queued while available through the RPH bridge.");
            response = Request(port, "POST", "/api/commands", "application/json", Json("{\"action\":\"duty.start\"}"), out status);
            Require(status == 409, "A duplicate Force Duty request was accepted.");

            Dictionary<string, object> gameState = new Dictionary<string, object>
            {
                { "gameSession", "fixture-session" }, { "readyForCommands", true }, { "pluginLoaded", true },
                { "onDuty", true }, { "lspdfrApiAvailable", true }, { "trafficControl", true },
                { "controlTarget", new Dictionary<string, object> { { "subjectId", "42" }, { "subjectType", "person" } } },
                { "trafficStopActive", true }, { "manualVehicleSpawn", true },
                { "callout", new Dictionary<string, object> { { "active", false } } },
                { "pursuit", new Dictionary<string, object> { { "active", false } } },
                { "registeredCallouts", new object[] { new Dictionary<string, object> { { "name", "Test Callout" }, { "pack", "Fixture Pack" } } } }
            };
            ingest.Invoke(coordinator, new object[] { "lspdfr", gameState, null });
            response = Request(port, "GET", "/api/status", null, null, out status);
            Require(status == 200 && response.Contains("\"gameConnected\":true") && response.Contains("\"dutyState\":\"on-duty\""), "Game status did not reflect the connected LSPDFR snapshot.");
            response = Request(port, "GET", "/api/callouts", null, null, out status);
            Require(status == 200 && response.Contains("Test Callout") && response.Contains("\"revision\":"), "Callout list or revision was not exposed.");

            response = Request(port, "POST", "/api/commands", "application/json", Json("{\"action\":\"control.cuff\",\"payload\":{}}"), out status);
            Require(status == 202 && response.Contains("queued"), "An identified live control target should accept an action without a repeated identity lookup.");
            response = Request(port, "POST", "/api/commands", "application/json", Json("{\"action\":\"dispatch.code2\",\"payload\":{}}"), out status);
            Require(status == 202, "A supported dispatch command was not queued from the LSPDFR bridge.");
            response = Request(port, "POST", "/api/commands", "application/json", Json("{\"action\":\"dispatch.k9\",\"payload\":{}}"), out status);
            Require(status == 202 && response.Contains("queued"), "K9 command was not queued while a traffic stop is active.");
            response = Request(port, "POST", "/api/commands", "application/json", Json("{\"action\":\"callout.start\",\"payload\":{\"name\":\"Test Callout\"}}"), out status);
            Require(status == 202, "Registered callout command was not queued.");
            response = Request(port, "POST", "/api/commands", "application/json", Json("{\"action\":\"callout.start\",\"payload\":{\"name\":\"Test Callout\"}}"), out status);
            Require(status == 409, "A second callout request was accepted while one is already queued.");
            response = Request(port, "POST", "/api/commands", "application/json", Json("{\"action\":\"vehicle.spawn\",\"payload\":{\"model\":\"police\",\"vehicleId\":\"lspd|police\",\"livery\":7}}"), out status);
            Require(status == 400 && response.Contains("livery"), "Unverified vehicle livery was accepted.");
            response = Request(port, "POST", "/api/commands", "application/json", Json("{\"action\":\"vehicle.spawn\",\"payload\":{\"model\":\"police\",\"vehicleId\":\"lspd|police\",\"livery\":1,\"extras\":[3],\"mode\":\"driver\"}}"), out status);
            Require(status == 202, "A verified vehicle spawn request was not queued.");
            response = Request(port, "POST", "/api/commands", "application/json", Json("{\"action\":\"vehicle.spawn\",\"payload\":{\"model\":\"police\",\"vehicleId\":\"lspd|police\",\"mode\":\"front\"}}"), out status);
            Require(status == 429 && response.Contains("retryAfterMs"), "A second spawn inside the configured cooldown must be rate limited.");
            response = Request(port, "POST", "/api/commands", "application/json", Json("{\"action\":\"map.waypoint\",\"payload\":{\"x\":12.5,\"y\":-42}}"), out status);
            Require(status == 202, "A valid waypoint was not queued.");
            response = Request(port, "POST", "/api/commands", "application/json", Json("{\"action\":\"map.waypoint\",\"payload\":{\"x\":12000,\"y\":-42}}"), out status);
            Require(status == 400, "An out-of-bounds waypoint was accepted.");

            response = Request(port, "POST", "/api/catalog/media-review", "application/json", Json("{\"kind\":\"agency\",\"id\":\"lspd\",\"decision\":\"approved\"}"), out status);
            Require(status == 404 && response.Contains("Aucun visuel"), "An unverified agency logo candidate must not be offered for approval or import.");
            response = Request(port, "GET", "/api/catalog", null, null, out status);
            Require(status == 200 && response.Contains("\"state\":\"missing\""), "An agency without an exact texture or bundled emblem must remain a placeholder.");

            byte[] photo;
            using (Bitmap bitmap = new Bitmap(24, 16))
            using (Graphics graphics = Graphics.FromImage(bitmap))
            using (MemoryStream stream = new MemoryStream())
            { graphics.Clear(Color.Navy); bitmap.Save(stream, ImageFormat.Jpeg); photo = stream.ToArray(); }
            response = Request(port, "POST", "/api/catalog/photo?agency=lspd&model=police", "image/jpeg", photo, out status);
            Require(status == 201 && File.Exists(Path.Combine(localData, "captures", "lspd", "police.jpg")), "Photo import did not create its local capture.");
            response = Request(port, "GET", "/captures/lspd/police.jpg", null, null, out status);
            Require(status == 200, "The imported local vehicle photo was not served.");

            Console.WriteLine("Native tablet application integration: PASS; static UI, APIs, command validation, catalog and photo import.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("Native tablet application integration: FAIL - " + exception);
            return 1;
        }
        finally
        {
            if (coordinator != null) coordinator.Dispose();
            string temp = Path.GetFullPath(Path.GetTempPath());
            string target = Path.GetFullPath(root);
            if (target.StartsWith(temp, StringComparison.OrdinalIgnoreCase) && Directory.Exists(target)) Directory.Delete(target, true);
        }
    }
}
