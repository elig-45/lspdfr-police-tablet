using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using LSPD_First_Response.Mod.API;
using LSPD_First_Response.Mod.Callouts;

namespace LSPDFRMobileCommandBridge
{
    internal static class CalloutCatalog
    {
        // LSPDFR 0.4.9695.26411 has StartCallout but no public registry getter.
        // These fields are the singleton and List<Type> used by Functions.RegisterCallout.
        private static readonly Guid VerifiedModule = new Guid("5bc765b3-21f2-45ce-8319-0e9c814302da");
        private static List<Dictionary<string, string>> cached;
        private static DateTime nextRefresh = DateTime.MinValue;

        internal static List<Dictionary<string, string>> Snapshot()
        {
            if (DateTime.UtcNow < nextRefresh) return cached;
            nextRefresh = DateTime.UtcNow.AddSeconds(5);
            try { cached = ReadRegistered(); }
            catch (Exception ex)
            {
                cached = null;
                Bridge.Log("Could not read the LSPDFR callout registry: " + ex.Message);
            }
            return cached;
        }

        private static List<Dictionary<string, string>> ReadRegistered()
        {
            Module module = typeof(Functions).Module;
            if (module.ModuleVersionId != VerifiedModule) return null;

            FieldInfo managerField = module.ResolveField(0x04001854);
            FieldInfo registryField = module.ResolveField(0x040022d8);
            if (!managerField.IsStatic || registryField.IsStatic || registryField.FieldType != typeof(List<Type>)) return null;
            object manager = managerField.GetValue(null);
            if (manager == null || !registryField.DeclaringType.IsInstanceOfType(manager)) return null;
            List<Type> registered = registryField.GetValue(manager) as List<Type>;
            if (registered == null) return null;

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rows = new List<Dictionary<string, string>>();
            foreach (Type callout in registered.ToArray())
            {
                var attribute = callout.GetCustomAttributesData()
                    .FirstOrDefault(item => item.AttributeType == typeof(CalloutInfoAttribute));
                string name = attribute == null || attribute.ConstructorArguments.Count == 0
                    ? null : attribute.ConstructorArguments[0].Value as string;
                if (String.IsNullOrWhiteSpace(name) || !names.Add(name)) continue;
                rows.Add(new Dictionary<string, string>
                {
                    { "name", name },
                    { "pack", callout.Assembly.GetName().Name }
                });
            }
            return rows.OrderBy(row => row["name"], StringComparer.OrdinalIgnoreCase).ToList();
        }

        internal static void Request(string name)
        {
            var rows = ReadRegistered();
            if (rows == null || !rows.Any(row => String.Equals(row["name"], name, StringComparison.Ordinal)))
                throw new InvalidOperationException("Cette intervention n’est plus enregistrée dans LSPDFR.");
            if (Functions.IsCalloutRunning())
                throw new InvalidOperationException("Termine l’intervention en cours avant d’en demander une autre.");
            Functions.StartCallout(name);
        }
    }
}
