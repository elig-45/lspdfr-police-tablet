using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Xml;

namespace LSPDFRMobileCommandBridge
{
    // C# replacement for the runtime catalog.js + fleet.js path.
    internal sealed class NativeVehicleCatalog
    {
        private readonly string gameRoot;
        private readonly string dataRoot;
        private readonly string packageRoot;
        private readonly string rageCliPath;
        private readonly NativeRageCli rageCli;
        private readonly Action<string> log;
        private readonly Action mediaUpdated;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
        private readonly object cacheLock = new object();
        private readonly object emblemWorkerLock = new object();
        private readonly List<Dictionary<string, object>> queuedEmblemAgencies = new List<Dictionary<string, object>>();
        private readonly HashSet<string> attemptedEmblemReferences = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly object photoWorkerLock = new object();
        private readonly List<Dictionary<string, object>> queuedVerifiedPhotos = new List<Dictionary<string, object>>();
        private readonly HashSet<string> photoFilesInFlight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> photoRetryAfter = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, object> cachedCatalog;
        private Dictionary<string, object> sources;
        private bool emblemWorkerRunning;
        private bool photoWorkerRunning;

        internal NativeVehicleCatalog(string gamePath, string localDataRoot, string contentRoot)
            : this(gamePath, localDataRoot, contentRoot, null, null)
        {
        }

        internal NativeVehicleCatalog(string gamePath, string localDataRoot, string contentRoot, Action<string> logAction, Action onMediaUpdated)
        {
            gameRoot = Path.GetFullPath(gamePath);
            dataRoot = Path.GetFullPath(localDataRoot);
            packageRoot = Path.Combine(contentRoot, "data");
            rageCliPath = Path.Combine(contentRoot, "tools", "rage.exe");
            rageCli = new NativeRageCli(rageCliPath, gameRoot, Path.Combine(Path.GetDirectoryName(dataRoot), "rage-cli-key-cache"));
            log = logAction;
            mediaUpdated = onMediaUpdated;
        }

        internal Dictionary<string, object> Get()
        {
            Dictionary<string, object> result;
            lock (cacheLock)
            {
                if (cachedCatalog == null) cachedCatalog = BuildFleet(ScanWithCachedDlc());
                result = cachedCatalog;
            }
            ScheduleEmblemExtraction(AsDictionaryList(GetValue(result, "agencies")));
            ScheduleVerifiedPhotoDownloads();
            return result;
        }

        internal Dictionary<string, object> Refresh()
        {
            Dictionary<string, object> result;
            lock (cacheLock)
            {
                Dictionary<string, object> inventory = ScanInstalled();
                cachedCatalog = BuildFleet(MergeInventory(ScanBase(), inventory));
                result = cachedCatalog;
            }
            lock (photoWorkerLock) photoRetryAfter.Clear();
            ScheduleEmblemExtraction(AsDictionaryList(GetValue(result, "agencies")));
            ScheduleVerifiedPhotoDownloads();
            return result;
        }

        internal void SaveDecision(string key, string decision)
        {
            string path = Path.Combine(dataRoot, "garage-media-decisions.json");
            Dictionary<string, object> values = ReadJson(path);
            values[key] = decision;
            WriteJsonAtomic(path, values);
            lock (cacheLock) cachedCatalog = null;
        }

        private Dictionary<string, object> ScanWithCachedDlc()
        {
            return MergeInventory(ScanBase(), ReadInventory());
        }

        private Dictionary<string, object> ScanBase()
        {
            string agencyFile = Path.Combine(gameRoot, "lspdfr", "data", "agency.xml");
            ParsedAgencies parsed = new ParsedAgencies();
            string scanError = null;
            try { parsed = ParseAgencyFile(agencyFile); }
            catch (Exception ex) { scanError = ex.Message; }
            string customRoot = Path.Combine(Path.GetDirectoryName(agencyFile), "custom");
            foreach (string file in FindFiles(customRoot, new Regex(@"^agency(?:[_-].+)?\.xml$", RegexOptions.IgnoreCase), 8).OrderBy(value => value, StringComparer.OrdinalIgnoreCase))
            {
                try { MergeParsed(parsed, ParseAgencyFile(file), RelativePath(gameRoot, file)); }
                catch { }
            }
            ApplyCaptureAndEmblemUrls(parsed);
            return new Dictionary<string, object>
            {
                { "updatedAt", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) },
                { "source", agencyFile }, { "sourceReadable", scanError == null }, { "scanError", scanError },
                { "vehicleSource", "Loadouts LSPDFR de base et personnalisés" },
                { "vehicleCoverage", "DLC RPF inventory has not been refreshed yet." },
                { "agencies", parsed.Agencies }, { "vehicles", parsed.Vehicles },
                { "pluginFiles", ReadPluginInventory() },
                { "rpfArchives", CountRpfArchives(Path.Combine(gameRoot, "mods")) }
            };
        }

        private ParsedAgencies ParseAgencyFile(string file)
        {
            XmlDocument document = LoadXml(file);
            ParsedAgencies result = new ParsedAgencies();
            foreach (XmlNode agencyNode in document.SelectNodes("//Agency"))
            {
                string name = ChildText(agencyNode, "Name");
                string shortName = ChildText(agencyNode, "ShortName");
                if (String.IsNullOrEmpty(shortName)) shortName = name;
                string scriptName = ChildText(agencyNode, "ScriptName");
                string dictionary = ChildText(agencyNode, "TextureDictionary");
                string textureName = ChildText(agencyNode, "TextureName");
                string id = SafeId(String.IsNullOrEmpty(scriptName) ? shortName : scriptName);
                Dictionary<string, object> agency = new Dictionary<string, object>
                {
                    { "id", id }, { "name", String.IsNullOrEmpty(name) ? shortName : name }, { "shortName", shortName },
                    { "scriptName", scriptName }, { "emblem", String.IsNullOrEmpty(textureName) ? dictionary : textureName },
                    { "emblemDictionary", dictionary }, { "emblemTextureName", textureName },
                    { "badgeModel", ChildText(agencyNode, "BadgeModel") }, { "vehicles", new List<string>() }
                };
                result.Agencies.Add(agency);
                foreach (XmlNode loadout in agencyNode.SelectNodes("./Loadouts/Loadout | ./Loadout"))
                {
                    string loadoutName = ChildText(loadout, "Name");
                    if (String.IsNullOrEmpty(loadoutName)) loadoutName = "Unclassified";
                    foreach (XmlNode vehicleNode in loadout.SelectNodes(".//Vehicle"))
                    {
                        string model = (vehicleNode.InnerText ?? String.Empty).Trim();
                        if (!Regex.IsMatch(model, "^[a-zA-Z0-9_]+$")) continue;
                        XmlAttributeCollection attrs = vehicleNode.Attributes;
                        List<int> liveries = ParseInts(GetAttribute(attrs, "livery_multi", "livery"));
                        List<int> extras = ParseInts(GetAttribute(attrs, "extras_multi", "extras"));
                        string key = id + "|" + model.ToLowerInvariant();
                        Dictionary<string, object> item;
                        if (!result.VehicleById.TryGetValue(key, out item))
                        {
                            item = new Dictionary<string, object>
                            {
                                { "id", key }, { "agencyId", id }, { "agencyName", agency["name"] }, { "agencyShortName", shortName },
                                { "model", model }, { "spawnId", model }, { "loadouts", new List<string>() }, { "categories", new List<string>() },
                                { "liveries", new List<int>() }, { "extras", new List<int>() }, { "spawnable", true },
                                { "availability", "configured in agency.xml" }, { "photoUrl", null }, { "photoAvailable", false },
                                { "source", "lspdfr/data/agency.xml" }
                            };
                            result.VehicleById[key] = item;
                            result.Vehicles.Add(item);
                            ((List<string>)agency["vehicles"]).Add(key);
                        }
                        AddUnique((List<string>)item["loadouts"], loadoutName);
                        AddUnique((List<string>)item["categories"], CategoryFromLoadout(loadoutName));
                        foreach (int value in liveries) AddUnique((List<int>)item["liveries"], value);
                        foreach (int value in extras) AddUnique((List<int>)item["extras"], value);
                    }
                }
            }
            return result;
        }

        private void MergeParsed(ParsedAgencies target, ParsedAgencies incoming, string customFile)
        {
            foreach (Dictionary<string, object> agency in incoming.Agencies)
            {
                string id = (string)agency["id"];
                Dictionary<string, object> previous = target.Agencies.FirstOrDefault(row => (string)row["id"] == id);
                if (previous == null) target.Agencies.Add(agency);
                else
                {
                    foreach (string vehicle in (List<string>)agency["vehicles"]) AddUnique((List<string>)previous["vehicles"], vehicle);
                    string dictionary = StringFrom(agency, "emblemDictionary");
                    string texture = StringFrom(agency, "emblemTextureName");
                    if (!String.IsNullOrWhiteSpace(dictionary) && !String.IsNullOrWhiteSpace(texture))
                    {
                        previous["emblemDictionary"] = dictionary;
                        previous["emblemTextureName"] = texture;
                        previous["emblem"] = texture;
                    }
                }
            }
            foreach (Dictionary<string, object> item in incoming.Vehicles)
            {
                string id = (string)item["id"];
                Dictionary<string, object> previous;
                if (!target.VehicleById.TryGetValue(id, out previous))
                {
                    item["source"] = customFile;
                    target.VehicleById[id] = item;
                    target.Vehicles.Add(item);
                    Dictionary<string, object> agency = target.Agencies.FirstOrDefault(row => (string)row["id"] == (string)item["agencyId"]);
                    if (agency != null) AddUnique((List<string>)agency["vehicles"], id);
                    continue;
                }
                foreach (string field in new[] { "loadouts", "categories", "liveries", "extras" })
                {
                    if (item[field] is List<string>) foreach (string value in (List<string>)item[field]) AddUnique((List<string>)previous[field], value);
                    else foreach (int value in (List<int>)item[field]) AddUnique((List<int>)previous[field], value);
                }
            }
        }

        private void ApplyCaptureAndEmblemUrls(ParsedAgencies parsed)
        {
            Dictionary<string, object> manifest = ReadJson(Path.Combine(dataRoot, "emblems", "manifest.json"));
            object rawEntries;
            int schema;
            string manifestGamePath = StringFrom(manifest, "gamePath");
            bool manifestMatches = Int32.TryParse(StringFrom(manifest, "schema"), NumberStyles.Integer, CultureInfo.InvariantCulture, out schema) && schema == 2 &&
                !String.IsNullOrWhiteSpace(manifestGamePath) &&
                String.Equals(Path.GetFullPath(manifestGamePath), gameRoot, StringComparison.OrdinalIgnoreCase);
            List<Dictionary<string, object>> entries = manifestMatches && manifest.TryGetValue("entries", out rawEntries)
                ? AsDictionaryList(rawEntries) : new List<Dictionary<string, object>>();
            foreach (Dictionary<string, object> item in parsed.Vehicles)
            {
                string agency = SafeId((string)item["agencyId"]);
                string model = SafeId((string)item["model"]);
                string capture = FindCaptureFile(agency, model);
                if (capture != null)
                {
                    item["photoUrl"] = "/captures/" + Uri.EscapeDataString(agency) + "/" + Uri.EscapeDataString(model) + Path.GetExtension(capture);
                    item["photoAvailable"] = true;
                }
            }
            foreach (Dictionary<string, object> agency in parsed.Agencies)
            {
                string id = SafeId((string)agency["id"]);
                string dictionary = StringFrom(agency, "emblemDictionary").ToLowerInvariant();
                string texture = StringFrom(agency, "emblemTextureName").ToLowerInvariant();
                bool exact = entries.Any(row => StringFrom(row, "agencyId") == id &&
                    StringFrom(row, "dictionary").ToLowerInvariant() == dictionary && StringFrom(row, "textureName").ToLowerInvariant() == texture &&
                    StringFrom(row, "file") == id + ".webp" &&
                    IsValidWebpFile(Path.Combine(dataRoot, "emblems", id + ".webp")));
                agency["emblemUrl"] = exact ? "/emblems/" + Uri.EscapeDataString(id) + ".webp" : null;
            }
        }

        private void ScheduleEmblemExtraction(List<Dictionary<string, object>> agencies)
        {
            bool startWorker = false;
            lock (emblemWorkerLock)
            {
                foreach (Dictionary<string, object> agency in agencies)
                {
                    string id = SafeId(StringFrom(agency, "id"));
                    string dictionary, texture;
                    if (!TryNativeEmblemReference(agency, out dictionary, out texture)) continue;
                    if (StringFrom(agency, "emblemUrl") == "/emblems/" + Uri.EscapeDataString(id) + ".webp") continue;
                    string key = id + "|" + dictionary + "#" + texture;
                    if (!attemptedEmblemReferences.Add(key)) continue;
                    queuedEmblemAgencies.Add(CloneDictionary(agency));
                }
                if (queuedEmblemAgencies.Count > 0 && !emblemWorkerRunning)
                {
                    emblemWorkerRunning = true;
                    startWorker = true;
                }
            }
            if (startWorker && !ThreadPool.QueueUserWorkItem(delegate { ProcessEmblemQueue(); }))
            {
                lock (emblemWorkerLock) emblemWorkerRunning = false;
                LogEmblem("Could not schedule the local agency emblem scan.");
            }
        }

        private void ProcessEmblemQueue()
        {
            while (true)
            {
                List<Dictionary<string, object>> batch;
                lock (emblemWorkerLock)
                {
                    if (queuedEmblemAgencies.Count == 0)
                    {
                        emblemWorkerRunning = false;
                        return;
                    }
                    batch = queuedEmblemAgencies.ToList();
                    queuedEmblemAgencies.Clear();
                }
                try
                {
                    if (ExtractNativeEmblems(batch))
                    {
                        lock (cacheLock) cachedCatalog = null;
                        if (mediaUpdated != null) mediaUpdated();
                    }
                }
                catch (Exception ex) { LogEmblem("Local agency emblem scan failed: " + ex.Message); }
            }
        }

        private bool ExtractNativeEmblems(List<Dictionary<string, object>> agencies)
        {
            if (OpenIvEditMode.IsActive())
            {
                LogEmblem("Agency emblem extraction skipped because OpenIV is in edit mode.");
                return false;
            }
            if (!File.Exists(rageCliPath))
            {
                LogEmblem("Agency emblem extraction skipped: the packaged RAGE CLI is missing.");
                return false;
            }

            List<Dictionary<string, object>> validAgencies = agencies.Where(agency =>
            {
                string dictionary, texture;
                return TryNativeEmblemReference(agency, out dictionary, out texture);
            }).ToList();
            if (validAgencies.Count == 0) return false;

            string updateRpf = new[] { Path.Combine(gameRoot, "mods", "update", "update.rpf"), Path.Combine(gameRoot, "update", "update.rpf") }.FirstOrDefault(File.Exists);
            string workRoot = Path.Combine(dataRoot, "work", "emblems-" + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
            string safeDataRoot = Path.GetFullPath(dataRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(workRoot);
            Directory.CreateDirectory(Path.Combine(dataRoot, "emblems"));
            try
            {
                string scaleformArchive = null;
                if (!String.IsNullOrEmpty(updateRpf))
                {
                    string scaleformOut = Path.Combine(workRoot, "scaleform");
                    Directory.CreateDirectory(scaleformOut);
                    try
                    {
                        rageCli.Run(180000, null, "extract", updateRpf, "x64/data/cdimages/scaleform_generic.rpf", "-o", scaleformOut, "--no-update-check");
                        scaleformArchive = FindFiles(scaleformOut, new Regex("^scaleform_generic\\.rpf$", RegexOptions.IgnoreCase), 10).FirstOrDefault();
                    }
                    catch (Exception ex) { LogEmblem("scaleform_generic.rpf was unavailable: " + ex.Message); }
                }

                Dictionary<string, Dictionary<string, object>> exported = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, Dictionary<string, object>> manifestEntries = ReadCurrentEmblemEntries();
                List<string> warnings = new List<string>();
                int count = 0;
                foreach (Dictionary<string, object> agency in validAgencies)
                {
                    string id = SafeId(StringFrom(agency, "id"));
                    string dictionary, texture;
                    TryNativeEmblemReference(agency, out dictionary, out texture);
                    string referenceKey = dictionary + "#" + texture;
                    Dictionary<string, object> source;
                    if (!exported.TryGetValue(referenceKey, out source))
                    {
                        source = ExportNativeTexture(dictionary, texture, scaleformArchive, updateRpf, workRoot);
                        exported[referenceKey] = source;
                    }
                    if (source == null)
                    {
                        warnings.Add(id + ": no exact texture found in the scaleform archive or existing local RAGE index.");
                        continue;
                    }
                    string imagePath = StringFrom(source, "imagePath");
                    if (!IsValidWebpFile(imagePath))
                    {
                        warnings.Add(id + ": RAGE CLI did not produce a valid WebP texture.");
                        continue;
                    }

                    string filename = id + ".webp";
                    string destination = Path.Combine(dataRoot, "emblems", filename);
                    string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.Copy(imagePath, temporary, true);
                        if (File.Exists(destination)) File.Replace(temporary, destination, null);
                        else File.Move(temporary, destination);
                    }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }

                    Dictionary<string, object> entry = new Dictionary<string, object>
                    {
                        { "agencyId", id }, { "agencyName", StringFrom(agency, "name") },
                        { "dictionary", dictionary }, { "textureName", texture },
                        { "resourceKey", StringFrom(source, "resourceKey") }, { "archive", StringFrom(source, "archive") },
                        { "itemId", GetValue(source, "itemId") }, { "file", filename }
                    };
                    manifestEntries[id] = entry;
                    count++;
                }

                if (count == 0)
                {
                    foreach (string warning in warnings) LogEmblem(warning);
                    return false;
                }
                Dictionary<string, object> manifest = new Dictionary<string, object>
                {
                    { "schema", 2 }, { "gamePath", gameRoot }, { "generatedAt", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) },
                    { "source", "Exact textures referenced by LSPDFR agency.xml; no generated or approximate artwork." },
                    { "entries", manifestEntries.Values.OrderBy(row => StringFrom(row, "agencyId"), StringComparer.OrdinalIgnoreCase).ToList() },
                    { "warnings", warnings }
                };
                WriteJsonAtomic(Path.Combine(dataRoot, "emblems", "manifest.json"), manifest);
                LogEmblem("Extracted " + count + " exact local LSPDFR agency emblem texture(s).");
                foreach (string warning in warnings) LogEmblem(warning);
                return true;
            }
            finally
            {
                string target = Path.GetFullPath(workRoot);
                if (target.StartsWith(safeDataRoot, StringComparison.OrdinalIgnoreCase) && Directory.Exists(target))
                    try { Directory.Delete(target, true); } catch { }
            }
        }

        private Dictionary<string, object> ExportNativeTexture(string dictionary, string texture, string scaleformArchive, string updateRpf, string workRoot)
        {
            string output = Path.Combine(workRoot, "textures", dictionary, texture);
            Directory.CreateDirectory(output);
            if (!String.IsNullOrEmpty(scaleformArchive))
            {
                try
                {
                    rageCli.Run(180000, null, "textures", scaleformArchive, dictionary + ".ytd", "--output", output, "--format", "webp", "--no-update-check");
                    string image = FindFiles(output, new Regex("^" + Regex.Escape(texture) + "\\.webp$", RegexOptions.IgnoreCase), 8).FirstOrDefault();
                    if (IsValidWebpFile(image))
                        return new Dictionary<string, object>
                        {
                            { "imagePath", image }, { "resourceKey", "x64/data/cdimages/scaleform_generic.rpf//" + dictionary + ".ytd#" + texture },
                            { "archive", String.IsNullOrEmpty(updateRpf) ? "scaleform_generic.rpf" : updateRpf }, { "itemId", null }
                        };
                }
                catch { }
            }
            return ExportFromExistingTextureIndex(dictionary, texture, output, workRoot);
        }

        private Dictionary<string, object> ExportFromExistingTextureIndex(string dictionary, string texture, string output, string workRoot)
        {
            string database = Path.Combine(dataRoot, "rage-catalog", "catalog.sqlite");
            string keyCache = Path.Combine(Path.GetDirectoryName(dataRoot), "rage-cli-key-cache");
            string keyFile = FindFiles(keyCache, new Regex("^gtav_aes_key\\.dat$", RegexOptions.IgnoreCase), 8).FirstOrDefault();
            if (!File.Exists(database) || keyFile == null) return null;
            string keys = Path.GetDirectoryName(keyFile);
            List<Dictionary<string, object>> matches = new List<Dictionary<string, object>>();
            foreach (string[] terms in new[] { new[] { dictionary, texture }, new[] { texture } })
            {
                string outputText;
                try
                {
                    List<string> args = new List<string> { "catalog", "search", "--kind", "texture" };
                    args.AddRange(terms);
                    args.AddRange(new[] { "--db", database, "--keys", keys, "--json", "--limit", "20000", "--no-update-check" });
                    outputText = rageCli.RunAndCapture(180000, null, args.ToArray());
                }
                catch { continue; }
                int start = outputText.IndexOf('{');
                if (start < 0) continue;
                try
                {
                    Dictionary<string, object> result = json.DeserializeObject(outputText.Substring(start)) as Dictionary<string, object>;
                    matches = AsDictionaryList(GetValue(result, "results")).Where(row => IsExactTextureCandidate(row, dictionary, texture)).ToList();
                }
                catch { matches.Clear(); }
                if (matches.Count > 0) break;
            }
            Dictionary<string, object> selected = matches.FirstOrDefault(row => Object.Equals(GetValue(row, "winner"), true)) ?? (matches.Count == 1 ? matches[0] : null);
            if (selected == null) return null;
            string itemId = StringFrom(selected, "id");
            string resourceKey = StringFrom(selected, "key").Replace('\\', '/');
            string archive = StringFrom(GetValue(selected, "archive") as Dictionary<string, object>, "path");
            if (String.IsNullOrEmpty(itemId) || !IsInsideGameRoot(archive)) return null;
            string indexed = Path.Combine(workRoot, "indexed", dictionary, texture);
            Directory.CreateDirectory(indexed);
            rageCli.Run(180000, null, "catalog", "get", itemId, "--db", database, "--keys", keys, "--output", indexed, "--no-update-check");
            string sourceDictionary = FindFiles(indexed, new Regex("^" + Regex.Escape(dictionary) + "\\.(?:ytd|ydd|ydr|yft)$", RegexOptions.IgnoreCase), 12).FirstOrDefault();
            if (sourceDictionary == null) return null;
            rageCli.Run(180000, null, "textures", sourceDictionary, "--output", output, "--format", "webp", "--no-update-check");
            string imagePath = FindFiles(output, new Regex("^" + Regex.Escape(texture) + "\\.webp$", RegexOptions.IgnoreCase), 8).FirstOrDefault();
            if (!IsValidWebpFile(imagePath)) return null;
            return new Dictionary<string, object>
            {
                { "imagePath", imagePath }, { "resourceKey", resourceKey }, { "archive", archive }, { "itemId", itemId }
            };
        }

        private bool IsExactTextureCandidate(Dictionary<string, object> entry, string dictionary, string texture)
        {
            string key = StringFrom(entry, "key").Replace('\\', '/').ToLowerInvariant();
            int hash = key.LastIndexOf('#');
            if (hash < 0 || !String.Equals(key.Substring(hash + 1), texture, StringComparison.OrdinalIgnoreCase)) return false;
            string resource = key.Substring(0, hash);
            int separator = resource.LastIndexOf('/');
            string filename = separator >= 0 ? resource.Substring(separator + 1) : resource;
            string extension = Path.GetExtension(filename);
            string basename = Path.GetFileNameWithoutExtension(filename);
            if (!new[] { ".ytd", ".ydd", ".ydr", ".yft" }.Contains(extension, StringComparer.OrdinalIgnoreCase) ||
                !String.Equals(basename, dictionary, StringComparison.OrdinalIgnoreCase)) return false;
            Dictionary<string, object> archive = GetValue(entry, "archive") as Dictionary<string, object>;
            return IsInsideGameRoot(StringFrom(archive, "path"));
        }

        private bool IsInsideGameRoot(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            try
            {
                string relative = RelativePath(gameRoot, Path.GetFullPath(path));
                return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(relative);
            }
            catch { return false; }
        }

        private Dictionary<string, Dictionary<string, object>> ReadCurrentEmblemEntries()
        {
            Dictionary<string, object> manifest = ReadJson(Path.Combine(dataRoot, "emblems", "manifest.json"));
            Dictionary<string, Dictionary<string, object>> result = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            int schema;
            string manifestGamePath = StringFrom(manifest, "gamePath");
            if (!Int32.TryParse(StringFrom(manifest, "schema"), NumberStyles.Integer, CultureInfo.InvariantCulture, out schema) || schema != 2 ||
                String.IsNullOrWhiteSpace(manifestGamePath) || !String.Equals(Path.GetFullPath(manifestGamePath), gameRoot, StringComparison.OrdinalIgnoreCase)) return result;
            foreach (Dictionary<string, object> entry in AsDictionaryList(GetValue(manifest, "entries")))
            {
                string id = SafeId(StringFrom(entry, "agencyId"));
                if (StringFrom(entry, "file") != id + ".webp" || !IsValidWebpFile(Path.Combine(dataRoot, "emblems", id + ".webp"))) continue;
                result[id] = entry;
            }
            return result;
        }

        private static bool TryNativeEmblemReference(Dictionary<string, object> agency, out string dictionary, out string texture)
        {
            dictionary = StringFrom(agency, "emblemDictionary").ToLowerInvariant();
            texture = StringFrom(agency, "emblemTextureName").ToLowerInvariant();
            Regex safeName = new Regex("^[a-z0-9_+.-]{1,128}$", RegexOptions.CultureInvariant);
            return safeName.IsMatch(dictionary) && safeName.IsMatch(texture) && dictionary != "." && dictionary != ".." && texture != "." && texture != "..";
        }

        private static bool IsValidWebpFile(string path)
        {
            if (String.IsNullOrEmpty(path)) return false;
            try
            {
                FileInfo info = new FileInfo(path);
                if (!info.Exists || info.Length < 16 || info.Length > 16 * 1024 * 1024) return false;
                byte[] header = new byte[12];
                using (FileStream stream = File.OpenRead(path))
                {
                    if (stream.Read(header, 0, header.Length) != header.Length) return false;
                }
                return Encoding.ASCII.GetString(header, 0, 4) == "RIFF" && Encoding.ASCII.GetString(header, 8, 4) == "WEBP";
            }
            catch { return false; }
        }

        private void LogEmblem(string message)
        {
            if (log != null) try { log(message); } catch { }
        }

        private void ScheduleVerifiedPhotoDownloads()
        {
            Dictionary<string, object> candidates = GetValue(Sources(), "photoCandidates") as Dictionary<string, object>;
            if (candidates == null || candidates.Count == 0) return;
            List<Dictionary<string, object>> verified = new List<Dictionary<string, object>>();
            foreach (object value in candidates.Values)
            {
                Dictionary<string, object> candidate = value as Dictionary<string, object>;
                if (candidate == null || !Object.Equals(GetValue(candidate, "verified"), true)) continue;
                string file = StringFrom(candidate, "file");
                Uri uri;
                if (!Regex.IsMatch(file, "^[a-z0-9_-]{1,64}$", RegexOptions.IgnoreCase) ||
                    !TryVerifiedPhotoUri(StringFrom(candidate, "url"), out uri)) continue;
                candidate["file"] = file.ToLowerInvariant();
                verified.Add(CloneDictionary(candidate));
            }

            bool startWorker = false;
            lock (photoWorkerLock)
            {
                DateTime now = DateTime.UtcNow;
                foreach (Dictionary<string, object> candidate in verified)
                {
                    string file = StringFrom(candidate, "file");
                    if (FindGaragePhoto(file) != null || photoFilesInFlight.Contains(file)) continue;
                    DateTime retry;
                    if (photoRetryAfter.TryGetValue(file, out retry) && retry > now) continue;
                    photoFilesInFlight.Add(file);
                    queuedVerifiedPhotos.Add(candidate);
                }
                if (queuedVerifiedPhotos.Count > 0 && !photoWorkerRunning)
                {
                    photoWorkerRunning = true;
                    startWorker = true;
                }
            }
            if (startWorker && !ThreadPool.QueueUserWorkItem(delegate { ProcessVerifiedPhotoQueue(); }))
            {
                lock (photoWorkerLock)
                {
                    foreach (Dictionary<string, object> candidate in queuedVerifiedPhotos) photoFilesInFlight.Remove(StringFrom(candidate, "file"));
                    queuedVerifiedPhotos.Clear();
                    photoWorkerRunning = false;
                }
                LogEmblem("Could not schedule the verified vehicle photo cache.");
            }
        }

        private void ProcessVerifiedPhotoQueue()
        {
            while (true)
            {
                List<Dictionary<string, object>> batch;
                lock (photoWorkerLock)
                {
                    if (queuedVerifiedPhotos.Count == 0)
                    {
                        photoWorkerRunning = false;
                        return;
                    }
                    batch = queuedVerifiedPhotos.ToList();
                    queuedVerifiedPhotos.Clear();
                }

                bool mediaChanged = false;
                foreach (Dictionary<string, object> candidate in batch)
                {
                    string file = StringFrom(candidate, "file");
                    bool downloaded = false;
                    try
                    {
                        downloaded = CacheVerifiedPhoto(candidate);
                        if (downloaded)
                        {
                            mediaChanged = true;
                            LogEmblem("Cached verified vehicle photo: " + file + ".");
                        }
                    }
                    catch (Exception ex) { LogEmblem("Verified vehicle photo " + file + " was not cached: " + ex.Message); }
                    lock (photoWorkerLock)
                    {
                        photoFilesInFlight.Remove(file);
                        if (downloaded || FindGaragePhoto(file) != null) photoRetryAfter.Remove(file);
                        else photoRetryAfter[file] = DateTime.UtcNow.AddMinutes(5);
                    }
                }
                if (mediaChanged)
                {
                    lock (cacheLock) cachedCatalog = null;
                    if (mediaUpdated != null) try { mediaUpdated(); } catch { }
                }
            }
        }

        private bool CacheVerifiedPhoto(Dictionary<string, object> candidate)
        {
            if (!Object.Equals(GetValue(candidate, "verified"), true)) return false;
            string file = StringFrom(candidate, "file");
            Uri uri;
            if (!Regex.IsMatch(file, "^[a-z0-9_-]{1,64}$", RegexOptions.IgnoreCase) ||
                !TryVerifiedPhotoUri(StringFrom(candidate, "url"), out uri)) return false;
            if (FindGaragePhoto(file) != null) return false;

            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(uri);
            request.Method = "GET";
            request.Accept = "image/jpeg,image/png,image/webp";
            request.UserAgent = "LSPDFR Police Tablet/1.0";
            request.AllowAutoRedirect = false;
            request.Timeout = 15000;
            request.ReadWriteTimeout = 15000;
            using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
            {
                string contentType = (response.ContentType ?? String.Empty).Split(';')[0].Trim().ToLowerInvariant();
                if (response.StatusCode != HttpStatusCode.OK || !contentType.StartsWith("image/", StringComparison.Ordinal))
                    throw new InvalidDataException("Source did not return an image.");
                if (response.ContentLength > 6 * 1024 * 1024) throw new InvalidDataException("Source image exceeds 6 MB.");
                byte[] bytes;
                using (Stream input = response.GetResponseStream())
                using (MemoryStream output = new MemoryStream())
                {
                    byte[] buffer = new byte[8192];
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (output.Length + read > 6 * 1024 * 1024) throw new InvalidDataException("Source image exceeds 6 MB.");
                        output.Write(buffer, 0, read);
                    }
                    bytes = output.ToArray();
                }
                string extension = PhotoExtension(bytes, contentType);
                if (extension == null) throw new InvalidDataException("Image bytes do not match a supported image format.");
                string directory = Path.Combine(dataRoot, "garage-photos");
                Directory.CreateDirectory(directory);
                string destination = Path.Combine(directory, file + extension);
                string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(temporary, bytes);
                    if (File.Exists(destination)) File.Replace(temporary, destination, null);
                    else File.Move(temporary, destination);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
                return true;
            }
        }

        private static bool TryVerifiedPhotoUri(string value, out Uri uri)
        {
            uri = null;
            Uri parsed;
            if (!Uri.TryCreate(value, UriKind.Absolute, out parsed) || parsed.Scheme != Uri.UriSchemeHttps ||
                !String.Equals(parsed.Host, "img.gta5-mods.com", StringComparison.OrdinalIgnoreCase) ||
                !parsed.IsDefaultPort || !String.IsNullOrEmpty(parsed.UserInfo) || !String.IsNullOrEmpty(parsed.Fragment)) return false;
            uri = parsed;
            return true;
        }

        internal static bool IsAllowedVehiclePhotoUrl(string value)
        {
            Uri uri;
            return TryVerifiedPhotoUri(value, out uri);
        }

        internal static string PhotoExtension(byte[] bytes, string contentType)
        {
            if (bytes == null || bytes.Length < 12) return null;
            // Some verified GTA5-Mods CDN variants label PNG payloads as image/webp.
            // Trust the image signature for the local extension; Content-Type has already
            // been checked as image/* before this method is called.
            if (bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[2] == 0xff) return ".jpg";
            if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4e && bytes[3] == 0x47 &&
                bytes[4] == 0x0d && bytes[5] == 0x0a && bytes[6] == 0x1a && bytes[7] == 0x0a) return ".png";
            if (Encoding.ASCII.GetString(bytes, 0, 4) == "RIFF" && Encoding.ASCII.GetString(bytes, 8, 4) == "WEBP") return ".webp";
            return null;
        }

        private string FindCaptureFile(string agency, string model)
        {
            string root = Path.Combine(dataRoot, "captures", agency);
            foreach (string ext in new[] { ".webp", ".jpg", ".jpeg", ".png" })
            {
                string path = Path.Combine(root, model + ext);
                if (File.Exists(path)) return path;
            }
            return null;
        }

        private Dictionary<string, object> MergeInventory(Dictionary<string, object> baseCatalog, Dictionary<string, object> inventory)
        {
            if (inventory == null) return baseCatalog;
            List<Dictionary<string, object>> agencies = AsDictionaryList(baseCatalog["agencies"]);
            List<Dictionary<string, object>> vehicles = AsDictionaryList(baseCatalog["vehicles"]);
            List<Dictionary<string, object>> discovered = AsDictionaryList(GetValue(inventory, "vehicles"));
            if (discovered.Count == 0) return baseCatalog;
            foreach (Dictionary<string, object> dlc in discovered)
            {
                string model = StringFrom(dlc, "model");
                List<Dictionary<string, object>> matches = vehicles.Where(row => String.Equals(StringFrom(row, "model"), model, StringComparison.OrdinalIgnoreCase)).ToList();
                List<Dictionary<string, object>> targets = matches.Count > 0 ? matches : new List<Dictionary<string, object>> { dlc };
                foreach (Dictionary<string, object> item in targets)
                {
                    string agencyId = StringFrom(item, "agencyId");
                    Dictionary<string, object> agency = agencies.FirstOrDefault(row => StringFrom(row, "id") == agencyId);
                    if (agency == null)
                    {
                        agency = new Dictionary<string, object>
                        {
                            { "id", agencyId }, { "name", StringFrom(item, "agencyName") }, { "shortName", StringFrom(item, "agencyShortName") },
                            { "scriptName", "" }, { "emblem", "" }, { "vehicles", new List<string>() }
                        };
                        agencies.Add(agency);
                    }
                    string id = StringFrom(item, "id");
                    Dictionary<string, object> target = vehicles.FirstOrDefault(row => StringFrom(row, "id") == id);
                    if (target != null)
                    {
                        target["package"] = GetValue(dlc, "package");
                        target["spawnable"] = GetValue(dlc, "spawnable");
                        target["availability"] = GetValue(dlc, "availability");
                        target["isDlc"] = true;
                    }
                    else
                    {
                        Dictionary<string, object> added = CloneDictionary(dlc);
                        added["photoUrl"] = null;
                        added["photoAvailable"] = false;
                        added["source"] = "DLC vehicles*.meta";
                        string capture = FindCaptureFile(SafeId(agencyId), SafeId(model));
                        if (capture != null)
                        {
                            added["photoUrl"] = "/captures/" + Uri.EscapeDataString(SafeId(agencyId)) + "/" + Uri.EscapeDataString(SafeId(model)) + Path.GetExtension(capture);
                            added["photoAvailable"] = true;
                        }
                        vehicles.Add(added);
                        AddUnique((List<string>)agency["vehicles"], StringFrom(added, "id"));
                    }
                }
            }
            baseCatalog["dlcPackages"] = GetValue(inventory, "packages") ?? new object[0];
            baseCatalog["dlcUpdatedAt"] = GetValue(inventory, "scannedAt");
            baseCatalog["dlcWarnings"] = GetValue(inventory, "warnings") ?? new object[0];
            baseCatalog["vehicleSource"] = "LSPDFR agency.xml + véhicules des archives dlcpacks RPF";
            baseCatalog["vehicleCoverage"] = "Véhicules configurés et modèles trouvés dans les DLC installés; seuls les DLC déclarés dans dlclist.xml sont activables.";
            return baseCatalog;
        }

        private Dictionary<string, object> ReadInventory()
        {
            Dictionary<string, object> inventory = ReadJson(Path.Combine(dataRoot, "dlc-inventory.json"));
            if (inventory == null) return null;
            string path = StringFrom(inventory, "gamePath");
            if (String.IsNullOrWhiteSpace(path)) return null;
            return String.Equals(Path.GetFullPath(path).TrimEnd('\\'), gameRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? inventory : null;
        }

        private Dictionary<string, object> BuildFleet(Dictionary<string, object> catalog)
        {
            Dictionary<string, object> vanillaEmergency = ReadJson(Path.Combine(packageRoot, "vanilla-emergency-vehicles.json"));
            HashSet<string> vanillaModels = new HashSet<string>(ToStringList(GetValue(vanillaEmergency, "models")).Select(value => value.ToLowerInvariant()), StringComparer.OrdinalIgnoreCase);
            Dictionary<string, object> fallbackAgencyByModel = GetValue(vanillaEmergency, "fallbackAgencyByModel") as Dictionary<string, object> ?? new Dictionary<string, object>();
            Dictionary<string, object> fallbackCategoriesByModel = GetValue(vanillaEmergency, "fallbackCategoriesByModel") as Dictionary<string, object> ?? new Dictionary<string, object>();
            Dictionary<string, object> fallbackAgency = GetValue(vanillaEmergency, "fallbackAgency") as Dictionary<string, object> ?? new Dictionary<string, object>();
            Dictionary<string, object> packData = Sources();
            Dictionary<string, object> packs = GetValue(packData, "packs") as Dictionary<string, object> ?? new Dictionary<string, object>();
            Dictionary<string, object> photoCandidates = GetValue(packData, "photoCandidates") as Dictionary<string, object> ?? new Dictionary<string, object>();
            Dictionary<string, object> agencyCandidates = GetValue(packData, "agencyCandidates") as Dictionary<string, object> ?? new Dictionary<string, object>();
            Dictionary<string, object> decisions = ReadJson(Path.Combine(dataRoot, "garage-media-decisions.json")) ?? new Dictionary<string, object>();
            List<Dictionary<string, object>> rawAgencies = AsDictionaryList(catalog["agencies"]);
            List<Dictionary<string, object>> rawVehicles = AsDictionaryList(catalog["vehicles"]);
            bool hasStateParks = rawAgencies.Any(row => StringFrom(row, "id") == "sasp");
            Dictionary<string, string[]> units = UnitMap();
            Dictionary<string, Dictionary<string, object>> extraAgencies = ExtraAgencies();
            extraAgencies["gtav_emergency"] = Agency(StringFrom(fallbackAgency, "id"), StringFrom(fallbackAgency, "name"), StringFrom(fallbackAgency, "shortName"));
            Dictionary<string, Dictionary<string, object>> agencies = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, object> agency in rawAgencies)
            {
                string id = StringFrom(agency, "id");
                if (id.StartsWith("dlc-", StringComparison.OrdinalIgnoreCase)) continue;
                string[] division = DivisionFor(id, hasStateParks, units);
                if (division != null) aliases[id] = division[0];
                else agencies[id] = CloneAgency(agency);
            }

            Dictionary<string, Dictionary<string, object>> vehicles = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, object> item in rawVehicles)
            {
                string model = StringFrom(item, "spawnId");
                if (String.IsNullOrEmpty(model)) model = StringFrom(item, "model");
                model = model.ToLowerInvariant();
                string package = StringFrom(item, "package").ToLowerInvariant();
                Dictionary<string, object> pack = GetValue(packs, package) as Dictionary<string, object>;
                Dictionary<string, object> packVehicles = pack == null ? null : GetValue(pack, "vehicles") as Dictionary<string, object>;
                object specificValue;
                List<object> specific = packVehicles != null && packVehicles.TryGetValue(model, out specificValue) ? ToObjectList(specificValue) : null;
                string[] division = StringFrom(item, "source") == "DLC vehicles*.meta" ? null : DivisionFor(StringFrom(item, "agencyId"), hasStateParks, units);
                bool configured = StringFrom(item, "source") != "DLC vehicles*.meta";
                string documentedAgency = specific != null && specific.Count > 0 ? Convert.ToString(specific[0], CultureInfo.InvariantCulture) : pack == null ? null : StringFrom(pack, "agency");
                string agencyId = division != null ? division[0] : configured ? StringFrom(item, "agencyId") : documentedAgency;
                if (agencyId == "sapr" && hasStateParks) agencyId = "sasp";
                if (String.IsNullOrEmpty(agencyId) && new[] { "lspdbuffalostxum", "lspdbuffsumk" }.Contains(model) && package == "lspdumkbuffalo") agencyId = "lspd";
                if (String.IsNullOrEmpty(agencyId) && vanillaModels.Contains(model))
                {
                    object fallbackId;
                    agencyId = fallbackAgencyByModel.TryGetValue(model, out fallbackId)
                        ? Convert.ToString(fallbackId, CultureInfo.InvariantCulture)
                        : StringFrom(fallbackAgency, "id");
                }
                if (String.IsNullOrEmpty(agencyId) && !vanillaModels.Contains(model)) continue;
                Dictionary<string, object> agency;
                if (!String.IsNullOrEmpty(agencyId) && !agencies.TryGetValue(agencyId, out agency) && extraAgencies.TryGetValue(agencyId, out agency)) agencies[agencyId] = agency;
                agencies.TryGetValue(agencyId ?? String.Empty, out agency);
                if (agency == null) continue;
                string id = (agency == null ? "unassigned" : StringFrom(agency, "id")) + "|" + model;
                List<string> categories = specific != null && specific.Count > 2 && !configured
                    ? new List<string> { Convert.ToString(specific[2], CultureInfo.InvariantCulture) }
                    : ToStringList(GetValue(item, "categories"));
                if (specific != null && specific.Count > 2) AddUnique(categories, Convert.ToString(specific[2], CultureInfo.InvariantCulture));
                Dictionary<string, object> existing;
                if (vehicles.TryGetValue(id, out existing))
                {
                    AddAll((List<string>)existing["loadouts"], ToStringList(GetValue(item, "loadouts")));
                    AddAll((List<string>)existing["categories"], categories);
                    AddAll((List<int>)existing["liveries"], ToIntList(GetValue(item, "liveries")));
                    AddAll((List<int>)existing["extras"], ToIntList(GetValue(item, "extras")));
                    AddAll((List<string>)existing["units"], division == null ? new List<string>() : new List<string> { division[1] });
                    AddUnique((List<string>)existing["previousIds"], StringFrom(item, "id"));
                    continue;
                }
                string[] vehicleSpecific = specific == null ? null : specific.Select(value => Convert.ToString(value, CultureInfo.InvariantCulture)).ToArray();
                Dictionary<string, object> vehicle = CloneDictionary(item);
                vehicle["id"] = id;
                vehicle["agencyId"] = agency == null ? null : GetValue(agency, "id");
                vehicle["agencyName"] = agency == null ? "Sans agence attribuée" : GetValue(agency, "name");
                vehicle["agencyShortName"] = agency == null ? "" : GetValue(agency, "shortName");
                vehicle["name"] = vehicleSpecific != null && vehicleSpecific.Length > 1 ? vehicleSpecific[1] : GetValue(item, "model");
                vehicle["packName"] = pack == null ? GetValue(item, "package") : GetValue(pack, "name");
                vehicle["packSource"] = pack == null ? null : GetValue(pack, "source");
                vehicle["units"] = division == null ? new List<string>() : new List<string> { division[1] };
                vehicle["previousIds"] = new List<string> { StringFrom(item, "id") };
                vehicle["loadouts"] = ToStringList(GetValue(item, "loadouts"));
                vehicle["categories"] = categories;
                vehicle["liveries"] = ToIntList(GetValue(item, "liveries"));
                vehicle["extras"] = ToIntList(GetValue(item, "extras"));
                vehicles[id] = vehicle;
                if (agency != null) AddUnique((List<string>)agency["vehicles"], id);
            }

            HashSet<string> representedModels = new HashSet<string>(vehicles.Values.Select(value => StringFrom(value, "spawnId").ToLowerInvariant()), StringComparer.OrdinalIgnoreCase);
            foreach (string model in vanillaModels)
            {
                if (representedModels.Contains(model)) continue;
                object mappedAgency;
                string agencyId = fallbackAgencyByModel.TryGetValue(model, out mappedAgency)
                    ? Convert.ToString(mappedAgency, CultureInfo.InvariantCulture)
                    : StringFrom(fallbackAgency, "id");
                Dictionary<string, object> agency;
                if (!agencies.TryGetValue(agencyId, out agency) && extraAgencies.TryGetValue(agencyId, out agency)) agencies[agencyId] = agency;
                if (!agencies.TryGetValue(agencyId, out agency)) continue;
                List<string> categories;
                object categoryValue;
                categories = fallbackCategoriesByModel.TryGetValue(model, out categoryValue)
                    ? ToStringList(categoryValue) : new List<string> { "patrol" };
                Dictionary<string, object> vehicle = new Dictionary<string, object>
                {
                    { "id", agencyId + "|" + model }, { "agencyId", agencyId }, { "agencyName", GetValue(agency, "name") },
                    { "agencyShortName", GetValue(agency, "shortName") }, { "model", model }, { "spawnId", model }, { "name", model },
                    { "package", null }, { "packName", "Véhicules GTA V" }, { "packSource", null },
                    { "source", StringFrom(vanillaEmergency, "source") }, { "availability", "Modèle officiel classé VC_EMERGENCY" },
                    { "isDlc", false }, { "spawnable", true }, { "loadouts", new List<string>() }, { "categories", categories },
                    { "liveries", new List<int>() }, { "extras", new List<int>() }, { "units", new List<string>() },
                    { "previousIds", new List<string>() }, { "photoUrl", null }, { "photoAvailable", false }
                };
                vehicles[agencyId + "|" + model] = vehicle;
                AddUnique((List<string>)agency["vehicles"], agencyId + "|" + model);
                representedModels.Add(model);
            }

            foreach (Dictionary<string, object> vehicle in vehicles.Values)
            {
                Dictionary<string, object> visual = VehicleVisual(vehicle, photoCandidates, decisions);
                vehicle["visual"] = visual;
                vehicle["photoAvailable"] = StringFrom(visual, "state") == "approved";
                vehicle["photoUrl"] = vehicle["photoAvailable"] is bool && (bool)vehicle["photoAvailable"] ? GetValue(visual, "image") : null;
            }
            foreach (Dictionary<string, object> agency in agencies.Values)
                agency["visual"] = AgencyVisual(agency);
            catalog["agencyAliases"] = aliases;
            catalog["agencies"] = agencies.Values.ToList();
            catalog["vehicles"] = vehicles.Values.ToList();
            return catalog;
        }

        private Dictionary<string, object> VehicleVisual(Dictionary<string, object> vehicle, Dictionary<string, object> candidates,
            Dictionary<string, object> decisions)
        {
            string model = SafeId(StringFrom(vehicle, "spawnId"));
            string agency = StringFrom(vehicle, "agencyId");
            List<string> ids = new List<string> { agency };
            foreach (string oldId in ToStringList(GetValue(vehicle, "previousIds"))) ids.Add(oldId.Split('|')[0]);
            foreach (string id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string capture = FindCaptureFile(SafeId(id), model);
                if (capture != null)
                    return new Dictionary<string, object> { { "state", "approved" }, { "image", "/captures/" + Uri.EscapeDataString(SafeId(id)) + "/" + Uri.EscapeDataString(model) + Path.GetExtension(capture) }, { "credit", "Image importée" } };
            }
            string key = StringFrom(vehicle, "package").ToLowerInvariant() + "|" + model.ToLowerInvariant();
            Dictionary<string, object> candidate = GetValue(candidates, key) as Dictionary<string, object>;
            if (candidate == null) return new Dictionary<string, object> { { "state", "missing" } };
            string file = SafeId(StringFrom(candidate, "file"));
            string photo = FindGaragePhoto(file);
            object decisionValue;
            decisions.TryGetValue("vehicle:" + StringFrom(vehicle, "id"), out decisionValue);
            string decision = decisionValue as string;
            if (decision == "rejected") return new Dictionary<string, object> { { "state", "missing" } };
            if (photo == null) return new Dictionary<string, object> { { "state", "missing" } };
            string imagePath = "/garage-photos/" + Uri.EscapeDataString(Path.GetFileNameWithoutExtension(photo)) + Path.GetExtension(photo);
            return new Dictionary<string, object>
            {
                { "state", Object.Equals(GetValue(candidate, "verified"), true) ? "approved" : decision == "approved" ? "approved" : "candidate" },
                { "image", imagePath }, { "source", GetValue(candidate, "source") ?? GetValue(vehicle, "packSource") }, { "credit", GetValue(candidate, "credit") }
            };
        }

        private Dictionary<string, object> AgencyVisual(Dictionary<string, object> agency)
        {
            string id = SafeId(StringFrom(agency, "id"));
            string dictionary = StringFrom(agency, "emblemDictionary").ToLowerInvariant();
            string texture = StringFrom(agency, "emblemTextureName").ToLowerInvariant();
            // Exact native exports have priority. dia_security is an atlas, not an agency crest.
            if (dictionary + "#" + texture != "dia_security#dia_security" &&
                StringFrom(agency, "emblemUrl") == "/emblems/" + id + ".webp" && File.Exists(Path.Combine(dataRoot, "emblems", id + ".webp")))
                return new Dictionary<string, object> { { "state", "approved" }, { "image", "/emblems/" + id + ".webp" }, { "credit", "Texture LSPDFR locale" } };
            string bundle = Path.Combine(packageRoot, "garage-emblems", id + ".webp");
            if (File.Exists(bundle)) return new Dictionary<string, object> { { "state", "approved" }, { "image", "/garage-emblems/" + id + ".webp" }, { "credit", "Écusson fourni" } };
            return new Dictionary<string, object> { { "state", "missing" } };
        }

        private string FindGaragePhoto(string file)
        {
            string root = Path.Combine(dataRoot, "garage-photos");
            foreach (string ext in new[] { ".webp", ".jpg", ".jpeg", ".png" })
            {
                string path = Path.Combine(root, file + ext);
                if (File.Exists(path)) return path;
            }
            return null;
        }

        private Dictionary<string, object> Sources()
        {
            if (sources == null) sources = ReadJson(Path.Combine(packageRoot, "garage-sources.json")) ?? new Dictionary<string, object>();
            return sources;
        }

        private static Dictionary<string, string[]> UnitMap()
        {
            return new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                {"lspd_swat",new[]{"lspd","SWAT"}},{"lssd_swat",new[]{"lssd","SWAT"}},{"bcso_swat",new[]{"bcso","SWAT"}},
                {"sahp_swat",new[]{"sahp","SWAT"}},{"nysp_swat",new[]{"nysp","SWAT"}},{"rhpd_swat",new[]{"rhpd","SWAT"}},{"dppd_swat",new[]{"dppd","SWAT"}},
                {"lspd_asu",new[]{"lspd","Appui aérien"}},{"lssd_asu",new[]{"lssd","Appui aérien"}},{"bcso_asu",new[]{"bcso","Appui aérien"}},
                {"sahp_asu",new[]{"sahp","Appui aérien"}},{"noose_asu",new[]{"noose","Appui aérien"}},
                {"lspdm",new[]{"lspd","Metro"}},{"hdu",new[]{"lspd","Déminage"}},{"pen",new[]{"lspd","Stationnement"}},
                {"lsfd_ems",new[]{"lsfd","Secours médicaux"}},{"lsfd_fire",new[]{"lsfd","Incendie"}},{"lsfd_sta",new[]{"lsfd","Caserne"}},
                {"lscofd_ems",new[]{"lscofd","Secours médicaux"}},{"lscofd_fire",new[]{"lscofd","Incendie"}},{"lscofd_sta",new[]{"lscofd","Caserne"}},
                {"bcfd_ems",new[]{"bcfd","Secours médicaux"}},{"bcfd_fire",new[]{"bcfd","Incendie"}},{"bcfd_sta",new[]{"bcfd","Caserne"}},
                {"saf_fire",new[]{"saf","Incendie"}},{"saf_leo",new[]{"saf","Protection"}},
                {"coastg_swat",new[]{"coastg_guard","SWAT"}},
                {"nooseriot",new[]{"noose","Maintien de l’ordre"}},{"noose_tru",new[]{"noose","Unité tactique"}},{"noose_pia",new[]{"noose","PIA"}},
                {"fibs",new[]{"fib","SWAT"}},{"fib_swat",new[]{"fib","Groupe d’intervention"}},{"fib_police",new[]{"fib","Police du FIB"}},
                {"gruppe_sechsad",new[]{"gruppe_sechs","Transport blindé"}},{"bobcat_secad",new[]{"bobcat_sec","Transport blindé"}},
                {"lls_secad",new[]{"lls_sec","Transport blindé"}},{"chuff_ad",new[]{"chuff_sec","Transport blindé"}}
            };
        }

        private static Dictionary<string, Dictionary<string, object>> ExtraAgencies()
        {
            Dictionary<string, Dictionary<string, object>> result = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            result["usaf"] = Agency("usaf", "U.S. Air Force Police", "USAF");
            result["lslg_ems"] = Agency("lslg_ems", "Los Santos Lifeguard", "LSLG");
            result["lscofd"] = Agency("lscofd", "Los Santos County Fire Department", "LSCoFD");
            result["bcfd"] = Agency("bcfd", "Blaine County Fire Department", "BCFD");
            result["saf"] = Agency("saf", "San Andreas Fire", "SAF");
            return result;
        }

        private static Dictionary<string, object> Agency(string id, string name, string shortName)
        {
            return new Dictionary<string, object> { { "id", id }, { "name", name }, { "shortName", shortName }, { "scriptName", "" }, { "vehicles", new List<string>() } };
        }

        private static string[] DivisionFor(string id, bool hasStateParks, Dictionary<string, string[]> units)
        {
            if (id == "sapr" && hasStateParks) return new[] { "sasp", "Rangers" };
            string[] result;
            return units.TryGetValue(id ?? String.Empty, out result) ? result : null;
        }

        private Dictionary<string, object> ScanInstalled()
        {
            if (OpenIvEditMode.IsActive()) throw new InvalidOperationException("OpenIV est en mode édition. Ferme cette session avant de scanner; aucune archive GTA V n’a été lue.");
            Dictionary<string, object> baseCatalog = ScanBase();
            string updateRpf = new[] { Path.Combine(gameRoot, "mods", "update", "update.rpf"), Path.Combine(gameRoot, "update", "update.rpf") }.FirstOrDefault(File.Exists);
            List<string> packRoots = new[] { Path.Combine(gameRoot, "update", "x64", "dlcpacks"), Path.Combine(gameRoot, "mods", "update", "x64", "dlcpacks") }.Where(Directory.Exists).ToList();
            Dictionary<string, object> inventory = new Dictionary<string, object>
            {
                { "gamePath", gameRoot }, { "scannedAt", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) },
                { "packages", new List<Dictionary<string, object>>() }, { "vehicles", new List<Dictionary<string, object>>() }, { "warnings", new List<string>() }
            };
            List<Dictionary<string, object>> packages = AsDictionaryList(inventory["packages"]);
            List<Dictionary<string, object>> vehicles = AsDictionaryList(inventory["vehicles"]);
            List<string> warnings = (List<string>)inventory["warnings"];
            if (!File.Exists(rageCliPath) || String.IsNullOrEmpty(updateRpf) || packRoots.Count == 0)
            {
                warnings.Add("RAGE CLI, update.rpf ou un dossier x64/dlcpacks est absent.");
                return inventory;
            }
            string workRoot = Path.Combine(dataRoot, "work", "catalog-" + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
            string keyCache = Path.Combine(Path.GetDirectoryName(dataRoot), "rage-cli-key-cache");
            Directory.CreateDirectory(workRoot);
            Directory.CreateDirectory(keyCache);
            try
            {
                HashSet<string> activePacks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string dlcListOut = Path.Combine(workRoot, "dlclist");
                Directory.CreateDirectory(dlcListOut);
                try
                {
                    RunRage("extract", updateRpf, "common/data/dlclist.xml", "-o", dlcListOut);
                    string dlcList = FindFiles(dlcListOut, new Regex("dlclist\\.xml$", RegexOptions.IgnoreCase), 8).FirstOrDefault();
                    if (dlcList == null) warnings.Add("dlclist.xml n’a pas pu être lu; le statut de chargement des DLC reste inconnu.");
                    else
                    {
                        string xml = File.ReadAllText(dlcList);
                        foreach (Match match in Regex.Matches(xml, @"dlcpacks:/([^/<]+)/", RegexOptions.IgnoreCase)) activePacks.Add(match.Groups[1].Value);
                    }
                }
                catch (Exception ex) { warnings.Add("Lecture de dlclist.xml impossible: " + ex.Message); }

                Dictionary<string, string> packageDirectories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string root in packRoots)
                    foreach (string directory in Directory.GetDirectories(root))
                    {
                        string name = Path.GetFileName(directory);
                        if (!packageDirectories.ContainsKey(name)) packageDirectories[name] = name;
                    }
                foreach (string packageName in packageDirectories.Values.OrderBy(value => value, StringComparer.OrdinalIgnoreCase))
                {
                    Dictionary<string, string> archivesByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string root in packRoots)
                    {
                        string packageRoot = Path.Combine(root, packageName);
                        if (!Directory.Exists(packageRoot)) continue;
                        foreach (string archive in FindFiles(packageRoot, new Regex("\\.rpf$", RegexOptions.IgnoreCase), 5))
                        {
                            string relative = RelativePath(packageRoot, archive).Replace('\\', '/').ToLowerInvariant();
                            archivesByPath[relative] = archive;
                        }
                    }
                    List<string> archives = archivesByPath.Values.ToList();
                    Dictionary<string, object> package = new Dictionary<string, object>
                    { { "name", packageName }, { "active", activePacks.Contains(packageName) }, { "archiveCount", archives.Count }, { "vehicleCount", 0 } };
                    packages.Add(package);
                    for (int archiveIndex = 0; archiveIndex < archives.Count; archiveIndex++)
                    {
                        string output = Path.Combine(workRoot, SafeId(packageName) + "-" + archiveIndex.ToString(CultureInfo.InvariantCulture));
                        Directory.CreateDirectory(output);
                        try { RunRage("extract", archives[archiveIndex], "*vehicles*.meta", "-o", output); }
                        catch (Exception ex) { warnings.Add(packageName + ": " + ex.Message); continue; }
                        foreach (string metaFile in FindFiles(output, new Regex("vehicles.*\\.meta$", RegexOptions.IgnoreCase), 8))
                        {
                            string xml;
                            try { xml = File.ReadAllText(metaFile); } catch { continue; }
                            foreach (Dictionary<string, object> record in ParseVehicleMetadata(xml))
                            {
                                string model = StringFrom(record, "model");
                                string[] agency = FindAgencyForDlc(AsDictionaryList(baseCatalog["agencies"]), packageName, model);
                                bool isActive = Object.Equals(package["active"], true);
                                string idPrefix = agency == null ? "dlc-" + SafeId(packageName) : agency[0];
                                vehicles.Add(new Dictionary<string, object>
                                {
                                    { "id", idPrefix + "|" + model.ToLowerInvariant() }, { "agencyId", idPrefix },
                                    { "agencyName", agency == null ? "DLC · " + packageName : agency[1] },
                                    { "agencyShortName", agency == null ? packageName : agency[2] },
                                    { "model", model }, { "spawnId", model }, { "loadouts", new List<string>() },
                                    { "categories", new List<string> { CategoryFromVehicleMeta(record) } },
                                    { "liveries", new List<int>() }, { "extras", new List<int>() },
                                    { "package", packageName }, { "isDlc", true }, { "spawnable", isActive },
                                    { "availability", isActive ? "DLC déclaré dans dlclist.xml" : "DLC installé mais absent de dlclist.xml" }
                                });
                            }
                        }
                    }
                    package["vehicleCount"] = vehicles.Where(row => StringFrom(row, "package") == packageName).Select(row => StringFrom(row, "model").ToLowerInvariant()).Distinct().Count();
                }
                Dictionary<string, Dictionary<string, object>> unique = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
                foreach (Dictionary<string, object> item in vehicles) unique[StringFrom(item, "id")] = item;
                inventory["vehicles"] = unique.Values.ToList();
                WriteJsonAtomic(Path.Combine(dataRoot, "dlc-inventory.json"), inventory);
                return inventory;
            }
            finally
            {
                string safeRoot = Path.GetFullPath(dataRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string target = Path.GetFullPath(workRoot);
                if (target.StartsWith(safeRoot, StringComparison.OrdinalIgnoreCase) && Directory.Exists(target))
                    try { Directory.Delete(target, true); } catch { }
            }
        }

        private void RunRage(params string[] args)
        {
            rageCli.Run(180000, null, args);
        }

        private static List<Dictionary<string, object>> ParseVehicleMetadata(string xml)
        {
            List<Dictionary<string, object>> result = new List<Dictionary<string, object>>();
            XmlDocument document = LoadXmlString(xml);
            foreach (XmlNode item in document.SelectNodes("//Item"))
            {
                string model = ChildText(item, "modelName");
                if (!Regex.IsMatch(model, "^[a-zA-Z0-9_]{1,48}$") || Regex.IsMatch(model, "_(hi|lo)$", RegexOptions.IgnoreCase)) continue;
                result.Add(new Dictionary<string, object> { { "model", model }, { "type", ChildText(item, "type") }, { "vehicleClass", ChildText(item, "vehicleClass") } });
            }
            return result;
        }

        private static string CategoryFromVehicleMeta(Dictionary<string, object> vehicle)
        {
            string value = (StringFrom(vehicle, "model") + " " + StringFrom(vehicle, "type") + " " + StringFrom(vehicle, "vehicleClass")).ToLowerInvariant();
            if (Regex.IsMatch(value, "helicopter|heli|plane|aircraft|vehicle_type_heli|vehicle_type_plane") || value.Contains("air")) return "air";
            if (Regex.IsMatch(value, "motorcycle|vehicle_type_bike|vehicle_type_quadbike")) return "motorcycle";
            if (Regex.IsMatch(value, "vc_off_road|offroad|off_road")) return "offroad";
            if (Regex.IsMatch(value, "(?:^|[^a-z])suv(?:$|[^a-z])|vc_suv")) return "suv";
            if (Regex.IsMatch(value, "noose|riot|bearcat|tactical")) return "tactical";
            if (Regex.IsMatch(value, "ambulance|fire|ems|rescue")) return "emergency";
            if (Regex.IsMatch(value, "van|transport|prisoner")) return "transport";
            if (Regex.IsMatch(value, "unmarked|slicktop|detective")) return "unmarked";
            return "patrol";
        }

        private static string[] FindAgencyForDlc(List<Dictionary<string, object>> agencies, string package, string model)
        {
            string pack = package.ToLowerInvariant(), key = model.ToLowerInvariant();
            List<Regex> targets = new List<Regex>();
            if (pack.Contains("noose")) targets.Add(new Regex("noose", RegexOptions.IgnoreCase));
            if (pack.Contains("bravo") || pack.Contains("ranger")) targets.Add(new Regex("sapr|park|ranger", RegexOptions.IgnoreCase));
            if (pack.Contains("lspd")) targets.Add(new Regex("lspd", RegexOptions.IgnoreCase));
            if (pack.Contains("lssd")) targets.Add(new Regex("lssd", RegexOptions.IgnoreCase));
            if (pack.Contains("sahp") || pack.Contains("sasp")) targets.Add(new Regex("sahp|sasp", RegexOptions.IgnoreCase));
            if (pack.Contains("fib")) targets.Add(new Regex("fib", RegexOptions.IgnoreCase));
            if (pack.Contains("iaa")) targets.Add(new Regex("iaa", RegexOptions.IgnoreCase));
            if (pack.Contains("lsfd")) targets.Add(new Regex("lsfd|fire", RegexOptions.IgnoreCase));
            foreach (Dictionary<string, object> agency in agencies)
            {
                string shortName = Regex.Replace(StringFrom(agency, "shortName").ToLowerInvariant(), "[^a-z0-9]", "");
                if (shortName.Length > 0 && (key.EndsWith(shortName, StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(key, Regex.Escape(shortName) + "(?:[_-]|$)", RegexOptions.IgnoreCase)))
                    targets.Add(new Regex(Regex.Escape(shortName), RegexOptions.IgnoreCase));
            }
            foreach (Regex target in targets)
            {
                Dictionary<string, object> agency = agencies.FirstOrDefault(row => target.IsMatch(
                    (StringFrom(row, "shortName") + " " + StringFrom(row, "name") + " " + StringFrom(row, "scriptName")).ToLowerInvariant()));
                if (agency != null) return new[] { StringFrom(agency, "id"), StringFrom(agency, "name"), StringFrom(agency, "shortName") };
            }
            return null;
        }

        private static string CategoryFromLoadout(string name)
        {
            string value = (name ?? String.Empty).ToLowerInvariant();
            if (Regex.IsMatch(value, "air|heli|helicopter")) return "air";
            if (Regex.IsMatch(value, "swat|tactical|noose|riot")) return "tactical";
            if (Regex.IsMatch(value, "motor|bike")) return "motorcycle";
            if (Regex.IsMatch(value, "\\bsuv\\b")) return "suv";
            if (Regex.IsMatch(value, "high.?speed|pursuit|interceptor")) return "highspeed";
            if (Regex.IsMatch(value, "transport|prisoner|van")) return "transport";
            if (Regex.IsMatch(value, "off.?road|ranger|utility")) return "offroad";
            if (Regex.IsMatch(value, "unmarked|plain.?clothes|detective")) return "unmarked";
            if (Regex.IsMatch(value, "fire|ems|ambulance|medical")) return "emergency";
            return "patrol";
        }

        private static XmlDocument LoadXml(string file)
        {
            XmlReaderSettings settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true };
            XmlDocument document = new XmlDocument { XmlResolver = null };
            using (XmlReader reader = XmlReader.Create(file, settings)) document.Load(reader);
            return document;
        }

        private static XmlDocument LoadXmlString(string value)
        {
            XmlReaderSettings settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true };
            XmlDocument document = new XmlDocument { XmlResolver = null };
            using (StringReader text = new StringReader(value)) using (XmlReader reader = XmlReader.Create(text, settings)) document.Load(reader);
            return document;
        }

        private static string ChildText(XmlNode node, string name)
        {
            XmlNode child = node == null ? null : node.SelectSingleNode("./" + name);
            return child == null ? String.Empty : (child.InnerText ?? String.Empty).Trim();
        }

        private static string GetAttribute(XmlAttributeCollection attrs, string primary, string fallback)
        {
            if (attrs == null) return String.Empty;
            XmlAttribute value = attrs[primary];
            if (value == null || String.IsNullOrEmpty(value.Value)) value = attrs[fallback];
            return value == null ? String.Empty : value.Value;
        }

        private static List<int> ParseInts(string value)
        {
            List<int> result = new List<int>();
            foreach (string part in Regex.Split(value ?? String.Empty, "[,\\s]+"))
            {
                int number;
                if (Int32.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out number)) AddUnique(result, number);
            }
            return result;
        }

        private void WriteJsonAtomic(string path, object value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + ".tmp";
            File.WriteAllText(temp, json.Serialize(value), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }

        private Dictionary<string, object> ReadJson(string path)
        {
            try { return json.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8)); }
            catch { return new Dictionary<string, object>(); }
        }

        private static object GetValue(IDictionary<string, object> value, string key)
        {
            object result;
            return value != null && value.TryGetValue(key, out result) ? result : null;
        }

        private static string StringFrom(IDictionary<string, object> value, string key)
        {
            object result = GetValue(value, key);
            return result == null ? String.Empty : Convert.ToString(result, CultureInfo.InvariantCulture);
        }

        private static List<Dictionary<string, object>> AsDictionaryList(object value)
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            IEnumerable enumerable = value as IEnumerable;
            if (enumerable != null && !(value is string)) foreach (object row in enumerable) { Dictionary<string, object> item = row as Dictionary<string, object>; if (item != null) rows.Add(item); }
            return rows;
        }

        private static List<object> ToObjectList(object value)
        {
            List<object> result = new List<object>();
            IEnumerable enumerable = value as IEnumerable;
            if (enumerable != null && !(value is string)) foreach (object item in enumerable) result.Add(item);
            return result;
        }

        private static List<string> ToStringList(object value)
        {
            List<string> result = new List<string>();
            if (value is IEnumerable && !(value is string)) foreach (object item in (IEnumerable)value) AddUnique(result, Convert.ToString(item, CultureInfo.InvariantCulture));
            else if (value is List<string>) result.AddRange((List<string>)value);
            else if (value is string) result.Add((string)value);
            return result;
        }

        private static List<int> ToIntList(object value)
        {
            List<int> result = new List<int>();
            if (value is IEnumerable && !(value is string)) foreach (object item in (IEnumerable)value) { int i; if (Int32.TryParse(Convert.ToString(item, CultureInfo.InvariantCulture), out i)) AddUnique(result, i); }
            else if (value is List<int>) result.AddRange((List<int>)value);
            else if (value is int) result.Add((int)value);
            return result;
        }

        private static Dictionary<string, object> CloneDictionary(IDictionary<string, object> source)
        {
            Dictionary<string, object> clone = new Dictionary<string, object>(StringComparer.Ordinal);
            if (source != null) foreach (KeyValuePair<string, object> pair in source) clone[pair.Key] = pair.Value;
            return clone;
        }

        private static Dictionary<string, object> CloneAgency(Dictionary<string, object> agency)
        {
            Dictionary<string, object> clone = CloneDictionary(agency);
            clone["vehicles"] = new List<string>();
            return clone;
        }

        private static string SafeId(string value)
        {
            string result = Regex.Replace((value ?? String.Empty).ToLowerInvariant(), "[^a-z0-9_-]+", "-").Trim('-');
            return String.IsNullOrEmpty(result) ? "unknown" : result;
        }

        private static void AddUnique<T>(List<T> list, T value)
        {
            if (!list.Contains(value)) list.Add(value);
        }

        private static void AddAll<T>(List<T> target, List<T> values)
        {
            if (values != null) foreach (T value in values) AddUnique(target, value);
        }

        private static List<string> ReadPluginInventory(string gamePath = null)
        {
            List<string> files = new List<string>();
            try
            {
                string pluginDir = Path.Combine(gamePath ?? String.Empty, "plugins", "LSPDFR");
                if (!Directory.Exists(pluginDir)) return files;
                foreach (string file in Directory.GetFiles(pluginDir, "*.dll")) files.Add(Path.GetFileNameWithoutExtension(file));
            }
            catch { }
            return files.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private List<string> ReadPluginInventory()
        {
            return ReadPluginInventory(gameRoot);
        }

        private static Dictionary<string, object> CountRpfArchives(string root)
        {
            int count = 0;
            List<string> sample = new List<string>();
            WalkRpf(root, root, 0, ref count, sample);
            return new Dictionary<string, object> { { "count", count }, { "sample", sample } };
        }

        private static void WalkRpf(string root, string current, int depth, ref int count, List<string> sample)
        {
            if (depth > 8) return;
            try
            {
                foreach (string file in Directory.GetFiles(current))
                    if (String.Equals(Path.GetExtension(file), ".rpf", StringComparison.OrdinalIgnoreCase))
                    { count++; if (sample.Count < 24) sample.Add(RelativePath(root, file)); }
                foreach (string directory in Directory.GetDirectories(current)) WalkRpf(root, directory, depth + 1, ref count, sample);
            }
            catch { }
        }

        private static List<string> FindFiles(string root, Regex filename, int depthLimit)
        {
            List<string> result = new List<string>();
            WalkFiles(root, filename, depthLimit, 0, result);
            return result;
        }

        private static void WalkFiles(string root, Regex filename, int depthLimit, int depth, List<string> found)
        {
            if (depth > depthLimit || !Directory.Exists(root)) return;
            try
            {
                foreach (string file in Directory.GetFiles(root)) if (filename.IsMatch(Path.GetFileName(file))) found.Add(file);
                if (depth < depthLimit) foreach (string directory in Directory.GetDirectories(root)) WalkFiles(directory, filename, depthLimit, depth + 1, found);
            }
            catch { }
        }

        private static string RelativePath(string root, string file)
        {
            Uri rootUri = new Uri(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
            Uri fileUri = new Uri(Path.GetFullPath(file));
            return Uri.UnescapeDataString(rootUri.MakeRelativeUri(fileUri).ToString()).Replace('/', Path.DirectorySeparatorChar);
        }

        private sealed class ParsedAgencies
        {
            internal readonly List<Dictionary<string, object>> Agencies = new List<Dictionary<string, object>>();
            internal readonly List<Dictionary<string, object>> Vehicles = new List<Dictionary<string, object>>();
            internal readonly Dictionary<string, Dictionary<string, object>> VehicleById = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
        }
    }
}
