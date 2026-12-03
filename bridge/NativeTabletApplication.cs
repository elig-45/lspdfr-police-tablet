using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Xml;

namespace LSPDFRMobileCommandBridge
{
    // HTTP routes shared by the tablet UI. This class never calls GTA APIs; it only
    // reads local files, validates requests and hands commands to the game bridge.
    internal sealed class NativeTabletApplication
    {
        private const int MaxJsonBytes = 1024 * 1024;
        private const int MaxCaptureBytes = 6 * 1024 * 1024;
        private const string Csp = "default-src 'self'; img-src 'self' data: blob:; media-src 'self' data:; style-src 'self' 'unsafe-inline'; script-src 'self'; connect-src 'self' ws:; object-src 'none'; base-uri 'self'; frame-ancestors 'none'";
        private static readonly HashSet<string> ValidActions = new HashSet<string>(StringComparer.Ordinal)
        {
            "dispatch.code2", "dispatch.code3", "dispatch.k9", "dispatch.swat", "dispatch.air",
            "dispatch.panic", "dispatch.openStopThePed", "dispatch.openCompuLite",
            "dispatch.state", "dispatch.ambulance", "dispatch.fire", "dispatch.spikes", "dispatch.roadblock",
            "vehicle.repair", "vehicle.spawn", "map.waypoint", "callout.start", "duty.start",
            "control.inspect", "control.plate", "control.cuff", "control.dismiss", "control.exit", "control.release",
            "control.alcohol", "control.drugs"
        };

        private readonly NativeBridgeCoordinator bridge;
        private readonly NativeVehicleCatalog catalog;
        private readonly string dataRoot;
        private readonly string gameRoot;
        private readonly string contentRoot;
        private readonly string webRoot;
        private readonly string tileRoot;
        private readonly string mapFile;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
        private readonly NativeGameMapBuilder mapBuilder;

        internal NativeTabletApplication(NativeBridgeCoordinator coordinator, string gamePath, string localDataRoot, string contentDirectory)
        {
            bridge = coordinator;
            gameRoot = Path.GetFullPath(gamePath);
            dataRoot = Path.GetFullPath(localDataRoot);
            contentRoot = Path.GetFullPath(contentDirectory);
            webRoot = Path.Combine(contentRoot, "web");
            tileRoot = Path.Combine(dataRoot, "map-tiles");
            mapFile = Path.Combine(dataRoot, "map", "map.json");
            catalog = new NativeVehicleCatalog(gameRoot, dataRoot, contentRoot, coordinator.Log, delegate
            {
                coordinator.Broadcast("catalog", new Dictionary<string, object> { { "mediaUpdated", true } });
            });
            mapBuilder = new NativeGameMapBuilder(gameRoot, dataRoot, contentRoot, coordinator.Log, coordinator.NotifyMapUpdated);
            foreach (string directory in new[] { dataRoot, Path.Combine(dataRoot, "captures"), Path.Combine(dataRoot, "portraits", "person"), Path.Combine(dataRoot, "logs"), Path.GetDirectoryName(mapFile) })
                Directory.CreateDirectory(directory);
        }

        internal void Start() { mapBuilder.Start(); }
        internal void Dispose() { mapBuilder.Dispose(); }

        internal TabletHttpResponse Handle(TabletHttpRequest request)
        {
            if (request == null) return Json(400, new Dictionary<string, object> { { "error", "invalid HTTP request" } });
            string method = request.Method ?? "GET";
            string path = request.Path ?? "/";
            if (method == "GET" && path == "/api/ping")
                return Json(200, new Dictionary<string, object> { { "service", "online" }, { "gameConnected", bridge.ActiveGame() != null } });

            if (path.StartsWith("/api/", StringComparison.Ordinal)) return HandleApi(request);
            if (method != "GET" && method != "HEAD") return Json(405, new Dictionary<string, object> { { "error", "method not allowed" } });
            if (path.StartsWith("/tiles/", StringComparison.Ordinal)) return ServeTile(path.Substring(7));
            if (path.StartsWith("/captures/", StringComparison.Ordinal)) return ServeNestedImage(path.Substring(10), "captures");
            if (path.StartsWith("/previews/", StringComparison.Ordinal)) return ServeNestedImage(path.Substring(10), "previews");
            if (path.StartsWith("/portraits/", StringComparison.Ordinal)) return ServeNestedImage(path.Substring(11), "portraits");
            if (path.StartsWith("/emblems/", StringComparison.Ordinal)) return ServeSimpleImage(path.Substring(9), "emblems", Path.Combine(dataRoot, "emblems"));
            if (path.StartsWith("/garage-photos/", StringComparison.Ordinal)) return ServeGarageImage(path.Substring(15), "garage-photos");
            if (path.StartsWith("/garage-emblems/", StringComparison.Ordinal)) return ServeGarageEmblem(path.Substring(16));
            return ServeWeb(path);
        }

        private TabletHttpResponse HandleApi(TabletHttpRequest request)
        {
            string path = request.Path;
            if (request.Method == "GET")
            {
                if (path == "/api/status") return Json(200, bridge.StatusSnapshot());
                if (path == "/api/map/stations") return Json(200, ReadStations(gameRoot));
                if (path == "/api/callouts") return Json(200, bridge.CalloutResponse());
                if (path == "/api/catalog") return Json(200, catalog.Get());
                return Json(404, Error("unknown API route"));
            }
            if (request.Method != "POST") return Json(405, Error("method not allowed"));
            if (path == "/api/catalog/refresh") return RefreshCatalog();
            if (path == "/api/catalog/media-review") return ReviewMedia(request);
            if (path == "/api/catalog/photo") return ImportPhoto(request);
            if (path == "/api/commands") return SubmitCommand(request);
            return Json(404, Error("unknown API route"));
        }

        private TabletHttpResponse RefreshCatalog()
        {
            Dictionary<string, object> refreshed;
            try { refreshed = catalog.Refresh(); }
            catch (InvalidOperationException ex)
            {
                if (ex.Message.IndexOf("OpenIV", StringComparison.OrdinalIgnoreCase) >= 0)
                    return Json(409, new Dictionary<string, object> { { "error", ex.Message }, { "code", "OPENIV_EDIT_MODE" } });
                bridge.Log("DLC catalog scan failed: " + ex.Message);
                refreshed = catalog.Get();
                AppendWarning(refreshed, ex.Message);
            }
            catch (Exception ex)
            {
                bridge.Log("DLC catalog scan failed: " + ex.Message);
                refreshed = catalog.Get();
                AppendWarning(refreshed, ex.Message);
            }
            bridge.Broadcast("catalog", new Dictionary<string, object>
            {
                { "updatedAt", GetValue(refreshed, "updatedAt") },
                { "agencies", AsRows(GetValue(refreshed, "agencies")).Count },
                { "vehicles", AsRows(GetValue(refreshed, "vehicles")).Count }
            });
            return Json(200, refreshed);
        }

        private TabletHttpResponse ReviewMedia(TabletHttpRequest request)
        {
            Dictionary<string, object> body = ReadJsonBody(request, 4096);
            if (body == null) return Json(400, Error("Révision illisible."));
            string kind = StringValue(body, "kind"), id = StringValue(body, "id"), decision = StringValue(body, "decision");
            if ((kind != "agency" && kind != "vehicle") || (decision != "approved" && decision != "rejected"))
                return Json(400, Error("Révision invalide."));
            Dictionary<string, object> current = catalog.Get();
            List<Dictionary<string, object>> rows = AsRows(GetValue(current, kind == "agency" ? "agencies" : "vehicles"));
            Dictionary<string, object> entry = rows.FirstOrDefault(row => StringValue(row, "id") == id);
            Dictionary<string, object> visual = entry == null ? null : GetValue(entry, "visual") as Dictionary<string, object>;
            if (visual == null || !(new[] { "candidate", "approved" }).Contains(StringValue(visual, "state")) || String.IsNullOrEmpty(StringValue(visual, "image")))
                return Json(404, Error("Aucun visuel à valider."));
            if (new[] { "Image importée", "Écusson fourni", "Texture LSPDFR locale" }.Contains(StringValue(visual, "credit")))
                return Json(409, Error("Ce visuel est déjà validé."));
            catalog.SaveDecision(kind + ":" + id, decision);
            bridge.Broadcast("catalog", new Dictionary<string, object> { { "mediaUpdated", true } });
            return Json(200, new Dictionary<string, object> { { "saved", true } });
        }

        private TabletHttpResponse ImportPhoto(TabletHttpRequest request)
        {
            Dictionary<string, string> query = ParseQuery(request.Target);
            string agency = SafeSegment(Query(query, "agency")), model = SafeSegment(Query(query, "model"));
            string contentType = request.Header("Content-Type").Split(';')[0].Trim().ToLowerInvariant();
            if (agency == null || model == null || !(new[] { "image/jpeg", "image/png", "image/webp" }).Contains(contentType))
                return Json(415, Error("photo must be JPEG, PNG or WebP"));
            if (request.Body == null || request.Body.Length == 0) return Json(400, Error("empty image"));
            if (request.Body.Length > MaxCaptureBytes) return Json(413, Error("request body too large"));
            Dictionary<string, object> current = catalog.Get();
            bool valid = AsRows(GetValue(current, "vehicles")).Any(vehicle =>
                (SafeSegment(StringValue(vehicle, "agencyId")) ?? "unassigned") == agency &&
                String.Equals(StringValue(vehicle, "spawnId"), model, StringComparison.OrdinalIgnoreCase));
            if (!valid) return Json(404, Error("Agence ou véhicule absent du catalogue."));
            try
            {
                string targetDirectory = Path.Combine(dataRoot, "captures", agency);
                Directory.CreateDirectory(targetDirectory);
                string target = Path.Combine(targetDirectory, model + (contentType == "image/png" ? ".png" : contentType == "image/webp" ? ".webp" : ".jpg"));
                byte[] saved = contentType == "image/webp" ? ValidateWebp(request.Body) : ResizeImage(request.Body, contentType);
                AtomicWrite(target, saved);
                bridge.Broadcast("catalog", new Dictionary<string, object> { { "mediaUpdated", true } });
                return Json(201, new Dictionary<string, object> { { "saved", true } });
            }
            catch (Exception ex)
            {
                bridge.Log("Photo import failed: " + ex.Message);
                return Json(400, Error("image could not be decoded"));
            }
        }

        private TabletHttpResponse SubmitCommand(TabletHttpRequest request)
        {
            Dictionary<string, object> body = ReadJsonBody(request, 16 * 1024);
            if (body == null) return Json(400, Error("invalid request"));
            string action = StringValue(body, "action");
            if (!ValidActions.Contains(action)) return Json(400, Error("unknown action"));
            Dictionary<string, object> game = bridge.ActiveGame();
            if (game == null) return Json(503, Error("game bridge not connected"));
            Dictionary<string, object> payload = GetValue(body, "payload") as Dictionary<string, object> ?? new Dictionary<string, object>();

            if (action == "duty.start" && !bridge.ForceDutyReady())
                return Json(409, Error("Force Duty indisponible dans cet état du jeu."));
            if (action.StartsWith("dispatch.", StringComparison.Ordinal) &&
                (StringValue(game, "lspdfrApiAvailable") != "True" || bridge.ActiveSource != "lspdfr"))
                return Json(503, Error("Dispatch attend la prise de service LSPDFR."));
            if (action == "dispatch.k9" && !IsTrue(GetValue(game, "trafficStopActive")))
                return Json(409, Error("Le renfort K9 exige un contrôle routier actif."));
            if (action.StartsWith("control.", StringComparison.Ordinal))
            {
                if (bridge.ActiveSource != "lspdfr" || !IsTrue(GetValue(game, "onDuty")) || !IsTrue(GetValue(game, "trafficControl")))
                    return Json(503, Error("Contrôles directs indisponibles. Prends ton service dans LSPDFR."));
                if (action != "control.inspect")
                {
                    string subjectId = StringValue(payload, "subjectId").Trim();
                    if (!Regex.IsMatch(subjectId, "^[0-9]{1,10}$"))
                    {
                        Dictionary<string, object> liveTarget = GetValue(game, "controlTarget") as Dictionary<string, object>;
                        subjectId = StringValue(liveTarget, "subjectId").Trim();
                        if (Regex.IsMatch(subjectId, "^[0-9]{1,10}$")) payload["subjectId"] = subjectId;
                        else payload.Remove("subjectId");
                    }
                }
            }
            if (action == "callout.start")
            {
                Dictionary<string, object> calloutResponse = bridge.CalloutResponse() as Dictionary<string, object>;
                if (bridge.ActiveSource != "lspdfr" || !IsTrue(GetValue(game, "onDuty")) || GetValue(calloutResponse, "revision") == null)
                    return Json(503, Error("Catalogue d’interventions indisponible. Prends ton service dans LSPDFR."));
                Dictionary<string, object> callout = GetValue(game, "callout") as Dictionary<string, object>;
                Dictionary<string, object> pursuit = GetValue(game, "pursuit") as Dictionary<string, object>;
                if (IsTrue(GetValue(callout, "active")) || IsTrue(GetValue(pursuit, "active")))
                    return Json(409, Error("Une intervention ou une poursuite est déjà en cours."));
                string name = StringValue(payload, "name");
                if (!bridge.CalloutSnapshot().Any(row => StringValue(row, "name") == name))
                    return Json(404, Error("Intervention non enregistrée dans LSPDFR."));
            }
            if (action == "vehicle.spawn")
            {
                string model = StringValue(payload, "model");
                if (!Regex.IsMatch(model, "^[a-zA-Z0-9_]{1,48}$")) return Json(400, Error("invalid spawn ID"));
                List<Dictionary<string, object>> candidates = AsRows(GetValue(catalog.Get(), "vehicles"))
                    .Where(item => String.Equals(StringValue(item, "spawnId"), model, StringComparison.OrdinalIgnoreCase)).ToList();
                string vehicleId = StringValue(payload, "vehicleId");
                Dictionary<string, object> vehicle = candidates.FirstOrDefault(item => StringValue(item, "id") == vehicleId || ToStringList(GetValue(item, "previousIds")).Contains(vehicleId)) ?? candidates.FirstOrDefault();
                if (vehicle == null && !IsTrue(GetValue(payload, "manual"))) return Json(404, Error("vehicle is not indexed in the local catalog"));
                if (vehicle == null && !IsTrue(GetValue(game, "manualVehicleSpawn"))) return Json(409, Error("Le spawn direct par ID exige le pont GTA à jour."));
                if (vehicle != null && GetValue(vehicle, "spawnable") is bool && !(bool)GetValue(vehicle, "spawnable")) return Json(409, Error("DLC installé mais absent de dlclist.xml"));
                object livery = GetValue(payload, "livery");
                if (HasKey(payload, "livery") && (vehicle == null || !ToIntList(GetValue(vehicle, "liveries")).Contains(ToInt(livery, Int32.MinValue))))
                    return Json(400, Error("livery is not verified for this vehicle"));
                object extras = GetValue(payload, "extras");
                if (HasKey(payload, "extras"))
                {
                    IEnumerable values = extras as IEnumerable;
                    List<int> allowed = vehicle == null ? new List<int>() : ToIntList(GetValue(vehicle, "extras"));
                    if (values == null || extras is string || values.Cast<object>().Any(value => !allowed.Contains(ToInt(value, Int32.MinValue))))
                        return Json(400, Error("extras are not verified for this vehicle"));
                }
                string mode = StringValue(payload, "mode");
                if (HasKey(payload, "mode") && mode != "front" && mode != "driver") return Json(400, Error("invalid spawn mode"));
            }
            if (action == "map.waypoint")
            {
                double x, y;
                if (!TryDouble(GetValue(payload, "x"), out x) || !TryDouble(GetValue(payload, "y"), out y) || Math.Abs(x) > 10000 || Math.Abs(y) > 10000)
                    return Json(400, Error("invalid map coordinate"));
            }

            if ((action == "duty.start" || action == "callout.start") && bridge.HasQueuedAction(action))
                return Json(409, Error(action == "duty.start" ? "Une prise de service est déjà demandée." : "Une intervention ou une poursuite est déjà en cours."));
            Dictionary<string, object> command = new Dictionary<string, object>
            {
                { "id", Guid.NewGuid().ToString("D") }, { "action", action }, { "payload", action == "duty.start" ? new Dictionary<string, object>() : payload },
                { "requestedAt", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) }
            };
            if (action == "duty.start") command["gameSession"] = StringValue(game, "gameSession");
            int spawnRetryMs;
            if (!bridge.TryEnqueue(command, action == "duty.start" || action == "callout.start", action == "map.waypoint", out spawnRetryMs))
            {
                if (spawnRetryMs > 0)
                    return Json(429, new Dictionary<string, object>
                    {
                        { "error", "Attends encore " + Math.Ceiling(spawnRetryMs / 1000d).ToString(CultureInfo.InvariantCulture) + " s avant le prochain spawn." },
                        { "retryAfterMs", spawnRetryMs }
                    });
                return Json(409, Error(action == "duty.start" ? "Une prise de service est déjà demandée." : "Une intervention ou une poursuite est déjà en cours."));
            }
            return Json(202, new Dictionary<string, object> { { "queued", true }, { "id", command["id"] } });
        }

        internal static Dictionary<string, object> ReadMapMetadata(string dataRoot)
        {
            string mapFile = Path.Combine(dataRoot, "map", "map.json");
            string tileRoot = Path.Combine(dataRoot, "map-tiles");
            Dictionary<string, object> metadata;
            try { metadata = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(mapFile, Encoding.UTF8)); }
            catch
            {
                return new Dictionary<string, object> { { "available", false }, { "message", "Carte locale absente. Le plugin la prépare depuis les textures du jeu lorsque les outils requis sont disponibles." } };
            }
            if (metadata == null) metadata = new Dictionary<string, object>();
            List<string> styles = ToStringList(GetValue(metadata, "styles"));
            metadata["available"] = !String.IsNullOrEmpty(StringValue(metadata, "source")) && styles.Any(style =>
            {
                string safe = SafeSegment(style);
                return safe != null && Directory.Exists(Path.Combine(tileRoot, safe));
            });
            return metadata;
        }

        private List<Dictionary<string, object>> ReadStations(string root)
        {
            string data = Path.Combine(root, "lspdfr", "data");
            List<string> files = new List<string> { Path.Combine(data, "stations.xml") };
            string custom = Path.Combine(data, "custom");
            if (Directory.Exists(custom))
                files.AddRange(Directory.GetFiles(custom).Where(file => Regex.IsMatch(Path.GetFileName(file), "^stations(?:[_-].+)?\\.xml$", RegexOptions.IgnoreCase)).OrderBy(file => file, StringComparer.OrdinalIgnoreCase));
            Dictionary<string, Dictionary<string, object>> stations = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                if (!File.Exists(file)) continue;
                try
                {
                    XmlDocument xml = LoadXml(file);
                    foreach (XmlNode node in xml.SelectNodes("//Station"))
                    {
                        string id = ChildText(node, "ScriptName").ToLowerInvariant();
                        string name = ChildText(node, "Name");
                        string[] parts = ChildText(node, "Position").Split(',').Select(part => part.Trim().TrimEnd('f', 'F')).ToArray();
                        if (String.IsNullOrEmpty(id) || String.IsNullOrEmpty(name) || parts.Length != 3) continue;
                        double x, y, z;
                        if (!Double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x) ||
                            !Double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y) ||
                            !Double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out z)) continue;
                        string agency = ChildText(node, "Agency");
                        bool fire = Regex.IsMatch(name, "fire station", RegexOptions.IgnoreCase) || Regex.IsMatch(agency, "^(ls(fd|cofd)|bcfd|saf)(?:_|$)", RegexOptions.IgnoreCase);
                        stations[id] = new Dictionary<string, object> { { "id", id }, { "name", name }, { "agency", agency }, { "x", x }, { "y", y }, { "kind", fire ? "fire" : "station" } };
                    }
                }
                catch { }
            }
            return stations.Values.ToList();
        }

        private TabletHttpResponse ServeTile(string relative)
        {
            string[] parts = relative.Split('/');
            if (parts.Length != 4) return Json(400, Error("invalid tile address"));
            string style = SafeSegment(Decode(parts[0]));
            int z, x, y;
            string filename = Decode(parts[3]);
            Match match = Regex.Match(filename, "^(\\d+)\\.(?:webp|png|jpe?g)$", RegexOptions.IgnoreCase);
            if (!Int32.TryParse(parts[1], out z) || !Int32.TryParse(parts[2], out x) || !match.Success || !Int32.TryParse(match.Groups[1].Value, out y))
                return Json(400, Error("invalid tile address"));
            Dictionary<string, object> metadata = ReadMapMetadata(dataRoot);
            List<string> styles = ToStringList(GetValue(metadata, "styles"));
            int maxZoom = GetValue(metadata, "maxZoom") == null ? 9 : ToInt(GetValue(metadata, "maxZoom"), 9);
            int matrixScale = Math.Max(1, ToInt(GetValue(metadata, "tileMatrixScale"), 1));
            string requestedExtension = Path.GetExtension(filename).TrimStart('.').ToLowerInvariant();
            string expectedExtension = StringValue(metadata, "tileScheme") == "gtadb" ? "jpg" : StringValue(metadata, "tileExtension").ToLowerInvariant();
            if (String.IsNullOrEmpty(expectedExtension)) expectedExtension = "webp";
            Dictionary<string, object> bounds = GetValue(metadata, "bounds") as Dictionary<string, object>;
            double minX = ToDouble(GetValue(bounds, "minX"), 0), maxX = ToDouble(GetValue(bounds, "maxX"), 0);
            double minY = ToDouble(GetValue(bounds, "minY"), 0), maxY = ToDouble(GetValue(bounds, "maxY"), 0);
            double ratio = maxX > minX && maxY > minY ? (maxY - minY) / (maxX - minX) : 1;
            long countX = z >= 0 && z < 30 ? (long)matrixScale * (1L << z) : 0;
            long countY = (long)Math.Ceiling(ratio * countX);
            if (style == null || !styles.Contains(style) || requestedExtension != expectedExtension || z < 0 || z > maxZoom || x < 0 || y < 0 || x >= countX || y >= countY)
                return Json(400, Error("invalid tile address"));
            string file;
            if (StringValue(metadata, "tileScheme") == "gtadb") file = Path.Combine(tileRoot, style, z.ToString(CultureInfo.InvariantCulture), z + "," + y + "," + x + ".jpg");
            else file = Path.Combine(tileRoot, style, z.ToString(CultureInfo.InvariantCulture), x + "-" + y + "." + expectedExtension);
            return FileResponse(file, "private, max-age=86400, immutable");
        }

        private TabletHttpResponse ServeNestedImage(string relative, string folder)
        {
            string[] parts = relative.Split('/');
            if (parts.Length != 2) return Json(400, Error("invalid image path"));
            string agency = SafeSegment(Decode(parts[0]));
            string file = SafeFileName(Decode(parts[1]));
            if (agency == null || file == null) return Json(400, Error("invalid image path"));
            return FileResponse(Path.Combine(dataRoot, folder, agency, file), "private, no-cache");
        }

        private TabletHttpResponse ServeSimpleImage(string relative, string folder, string root)
        {
            if (folder == "emblems")
            {
                string id = SafeSegment(Path.GetFileNameWithoutExtension(Decode(relative)));
                string ext = Path.GetExtension(Decode(relative)).ToLowerInvariant();
                if (id == null || ext != ".webp") return Json(400, Error("invalid emblem path"));
                return FileResponse(Path.Combine(root, id + ".webp"), "private, max-age=3600");
            }
            return Json(404, Error("not found"));
        }

        private TabletHttpResponse ServeGarageImage(string relative, string folder)
        {
            string file = SafeFileName(Decode(relative));
            if (file == null) return Json(400, Error("invalid garage image"));
            return FileResponse(Path.Combine(dataRoot, folder, file), "private, no-cache");
        }

        private TabletHttpResponse ServeGarageEmblem(string relative)
        {
            string file = SafeFileName(Decode(relative));
            if (file == null || Path.GetExtension(file).ToLowerInvariant() != ".webp") return Json(400, Error("invalid emblem path"));
            string bundled = Path.Combine(contentRoot, "data", "garage-emblems", file);
            if (!File.Exists(bundled)) bundled = Path.Combine(dataRoot, "garage-emblems", file);
            return FileResponse(bundled, "private, no-cache");
        }

        private TabletHttpResponse ServeWeb(string path)
        {
            string decoded = Decode(path);
            if (decoded == "/") decoded = "/index.html";
            string root = Path.GetFullPath(webRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string file;
            try { file = Path.GetFullPath(Path.Combine(webRoot, decoded.TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar))); }
            catch { return Json(403, Error("path rejected")); }
            if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return Json(403, Error("path rejected"));
            TabletHttpResponse response = FileResponse(file, "no-store");
            if (Path.GetExtension(file).Equals(".html", StringComparison.OrdinalIgnoreCase)) response.AddContentSecurityPolicy = true;
            return response;
        }

        private TabletHttpResponse FileResponse(string file, string cache)
        {
            if (String.IsNullOrEmpty(file) || !File.Exists(file)) return new TabletHttpResponse { Status = 404, ContentType = "text/plain; charset=utf-8", Body = Encoding.UTF8.GetBytes("Not found") };
            return TabletHttpResponse.File(file, ContentType(file), cache, false);
        }

        private TabletHttpResponse Json(int status, object value)
        {
            return new TabletHttpResponse { Status = status, Body = Encoding.UTF8.GetBytes(json.Serialize(value ?? new Dictionary<string, object>())) };
        }

        private static Dictionary<string, object> Error(string message) { return new Dictionary<string, object> { { "error", message } }; }

        private Dictionary<string, object> ReadJsonBody(TabletHttpRequest request, int limit)
        {
            if (request.Body == null || request.Body.Length == 0 || request.Body.Length > limit || request.Body.Length > MaxJsonBytes) return null;
            try { return json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(request.Body)); }
            catch { return null; }
        }

        private static void AppendWarning(Dictionary<string, object> catalog, string warning)
        {
            List<string> warnings = ToStringList(GetValue(catalog, "dlcWarnings"));
            warnings.Add(warning);
            catalog["dlcWarnings"] = warnings;
        }

        private static Dictionary<string, string> ParseQuery(string target)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int q = (target ?? String.Empty).IndexOf('?');
            if (q < 0) return result;
            foreach (string part in target.Substring(q + 1).Split('&'))
            {
                string[] pair = part.Split(new[] { '=' }, 2);
                try { result[Uri.UnescapeDataString(pair[0].Replace('+', ' '))] = pair.Length > 1 ? Uri.UnescapeDataString(pair[1].Replace('+', ' ')) : String.Empty; }
                catch { }
            }
            return result;
        }

        private static string Query(Dictionary<string, string> query, string key) { string value; return query.TryGetValue(key, out value) ? value : null; }
        private static string Decode(string value) { try { return Uri.UnescapeDataString(value ?? String.Empty); } catch { return String.Empty; } }
        private static string SafeSegment(string value) { return !String.IsNullOrEmpty(value) && Regex.IsMatch(value, "^[a-zA-Z0-9_-]{1,64}$") ? value.ToLowerInvariant() : null; }
        private static string SafeFileName(string value) { return !String.IsNullOrEmpty(value) && Regex.IsMatch(value, "^[a-zA-Z0-9_-]{1,64}\\.(?:webp|png|jpe?g)$", RegexOptions.IgnoreCase) ? value : null; }
        private static string ContentType(string file)
        {
            switch (Path.GetExtension(file).ToLowerInvariant())
            {
                case ".html": return "text/html; charset=utf-8"; case ".css": return "text/css; charset=utf-8";
                case ".js": return "application/javascript; charset=utf-8"; case ".svg": return "image/svg+xml";
                case ".png": return "image/png"; case ".jpg": case ".jpeg": return "image/jpeg";
                case ".webp": return "image/webp"; case ".ico": return "image/x-icon"; case ".json": return "application/json; charset=utf-8";
                case ".woff": return "font/woff"; case ".woff2": return "font/woff2"; default: return "application/octet-stream";
            }
        }

        private static byte[] ValidateWebp(byte[] data)
        {
            if (data.Length < 12 || Encoding.ASCII.GetString(data, 0, 4) != "RIFF" || Encoding.ASCII.GetString(data, 8, 4) != "WEBP")
                throw new InvalidDataException("Invalid WebP signature.");
            uint declaredLength = BitConverter.ToUInt32(data, 4);
            if (declaredLength > data.Length - 8) throw new InvalidDataException("Truncated WebP image.");
            return data;
        }

        private static byte[] ResizeImage(byte[] data, string contentType)
        {
            using (MemoryStream input = new MemoryStream(data))
            using (Image image = Image.FromStream(input, true, true))
            {
                if ((long)image.Width * image.Height > 45000000L) throw new InvalidDataException("Image exceeds the decode size limit.");
                RotateExif(image);
                double scale = Math.Min(1.0, Math.Min(1400.0 / image.Width, 900.0 / image.Height));
                int width = Math.Max(1, (int)Math.Round(image.Width * scale));
                int height = Math.Max(1, (int)Math.Round(image.Height * scale));
                using (Bitmap output = new Bitmap(width, height, PixelFormat.Format32bppArgb))
                using (Graphics graphics = Graphics.FromImage(output))
                using (MemoryStream result = new MemoryStream())
                {
                    graphics.Clear(contentType == "image/png" ? Color.Transparent : Color.Black);
                    graphics.CompositingQuality = CompositingQuality.HighQuality;
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.SmoothingMode = SmoothingMode.HighQuality;
                    graphics.DrawImage(image, 0, 0, width, height);
                    if (contentType == "image/png") output.Save(result, ImageFormat.Png);
                    else
                    {
                        ImageCodecInfo encoder = ImageCodecInfo.GetImageEncoders().First(item => item.MimeType == "image/jpeg");
                        using (EncoderParameters parameters = new EncoderParameters(1))
                        {
                            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 84L);
                            output.Save(result, encoder, parameters);
                        }
                    }
                    return result.ToArray();
                }
            }
        }

        private static void RotateExif(Image image)
        {
            const int orientation = 0x0112;
            if (!image.PropertyIdList.Contains(orientation)) return;
            try
            {
                int value = BitConverter.ToUInt16(image.GetPropertyItem(orientation).Value, 0);
                switch (value)
                {
                    case 2: image.RotateFlip(RotateFlipType.RotateNoneFlipX); break;
                    case 3: image.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
                    case 4: image.RotateFlip(RotateFlipType.Rotate180FlipX); break;
                    case 5: image.RotateFlip(RotateFlipType.Rotate90FlipX); break;
                    case 6: image.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
                    case 7: image.RotateFlip(RotateFlipType.Rotate270FlipX); break;
                    case 8: image.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
                }
                image.RemovePropertyItem(orientation);
            }
            catch { }
        }

        private static void AtomicWrite(string file, byte[] bytes)
        {
            string temp = file + ".tmp";
            File.WriteAllBytes(temp, bytes);
            if (File.Exists(file)) File.Replace(temp, file, null); else File.Move(temp, file);
        }

        private static XmlDocument LoadXml(string file)
        {
            XmlReaderSettings settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true };
            XmlDocument document = new XmlDocument { XmlResolver = null };
            using (XmlReader reader = XmlReader.Create(file, settings)) document.Load(reader);
            return document;
        }

        private static string ChildText(XmlNode node, string name)
        {
            XmlNode child = node == null ? null : node.SelectSingleNode("./" + name);
            return child == null ? String.Empty : (child.InnerText ?? String.Empty).Trim();
        }

        private static object GetValue(IDictionary<string, object> dictionary, string key)
        {
            object value;
            return dictionary != null && dictionary.TryGetValue(key, out value) ? value : null;
        }

        private static bool HasKey(IDictionary<string, object> dictionary, string key) { return dictionary != null && dictionary.ContainsKey(key); }

        private static string StringValue(IDictionary<string, object> dictionary, string key)
        {
            object value = GetValue(dictionary, key);
            return value == null ? String.Empty : Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private static List<Dictionary<string, object>> AsRows(object value)
        {
            List<Dictionary<string, object>> result = new List<Dictionary<string, object>>();
            IEnumerable rows = value as IEnumerable;
            if (rows != null && !(value is string)) foreach (object row in rows) { Dictionary<string, object> item = row as Dictionary<string, object>; if (item != null) result.Add(item); }
            return result;
        }

        private static List<string> ToStringList(object value)
        {
            List<string> result = new List<string>();
            IEnumerable rows = value as IEnumerable;
            if (rows != null && !(value is string)) foreach (object row in rows) result.Add(Convert.ToString(row, CultureInfo.InvariantCulture));
            else if (value is string) result.Add((string)value);
            return result;
        }

        private static List<int> ToIntList(object value)
        {
            List<int> result = new List<int>();
            IEnumerable rows = value as IEnumerable;
            if (rows != null && !(value is string)) foreach (object row in rows) { int parsed; if (Int32.TryParse(Convert.ToString(row, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)) result.Add(parsed); }
            return result;
        }

        private static bool IsTrue(object value) { return value is bool && (bool)value; }
        private static int ToInt(object value, int fallback)
        {
            if (value == null) return 0;
            if (value is bool) return (bool)value ? 1 : 0;
            string text = Convert.ToString(value, CultureInfo.InvariantCulture);
            if (String.IsNullOrWhiteSpace(text)) return 0;
            double number;
            if (Double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number) &&
                !Double.IsNaN(number) && !Double.IsInfinity(number) && number == Math.Truncate(number) && number >= Int32.MinValue && number <= Int32.MaxValue)
                return (int)number;
            return fallback;
        }
        private static double ToDouble(object value, double fallback) { double parsed; return Double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) ? parsed : fallback; }
        private static bool TryDouble(object value, out double result)
        {
            result = 0;
            bool numeric = value is byte || value is sbyte || value is short || value is ushort || value is int || value is uint ||
                value is long || value is ulong || value is float || value is double || value is decimal;
            return numeric && Double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out result) &&
                !Double.IsNaN(result) && !Double.IsInfinity(result);
        }
    }
}
