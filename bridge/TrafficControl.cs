using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using LSPD_First_Response.Mod.API;
using Rage;
using Rage.Native;

namespace LSPDFRMobileCommandBridge
{
    internal static class TrafficControl
    {
        private static Type stopThePed;
        private static DateTime nextSnapshot;
        private static Dictionary<string, object> lastSnapshot;
        private static Dictionary<string, object> latestLookup;
        private static readonly object lookupLock = new object();
        private static readonly ConcurrentQueue<PendingLookup> pendingLookups = new ConcurrentQueue<PendingLookup>();
        private static int pendingLookupCount;
        private static DateTime nextDismissalAt = DateTime.MinValue;

        private sealed class PendingLookup
        {
            internal string EventName;
            internal object[] Arguments;
        }

        internal static Dictionary<string, object> LatestLookup
        {
            get { lock (lookupLock) return latestLookup == null ? null : new Dictionary<string, object>(latestLookup); }
        }

        internal static void EnqueueLookup(string eventName, object[] arguments)
        {
            if (eventName != "OnVehicleLookedUp" && eventName != "OnPedLookedUp" &&
                eventName != "StopThePed.askIdEvent" && eventName != "StopThePed.askDriverLicenseEvent" &&
                eventName != "StopThePed.breathalyzerTestEvent" && eventName != "StopThePed.drugSwabTestEvent" &&
                eventName != "StopThePed.releasePedArrestEvent") return;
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
                    Ped portraitPed = null;
                    bool alcoholTest = pending.EventName == "StopThePed.breathalyzerTestEvent";
                    bool drugTest = pending.EventName == "StopThePed.drugSwabTestEvent";
                    bool releaseEvent = pending.EventName == "StopThePed.releasePedArrestEvent";
                    if (pending.EventName == "OnVehicleLookedUp") record = DescribeLookedUpVehicle(FindVehicle(pending.Arguments) ?? CurrentPulloverVehicle());
                    else
                    {
                        Ped eventPed = FindPed(pending.Arguments);
                        if (pending.EventName.StartsWith("StopThePed.", StringComparison.Ordinal) && eventPed == null)
                        {
                            Bridge.Log("Stop The Ped event did not include a live pedestrian; no tablet record was created.");
                            continue;
                        }
                        portraitPed = eventPed ?? Subject();
                        record = portraitPed == null ? DescribeLookedUpPersona(pending.Arguments) : Describe(portraitPed, true);
                        if (record != null) record["subjectType"] = "person";
                    }
                    if (record == null)
                    {
                        Bridge.Log("LSPDFR reported " + pending.EventName + " without an accessible live subject; no tablet record was created.");
                        continue;
                    }
                    record["lookupId"] = Guid.NewGuid().ToString("N");
                    record["source"] = alcoholTest || drugTest ? "lspdfr-test" : releaseEvent ? "lspdfr-interaction" : "lspdfr-lookup";
                    if (pending.EventName.StartsWith("StopThePed.", StringComparison.Ordinal)) record["lookupProvider"] = "stop-the-ped";
                    if (alcoholTest)
                    {
                        object reading = portraitPed == null ? null : ReadStopThePed("isPedAlcoholOverLimit", portraitPed, typeof(Ped));
                        record["alcoholTestStatus"] = reading is bool ? "Test effectué" : "Résultat indisponible";
                        if (reading is bool) record["alcoholTestResult"] = (bool)reading ? "Positif" : "Négatif";
                        record["alcoholTestPending"] = false;
                    }
                    else if (drugTest)
                    {
                        object reading = portraitPed == null ? null : ReadStopThePed("isPedUnderDrugsInfluence", portraitPed, typeof(Ped));
                        record["drugTestStatus"] = reading is bool ? "Test effectué" : "Résultat indisponible";
                        if (reading is bool) record["drugTestResult"] = (bool)reading ? "Positif" : "Négatif";
                        record["drugTestPending"] = false;
                    }
                    else if (releaseEvent)
                    {
                        record["arrested"] = false;
                        record["interactionStatus"] = "Menottes retirées en jeu";
                        record["releasePending"] = false;
                    }
                    lock (lookupLock) latestLookup = record;
                    if (portraitPed != null && !alcoholTest && !drugTest)
                        PedPortraitCapture.Request(portraitPed, Convert.ToString(record["lookupId"]));
                    records.Add(record);
                }
                catch (Exception ex) { Bridge.Log("Could not read an LSPDFR lookup result: " + ex.Message); }
            }
            return records;
        }

        internal static void SetPortrait(string lookupId, string portraitUrl)
        {
            if (String.IsNullOrWhiteSpace(lookupId) || String.IsNullOrWhiteSpace(portraitUrl)) return;
            lock (lookupLock)
            {
                if (latestLookup == null || !String.Equals(Convert.ToString(latestLookup["lookupId"]), lookupId, StringComparison.Ordinal)) return;
                latestLookup["portraitUrl"] = portraitUrl;
            }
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
                    if (Functions.IsPedArrested(ped)) throw new InvalidOperationException("L’individu est déjà arrêté.");
                    if (Functions.IsPedGettingArrested(ped) || Functions.IsPedBeingCuffed(ped)) throw new InvalidOperationException("Le menottage est déjà en cours.");
                    Ped player = Game.LocalPlayer == null ? null : Game.LocalPlayer.Character;
                    Ped partner = FindNearbyPartner(player);
                    if (partner != null && StartPartnerArrest(partner, ped))
                    {
                        data["interactionStatus"] = "Menottage demandé au partenaire";
                        data["interactionActor"] = "partner";
                        message = "Le partenaire s’approche pour menotter l’individu. Le statut changera après l’arrestation réelle.";
                    }
                    else
                    {
                        if (player == null || !player.Exists() || player.IsDead) throw new InvalidOperationException("Le personnage du joueur n’est pas disponible.");
                        if (player.CurrentVehicle != null && player.CurrentVehicle.Exists()) throw new InvalidOperationException("Sors du véhicule et approche-toi de l’individu pour le menotter.");
                        if (player.Position.DistanceTo(ped.Position) > 2.4f)
                            throw new InvalidOperationException("Aucun partenaire n’est disponible. Approche-toi de l’individu avant de demander le menottage.");
                        bool facing = false;
                        try { facing = NativeFunction.CallByName<bool>("IS_ENTITY_FACING_ENTITY", player, ped, 30f); } catch { }
                        if (!facing) throw new InvalidOperationException("Aucun partenaire n’est disponible. Place-toi face à l’individu pour le menotter.");
                        if (!Bridge.BeginPlayerArrestInput(ped)) throw new InvalidOperationException("GTA V doit être au premier plan et le contrôle du personnage disponible.");
                        data["interactionStatus"] = "Action de menottage déclenchée par le joueur";
                        data["interactionActor"] = "player";
                        message = "Action de menottage LSPDFR déclenchée. Le statut changera uniquement si l’arrestation aboutit en jeu.";
                    }
                    break;
                case "control.dismiss":
                    if (Functions.IsPedArrested(ped) || Functions.IsPedGettingArrested(ped) || Functions.IsPedBeingCuffed(ped))
                        throw new InvalidOperationException("Libère d’abord l’individu avant de le renvoyer.");
                    if (DateTime.UtcNow < nextDismissalAt) throw new InvalidOperationException("Le départ de l’individu est déjà en cours.");
                    DismissPed(ped);
                    nextDismissalAt = DateTime.UtcNow.AddSeconds(4);
                    data["dismissPending"] = true;
                    data["interactionStatus"] = "Départ demandé";
                    message = ped.CurrentVehicle != null && ped.CurrentVehicle.Exists() && ped.CurrentVehicle.Driver != null &&
                        ped.CurrentVehicle.Driver.Exists() && ped.CurrentVehicle.Driver.Handle == ped.Handle
                        ? "L’individu quitte les lieux au volant."
                        : ped.CurrentVehicle != null && ped.CurrentVehicle.Exists()
                            ? "L’individu sort du véhicule puis s’éloigne à pied."
                            : "L’individu s’éloigne à pied.";
                    break;
                case "control.exit":
                    if (ped.CurrentVehicle == null || !ped.CurrentVehicle.Exists()) throw new InvalidOperationException("L’individu est déjà hors du véhicule.");
                    ped.Tasks.LeaveVehicle(ped.CurrentVehicle, LeaveVehicleFlags.None);
                    message = "Consigne de sortie du véhicule envoyée.";
                    break;
                case "control.release":
                    if (!Functions.IsPedArrested(ped)) throw new InvalidOperationException("L’individu n’est pas arrêté par LSPDFR.");
                    data["releasePending"] = true;
                    data["interactionStatus"] = "Libération à effectuer en jeu";
                    message = "Effectue la libération avec l’interaction réelle de Stop The Ped en jeu. La tablette se mettra à jour après l’événement de libération.";
                    break;
                case "control.alcohol":
                case "control.drugs":
                    bool alcohol = action == "control.alcohol";
                    if (!StopThePedAvailable) throw new InvalidOperationException("Stop The Ped n’est pas chargé.");
                    string pendingField = alcohol ? "alcoholTestPending" : "drugTestPending";
                    string statusField = alcohol ? "alcoholTestStatus" : "drugTestStatus";
                    data[pendingField] = true;
                    data[statusField] = "À effectuer en jeu";
                    message = alcohol
                        ? "Approche-toi de l’individu et effectue le Breathalyzer Test dans Stop The Ped. Le résultat réel apparaîtra après le test."
                        : "Approche-toi de l’individu et effectue le Drug Swab Test dans Stop The Ped. Le résultat réel apparaîtra après le test.";
                    break;
                default: throw new InvalidOperationException("Fonction de contrôle inconnue.");
            }
            data["arrested"] = Functions.IsPedArrested(ped);
            nextSnapshot = DateTime.MinValue;
            return data;
        }

        private static Ped FindNearbyPartner(Ped player)
        {
            if (player == null || !player.Exists()) return null;
            try
            {
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type api = assembly.GetType("UltimateBackup.API.Functions", false);
                    if (api == null) continue;
                    MethodInfo find = api.GetMethods(BindingFlags.Public | BindingFlags.Static)
                        .FirstOrDefault(method => method.Name == "getLocalPatrolPed" && method.ReturnType == typeof(Ped) &&
                            method.GetParameters().Length == 2 && method.GetParameters()[0].ParameterType == typeof(Vector3) &&
                            method.GetParameters()[1].ParameterType == typeof(float));
                    MethodInfo isBackup = api.GetMethods(BindingFlags.Public | BindingFlags.Static)
                        .FirstOrDefault(method => method.Name == "isUltimateBackupCop" && method.ReturnType == typeof(bool) &&
                            method.GetParameters().Length == 1 && method.GetParameters()[0].ParameterType == typeof(Ped));
                    if (find == null || isBackup == null) return null;
                    Ped candidate = find.Invoke(null, new object[] { player.Position, 18f }) as Ped;
                    if (candidate == null || !candidate.Exists() || candidate.IsDead || candidate.Handle == player.Handle ||
                        candidate.Position.DistanceTo(player.Position) > 20f || !Convert.ToBoolean(isBackup.Invoke(null, new object[] { candidate }))) return null;
                    return candidate;
                }
            }
            catch (Exception ex) { Bridge.Log("Could not find an Ultimate Backup partner for the control action: " + ex.Message); }
            return null;
        }

        private static bool StartPartnerArrest(Ped partner, Ped suspect)
        {
            try
            {
                LHandle handle = Functions.StartPedArrestPed(partner, suspect, true);
                PropertyInfo result = handle == null ? null : handle.GetType().GetProperty("Object", BindingFlags.Public | BindingFlags.Instance);
                return result != null && result.GetValue(handle, null) != null;
            }
            catch (Exception ex)
            {
                Bridge.Log("LSPDFR could not start the partner arrest interaction: " + ex.Message);
                return false;
            }
        }

        private static void DismissPed(Ped ped)
        {
            Vehicle vehicle = ped.CurrentVehicle;
            LHandle pullover = null;
            if (Functions.IsPlayerPerformingPullover())
            {
                pullover = Functions.GetCurrentPullover();
                Ped pulloverSuspect = pullover == null ? null : Functions.GetPulloverSuspect(pullover);
                if (pulloverSuspect != null && pulloverSuspect.Exists() && pulloverSuspect.Handle == ped.Handle)
                    Functions.RemovePedFromPullover(pullover, ped, true);
                else pullover = null;
            }
            if (pullover == null && Functions.IsPedStoppedByPlayer(ped)) Functions.SetPedAsStopped(ped, false);

            if (vehicle != null && vehicle.Exists())
            {
                Ped driver = vehicle.Driver;
                if (driver != null && driver.Exists() && driver.Handle == ped.Handle)
                {
                    NativeFunction.CallByName<int>("TASK_VEHICLE_DRIVE_WANDER", ped, vehicle, 8f, 786603);
                    return;
                }

                ped.Tasks.LeaveVehicle(vehicle, LeaveVehicleFlags.None);
                GameFiber.StartNew(delegate
                {
                    DateTime deadline = DateTime.UtcNow.AddSeconds(8);
                    while (DateTime.UtcNow < deadline && ped.Exists() && !ped.IsDead)
                    {
                        Vehicle occupied = ped.CurrentVehicle;
                        if (occupied == null || !occupied.Exists()) break;
                        GameFiber.Sleep(150);
                    }
                    if (!ped.Exists() || ped.IsDead) return;
                    Vehicle remainingVehicle = ped.CurrentVehicle;
                    if (remainingVehicle != null && remainingVehicle.Exists()) return;
                    if (Functions.IsPedStoppedByPlayer(ped)) Functions.SetPedAsStopped(ped, false);
                    NativeFunction.CallByName<int>("TASK_WANDER_STANDARD", ped, 10f, 10);
                }, "LSPDFR Mobile Command Dismiss Ped");
                return;
            }

            NativeFunction.CallByName<int>("TASK_WANDER_STANDARD", ped, 10f, 10);
        }
    }
}
