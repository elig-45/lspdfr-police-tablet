using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;

namespace LSPDFRMobileCommandBridge
{
    // Stop The Ped exposes the actual pedestrian for identity and completed test events.
    // Reflection keeps this bridge optional when Stop The Ped is not installed.
    internal sealed class StopThePedIdentitySubscription : IDisposable
    {
        private readonly List<KeyValuePair<EventInfo, Delegate>> subscriptions = new List<KeyValuePair<EventInfo, Delegate>>();
        private readonly HashSet<string> attached = new HashSet<string>(StringComparer.Ordinal);
        private readonly Action<string, object[]> callback;
        private readonly Action<string> log;
        private readonly object gate = new object();
        private DateTime nextDiscovery;
        private bool disposed;

        internal StopThePedIdentitySubscription(Action<string, object[]> handler, Action<string> logger)
        {
            callback = handler;
            log = logger;
        }

        internal void TryAttach()
        {
            lock (gate)
            {
                if (disposed || attached.Count == 5) return;
                if (DateTime.UtcNow < nextDiscovery) return;
                nextDiscovery = DateTime.UtcNow.AddSeconds(2);
                Type eventsType = null;
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (!String.Equals(assembly.GetName().Name, "StopThePed", StringComparison.OrdinalIgnoreCase)) continue;
                    eventsType = assembly.GetType("StopThePed.API.Events", false);
                    break;
                }
                if (eventsType == null) return;
                AttachEvent(eventsType, "askIdEvent");
                AttachEvent(eventsType, "askDriverLicenseEvent");
                AttachEvent(eventsType, "breathalyzerTestEvent");
                AttachEvent(eventsType, "drugSwabTestEvent");
                AttachEvent(eventsType, "releasePedArrestEvent");
            }
        }

        private void AttachEvent(Type eventsType, string eventName)
        {
            if (attached.Contains(eventName)) return;
            try
            {
                EventInfo eventInfo = eventsType.GetEvent(eventName, BindingFlags.Public | BindingFlags.Static);
                if (eventInfo == null || eventInfo.EventHandlerType == null)
                {
                    attached.Add(eventName);
                    WriteLog("Stop The Ped event is unavailable: " + eventName);
                    return;
                }

                MethodInfo invoke = eventInfo.EventHandlerType.GetMethod("Invoke");
                ParameterInfo[] signature = invoke == null ? new ParameterInfo[0] : invoke.GetParameters();
                if (invoke == null || invoke.ReturnType != typeof(void) || signature.Length != 1 ||
                    signature[0].ParameterType != typeof(Rage.Ped) || signature[0].ParameterType.IsByRef)
                {
                    attached.Add(eventName);
                    WriteLog("Stop The Ped event has an unsupported signature: " + eventName);
                    return;
                }

                ParameterExpression ped = Expression.Parameter(typeof(Rage.Ped), "ped");
                NewArrayExpression args = Expression.NewArrayInit(typeof(object), Expression.Convert(ped, typeof(object)));
                MethodCallExpression body = Expression.Call(Expression.Constant(callback),
                    typeof(Action<string, object[]>).GetMethod("Invoke"), Expression.Constant("StopThePed." + eventName), args);
                Delegate handler = Expression.Lambda(eventInfo.EventHandlerType, body, ped).Compile();
                eventInfo.AddEventHandler(null, handler);
                subscriptions.Add(new KeyValuePair<EventInfo, Delegate>(eventInfo, handler));
                attached.Add(eventName);
                WriteLog("Subscribed to Stop The Ped event: " + eventName);
            }
            catch (Exception ex)
            {
                attached.Add(eventName);
                WriteLog("Could not subscribe to Stop The Ped event " + eventName + ": " + ex.Message);
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                foreach (KeyValuePair<EventInfo, Delegate> entry in subscriptions)
                    try { entry.Key.RemoveEventHandler(null, entry.Value); } catch { }
                subscriptions.Clear();
            }
        }

        private void WriteLog(string message)
        {
            if (log != null) try { log(message); } catch { }
        }
    }
}
