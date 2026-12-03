using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Rage;
using Rage.Native;

#if !LSPDFR_PLUGIN
[assembly: Rage.Attributes.Plugin(
    "LSPDFR Mobile Command Terminal",
    Author = "Local project",
    Description = "Local tablet bridge for LSPDFR",
    PrefersSingleInstance = true)]
#endif

namespace LSPDFRMobileCommandBridge
{
    // The local C# transport runs on worker threads; GTA and LSPDFR calls stay in the game fiber.
    internal static class Bridge
    {
        private const string AppFolder = "LSPDFRMobileCommand";
        private static string gamePath;
        private static Type lspdfrFunctions;
        private static DateTime nextLspdfrLookup = DateTime.MinValue;
        private static Func<Ped, bool> ultimateBackupCopPredicate;
        private static DateTime nextUltimateBackupLookup = DateTime.MinValue;
        private static readonly List<Ped> cachedUltimateBackupPeds = new List<Ped>();
        private static DateTime nextUltimateBackupWorldScan = DateTime.MinValue;
        private static int vehicleSpawnCooldownMs = 3000;
        private static DateTime nextVehicleSpawnAtUtc = DateTime.MinValue;

#if RELOADABLE_MODULE
        internal static void ConfigureGameplay(string path)
        {
            gamePath = path;
            string root = String.IsNullOrWhiteSpace(path) ? AppDomain.CurrentDomain.BaseDirectory : path;
            LoadVehicleSpawnCooldown(Path.Combine(root, "plugins", ".env"));
        }
#else
        private static readonly string GameSession = Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture);
#if LSPDFR_PLUGIN
        private const string BridgeSource = "lspdfr";
#else
        private const string BridgeSource = "rage";
#endif
        private static readonly ConcurrentQueue<Dictionary<string, object>> Commands = new ConcurrentQueue<Dictionary<string, object>>();
        private static readonly ConcurrentQueue<string> Results = new ConcurrentQueue<string>();
        private static readonly ConcurrentQueue<string> PendingStartupNotifications = new ConcurrentQueue<string>();
        private static int startupFailureNotificationQueued;
        private static volatile bool stopping;
        private static volatile bool dutyReady = BridgeSource == "rage";
        private static int bridgePort = 8788;
        private static int uiPort = 8787;
        private static NativeGameServer nativeServer;
#if !LSPDFR_PLUGIN
        private static NativeBridgeCoordinator tabletServer;
#endif
#if LSPDFR_PLUGIN
        private static volatile bool onDuty;
        private static DateTime dutyReadyAfter = DateTime.MaxValue;
        private static StopThePedIdentitySubscription stopThePedIdentitySubscription;
#endif
        private static string latestState;
#if LSPDFR_PLUGIN
        private static DevelopmentReload.Logic activeLogic;
        private static DevelopmentReload.Logic lastCandidate;
        private static Thread developmentReloadThread;
#endif

        internal static void Start()
        {
            stopping = false;
            Interlocked.Exchange(ref startupFailureNotificationQueued, 0);
            string staleNotification;
            while (PendingStartupNotifications.TryDequeue(out staleNotification)) { }
            cachedUltimateBackupPeds.Clear();
            nextUltimateBackupWorldScan = DateTime.MinValue;
            LoadConfiguration();
            int nativePort = bridgePort + (BridgeSource == "lspdfr" ? 1 : 0);
            try
            {
                nativeServer = new NativeGameServer(nativePort, BridgeSource, ReadLatestState, DrainResults, EnqueueNativeCommand, Log);
                nativeServer.Start();
                Log("Plugin loaded (" + BridgeSource + "). Native local bridge: 127.0.0.1:" + nativeServer.Port);
            }
            catch (Exception ex)
            {
                Log("Native local bridge could not start: " + ex);
                QueueStartupFailureNotification("pont local", nativePort, ex);
            }
#if !LSPDFR_PLUGIN
            try
            {
                string appHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppFolder);
                string contentRoot = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                tabletServer = new NativeBridgeCoordinator(uiPort, bridgePort, gamePath, Path.Combine(appHome, "data"), contentRoot, Log);
                tabletServer.Start();
                Log("Tablet ready at http://PC-IP:" + tabletServer.WebPort + "/tablet/index.html");
            }
            catch (Exception ex)
            {
                Log("Native tablet HTTP/WebSocket server could not start: " + ex);
                QueueStartupFailureNotification("serveur HTTP/WebSocket", uiPort, ex);
            }
#endif
#if LSPDFR_PLUGIN
            try
            {
                stopThePedIdentitySubscription = new StopThePedIdentitySubscription(QueueLspdfrLookup, Log);
                stopThePedIdentitySubscription.TryAttach();
                PedPortraitCapture.Start();
            }
            catch (Exception ex) { Log("Automatic Stop The Ped portrait capture is unavailable: " + ex.Message); }
            developmentReloadThread = new Thread(DevelopmentReloadLoop) { IsBackground = true, Name = "LSPDFR Tablet Development Reload" };
            developmentReloadThread.Start();
#endif
            GameFiber.StartNew(GameLoop, "LSPDFR Mobile Command Game Fiber");
        }

        internal static void Stop()
        {
#if LSPDFR_PLUGIN
            StopThePedIdentitySubscription identitySubscription = stopThePedIdentitySubscription;
            stopThePedIdentitySubscription = null;
            if (identitySubscription != null) identitySubscription.Dispose();
            PedPortraitCapture.Stop();
#endif
            StopWorkers();
            Log("Plugin stopped.");
        }

#if LSPDFR_PLUGIN
        internal static void QueueLspdfrLookup(string eventName, object[] arguments)
        {
            TrafficControl.EnqueueLookup(eventName, arguments);
        }
#endif

        internal static bool IsStopping { get { return stopping; } }

#if LSPDFR_PLUGIN
        internal static void SetDutyState(bool active)
        {
            onDuty = active;
            dutyReadyAfter = DateTime.MaxValue;
            SetDutyReady(false);
        }

        private static void RefreshDutyReady()
        {
            bool canPatrol = onDuty && !Game.IsLoading && Game.IsScreenFadedIn
                && Game.LocalPlayer != null && Game.LocalPlayer.HasControl
                && !LSPD_First_Response.Mod.API.Functions.IsPlayerInStationMenu();
            if (!canPatrol)
            {
                dutyReadyAfter = DateTime.MaxValue;
                SetDutyReady(false);
                return;
            }

            DateTime now = DateTime.UtcNow;
            if (dutyReadyAfter == DateTime.MaxValue) dutyReadyAfter = now.AddSeconds(1);
            SetDutyReady(now >= dutyReadyAfter);
        }

        private static void SetDutyReady(bool ready)
        {
            if (dutyReady == ready) return;
            dutyReady = ready;
            Interlocked.Exchange(ref latestState, null);
            Log(ready ? "LSPDFR player has control; Dispatch ready." : "LSPDFR gameplay unavailable; Dispatch suspended.");
        }
#endif

#if LSPDFR_PLUGIN
        private static void DevelopmentReloadLoop()
        {
            while (!stopping)
            {
                try { DevelopmentReload.CheckForUpdate(gamePath); }
                catch (Exception ex) { Log("Development module check failed: " + ex.Message); }
                Thread.Sleep(250);
            }
        }
#endif

        private static void StopWorkers()
        {
            stopping = true;
#if !LSPDFR_PLUGIN
            NativeBridgeCoordinator coordinator = tabletServer;
            tabletServer = null;
            if (coordinator != null) coordinator.Dispose();
#endif
            NativeGameServer server = nativeServer;
            nativeServer = null;
            if (server != null) server.Dispose();
        }

        private static void LoadConfiguration()
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppFolder);
            string file = Path.Combine(directory, "config.json");
            Dictionary<string, object> values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(file))
                {
                    values = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(file)) ?? values;
                    object value;
                    if (values.TryGetValue("gamePath", out value)) gamePath = Convert.ToString(value, CultureInfo.InvariantCulture);
                    if (values.TryGetValue("bridgePort", out value))
                    {
                        int configuredPort = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                        if (configuredPort >= 1024 && configuredPort <= 65534) bridgePort = configuredPort;
                    }
                    if (values.TryGetValue("uiPort", out value))
                    {
                        int configuredPort = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                        if (configuredPort >= 1024 && configuredPort <= 65535) uiPort = configuredPort;
                    }
                }
            }
            catch (Exception ex) { Log("Could not read local bridge configuration: " + ex.Message); }
            if (String.IsNullOrWhiteSpace(gamePath))
            {
                try { gamePath = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName); }
                catch { }
                if (String.IsNullOrWhiteSpace(gamePath)) gamePath = AppDomain.CurrentDomain.BaseDirectory;
            }
            LoadVehicleSpawnCooldown(Path.Combine(gamePath, "plugins", ".env"));
            try
            {
                Directory.CreateDirectory(directory);
                Directory.CreateDirectory(Path.Combine(directory, "data", "logs"));
                values["gamePath"] = gamePath;
                values["bridgePort"] = bridgePort;
                values["uiPort"] = uiPort;
                values.Remove("localBridgeSecret");
                string temp = file + ".tmp";
                File.WriteAllText(temp, new JavaScriptSerializer().Serialize(values), new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(temp, file, null); else File.Move(temp, file);
            }
            catch (Exception ex) { Log("Could not save local tablet configuration: " + ex.Message); }
        }

        private static string ReadLatestState()
        {
            return Interlocked.Exchange(ref latestState, null);
        }

        private static bool EnqueueNativeCommand(string json)
        {
            try
            {
                Dictionary<string, object> command = Deserialize(json);
                string id = GetString(command, "id");
                string action = GetString(command, "action");
                if (String.IsNullOrWhiteSpace(id) || String.IsNullOrWhiteSpace(action) || !IsNativeAction(action)) return false;
                Commands.Enqueue(command);
                return true;
            }
            catch { return false; }
        }

        private static bool IsNativeAction(string action)
        {
            return new HashSet<string>(StringComparer.Ordinal)
            {
                "dispatch.code2", "dispatch.code3", "dispatch.k9", "dispatch.swat", "dispatch.air",
                "dispatch.panic", "dispatch.openStopThePed", "dispatch.openCompuLite", "dispatch.state",
                "dispatch.ambulance", "dispatch.fire", "dispatch.spikes", "dispatch.roadblock",
                "vehicle.repair", "vehicle.spawn", "map.waypoint", "callout.start", "duty.start",
                "control.inspect", "control.plate", "control.cuff", "control.dismiss", "control.exit", "control.release",
                "control.alcohol", "control.drugs"
            }.Contains(action);
        }

        private static List<string> DrainResults()
        {
            List<string> results = new List<string>();
            string result;
            while (results.Count < 20 && Results.TryDequeue(out result)) results.Add(result);
            return results;
        }

        private static Dictionary<string, object> Deserialize(string json)
        {
            return new JavaScriptSerializer { MaxJsonLength = 1024 * 1024 }.Deserialize<Dictionary<string, object>>(json);
        }

        private static void GameLoop()
        {
            DateTime nextState = DateTime.MinValue;
            var serializer = new JavaScriptSerializer { MaxJsonLength = 1024 * 1024 };
            while (!stopping)
            {
                try
                {
                    DrainStartupNotifications();
#if LSPDFR_PLUGIN
                    RefreshDutyReady();
                    StopThePedIdentitySubscription identitySubscription = stopThePedIdentitySubscription;
                    if (identitySubscription != null) identitySubscription.TryAttach();
                    PedPortraitCapture.Pump();
                    foreach (Dictionary<string, object> lookup in TrafficControl.ProcessPendingLookups())
                    {
                        string kind = GetString(lookup, "subjectType");
                        string message = kind == "vehicle" ? "Identification du véhicule reçue de LSPDFR."
                            : lookup.ContainsKey("alcoholTestStatus") ? (Convert.ToString(lookup["alcoholTestStatus"]) == "Test effectué"
                                ? "Résultat réel du test d’alcoolémie reçu de Stop The Ped." : "Test d’alcoolémie terminé; résultat indisponible.")
                            : lookup.ContainsKey("drugTestStatus") ? (Convert.ToString(lookup["drugTestStatus"]) == "Test effectué"
                                ? "Résultat réel du test de stupéfiants reçu de Stop The Ped." : "Test de stupéfiants terminé; résultat indisponible.")
                            : lookup.ContainsKey("releasePending") && !Convert.ToBoolean(lookup["releasePending"])
                                ? "Libération réelle confirmée par Stop The Ped."
                            : "Identité reçue de LSPDFR.";
                        Results.Enqueue(SerializeResult(GetString(lookup, "lookupId"), "control.lookup", true, message, null, null, lookup));
                    }
#endif
                    if (DateTime.UtcNow >= nextState)
                    {
                        Interlocked.Exchange(ref latestState, CaptureSnapshot(serializer));
                        nextState = DateTime.UtcNow.AddMilliseconds(450);
                    }
                    Dictionary<string, object> command;
                    int handled = 0;
                    while (handled++ < 4 && Commands.TryDequeue(out command)) RunCommand(command);
                }
                catch (Exception ex) { Log("Game fiber error: " + ex); }
                GameFiber.Sleep(100);
            }
        }

        private static void QueueStartupFailureNotification(string service, int port, Exception exception)
        {
            if (Interlocked.Exchange(ref startupFailureNotificationQueued, 1) != 0) return;
            SocketException socketException = exception as SocketException;
            for (Exception inner = exception.InnerException; socketException == null && inner != null; inner = inner.InnerException)
                socketException = inner as SocketException;

            string message = socketException != null && socketException.SocketErrorCode == SocketError.AddressAlreadyInUse
                ? "LSPDFR Police Tablet : port " + port.ToString(CultureInfo.InvariantCulture) + " déjà utilisé. Ferme le serveur qui l'occupe, puis recharge le plugin."
                : "LSPDFR Police Tablet : le " + service + " n'a pas démarré. Consulte bridge.log.";
            PendingStartupNotifications.Enqueue(message);
            Log("In-game startup warning queued: " + message);
        }

        private static void DrainStartupNotifications()
        {
            string message;
            while (PendingStartupNotifications.TryDequeue(out message))
            {
                try { Game.DisplayNotification(message); }
                catch (Exception ex) { Log("Could not display startup notification: " + ex.Message); }
            }
        }

        private static string CaptureSnapshot(JavaScriptSerializer serializer)
        {
#if LSPDFR_PLUGIN
            if (!dutyReady)
                return serializer.Serialize(new Dictionary<string, object> {
                    { "gameSession", GameSession }, { "readyForCommands", false }, { "onDuty", onDuty }
                });
            var candidate = DevelopmentReload.Candidate;
            if (!System.Object.ReferenceEquals(lastCandidate, candidate))
            {
                lastCandidate = candidate;
                if (candidate == null)
                {
                    activeLogic = null;
                    Log("Development module disabled; built-in logic restored.");
                }
                else
                {
                    try
                    {
                        string snapshot = SerializeDevelopmentState(serializer, candidate);
                        activeLogic = candidate;
                        Log("Development module active: " + candidate.Revision);
                        return snapshot;
                    }
                    catch (Exception ex) { Log("Development module rejected: " + ex.Message); }
                }
            }
            if (activeLogic != null)
            {
                try { return SerializeDevelopmentState(serializer, activeLogic); }
                catch (Exception ex)
                {
                    activeLogic = null;
                    Log("Development module stopped; built-in logic restored: " + ex.Message);
                }
            }
#endif
            var embedded = CaptureGameState();
            embedded["gameSession"] = GameSession;
            embedded["waypoint"] = WaypointTracking.Capture();
            return serializer.Serialize(embedded);
        }

#if LSPDFR_PLUGIN
        private static string SerializeDevelopmentState(JavaScriptSerializer serializer, DevelopmentReload.Logic logic)
        {
            var state = logic.Capture();
            if (state == null || !state.ContainsKey("player") || !state.ContainsKey("lspdfrApiAvailable"))
                throw new InvalidOperationException("The module did not return a game snapshot.");
            state["developmentRevision"] = logic.Revision;
            state["gameSession"] = GameSession;
            state["manualVehicleSpawn"] = true;
            state["vehicleSpawnCooldownMs"] = vehicleSpawnCooldownMs;
            state["trafficControl"] = true;
            state["stopThePedAvailable"] = TrafficControl.StopThePedAvailable;
            state["controlTarget"] = TrafficControl.Snapshot();
            state["controlLookup"] = TrafficControl.LatestLookup;
            state["waypoint"] = WaypointTracking.Capture();
            return serializer.Serialize(state);
        }
#endif

        private static void RunCommand(Dictionary<string, object> command)
        {
            try
            {
                if (!dutyReady) throw new InvalidOperationException("La prise de service LSPDFR est en cours.");
                if (GetString(command, "action") == "vehicle.spawn" && command.ContainsKey("payload"))
                {
                    var payload = command["payload"] as Dictionary<string, object>;
                    if (payload != null && payload.ContainsKey("manual") && System.Object.Equals(payload["manual"], true))
                        ValidateVehicleModel(GetString(payload, "model"));
                }
#if LSPDFR_PLUGIN
                if (activeLogic != null)
                {
                    bool vehicleSpawn = GetString(command, "action") == "vehicle.spawn";
                    if (vehicleSpawn) EnsureVehicleSpawnCooldown();
                    string result = activeLogic.Execute(command);
                    if (vehicleSpawn && CommandSucceeded(result))
                        nextVehicleSpawnAtUtc = DateTime.UtcNow.AddMilliseconds(vehicleSpawnCooldownMs);
                    Results.Enqueue(result);
                    return;
                }
#endif
                Results.Enqueue(ExecuteCommand(command));
            }
            catch (Exception ex)
            {
                Results.Enqueue(SerializeResult(GetString(command, "id"), GetString(command, "action"),
                    false, null, ex.Message, null));
            }
        }

        private static bool CommandSucceeded(string serializedResult)
        {
            try
            {
                Dictionary<string, object> result = Deserialize(serializedResult);
                object ok;
                return result != null && result.TryGetValue("ok", out ok) && System.Object.Equals(ok, true);
            }
            catch { return false; }
        }
#endif

        private static void LoadVehicleSpawnCooldown(string envFile)
        {
            string value = Environment.GetEnvironmentVariable("LSPDFR_TABLET_SPAWN_COOLDOWN_MS");
            if (String.IsNullOrWhiteSpace(value) && File.Exists(envFile))
            {
                try
                {
                    foreach (string line in File.ReadAllLines(envFile))
                    {
                        string trimmed = line.Trim();
                        if (trimmed.Length == 0 || trimmed.StartsWith("#", StringComparison.Ordinal)) continue;
                        if (trimmed.StartsWith("export ", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed.Substring(7).TrimStart();
                        int separator = trimmed.IndexOf('=');
                        if (separator <= 0 || !String.Equals(trimmed.Substring(0, separator).Trim(), "LSPDFR_TABLET_SPAWN_COOLDOWN_MS", StringComparison.OrdinalIgnoreCase)) continue;
                        value = trimmed.Substring(separator + 1).Trim().Trim('"', '\'');
                        break;
                    }
                }
                catch (Exception ex) { Log("Could not read plugin .env settings: " + ex.Message); }
            }
            if (!String.IsNullOrWhiteSpace(value))
            {
                int parsed;
                if (Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) && parsed >= 0 && parsed <= 60000)
                    vehicleSpawnCooldownMs = parsed;
                else Log("LSPDFR_TABLET_SPAWN_COOLDOWN_MS must be between 0 and 60000; using 3000 ms.");
            }
            Log("Vehicle spawn cooldown: " + vehicleSpawnCooldownMs.ToString(CultureInfo.InvariantCulture) + " ms.");
        }

        internal static Dictionary<string, object> CaptureGameState()
        {
            Dictionary<string, object> state = new Dictionary<string, object>();
            state["pluginLoaded"] = true;
            state["manualVehicleSpawn"] = true;
            state["vehicleSpawnCooldownMs"] = vehicleSpawnCooldownMs;
            state["lspdfrApiAvailable"] = LspdfrApi() != null;
#if LSPDFR_PLUGIN
            state["registeredCallouts"] = CalloutCatalog.Snapshot();
            state["trafficControl"] = true;
            state["stopThePedAvailable"] = TrafficControl.StopThePedAvailable;
            state["controlTarget"] = TrafficControl.Snapshot();
            state["controlLookup"] = TrafficControl.LatestLookup;
#endif
            state["agencyApiAvailable"] = LspdfrAgencyMethod() != null;
            state["pursuitApiAvailable"] = LspdfrPursuitApiAvailable();
            string agency = CurrentAgency();
#if LSPDFR_PLUGIN
            state["onDuty"] = true;
#else
            state["onDuty"] = false;
#endif
            Ped player = null;
            try { player = Game.LocalPlayer != null ? Game.LocalPlayer.Character : null; } catch { }
            if (player == null || !player.Exists())
            {
                state["onDuty"] = false;
                state["player"] = null;
                state["vehicle"] = null;
                state["pursuit"] = new Dictionary<string, object> { { "active", false }, { "suspectCount", 0 } };
                state["callout"] = new Dictionary<string, object> { { "active", false } };
                state["backupApiAvailable"] = false;
                state["backupUnitCount"] = 0;
                state["entities"] = new object[0];
                return state;
            }

            state["player"] = PositionRecord(player, agency);
#if !LSPDFR_PLUGIN
            state["forceDutyReady"] = CanRequestForceDuty(player);
#endif
            Vehicle currentVehicle = null;
            try { currentVehicle = player.CurrentVehicle; } catch { }
            state["vehicle"] = currentVehicle != null && currentVehicle.Exists()
                ? (object)PositionRecord(currentVehicle, null, true)
                : new Dictionary<string, object> { { "active", false } };

            object pursuit = ActivePursuit();
#if LSPDFR_PLUGIN
            state["trafficStopActive"] = pursuit == null && TrafficControl.InTrafficStop;
#endif
            List<object> entities = new List<object>();
            HashSet<int> copHandles = new HashSet<int>();
            int pursuitUnits = 0;
            int backupUnits = 0;
            if (pursuit != null)
            {
                HashSet<int> targetVehicleHandles = new HashSet<int>();
                foreach (object cop in PursuitEntities("GetPursuitCops", pursuit))
                {
                    Dictionary<string, object> record = EntityRecord(cop, "cop");
                    if (record != null)
                    {
                        int handle = Convert.ToInt32(record["id"], CultureInfo.InvariantCulture);
                        if (copHandles.Add(handle))
                        {
                            entities.Add(record);
                            pursuitUnits++;
                        }
                    }
                }
                int suspects = 0;
                int targetVehicles = 0;
                foreach (object ped in PursuitEntities("GetPursuitPeds", pursuit))
                {
                    int pedHandle = EntityHandle(ped);
                    if (copHandles.Contains(pedHandle)) continue;

                    Dictionary<string, object> record = EntityRecord(ped, "suspect");
                    if (record != null)
                    {
                        entities.Add(record);
                        suspects++;

                        Dictionary<string, object> targetVehicle = SuspectVehicleRecord(ped);
                        if (targetVehicle != null)
                        {
                            int vehicleHandle = Convert.ToInt32(targetVehicle["id"], CultureInfo.InvariantCulture);
                            if (targetVehicleHandles.Add(vehicleHandle))
                            {
                                entities.Add(targetVehicle);
                                targetVehicles++;
                            }
                        }
                    }
                }
                state["pursuit"] = new Dictionary<string, object>
                {
                    { "active", true }, { "unitCount", pursuitUnits },
                    { "suspectCount", suspects }, { "targetVehicleCount", targetVehicles }
                };
            }
            else state["pursuit"] = new Dictionary<string, object>
            {
                { "active", false }, { "unitCount", 0 }, { "suspectCount", 0 }, { "targetVehicleCount", 0 }
            };

            Func<Ped, bool> isUltimateBackupCop = UltimateBackupCopPredicate();
            if (isUltimateBackupCop != null)
            {
                if (DateTime.UtcNow >= nextUltimateBackupWorldScan)
                {
                    nextUltimateBackupWorldScan = DateTime.UtcNow.AddSeconds(1);
                    List<Ped> activeBackupPeds = new List<Ped>();
                    HashSet<int> backupHandles = new HashSet<int>();
                    try
                    {
                        foreach (Ped ped in World.GetAllPeds())
                        {
                            if (ped == null || !ped.Exists()) continue;
                            int handle = EntityHandle(ped);
                            if (copHandles.Contains(handle) || !backupHandles.Add(handle)) continue;
                            bool isBackup;
                            try { isBackup = isUltimateBackupCop(ped); }
                            catch { continue; }
                            if (isBackup) activeBackupPeds.Add(ped);
                        }
                        cachedUltimateBackupPeds.Clear();
                        cachedUltimateBackupPeds.AddRange(activeBackupPeds);
                    }
                    catch (Exception ex) { Log("Could not enumerate Ultimate Backup units: " + ex.Message); }
                }

                foreach (Ped ped in cachedUltimateBackupPeds)
                {
                    Dictionary<string, object> record = EntityRecord(ped, "backup");
                    if (record == null) continue;
                    entities.Add(record);
                    backupUnits++;
                }
            }
            state["backupApiAvailable"] = isUltimateBackupCop != null;
            state["backupUnitCount"] = backupUnits;
            state["callout"] = CurrentCalloutRecord();
            state["entities"] = entities;
            return state;
        }

        private static Func<Ped, bool> UltimateBackupCopPredicate()
        {
            if (ultimateBackupCopPredicate != null) return ultimateBackupCopPredicate;
            if (DateTime.UtcNow < nextUltimateBackupLookup) return null;
            nextUltimateBackupLookup = DateTime.UtcNow.AddSeconds(5);
            try
            {
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type type = assembly.GetType("UltimateBackup.API.Functions", false);
                    if (type == null) continue;
                    MethodInfo method = type.GetMethods(BindingFlags.Public | BindingFlags.Static)
                        .FirstOrDefault(m => m.Name == "isUltimateBackupCop" && m.ReturnType == typeof(bool) &&
                            m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Ped));
                    if (method == null) return null;
                    ultimateBackupCopPredicate = (Func<Ped, bool>)Delegate.CreateDelegate(typeof(Func<Ped, bool>), method);
                    return ultimateBackupCopPredicate;
                }
            }
            catch (Exception ex) { Log("Ultimate Backup map API unavailable: " + ex.Message); }
            return null;
        }

        private static Dictionary<string, object> SuspectVehicleRecord(object suspect)
        {
            try
            {
                Ped ped = suspect as Ped;
                if (ped == null || !ped.Exists()) return null;
                Vehicle vehicle = ped.CurrentVehicle;
                if (vehicle == null || !vehicle.Exists()) return null;
                return EntityRecord(vehicle, "targetVehicle");
            }
            catch { return null; }
        }

        private static Dictionary<string, object> PositionRecord(Entity entity, string agency, bool active = false)
        {
            Vector3 p = entity.Position;
            Dictionary<string, object> data = new Dictionary<string, object>
            {
                { "x", p.X }, { "y", p.Y }, { "z", p.Z }, { "heading", entity.Heading }
            };
            if (!String.IsNullOrEmpty(agency)) data["agency"] = agency;
            if (active) data["active"] = true;
            return data;
        }

        private static Dictionary<string, object> EntityRecord(object entity, string kind)
        {
            try
            {
                if (entity == null) return null;
                PropertyInfo exists = entity.GetType().GetProperty("Exists");
                if (exists != null && exists.PropertyType == typeof(bool) && !(bool)exists.GetValue(entity, null)) return null;
                PropertyInfo positionProperty = entity.GetType().GetProperty("Position");
                PropertyInfo headingProperty = entity.GetType().GetProperty("Heading");
                if (positionProperty == null || headingProperty == null) return null;
                Vector3 p = (Vector3)positionProperty.GetValue(entity, null);
                object heading = headingProperty.GetValue(entity, null);
                int handle = EntityHandle(entity);
                return new Dictionary<string, object>
                {
                    { "id", handle }, { "kind", kind }, { "x", p.X }, { "y", p.Y }, { "z", p.Z },
                    { "heading", Convert.ToSingle(heading, CultureInfo.InvariantCulture) },
                    { "label", kind == "cop" ? "Unité LSPDFR · poursuite" :
                        kind == "backup" ? "Renfort actif · Ultimate Backup" :
                        kind == "targetVehicle" ? "Véhicule cible · poursuite" : "Cible · poursuite" }
                };
            }
            catch { return null; }
        }

        private static int EntityHandle(object entity)
        {
            try { return Convert.ToInt32(entity.GetType().GetProperty("Handle").GetValue(entity, null), CultureInfo.InvariantCulture); }
            catch { return 0; }
        }

        private static string CurrentAgency()
        {
            try
            {
                MethodInfo method = LspdfrAgencyMethod();
                return method == null ? null : Convert.ToString(method.Invoke(null, null), CultureInfo.InvariantCulture);
            }
            catch { return null; }
        }

        private static MethodInfo LspdfrAgencyMethod()
        {
            Type api = LspdfrApi();
            return api == null ? null : api.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(method => method.Name == "GetCurrentAgencyScriptName" &&
                    method.GetParameters().Length == 0 && method.ReturnType == typeof(string));
        }

        private static bool LspdfrPursuitApiAvailable()
        {
            Type api = LspdfrApi();
            if (api == null) return false;
            MethodInfo getActive = api.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(method => method.Name == "GetActivePursuit" && method.GetParameters().Length == 0);
            MethodInfo isRunning = api.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(method => method.Name == "IsPursuitStillRunning" && method.GetParameters().Length == 1);
            return getActive != null && isRunning != null;
        }

        private static Type LspdfrApi()
        {
            if (lspdfrFunctions != null) return lspdfrFunctions;
            if (DateTime.UtcNow < nextLspdfrLookup) return null;
            nextLspdfrLookup = DateTime.UtcNow.AddSeconds(3);
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type type = assembly.GetType("LSPD_First_Response.Mod.API.Functions", false);
                if (type != null) { lspdfrFunctions = type; break; }
            }
            return lspdfrFunctions;
        }

        private static object ActivePursuit()
        {
            try
            {
                Type api = LspdfrApi();
                MethodInfo get = api == null ? null : api.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(method => method.Name == "GetActivePursuit" && method.GetParameters().Length == 0);
                if (get == null) return null;
                object pursuit = get.Invoke(null, null);
                if (pursuit == null) return null;
                MethodInfo still = api.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "IsPursuitStillRunning" && m.GetParameters().Length == 1);
                return still != null && Convert.ToBoolean(still.Invoke(null, new[] { pursuit }), CultureInfo.InvariantCulture) ? pursuit : null;
            }
            catch { return null; }
        }

        private static Dictionary<string, object> CurrentCalloutRecord()
        {
            Dictionary<string, object> record = new Dictionary<string, object> { { "active", false } };
            try
            {
                Type api = LspdfrApi();
                MethodInfo running = api == null ? null : api.GetMethod("IsCalloutRunning", BindingFlags.Public | BindingFlags.Static);
                if (running == null || !Convert.ToBoolean(running.Invoke(null, null), CultureInfo.InvariantCulture)) return record;

                record["active"] = true;
                MethodInfo get = api.GetMethod("GetCurrentCallout", BindingFlags.Public | BindingFlags.Static);
                if (get == null) return record;
                object handle = get.Invoke(null, null);
                if (handle == null) return record;
                MethodInfo friendlyName = api.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "GetCalloutFriendlyName" && m.GetParameters().Length == 1);
                MethodInfo internalName = api.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "GetCalloutName" && m.GetParameters().Length == 1);
                object name = friendlyName != null ? friendlyName.Invoke(null, new[] { handle }) : null;
                if (String.IsNullOrWhiteSpace(Convert.ToString(name, CultureInfo.InvariantCulture)) && internalName != null)
                    name = internalName.Invoke(null, new[] { handle });
                string text = Convert.ToString(name, CultureInfo.InvariantCulture);
                if (!String.IsNullOrWhiteSpace(text)) record["name"] = text;
            }
            catch { }
            return record;
        }

        private static IEnumerable PursuitEntities(string name, object pursuit)
        {
            try
            {
                Type api = LspdfrApi();
                MethodInfo method = api == null ? null : api.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == name && m.GetParameters().Length == 1);
                return method == null ? new object[0] : method.Invoke(null, new[] { pursuit }) as IEnumerable ?? new object[0];
            }
            catch { return new object[0]; }
        }

        internal static string ExecuteCommand(Dictionary<string, object> command)
        {
            string id = GetString(command, "id");
            string action = GetString(command, "action");
            Dictionary<string, object> payload = command.ContainsKey("payload") ? command["payload"] as Dictionary<string, object> : null;
            if (payload == null) payload = new Dictionary<string, object>();
            string message = null;
            string vehicleId = GetString(payload, "vehicleId");
            Dictionary<string, object> record = null;
            try
            {
                switch (action)
                {
                    case "dispatch.code2": DispatchBackup("code2"); message = "Renfort Code 2 demandé."; break;
                    case "dispatch.code3": DispatchBackup("code3"); message = "Renfort Code 3 demandé."; break;
                    case "dispatch.k9": DispatchK9(); message = "Unité canine demandée via Ultimate Backup."; break;
                    case "dispatch.swat": DispatchTactical(); message = "Unité tactique demandée."; break;
                    case "dispatch.air": DispatchAir(); message = "Appui aérien demandé."; break;
                    case "dispatch.state":
                        bool chasing = ActivePursuit() != null;
                        if (!CallUltimateBackup(chasing ? "callPursuitBackup" : "callCode3Backup", false, true))
                            RequestLspdfrBackup(chasing ? "Pursuit" : "Code3", "StateUnit");
                        message = "Renfort d’État demandé.";
                        break;
                    case "dispatch.ambulance":
                        if (!CallUltimateBackup("callAmbulance")) RequestLspdfrBackup("Code3", "Ambulance");
                        message = "Ambulance demandée.";
                        break;
                    case "dispatch.fire":
                        if (!CallUltimateBackup("callFireDepartment")) RequestLspdfrBackup("Code3", "Firetruck");
                        message = "Pompiers demandés.";
                        break;
                    case "dispatch.spikes":
                    case "dispatch.roadblock":
                        if (ActivePursuit() == null) throw new InvalidOperationException("Aucune poursuite active.");
                        bool spikes = action == "dispatch.spikes";
                        if (!CallUltimateBackup(spikes ? "callSpikeStripsBackup" : "callRoadBlockBackup"))
                            throw new InvalidOperationException("L’API Ultimate Backup est indisponible.");
                        message = spikes ? "Hérisson demandé." : "Barrage demandé.";
                        break;
                    case "dispatch.panic": DispatchPanic(); message = "Panic Button transmis au dispatch."; break;
#if LSPDFR_PLUGIN
                    case "control.inspect":
                    case "control.plate":
                    case "control.cuff":
                    case "control.dismiss":
                    case "control.exit":
                    case "control.release":
                    case "control.alcohol":
                    case "control.drugs":
                        record = TrafficControl.Run(action, GetString(payload, "subjectId"), out message);
                        break;
                    case "callout.start":
                        if (ActivePursuit() != null) throw new InvalidOperationException("Une poursuite est déjà en cours.");
                        CalloutCatalog.Request(GetString(payload, "name"));
                        message = "Intervention demandée. Consulte la radio en jeu.";
                        break;
#endif
                    case "dispatch.openStopThePed": OpenStopThePed(); message = "Touche d’ouverture Stop The Ped transmise; ouverture non vérifiée."; break;
                    case "dispatch.openCompuLite": OpenCompuLite(); message = "Touche d’ouverture CompuLite transmise; ouverture non vérifiée."; break;
#if !LSPDFR_PLUGIN
                    case "duty.start":
                        if (!String.Equals(GameSession, GetString(command, "gameSession"), StringComparison.Ordinal))
                            throw new InvalidOperationException("La session GTA a changé.");
                        RequestForceDuty();
                        message = "Force Duty envoyé à RAGE Plugin Hook. En attente de la confirmation LSPDFR.";
                        break;
#endif
                    case "vehicle.repair": RepairPlayerVehicle(); message = "Véhicule réparé et nettoyé."; break;
                    case "vehicle.spawn":
                        EnsureVehicleSpawnCooldown();
                        SpawnVehicle(payload);
                        nextVehicleSpawnAtUtc = DateTime.UtcNow.AddMilliseconds(vehicleSpawnCooldownMs);
                        message = "Véhicule créé : " + GetString(payload, "model");
                        break;
                    case "map.waypoint": SetWaypoint(payload); message = "Waypoint défini dans GTA V."; break;
                    default: throw new InvalidOperationException("Commande inconnue.");
                }
                return SerializeResult(id, action, true, message, null, vehicleId, record);
            }
            catch (Exception ex)
            {
                Log("Command " + action + " failed: " + ex.Message);
                return SerializeResult(id, action, false, null, ex.Message, vehicleId);
            }
        }

        private static void DispatchBackup(string kind)
        {
            bool pursuit = ActivePursuit() != null;
            if (pursuit)
            {
                RequestLspdfrBackup("Pursuit", "LocalUnit");
                return;
            }
            string method = kind == "code2" ? "callCode2Backup" : "callCode3Backup";
            if (!CallUltimateBackup(method)) RequestLspdfrBackup(kind == "code2" ? "Code2" : "Code3", "LocalUnit");
        }

        private static void DispatchK9()
        {
#if LSPDFR_PLUGIN
            if (!TrafficControl.InTrafficStop || ActivePursuit() != null)
                throw new InvalidOperationException("Le renfort K9 exige un contrôle routier actif.");
            if (!CallUltimateBackup("callK9Backup"))
                throw new InvalidOperationException("L’API K9 d’Ultimate Backup n’est pas chargée. Aucune commande de remplacement ne peut garantir une unité canine.");
#else
            throw new InvalidOperationException("Le renfort K9 exige un contrôle routier LSPDFR actif.");
#endif
        }

        private static void DispatchTactical()
        {
            if (ActivePursuit() != null) { RequestLspdfrBackup("Pursuit", "SwatTeam"); return; }
            if (!CallUltimateBackup("callCode3SwatBackup", false, true)) RequestLspdfrBackup("Code3", "SwatTeam");
        }

        private static void DispatchAir()
        {
            if (ActivePursuit() != null) { RequestLspdfrBackup("Pursuit", "AirUnit"); return; }
            if (!CallUltimateBackup("callAirSupportBackup") && !CallUltimateBackup("callAirBackup"))
                RequestLspdfrBackup("Code3", "AirUnit");
        }

        private static void DispatchPanic()
        {
            if (CallUltimateBackup("callPanicButtonBackup", false)) return;
            for (int i = 0; i < 4; i++) RequestLspdfrBackup("Code3", "LocalUnit");
            RequestLspdfrBackup("Code3", "SwatTeam");
            RequestLspdfrBackup("Code3", "Ambulance");
        }

        // Ultimate Backup exposes public API methods in the installed build. Resolve those
        // methods at runtime so this bridge does not bind to one UB binary version.
        private static bool CallUltimateBackup(string name, params object[] args)
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type type = assembly.GetType("UltimateBackup.API.Functions", false);
                if (type == null) continue;
                MethodInfo method = type.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == name && m.GetParameters().Length == args.Length);
                if (method == null) continue;
                method.Invoke(null, args);
                return true;
            }
            return false;
        }

        private static void RequestLspdfrBackup(string responseName, string unitName)
        {
            Type api = LspdfrApi();
            MethodInfo method = api == null ? null : api.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "RequestBackup" && m.GetParameters().Length == 3);
            if (method == null) throw new InvalidOperationException("LSPDFR RequestBackup API introuvable.");
            Ped player = Game.LocalPlayer.Character;
            Type[] parameterTypes = method.GetParameters().Select(p => p.ParameterType).ToArray();
            object response = Enum.Parse(parameterTypes[1], responseName, true);
            object unit = Enum.Parse(parameterTypes[2], unitName, true);
            method.Invoke(null, new object[] { player.Position, response, unit });
        }

        private static void OpenStopThePed()
        {
            if (LoadedAssembly("StopThePed"))
            {
                SendConfiguredKey(Path.Combine(gamePath ?? String.Empty, "plugins", "LSPDFR", "StopThePed.ini"), "Keys", "ContextMenuKey", "G", "ContextMenuModifierKey", "None");
                return;
            }
            throw new InvalidOperationException("Stop The Ped n’est pas chargé; son API publique ne fournit pas de commande d’ouverture du menu.");
        }

        private static void OpenCompuLite()
        {
            Ped player = Game.LocalPlayer.Character;
            Vehicle vehicle = player.CurrentVehicle;
            if (vehicle == null || !vehicle.Exists()) throw new InvalidOperationException("CompuLite exige d’être dans un véhicule.");
            if (!vehicle.IsPoliceVehicle) throw new InvalidOperationException("CompuLite exige un véhicule reconnu comme véhicule de police par GTA V.");
            if (LoadedAssembly("CompuLite"))
            {
                SendConfiguredKey(Path.Combine(gamePath ?? String.Empty, "plugins", "LSPDFR", "CompuLite.ini"), "Keys", "OpenComputerKey", "E", "OpenComputerModifierKey", "None");
                return;
            }
            throw new InvalidOperationException("CompuLite n’est pas chargé et aucune API publique d’ouverture n’est disponible.");
        }

#if !LSPDFR_PLUGIN
        private static DateTime nextDutyRequest;

        private static bool CanRequestForceDuty(Ped player)
        {
            return player != null && player.Exists() && !player.IsDead && Game.LocalPlayer.HasControl
                && !Game.IsLoading && !Game.IsPaused && Game.IsScreenFadedIn && !Game.Console.IsOpen;
        }

        private static void RequestForceDuty()
        {
            if (DateTime.UtcNow < nextDutyRequest)
                throw new InvalidOperationException("Une prise de service vient d’être demandée.");
            Ped player = Game.LocalPlayer == null ? null : Game.LocalPlayer.Character;
            if (!CanRequestForceDuty(player))
                throw new InvalidOperationException("Reprends le contrôle du personnage et ferme la console RPH.");
            string ini = Path.Combine(gamePath ?? String.Empty, "RagePluginHook.ini");
            string consoleKey = ReadIni(ini, "Variables", "ConsoleKey", "F4");
            if (!KeyInput.TapForForegroundGame(consoleKey, "None"))
                throw new InvalidOperationException("Place GTA V au premier plan pour exécuter Force Duty.");
            nextDutyRequest = DateTime.UtcNow.AddSeconds(5);
            DateTime deadline = DateTime.UtcNow.AddSeconds(1);
            while (!Game.Console.IsOpen && DateTime.UtcNow < deadline) GameFiber.Sleep(40);
            if (!Game.Console.IsOpen)
                throw new InvalidOperationException("La console RAGE Plugin Hook ne s’est pas ouverte.");
            try
            {
                SendConsoleKey("A", "LeftControl");
                SendConsoleKey("Backspace");
                foreach (char letter in "ForceDuty") SendConsoleKey(letter.ToString());
                SendConsoleKey("Enter");
            }
            finally
            {
                if (Game.Console.IsOpen) KeyInput.TapForForegroundGame(consoleKey, "None");
            }
        }

        private static void SendConsoleKey(string key, string modifier = "None")
        {
            if (!Game.Console.IsOpen || !KeyInput.TapForForegroundGame(key, modifier))
                throw new InvalidOperationException("La saisie de Force Duty a été interrompue.");
        }
#endif

        private static bool LoadedAssembly(string name)
        {
            return AppDomain.CurrentDomain.GetAssemblies().Any(a => String.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase));
        }

        private static void SendConfiguredKey(string file, string section, string keyName, string defaultKey, string modifierName, string defaultModifier)
        {
            string key = ReadIni(file, section, keyName, defaultKey);
            string modifier = ReadIni(file, section, modifierName, defaultModifier);
            if (!KeyInput.TapForForegroundGame(key, modifier))
                throw new InvalidOperationException("La touche configurée (" + modifier + " + " + key + ") n’a pas été envoyée : GTA V doit être au premier plan et les touches doivent être reconnues.");
        }

#if LSPDFR_PLUGIN
        internal static bool BeginPlayerArrestInput(Ped suspect)
        {
            Ped player = Game.LocalPlayer == null ? null : Game.LocalPlayer.Character;
            if (suspect == null || !suspect.Exists() || player == null || !player.Exists() || player.IsDead ||
                Game.LocalPlayer == null || !Game.LocalPlayer.HasControl || Game.IsLoading || Game.IsPaused ||
                !Game.IsScreenFadedIn || Game.Console.IsOpen) return false;

            GameFiber.StartNew(delegate
            {
                try
                {
                    Ped currentPlayer = Game.LocalPlayer == null ? null : Game.LocalPlayer.Character;
                    if (currentPlayer == null || !currentPlayer.Exists() || !suspect.Exists() || suspect.IsDead ||
                        currentPlayer.Position.DistanceTo(suspect.Position) > 2.4f) return;
                    if (!KeyInput.HoldForForegroundGame("E", 700))
                        Log("Player arrest input was not sent because GTA V lost foreground focus.");
                }
                catch (Exception ex) { Log("Could not start the player arrest interaction: " + ex.Message); }
            }, "LSPDFR Mobile Command Player Arrest");
            return true;
        }
#endif

        private static string ReadIni(string file, string section, string name, string fallback)
        {
            try
            {
                string current = String.Empty;
                foreach (string raw in File.ReadAllLines(file))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                    if (line.StartsWith("[") && line.EndsWith("]")) { current = line.Substring(1, line.Length - 2).Trim(); continue; }
                    int equals = line.IndexOf('=');
                    if (equals > 0 && String.Equals(current, section, StringComparison.OrdinalIgnoreCase) &&
                        String.Equals(line.Substring(0, equals).Trim(), name, StringComparison.OrdinalIgnoreCase))
                        return line.Substring(equals + 1).Trim();
                }
            }
            catch { }
            return fallback;
        }

        private static void RepairPlayerVehicle()
        {
            Vehicle vehicle = Game.LocalPlayer.Character.CurrentVehicle;
            if (vehicle == null || !vehicle.Exists()) throw new InvalidOperationException("Aucun véhicule occupé.");
            vehicle.Repair();
            PropertyInfo dirt = vehicle.GetType().GetProperty("DirtLevel");
            if (dirt != null && dirt.CanWrite) dirt.SetValue(vehicle, Convert.ChangeType(0f, dirt.PropertyType, CultureInfo.InvariantCulture), null);
        }

        private static Model ValidateVehicleModel(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length > 48 || name.Any(c => !Char.IsLetterOrDigit(c) && c != '_'))
                throw new InvalidOperationException("Spawn ID invalide.");
            Model model = new Model(name);
            if (!model.IsValid || !model.IsInCdImage || !NativeFunction.CallByName<bool>("IS_MODEL_A_VEHICLE", model.Hash))
                throw new InvalidOperationException("Aucun véhicule chargé avec ce spawn ID : " + name);
            return model;
        }

        private static void SpawnVehicle(Dictionary<string, object> payload)
        {
            string name = GetString(payload, "model");
            Model model = ValidateVehicleModel(name);
            model.Load();
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (!model.IsLoaded && DateTime.UtcNow < deadline) GameFiber.Sleep(50);
            if (!model.IsLoaded) throw new InvalidOperationException("Délai de chargement du modèle dépassé : " + name);
            Ped player = Game.LocalPlayer.Character;
            Vector3 spawn = player.GetOffsetPosition(new Vector3(0f, 8f, 0f));
            Vehicle vehicle = new Vehicle(model, spawn, player.Heading);
            if (vehicle == null || !vehicle.Exists()) throw new InvalidOperationException("GTA V n’a pas créé le véhicule.");
            MethodInfo persistent = vehicle.GetType().GetMethod("MakePersistent", Type.EmptyTypes);
            if (persistent != null) persistent.Invoke(vehicle, null);
            object rawLivery;
            if (payload.TryGetValue("livery", out rawLivery) && rawLivery != null)
            {
                int livery = Convert.ToInt32(rawLivery, CultureInfo.InvariantCulture);
                PropertyInfo property = vehicle.GetType().GetProperty("Livery");
                if (property != null && property.CanWrite) property.SetValue(vehicle, Convert.ChangeType(livery, property.PropertyType, CultureInfo.InvariantCulture), null);
                else NativeFunction.CallByName<int>("SET_VEHICLE_LIVERY", vehicle, livery);
            }
            object rawExtras;
            IEnumerable extras = payload.TryGetValue("extras", out rawExtras) ? rawExtras as IEnumerable : null;
            if (extras != null)
            {
                foreach (object rawExtra in extras)
                {
                    int extra = Convert.ToInt32(rawExtra, CultureInfo.InvariantCulture);
                    if (extra >= 0 && extra <= 20) NativeFunction.CallByName<int>("SET_VEHICLE_EXTRA", vehicle, extra, false);
                }
            }
            if (String.Equals(GetString(payload, "mode"), "driver", StringComparison.OrdinalIgnoreCase)) player.WarpIntoVehicle(vehicle, -1);
        }

        private static void EnsureVehicleSpawnCooldown()
        {
            if (vehicleSpawnCooldownMs <= 0) return;
            double remaining = (nextVehicleSpawnAtUtc - DateTime.UtcNow).TotalMilliseconds;
            if (remaining <= 0) return;
            throw new InvalidOperationException("Attends encore " + Math.Ceiling(remaining / 1000d).ToString(CultureInfo.InvariantCulture) + " s avant le prochain spawn.");
        }

        private static void SetWaypoint(Dictionary<string, object> payload)
        {
            double x = GetNumber(payload, "x");
            double y = GetNumber(payload, "y");
            NativeFunction.CallByName<int>("SET_NEW_WAYPOINT", (float)x, (float)y);
        }

        private static double GetNumber(Dictionary<string, object> values, string key)
        {
            object value;
            return values.TryGetValue(key, out value) ? Convert.ToDouble(value, CultureInfo.InvariantCulture) : 0d;
        }

        private static string GetString(IDictionary<string, object> values, string key)
        {
            object value;
            return values != null && values.TryGetValue(key, out value) && value != null ? Convert.ToString(value, CultureInfo.InvariantCulture) : String.Empty;
        }

        private static string SerializeResult(string id, string action, bool ok, string message, string error, string vehicleId,
            Dictionary<string, object> record = null)
        {
            Dictionary<string, object> result = new Dictionary<string, object>
            {
                { "id", id }, { "action", action }, { "ok", ok }, { "message", message }, { "error", error }
            };
            if (!String.IsNullOrEmpty(vehicleId)) result["vehicleId"] = vehicleId;
            if (record != null) result["record"] = record;
            return new JavaScriptSerializer().Serialize(result);
        }

        internal static void Log(string message)
        {
            try
            {
                string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppFolder, "data", "logs");
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, "bridge.log"), DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) + " " + message + Environment.NewLine);
            }
            catch { }
        }

        private static class KeyInput
        {
            private const uint KeyUp = 0x0002;
            [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
            [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
            [DllImport("user32.dll")] private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);

            public static bool TapForForegroundGame(string key, string modifier)
            {
                IntPtr gameWindow = Process.GetCurrentProcess().MainWindowHandle;
                uint foregroundPid;
                GetWindowThreadProcessId(GetForegroundWindow(), out foregroundPid);
                if (gameWindow == IntPtr.Zero || foregroundPid != (uint)Process.GetCurrentProcess().Id) return false;
                byte keyCode;
                if (!TryVirtualKey(key, out keyCode)) return false;
                byte modifierCode = 0;
                bool hasModifier = !String.IsNullOrWhiteSpace(modifier) && !String.Equals(modifier, "None", StringComparison.OrdinalIgnoreCase);
                if (hasModifier && !TryVirtualKey(modifier, out modifierCode)) return false;
                if (hasModifier) keybd_event(modifierCode, 0, 0, UIntPtr.Zero);
                GameFiber.Sleep(35);
                keybd_event(keyCode, 0, 0, UIntPtr.Zero);
                GameFiber.Sleep(45);
                keybd_event(keyCode, 0, KeyUp, UIntPtr.Zero);
                if (hasModifier) keybd_event(modifierCode, 0, KeyUp, UIntPtr.Zero);
                GameFiber.Sleep(50);
                return true;
            }

            public static bool HoldForForegroundGame(string key, int durationMs)
            {
                IntPtr gameWindow = Process.GetCurrentProcess().MainWindowHandle;
                uint foregroundPid;
                GetWindowThreadProcessId(GetForegroundWindow(), out foregroundPid);
                if (gameWindow == IntPtr.Zero || foregroundPid != (uint)Process.GetCurrentProcess().Id) return false;
                byte keyCode;
                if (!TryVirtualKey(key, out keyCode)) return false;
                keybd_event(keyCode, 0, 0, UIntPtr.Zero);
                try { GameFiber.Sleep(Math.Max(100, Math.Min(durationMs, 1200))); }
                finally { keybd_event(keyCode, 0, KeyUp, UIntPtr.Zero); }
                return true;
            }

            private static bool TryVirtualKey(string name, out byte code)
            {
                string key = (name ?? String.Empty).Trim();
                if (key.Length == 1)
                {
                    char c = Char.ToUpperInvariant(key[0]);
                    if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) { code = (byte)c; return true; }
                }
                Dictionary<string, byte> map = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase)
                {
                    { "Escape", 0x1B }, { "Enter", 0x0D }, { "Return", 0x0D }, { "Tab", 0x09 },
                    { "Space", 0x20 }, { "Back", 0x08 }, { "Backspace", 0x08 },
                    { "LeftControl", 0xA2 }, { "LControl", 0xA2 }, { "LCtrl", 0xA2 }, { "RightControl", 0xA3 }, { "RControl", 0xA3 },
                    { "LeftShift", 0xA0 }, { "LShift", 0xA0 }, { "RightShift", 0xA1 }, { "RShift", 0xA1 },
                    { "LeftAlt", 0xA4 }, { "LAlt", 0xA4 }, { "RightAlt", 0xA5 }, { "RAlt", 0xA5 },
                    { "Up", 0x26 }, { "Down", 0x28 }, { "Left", 0x25 }, { "Right", 0x27 }
                };
                for (int i = 0; i <= 9; i++) map["NumPad" + i] = (byte)(0x60 + i);
                for (int i = 1; i <= 12; i++) map["F" + i] = (byte)(0x70 + i - 1);
                return map.TryGetValue(key, out code);
            }
        }
    }

#if !LSPDFR_PLUGIN
    public static class EntryPoint
    {
        public static void Main()
        {
            Bridge.Start();
            while (!Bridge.IsStopping) GameFiber.Sleep(250);
        }

        public static void OnUnload(bool isTerminating)
        {
            Bridge.Stop();
        }
    }
#endif
}
