using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace LSPDFRMobileCommandBridge
{
    // Bridges the web host to the two RPH plugin fibers using loopback-only HTTP.
    internal sealed class NativeBridgeCoordinator : IDisposable
    {
        private readonly object stateLock = new object();
        private readonly object commandLock = new object();
        private readonly Dictionary<string, BridgeSnapshot> bridges = new Dictionary<string, BridgeSnapshot>(StringComparer.Ordinal);
        private readonly List<Dictionary<string, object>> commands = new List<Dictionary<string, object>>();
        private readonly List<Dictionary<string, object>> recentResults = new List<Dictionary<string, object>>();
        private DateTime nextVehicleSpawnAllowedAtUtc = DateTime.MinValue;
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
        private readonly NativeTabletHttpServer webServer;
        private readonly string gameRoot;
        private readonly string dataRoot;
        private readonly string contentRoot;
        private readonly string logFile;
        private readonly int bridgePort;
        private readonly Action<string> externalLog;
        private readonly BridgePump ragePump;
        private readonly BridgePump lspdfrPump;
        private readonly NativeTabletApplication application;
        private Thread heartbeatThread;
        private string publishedSource;
        private volatile bool stopping;

        internal int WebPort { get { return webServer.Port; } }
        internal string GameRoot { get { return gameRoot; } }
        internal string DataRoot { get { return dataRoot; } }
        internal string ContentRoot { get { return contentRoot; } }
        internal string ActiveSource { get { BridgeSnapshot active = ActiveBridge(); return active == null ? null : active.Source; } }

        internal NativeBridgeCoordinator(int uiPort, int bridgePortValue, string gamePath, string localDataRoot,
            string contentDirectory, Action<string> logger)
        {
            bridgePort = bridgePortValue;
            gameRoot = gamePath;
            dataRoot = localDataRoot;
            contentRoot = contentDirectory;
            externalLog = logger;
            logFile = Path.Combine(dataRoot, "logs", "terminal.log");
            Directory.CreateDirectory(Path.GetDirectoryName(logFile));
            ragePump = new BridgePump(this, "rage", bridgePort);
            lspdfrPump = new BridgePump(this, "lspdfr", bridgePort + 1);
            application = new NativeTabletApplication(this, gameRoot, dataRoot, contentRoot);
            webServer = new NativeTabletHttpServer(uiPort, HandleHttp, InitialSocketSnapshot, Log);
        }

        internal void Start()
        {
            webServer.Start();
            application.Start();
            ragePump.Start();
            lspdfrPump.Start();
            heartbeatThread = new Thread(HeartbeatLoop) { IsBackground = true, Name = "LSPDFR Tablet state heartbeat" };
            heartbeatThread.Start();
            Log("C# tablet server listening on 0.0.0.0:" + webServer.Port);
            Log("Game root: " + gameRoot);
        }

        private string InitialSocketSnapshot()
        {
            return serializer.Serialize(new Dictionary<string, object>
            { { "type", "snapshot" }, { "data", CurrentStatus() }, { "at", UnixMilliseconds() } });
        }

        private Dictionary<string, object> CurrentStatus()
        {
            BridgeSnapshot active = ActiveBridge();
            Dictionary<string, object> game = active == null ? null : active.Game;
            Dictionary<string, object> map = NativeTabletApplication.ReadMapMetadata(dataRoot);
            return new Dictionary<string, object>
            {
                { "service", "online" },
                { "gameConnected", active != null },
                { "bridgeSource", active == null ? null : active.Source },
                { "dutyState", active == null ? "offline" : PlayerOnDuty(active) ? "on-duty" : "off-duty" },
                { "forceDutyAvailable", ForceDutyAvailable(active) },
                { "lastGameHeartbeat", active == null ? null : active.ReceivedAt.ToString("o", CultureInfo.InvariantCulture) },
                { "game", game },
                { "map", map }
            };
        }

        internal Dictionary<string, object> StatusSnapshot() { return CurrentStatus(); }

        internal Dictionary<string, object> ActiveGame()
        {
            BridgeSnapshot active = ActiveBridge();
            return active == null ? null : active.Game;
        }

        internal List<Dictionary<string, object>> CalloutSnapshot()
        {
            BridgeSnapshot active = ActiveBridge();
            return active == null || active.Callouts == null ? new List<Dictionary<string, object>>() : active.Callouts;
        }

        internal object CalloutResponse()
        {
            BridgeSnapshot active = ActiveBridge();
            return new Dictionary<string, object>
            {
                { "revision", active == null ? null : GetValue(active.Game, "calloutCatalogRevision") },
                { "callouts", active == null || active.Callouts == null ? new List<Dictionary<string, object>>() : active.Callouts }
            };
        }

        private TabletHttpResponse HandleHttp(TabletHttpRequest request)
        {
            return application.Handle(request);
        }

        internal void Broadcast(string type, object data)
        {
            string packet = serializer.Serialize(new Dictionary<string, object>
            { { "type", type }, { "data", data }, { "at", UnixMilliseconds() } });
            webServer.Broadcast(packet);
        }

        internal void NotifyMapUpdated() { Broadcast("state", CurrentStatus()); }

        internal bool HasQueuedAction(string action)
        {
            lock (commandLock) return commands.Any(command => GetString(command, "action") == action);
        }

        internal bool TryEnqueue(Dictionary<string, object> command, bool rejectDuplicateAction, bool coalesceWaypoints, out int spawnRetryMs)
        {
            string action = GetString(command, "action");
            spawnRetryMs = 0;
            int spawnCooldownMs = action == "vehicle.spawn" ? ConfiguredVehicleSpawnCooldownMs() : 0;
            lock (commandLock)
            {
                if (action == "vehicle.spawn" && spawnCooldownMs > 0)
                {
                    double remaining = (nextVehicleSpawnAllowedAtUtc - DateTime.UtcNow).TotalMilliseconds;
                    if (remaining > 0)
                    {
                        spawnRetryMs = Math.Max(1, (int)Math.Ceiling(remaining));
                        return false;
                    }
                    nextVehicleSpawnAllowedAtUtc = DateTime.UtcNow.AddMilliseconds(spawnCooldownMs);
                }
                if (rejectDuplicateAction && commands.Any(queued => GetString(queued, "action") == action)) return false;
                if (coalesceWaypoints && action == "map.waypoint")
                    for (int i = commands.Count - 1; i >= 0; i--) if (GetString(commands[i], "action") == action) commands.RemoveAt(i);
                commands.Add(command);
            }
            Log("Command queued: " + action);
            return true;
        }

        private int ConfiguredVehicleSpawnCooldownMs()
        {
            object value = GetValue(ActiveGame(), "vehicleSpawnCooldownMs");
            int configured;
            if (value != null && Int32.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out configured) && configured >= 0 && configured <= 60000) return configured;
            return 3000;
        }

        private BridgeSnapshot ActiveBridge()
        {
            lock (stateLock)
            {
                BridgeSnapshot bridge;
                DateTime now = DateTime.UtcNow;
                if (bridges.TryGetValue("lspdfr", out bridge) && IsActive(bridge, now)) return bridge;
                if (bridges.TryGetValue("rage", out bridge) && IsActive(bridge, now)) return bridge;
                return null;
            }
        }

        private static bool IsActive(BridgeSnapshot bridge, DateTime now)
        {
            return bridge.Game != null && !Object.Equals(GetValue(bridge.Game, "readyForCommands"), false) &&
                (now - bridge.ReceivedAt).TotalMilliseconds < 2500;
        }

        private bool PlayerOnDuty(BridgeSnapshot bridge)
        {
            if (Object.Equals(GetValue(bridge.Game, "onDuty"), true)) return true;
            object session = GetValue(bridge.Game, "gameSession");
            BridgeSnapshot lspdfr;
            lock (stateLock)
            {
                return bridges.TryGetValue("lspdfr", out lspdfr) && lspdfr != null &&
                    Object.Equals(session, GetValue(lspdfr.Game, "gameSession")) && Object.Equals(GetValue(lspdfr.Game, "onDuty"), true);
            }
        }

        private bool ForceDutyAvailable(BridgeSnapshot bridge)
        {
            return bridge != null && bridge.Source == "rage" && Object.Equals(GetValue(bridge.Game, "forceDutyReady"), true) &&
                !String.IsNullOrEmpty(GetString(bridge.Game, "gameSession")) && !PlayerOnDuty(bridge);
        }

        private void OnSnapshot(string source, Dictionary<string, object> rawState, List<Dictionary<string, object>> results)
        {
            if (rawState == null) return;
            object registered;
            rawState.TryGetValue("registeredCallouts", out registered);
            List<Dictionary<string, object>> callouts = new List<Dictionary<string, object>>();
            IEnumerable sourceCallouts = registered as IEnumerable;
            if (registered is string) sourceCallouts = null;
            if (source == "lspdfr" && sourceCallouts != null)
            {
                foreach (object row in sourceCallouts)
                {
                    Dictionary<string, object> item = row as Dictionary<string, object>;
                    if (item != null && GetValue(item, "name") is string && GetValue(item, "pack") is string) callouts.Add(item);
                }
            }
            rawState.Remove("registeredCallouts");
            bool hasCallouts = source == "lspdfr" && sourceCallouts != null;
            string signature = hasCallouts ? serializer.Serialize(callouts) : null;
            BridgeSnapshot previous;
            string revision;
            lock (stateLock)
            {
                if (bridges.TryGetValue(source, out previous) && String.Equals(previous.CalloutSignature, signature, StringComparison.Ordinal))
                    revision = previous.CalloutRevision;
                else revision = hasCallouts ? Guid.NewGuid().ToString("N") : null;
            }
            rawState["receivedAt"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            rawState["calloutCatalogRevision"] = revision;
            BridgeSnapshot snapshot = new BridgeSnapshot
            {
                Source = source,
                Game = rawState,
                Callouts = hasCallouts ? callouts : null,
                CalloutSignature = signature,
                CalloutRevision = revision,
                ReceivedAt = DateTime.UtcNow
            };
            lock (stateLock) bridges[source] = snapshot;

            BridgeSnapshot active = ActiveBridge();
            if (active == snapshot)
            {
                publishedSource = source;
                Broadcast("state", CurrentStatus());
            }
            if (results != null) foreach (Dictionary<string, object> result in results) RecordResult(result);
        }

        private void RecordResult(Dictionary<string, object> result)
        {
            if (result == null) return;
            lock (commandLock)
            {
                recentResults.Insert(0, result);
                if (recentResults.Count > 20) recentResults.RemoveAt(recentResults.Count - 1);
            }
            Broadcast("command-result", result);
            if (Object.Equals(GetValue(result, "ok"), true)) Log("Command completed: " + GetString(result, "action"));
            else Log("Command failed: " + GetString(result, "action") + " " + GetString(result, "error"));
        }

        internal void PollSource(string source, int port)
        {
            try
            {
                Dictionary<string, object> snapshot = RequestJson(port, "/snapshot", "GET", null);
                if (!Object.Equals(GetValue(snapshot, "source"), source)) throw new InvalidDataException("native bridge source mismatch");
                Dictionary<string, object> game = GetValue(snapshot, "state") as Dictionary<string, object>;
                if (game == null) throw new InvalidDataException("native bridge state is absent");
                List<Dictionary<string, object>> results = AsDictionaryList(GetValue(snapshot, "results"));
                OnSnapshot(source, game, results);
                DeliverQueuedCommand(source, port);
            }
            catch (WebException ex)
            {
                HttpWebResponse response = ex.Response as HttpWebResponse;
                if (response != null && response.StatusCode == HttpStatusCode.ServiceUnavailable) { response.Dispose(); return; }
                if (response != null) response.Dispose();
                LogRateLimited(source, "Native " + source + " bridge unavailable: " + ex.Message);
            }
            catch (Exception ex) { LogRateLimited(source, "Native " + source + " bridge unavailable: " + ex.Message); }
        }

        private readonly Dictionary<string, DateTime> warnings = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private void LogRateLimited(string source, string message)
        {
            DateTime previous;
            lock (warnings)
            {
                if (warnings.TryGetValue(source, out previous) && (DateTime.UtcNow - previous).TotalSeconds < 8) return;
                warnings[source] = DateTime.UtcNow;
            }
            Log(message);
        }

        private void DeliverQueuedCommand(string source, int port)
        {
            BridgeSnapshot active = ActiveBridge();
            if (active == null || active.Source != source) return;
            Dictionary<string, object> command = null;
            lock (commandLock)
            {
                PruneCommands();
                for (int i = 0; i < commands.Count; i++)
                {
                    string action = GetString(commands[i], "action");
                    if (action == "duty.start")
                    {
                        if (Object.Equals(GetValue(commands[i], "gameSession"), GetValue(active.Game, "gameSession")) && ForceDutyAvailable(active))
                        { command = commands[i]; commands.RemoveAt(i); break; }
                    }
                    else if (!RequiresLspdfr(action) || source == "lspdfr")
                    { command = commands[i]; commands.RemoveAt(i); break; }
                }
            }
            if (command == null) return;
            try { RequestJson(port, "/command", "POST", command); }
            catch (Exception ex)
            {
                lock (commandLock) commands.Insert(0, command);
                LogRateLimited(source, "Command relay failed: " + ex.Message);
            }
        }

        private void PruneCommands()
        {
            for (int i = commands.Count - 1; i >= 0; i--)
            {
                DateTime requested;
                string text = GetString(commands[i], "requestedAt");
                if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out requested)) continue;
                string action = GetString(commands[i], "action");
                if ((RequiresLspdfr(action) || action == "duty.start" || action == "map.waypoint") && (DateTime.UtcNow - requested.ToUniversalTime()).TotalMilliseconds >= 3000)
                    commands.RemoveAt(i);
            }
        }

        internal Dictionary<string, object> RequestJson(int port, string route, string method, Dictionary<string, object> payload)
        {
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + route);
            request.Method = method;
            request.Proxy = null;
            request.Timeout = 900;
            request.ReadWriteTimeout = 900;
            if (payload != null)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(serializer.Serialize(payload));
                request.ContentType = "application/json; charset=utf-8";
                request.ContentLength = bytes.Length;
                using (Stream stream = request.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
            }
            using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
            using (StreamReader reader = new StreamReader(response.GetResponseStream()))
            {
                string body = reader.ReadToEnd();
                Dictionary<string, object> result = serializer.Deserialize<Dictionary<string, object>>(body);
                return result ?? new Dictionary<string, object>();
            }
        }

        private static bool RequiresLspdfr(string action)
        {
            return action == "callout.start" || action.StartsWith("control.", StringComparison.Ordinal) || action.StartsWith("dispatch.", StringComparison.Ordinal);
        }

        internal bool ForceDutyReady() { return ForceDutyAvailable(ActiveBridge()); }
        internal bool PlayerOnDutyNow() { BridgeSnapshot active = ActiveBridge(); return active != null && PlayerOnDuty(active); }

        private void HeartbeatLoop()
        {
            while (!stopping)
            {
                ExpireQueuedVehicleSpawns();
                BridgeSnapshot active = ActiveBridge();
                string source = active == null ? null : active.Source;
                if (!String.Equals(source, publishedSource, StringComparison.Ordinal))
                {
                    publishedSource = source;
                    Broadcast("state", CurrentStatus());
                }
                Thread.Sleep(500);
            }
        }

        private void ExpireQueuedVehicleSpawns()
        {
            List<Dictionary<string, object>> expired = new List<Dictionary<string, object>>();
            lock (commandLock)
            {
                for (int i = commands.Count - 1; i >= 0; i--)
                {
                    Dictionary<string, object> command = commands[i];
                    if (GetString(command, "action") != "vehicle.spawn") continue;
                    DateTime requested;
                    if (!DateTime.TryParse(GetString(command, "requestedAt"), CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal, out requested) || (DateTime.UtcNow - requested.ToUniversalTime()).TotalSeconds < 10) continue;
                    commands.RemoveAt(i);
                    expired.Add(new Dictionary<string, object>
                    {
                        { "id", GetString(command, "id") }, { "action", "vehicle.spawn" }, { "ok", false },
                        { "error", "Le spawn n’a pas été transmis au jeu à temps. Réessaie." }
                    });
                }
            }
            foreach (Dictionary<string, object> result in expired) RecordResult(result);
        }

        private static object GetValue(IDictionary<string, object> values, string key)
        {
            object value;
            return values != null && values.TryGetValue(key, out value) ? value : null;
        }

        internal static string GetString(IDictionary<string, object> values, string key)
        {
            object value = GetValue(values, key);
            return value == null ? String.Empty : Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        internal static List<Dictionary<string, object>> AsDictionaryList(object value)
        {
            List<Dictionary<string, object>> result = new List<Dictionary<string, object>>();
            IEnumerable rows = value as IEnumerable;
            if (rows != null && !(value is string)) foreach (object row in rows) { Dictionary<string, object> item = row as Dictionary<string, object>; if (item != null) result.Add(item); }
            return result;
        }

        private static long UnixMilliseconds()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        internal void Log(string message)
        {
            string line = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + " " + message + Environment.NewLine;
            try { File.AppendAllText(logFile, line); } catch { }
            if (externalLog != null) externalLog(message);
        }

        public void Dispose()
        {
            stopping = true;
            ragePump.Dispose();
            lspdfrPump.Dispose();
            if (heartbeatThread != null && heartbeatThread.IsAlive) heartbeatThread.Join(500);
            application.Dispose();
            webServer.Dispose();
            Log("C# tablet server stopped.");
        }

        private sealed class BridgeSnapshot
        {
            internal string Source;
            internal Dictionary<string, object> Game;
            internal List<Dictionary<string, object>> Callouts;
            internal string CalloutSignature;
            internal string CalloutRevision;
            internal DateTime ReceivedAt;
        }

        private sealed class BridgePump : IDisposable
        {
            private readonly NativeBridgeCoordinator owner;
            private readonly string source;
            private readonly int port;
            private Thread thread;
            internal BridgePump(NativeBridgeCoordinator coordinator, string bridgeSource, int bridgePort)
            { owner = coordinator; source = bridgeSource; port = bridgePort; }
            internal void Start()
            {
                thread = new Thread(Loop) { IsBackground = true, Name = "LSPDFR Tablet " + source + " bridge poll" };
                thread.Start();
            }
            private void Loop()
            {
                while (!owner.stopping)
                {
                    owner.PollSource(source, port);
                    Thread.Sleep(250);
                }
            }
            public void Dispose()
            {
                if (thread != null && thread.IsAlive) thread.Join(1000);
            }
        }
    }
}
