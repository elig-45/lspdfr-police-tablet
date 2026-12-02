using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using LSPDFRMobileCommandBridge;

internal static class NativeVehicleCatalogHarness
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static object Get(IDictionary<string, object> value, string key)
    {
        object item;
        return value.TryGetValue(key, out item) ? item : null;
    }

    private static List<Dictionary<string, object>> Rows(object value)
    {
        List<Dictionary<string, object>> result = new List<Dictionary<string, object>>();
        if (value is List<Dictionary<string, object>>) return (List<Dictionary<string, object>>)value;
        foreach (object row in (IEnumerable)value) result.Add((Dictionary<string, object>)row);
        return result;
    }

    public static int Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "LSPDFRNativeCatalog-" + Guid.NewGuid().ToString("N"));
        string game = Path.Combine(root, "game");
        string content = Path.Combine(root, "content");
        string local = Path.Combine(root, "local", "data");
        try
        {
            Require(NativeVehicleCatalog.IsAllowedVehiclePhotoUrl("https://img.gta5-mods.com/q75-w650/images/verified.jpg"), "Verified photo CDN HTTPS URLs must be eligible for background caching.");
            Require(!NativeVehicleCatalog.IsAllowedVehiclePhotoUrl("http://img.gta5-mods.com/images/photo.jpg") &&
                !NativeVehicleCatalog.IsAllowedVehiclePhotoUrl("https://example.com/photo.jpg") &&
                !NativeVehicleCatalog.IsAllowedVehiclePhotoUrl("https://user@img.gta5-mods.com/photo.jpg") &&
                !NativeVehicleCatalog.IsAllowedVehiclePhotoUrl("https://img.gta5-mods.com:444/photo.jpg"), "Photo caching must reject insecure, untrusted or non-standard source URLs.");
            Require(NativeVehicleCatalog.PhotoExtension(new byte[] { 0xff, 0xd8, 0xff, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, "image/jpeg") == ".jpg" &&
                NativeVehicleCatalog.PhotoExtension(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 0, 0, 0, 0 }, "image/webp") == ".png" &&
                NativeVehicleCatalog.PhotoExtension(Encoding.ASCII.GetBytes("not an image"), "image/jpeg") == null, "Cached image type must match its file signature.");
            Directory.CreateDirectory(Path.Combine(game, "lspdfr", "data"));
            Directory.CreateDirectory(Path.Combine(content, "data", "garage-emblems"));
            Directory.CreateDirectory(Path.Combine(local, "emblems"));
            File.WriteAllText(Path.Combine(game, "lspdfr", "data", "agency.xml"),
                "<Agencies>" +
                "<Agency><Name>Los Santos Police Department</Name><ShortName>LSPD</ShortName><ScriptName>lspd</ScriptName><TextureDictionary>police_logo</TextureDictionary><TextureName>lspd_badge</TextureName><Loadouts><Loadout><Name>Patrol</Name><Vehicle livery=\"1,2\" extras=\"3\">police</Vehicle></Loadout></Loadouts></Agency>" +
                "<Agency><Name>LSPD SWAT</Name><ShortName>SWAT</ShortName><ScriptName>lspd_swat</ScriptName><TextureDictionary>police_logo</TextureDictionary><TextureName>lspd_badge</TextureName><Loadout><Name>SWAT</Name><Vehicle>lspd_swat</Vehicle></Loadout></Agency>" +
                "</Agencies>", new UTF8Encoding(false));
            Directory.CreateDirectory(Path.Combine(game, "lspdfr", "data", "custom"));
            File.WriteAllText(Path.Combine(game, "lspdfr", "data", "custom", "agency_custom.xml"),
                "<Agencies><Agency><Name>LSPD Custom</Name><ShortName>LSPD</ShortName><ScriptName>lspd</ScriptName><TextureDictionary>custom_police_logo</TextureDictionary><TextureName>lspd_custom_badge</TextureName></Agency>" +
                "<Agency><Name>Test Custom Agency</Name><ShortName>TCA</ShortName><ScriptName>test_custom_agency</ScriptName><TextureDictionary>missing_logo</TextureDictionary><TextureName>missing_badge</TextureName></Agency></Agencies>", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(content, "data", "garage-sources.json"), "{\"packs\":{},\"photoCandidates\":{},\"agencyCandidates\":{\"test_custom_agency\":{\"image\":\"candidate.webp\",\"source\":\"fixture\",\"credit\":\"candidate\"}}}", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(content, "data", "vanilla-emergency-vehicles.json"),
                "{\"source\":\"fixture\",\"verifiedClass\":\"VC_EMERGENCY\",\"models\":[\"police\",\"lguard\",\"polbuffalo\"],\"fallbackAgencyByModel\":{\"lguard\":\"lslg_ems\"},\"fallbackAgency\":{\"id\":\"gtav_emergency\",\"name\":\"GTA V Emergency\",\"shortName\":\"GTA V\"},\"fallbackCategoriesByModel\":{\"lguard\":[\"emergency\"]}}", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(content, "data", "garage-emblems", "lspd.webp"), "fallback");
            Directory.CreateDirectory(Path.Combine(local, "garage-emblems"));
            File.WriteAllText(Path.Combine(local, "garage-emblems", "candidate.webp"), "candidate");
            File.WriteAllBytes(Path.Combine(local, "emblems", "lspd.webp"), Encoding.ASCII.GetBytes("RIFF0000WEBPVP8 "));
            File.WriteAllText(Path.Combine(local, "emblems", "manifest.json"),
                "{\"schema\":2,\"gamePath\":\"" + game.Replace("\\", "\\\\") + "\",\"entries\":[{\"agencyId\":\"lspd\",\"dictionary\":\"custom_police_logo\",\"textureName\":\"lspd_custom_badge\",\"file\":\"lspd.webp\"}]}");
            File.WriteAllText(Path.Combine(local, "dlc-inventory.json"),
                "{\"gamePath\":\"" + game.Replace("\\", "\\\\") + "\",\"scannedAt\":\"2026-12-02T00:00:00Z\",\"packages\":[{\"name\":\"test_pack\",\"active\":true,\"archiveCount\":1,\"vehicleCount\":2}],\"vehicles\":[{\"id\":\"lspd|police\",\"agencyId\":\"lspd\",\"agencyName\":\"Los Santos Police Department\",\"agencyShortName\":\"LSPD\",\"model\":\"police\",\"spawnId\":\"police\",\"loadouts\":[],\"categories\":[\"patrol\"],\"liveries\":[],\"extras\":[],\"package\":\"test_pack\",\"isDlc\":true,\"spawnable\":true,\"availability\":\"DLC déclaré dans dlclist.xml\"},{\"id\":\"dlc-test_pack|adder\",\"agencyId\":\"dlc-test_pack\",\"agencyName\":\"DLC · test_pack\",\"agencyShortName\":\"test_pack\",\"model\":\"adder\",\"spawnId\":\"adder\",\"loadouts\":[],\"categories\":[\"patrol\"],\"liveries\":[],\"extras\":[],\"package\":\"test_pack\",\"isDlc\":true,\"spawnable\":true,\"availability\":\"DLC déclaré dans dlclist.xml\"}]}");

            NativeVehicleCatalog catalogService = new NativeVehicleCatalog(game, local, content);
            Dictionary<string, object> catalog = catalogService.Get();
            List<Dictionary<string, object>> agencies = Rows(Get(catalog, "agencies"));
            List<Dictionary<string, object>> vehicles = Rows(Get(catalog, "vehicles"));
            Dictionary<string, object> lspdAgency = agencies.Find(row => (string)Get(row, "id") == "lspd");
            Require(lspdAgency != null && agencies.Find(row => (string)Get(row, "id") == "lspd_swat") == null, "SWAT division must be grouped under its agency.");
            Dictionary<string, object> agencyVisual = (Dictionary<string, object>)Get(lspdAgency, "visual");
            Require((string)Get(agencyVisual, "image") == "/emblems/lspd.webp", "Exact native emblem must take priority over bundled fallback; got " + Get(agencyVisual, "image") + " (" + Get(agencyVisual, "credit") + "), url=" + Get(lspdAgency, "emblemUrl") + ", dict=" + Get(lspdAgency, "emblemDictionary") + ", tex=" + Get(lspdAgency, "emblemTextureName") + ".");
            Require((string)Get(lspdAgency, "emblemDictionary") == "custom_police_logo" && (string)Get(lspdAgency, "emblemTextureName") == "lspd_custom_badge", "Custom agency XML must override the native texture reference used for extraction.");
            Dictionary<string, object> noLogoAgency = agencies.Find(row => (string)Get(row, "id") == "test_custom_agency");
            Dictionary<string, object> noLogoVisual = (Dictionary<string, object>)Get(noLogoAgency, "visual");
            Require((string)Get(noLogoVisual, "state") == "missing" && Get(noLogoVisual, "image") == null, "Agencies without an exact texture or bundled patch must use a placeholder instead of an unverified logo candidate.");
            Require(vehicles.Count == 4, "Only configured or known emergency vehicles must be retained, including vanilla fallback models.");
            Require(vehicles.All(row => !String.Equals((string)Get(row, "spawnId"), "adder", StringComparison.OrdinalIgnoreCase)), "Unassigned civilian DLC vehicles must be excluded.");
            Dictionary<string, object> police = vehicles.Find(row => (string)Get(row, "spawnId") == "police");
            Require(police != null && (string)Get(police, "package") == "test_pack" && (bool)Get(police, "isDlc"), "Cached DLC metadata must merge into the configured vehicle.");
            Require(((List<int>)Get(police, "liveries")).Count == 2 && ((List<int>)Get(police, "extras")).Contains(3), "Agency livery and extra metadata must survive the scan.");
            Dictionary<string, object> swat = vehicles.Find(row => (string)Get(row, "spawnId") == "lspd_swat");
            Require(swat != null && (string)Get(swat, "agencyId") == "lspd" && ((List<string>)Get(swat, "units")).Contains("SWAT"), "SWAT division vehicles must stay under LSPD.");
            Dictionary<string, object> lifeguard = vehicles.Find(row => (string)Get(row, "spawnId") == "lguard");
            Require(lifeguard != null && (string)Get(lifeguard, "agencyId") == "lslg_ems", "The vanilla Lifeguard model must be present in its official service group.");
            Dictionary<string, object> vanillaPolice = vehicles.Find(row => (string)Get(row, "spawnId") == "polbuffalo");
            Require(vanillaPolice != null && (string)Get(vanillaPolice, "agencyId") == "gtav_emergency", "Unassigned vanilla emergency vehicles must stay in the GTA V emergency group.");

            JavaScriptSerializer serializer = new JavaScriptSerializer();
            File.WriteAllText(Path.Combine(local, "emblems", "manifest.json"), serializer.Serialize(new Dictionary<string, object>
            {
                { "schema", 2 }, { "gamePath", game + "-other-install" },
                { "entries", new object[] { new Dictionary<string, object> { { "agencyId", "lspd" }, { "dictionary", "custom_police_logo" }, { "textureName", "lspd_custom_badge" }, { "file", "lspd.webp" } } } }
            }));
            Dictionary<string, object> wrongInstallCatalog = new NativeVehicleCatalog(game, local, content).Get();
            Dictionary<string, object> wrongInstallAgency = Rows(Get(wrongInstallCatalog, "agencies")).Find(row => (string)Get(row, "id") == "lspd");
            Dictionary<string, object> wrongInstallVisual = (Dictionary<string, object>)Get(wrongInstallAgency, "visual");
            Require((string)Get(wrongInstallVisual, "image") == "/garage-emblems/lspd.webp", "A cache generated for another game installation must not override the bundled fallback.");
            Console.WriteLine("Native vehicle catalog integration: PASS; agencies=" + agencies.Count + "; vehicles=" + vehicles.Count);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Native vehicle catalog integration: FAIL - " + ex);
            return 1;
        }
        finally
        {
            string tempRoot = Path.GetFullPath(Path.GetTempPath());
            string target = Path.GetFullPath(root);
            if (target.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) && Directory.Exists(target)) Directory.Delete(target, true);
        }
    }
}
