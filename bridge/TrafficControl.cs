using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using LSPD_First_Response.Mod.API;
using Rage;

namespace LSPDFRMobileCommandBridge
{
    internal static class TrafficControl
    {
        private static Type stopThePed;
        private static DateTime nextSnapshot;
        private static Dictionary<string, object> lastSnapshot;
        private static Dictionary<string, object> latestLookup;
        private static readonly ConcurrentQueue<PendingLookup> pendingLookups = new ConcurrentQueue<PendingLookup>();
        private static int pendingLookupCount;

        private sealed class PendingLookup
        {
            internal string EventName;
            internal object[] Arguments;
        }

        internal static Dictionary<string, object> LatestLookup { get { return latestLookup; } }

        internal static void EnqueueLookup(string eventName, object[] arguments)
        {
            if (eventName != "OnVehicleLookedUp" && eventName != "OnPedLookedUp") return;
            if (System.Threading.Interlocked.Increment(ref pendingLookupCount) > 8)
            {
                System.Threading.Interlocked.Decrement(ref pendingLookupCount);
                return;
            }
            pendingLookups.Enqueue(new PendingLookup { EventName = eventName, Arguments = arguments ?? new object[0] });
        }

        internal static List<Dictionary<string, object>> ProcessPendingLookups()
        {
            List<Dictionary<string, object>> records = new List<Dictionary<string, object>>();
            PendingLookup pending;
            int processed = 0;
            while (processed++ < 8 && pendingLookups.TryDequeue(out pending))
            {
                System.Threading.Interlocked.Decrement(ref pendingLookupCount);
                try
                {
                    Dictionary<string, object> record;
                    if (pending.EventName == "OnVehicleLookedUp") record = DescribeLookedUpVehicle(FindVehicle(pending.Arguments) ?? CurrentPulloverVehicle());
                    else
                    {
                        Ped ped = FindPed(pending.Arguments) ?? Subject();
                        record = ped == null ? DescribeLookedUpPersona(pending.Arguments) : Describe(ped, true);
                        if (record != null) record["subjectType"] = "person";
                    }
                    if (record == null)
                    {
                        Bridge.Log("LSPDFR reported " + pending.EventName + " without an accessible live subject; no tablet record was created.");
                        continue;
                    }
                    record["lookupId"] = Guid.NewGuid().ToString("N");
                    record["source"] = "lspdfr-lookup";
                    latestLookup = record;
                    records.Add(record);
                }
                catch (Exception ex) { Bridge.Log("Could not read an LSPDFR lookup result: " + ex.Message); }
            }
            return records;
        }

        private static Type StopThePed()
        {
            if (stopThePed == null)
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly.GetName().Name != "StopThePed") continue;
                    stopThePed = assembly.GetType("StopThePed.API.Functions");
                    break;
                }
            return stopThePed;
        }

        internal static bool StopThePedAvailable { get { return StopThePed() != null; } }
        internal static bool InTrafficStop { get { return Functions.IsPlayerPerformingPullover(); } }

        private static object ReadStopThePed(string name, object entity, Type type)
        {
            Type api = StopThePed();
            MethodInfo method = api == null ? null : api.GetMethod(name, new[] { type });
            return method == null ? null : method.Invoke(null, new[] { entity });
        }

        private static bool Valid(Ped ped, Ped player)
        {
            return ped != null && ped.Exists() && !ped.IsDead && ped.Handle != player.Handle
                && ped.Position.DistanceTo(player.Position) <= 12f;
        }

        private static Ped Subject()
        {
            Ped player = Game.LocalPlayer == null ? null : Game.LocalPlayer.Character;
            if (player == null || !player.Exists() || player.IsDead) return null;
            if (Functions.IsPlayerPerformingPullover())
            {
                Ped suspect = Functions.GetPulloverSuspect(Functions.GetCurrentPullover());
                if (Valid(suspect, player)) return suspect;
            }
            return World.GetAllPeds().Where(ped => Valid(ped, player) &&
                ((Functions.IsPedArrested(ped) && Functions.GetPedArrestingOfficer(ped) == player) ||
                    System.Object.Equals(ReadStopThePed("isPedStopped", ped, typeof(Ped)), true)))
                .OrderBy(ped => ped.Position.DistanceTo(player.Position)).FirstOrDefault();
        }

        internal static Dictionary<string, object> Snapshot()
        {
            if (DateTime.UtcNow < nextSnapshot) return lastSnapshot;
            nextSnapshot = DateTime.UtcNow.AddMilliseconds(1200);
            try
            {
                Ped ped = Subject();
                lastSnapshot = ped == null ? null : Describe(ped, true);
            }
            catch (Exception ex)
            {
                lastSnapshot = null;
                Bridge.Log("Could not read the current traffic stop: " + ex.Message);
            }
            return lastSnapshot;
        }

        private static Dictionary<string, object> Describe(Ped ped, bool includeIdentity)
        {
            var data = new Dictionary<string, object> { { "subjectId", ped.Handle.ToString() }, { "subjectType", "person" } };
            if (includeIdentity)
            {
                var persona = Functions.GetPersonaForPed(ped);
                if (persona != null)
                {
                    data["name"] = persona.FullName;
                    data["forename"] = persona.Forename;
                    data["surname"] = persona.Surname;
                    data["birthDate"] = persona.Birthday.ToString("yyyy-MM-dd");
                    data["gender"] = persona.Gender.ToString();
                    data["wanted"] = persona.Wanted;
                    data["license"] = persona.ELicenseState.ToString();
                    data["citations"] = persona.Citations;
                    data["timesStopped"] = persona.TimesStopped;
                    data["advisory"] = persona.AdvisoryText;
                }
            }
            Vehicle occupied = ped.CurrentVehicle;
            Vehicle vehicle = occupied ?? ped.LastVehicle;
            data["inVehicle"] = occupied != null && occupied.Exists();
            data["arrested"] = Functions.IsPedArrested(ped);
            if (vehicle != null && vehicle.Exists())
            {
                data["plate"] = vehicle.LicensePlate;
                data["model"] = vehicle.Model.Name;
            }
            return data;
        }

        private static Dictionary<string, object> DescribeLookedUpVehicle(Vehicle vehicle)
        {
            if (vehicle == null || !vehicle.Exists()) return null;
            string model = vehicle.Model.Name;
            Dictionary<string, object> data = new Dictionary<string, object>
            {
                { "subjectId", "vehicle:" + vehicle.Handle.ToString() }, { "subjectType", "vehicle" },
                { "plate", vehicle.LicensePlate }, { "model", model }, { "name", model }
            };
            try { data["owner"] = Functions.GetVehicleOwnerName(vehicle); } catch { }
            object registration = ReadStopThePed("getVehicleRegistrationStatus", vehicle, typeof(Vehicle));
            object insurance = ReadStopThePed("getVehicleInsuranceStatus", vehicle, typeof(Vehicle));
            if (registration != null) data["registration"] = Convert.ToString(registration);
            if (insurance != null) data["insurance"] = Convert.ToString(insurance);
            try
            {
                PropertyInfo color = vehicle.GetType().GetProperty("PrimaryColor", BindingFlags.Public | BindingFlags.Instance);
                object value = color == null ? null : color.GetValue(vehicle, null);
                if (value != null) data["vehicleColor"] = value.ToString();
            }
            catch { }
            return data;
        }

        private static Dictionary<string, object> DescribeLookedUpPersona(object[] arguments)
        {
            if (arguments == null) return null;
            object persona = arguments.FirstOrDefault(value => value != null &&
                value.GetType().GetProperty("FullName", BindingFlags.Public | BindingFlags.Instance) != null);
            if (persona == null) return null;
            Dictionary<string, object> data = new Dictionary<string, object>
            {
                { "subjectId", "lookup-person:" + Guid.NewGuid().ToString("N") }, { "subjectType", "person" }
            };
            CopyPersonaProperty(persona, data, "FullName", "name");
            CopyPersonaProperty(persona, data, "Forename", "forename");
            CopyPersonaProperty(persona, data, "Surname", "surname");
            CopyPersonaProperty(persona, data, "Birthday", "birthDate");
            CopyPersonaProperty(persona, data, "Gender", "gender");
            CopyPersonaProperty(persona, data, "Wanted", "wanted");
            CopyPersonaProperty(persona, data, "ELicenseState", "license");
            CopyPersonaProperty(persona, data, "Citations", "citations");
            CopyPersonaProperty(persona, data, "TimesStopped", "timesStopped");
            CopyPersonaProperty(persona, data, "AdvisoryText", "advisory");
            return data.ContainsKey("name") ? data : null;
        }

        private static void CopyPersonaProperty(object source, Dictionary<string, object> target, string propertyName, string fieldName)
        {
            try
            {
                PropertyInfo property = source.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
                object value = property == null ? null : property.GetValue(source, null);
                if (value == null) return;
                if (fieldName == "birthDate" && value is DateTime) value = ((DateTime)value).ToString("yyyy-MM-dd");
                target[fieldName] = value;
            }
            catch { }
        }

        private static Vehicle FindVehicle(object[] arguments)
        {
            if (arguments != null) foreach (object value in arguments)
            {
                Vehicle found = FindVehicle(value, 0);
                if (found != null) return found;
            }
            return null;
        }

        private static Vehicle CurrentPulloverVehicle()
        {
            try
            {
                if (!Functions.IsPlayerPerformingPullover()) return null;
                var pullover = Functions.GetCurrentPullover();
                Ped suspect = pullover == null ? null : Functions.GetPulloverSuspect(pullover);
                if (suspect == null || !suspect.Exists()) return null;
                Vehicle vehicle = suspect.CurrentVehicle;
                return vehicle != null && vehicle.Exists() ? vehicle : suspect.LastVehicle;
            }
            catch { return null; }
        }

        private static Vehicle FindVehicle(object value, int depth)
        {
            if (value == null || depth > 2) return null;
            Vehicle vehicle = value as Vehicle;
            if (vehicle != null && vehicle.Exists()) return vehicle;
            Ped ped = value as Ped;
            if (ped != null && ped.Exists())
            {
                Vehicle occupied = ped.CurrentVehicle;
                if (occupied != null && occupied.Exists()) return occupied;
                Vehicle last = ped.LastVehicle;
                if (last != null && last.Exists()) return last;
            }
            foreach (string name in new[] { "Vehicle", "TargetVehicle", "Entity", "Target", "Subject" })
            {
                object nested = ReadMember(value, name);
                if (nested == null || System.Object.ReferenceEquals(nested, value)) continue;
                vehicle = FindVehicle(nested, depth + 1);
                if (vehicle != null) return vehicle;
            }
            return null;
        }

        private static Ped FindPed(object[] arguments)
        {
            if (arguments != null) foreach (object value in arguments)
            {
                Ped found = FindPed(value, 0);
                if (found != null) return found;
            }
            return null;
        }

        private static Ped FindPed(object value, int depth)
        {
            if (value == null || depth > 2) return null;
            Ped ped = value as Ped;
            if (ped != null && ped.Exists()) return ped;
            foreach (string name in new[] { "Ped", "TargetPed", "Entity", "Target", "Subject" })
            {
                object nested = ReadMember(value, name);
                if (nested == null || System.Object.ReferenceEquals(nested, value)) continue;
                ped = FindPed(nested, depth + 1);
                if (ped != null) return ped;
            }
            return null;
        }

        private static object ReadMember(object source, string name)
        {
            if (source == null) return null;
            try
            {
                Type type = source.GetType();
                PropertyInfo property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                if (property != null && property.GetIndexParameters().Length == 0) return property.GetValue(source, null);
                FieldInfo field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
                return field == null ? null : field.GetValue(source);
            }
            catch { return null; }
        }

        internal static Dictionary<string, object> Run(string action, string subjectId, out string message)
        {
            Ped ped = Subject();
            if (ped == null) throw new InvalidOperationException("Aucun individu contrôlé à moins de 12 m.");
            int requestedHandle;
            bool hasRequestedHandle = Int32.TryParse(subjectId, out requestedHandle);
            if (action != "control.inspect" && hasRequestedHandle && ped.Handle != requestedHandle)
                throw new InvalidOperationException("Le sujet du contrôle a changé depuis l’affichage de la fiche. Actualise la fiche et réessaie.");

            var data = Describe(ped, action == "control.inspect");
            Vehicle vehicle = ped.CurrentVehicle ?? ped.LastVehicle;
            switch (action)
            {
                case "control.inspect":
                    message = "Identité relevée.";
                    break;
                case "control.plate":
                    if (vehicle == null || !vehicle.Exists()) throw new InvalidOperationException("Aucun véhicule associé au contrôle.");
                    data["owner"] = Functions.GetVehicleOwnerName(vehicle);
                    data["registration"] = Convert.ToString(ReadStopThePed("getVehicleRegistrationStatus", vehicle, typeof(Vehicle)));
                    data["insurance"] = Convert.ToString(ReadStopThePed("getVehicleInsuranceStatus", vehicle, typeof(Vehicle)));
                    message = "Plaque vérifiée.";
                    break;
                case "control.cuff":
                    if (ped.CurrentVehicle != null && ped.CurrentVehicle.Exists()) throw new InvalidOperationException("L’individu est encore dans son véhicule.");
                    if (!Functions.IsPedArrested(ped)) Functions.SetPedAsArrested(ped, true, true);
                    message = "Arrestation enregistrée par LSPDFR.";
                    break;
                case "control.exit":
                    if (ped.CurrentVehicle == null || !ped.CurrentVehicle.Exists()) throw new InvalidOperationException("L’individu est déjà hors du véhicule.");
                    ped.Tasks.LeaveVehicle(ped.CurrentVehicle, LeaveVehicleFlags.None);
                    message = "Consigne de sortie du véhicule envoyée.";
                    break;
                case "control.release":
                    if (!Functions.IsPedArrested(ped)) throw new InvalidOperationException("L’individu n’est pas arrêté par LSPDFR.");
                    if (!Functions.ForceClearPedArrestedState(ped, false)) throw new InvalidOperationException("LSPDFR n’a pas libéré l’individu.");
                    message = "Individu libéré par LSPDFR.";
                    break;
                case "control.alcohol":
                case "control.drugs":
                    bool alcohol = action == "control.alcohol";
                    object reading = ReadStopThePed(alcohol ? "isPedAlcoholOverLimit" : "isPedUnderDrugsInfluence", ped, typeof(Ped));
                    if (!(reading is bool)) throw new InvalidOperationException("L’indicateur de Stop The Ped est indisponible.");
                    data[alcohol ? "alcoholOverLimit" : "underDrugsInfluence"] = reading;
                    message = alcohol ? "Indicateur d’alcool lu." : "Indicateur de stupéfiants lu.";
                    break;
                default: throw new InvalidOperationException("Fonction de contrôle inconnue.");
            }
            data["arrested"] = Functions.IsPedArrested(ped);
            nextSnapshot = DateTime.MinValue;
            return data;
        }
    }
}
