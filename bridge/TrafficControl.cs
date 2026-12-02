using System;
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
            var data = new Dictionary<string, object> { { "subjectId", ped.Handle.ToString() } };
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

        internal static Dictionary<string, object> Run(string action, string subjectId, out string message)
        {
            Ped ped = Subject();
            if (ped == null) throw new InvalidOperationException("Aucun individu contrôlé à moins de 12 m.");
            string id = ped.Handle.ToString();
            if (action != "control.inspect" && !String.Equals(id, subjectId, StringComparison.Ordinal))
                throw new InvalidOperationException("Le contrôle a changé. Relève de nouveau l’identité.");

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
