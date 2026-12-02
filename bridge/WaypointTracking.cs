using System;
using System.Collections.Generic;
using Rage;
using Rage.Native;

namespace LSPDFRMobileCommandBridge
{
    internal static class WaypointTracking
    {
        private const int WaypointSprite = 8;
        private const int WaypointRouteSlot = 0;
        private static Vector3? waypoint;
        private static List<float[]> route = new List<float[]>();
        private static DateTime nextSample;
        private static bool reportedError;
        private static bool routeUnavailable;

        internal static Dictionary<string, object> Capture()
        {
            try
            {
                if (!NativeFunction.CallByName<bool>("IS_WAYPOINT_ACTIVE")) return Clear();
                int blip = NativeFunction.CallByName<int>("GET_FIRST_BLIP_INFO_ID", WaypointSprite);
                if (blip == 0 || !NativeFunction.CallByName<bool>("DOES_BLIP_EXIST", blip)) return Clear();
                Vector3 position = NativeFunction.CallByName<Vector3>("GET_BLIP_INFO_ID_COORD", blip);
                if (!IsValid(position)) return Clear();

                DateTime now = DateTime.UtcNow;
                if (!waypoint.HasValue || Distance(waypoint.Value, position) > 1f)
                {
                    waypoint = position;
                    route.Clear();
                    nextSample = now.AddMilliseconds(450);
                }
                else if (!routeUnavailable && now >= nextSample)
                {
                    nextSample = now.AddMilliseconds(1500);
                    var player = Game.LocalPlayer == null ? null : Game.LocalPlayer.Character;
                    if (player != null && player.Exists())
                    {
                        try { SampleRoute(player.Position, position); }
                        catch (Exception ex)
                        {
                            route.Clear();
                            routeUnavailable = true;
                            Bridge.Log("Could not sample the GPS route: " + ex.Message);
                        }
                    }
                }
                return new Dictionary<string, object> {
                    { "x", position.X }, { "y", position.Y }, { "route", route }
                };
            }
            catch (Exception ex)
            {
                if (!reportedError)
                {
                    reportedError = true;
                    Bridge.Log("Could not read the GPS waypoint: " + ex.Message);
                }
                return Clear();
            }
        }

        private static void SampleRoute(Vector3 player, Vector3 destination)
        {
            route.Clear();
            int length = NativeFunction.CallByName<int>("GET_GPS_BLIP_ROUTE_LENGTH");
            float limit = length > 0 ? length : Math.Max(1500f, Distance(player, destination) * 3f);
            limit = Math.Min(24000f, limit);
            float step = Math.Max(8f, limit / 300f);
            Vector3? previous = null;
            for (float distance = 0f; ; distance = Math.Min(distance + step, limit))
            {
                Vector3 point;
                // GET_POS_ALONG_GPS_TYPE_ROUTE reads the player waypoint slot.
                if (!NativeFunction.Natives.xF3162836C28F9DA5<bool>(out point, true, distance, WaypointRouteSlot) || !IsValid(point)) break;
                if (previous.HasValue && Distance(previous.Value, point) < 0.5f) break;
                route.Add(new[] { Round(point.X), Round(point.Y) });
                previous = point;
                if (distance >= limit) break;
            }
        }

        private static float Distance(Vector3 a, Vector3 b)
        {
            float x = a.X - b.X;
            float y = a.Y - b.Y;
            return (float)Math.Sqrt(x * x + y * y);
        }

        private static bool IsValid(Vector3 point)
        {
            return Math.Abs(point.X) < 16384f && Math.Abs(point.Y) < 16384f;
        }

        private static float Round(float coordinate) { return (float)Math.Round(coordinate, 1); }

        private static Dictionary<string, object> Clear()
        {
            waypoint = null;
            route.Clear();
            return null;
        }
    }
}
