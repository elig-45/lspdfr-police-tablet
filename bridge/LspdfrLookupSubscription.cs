using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;

namespace LSPDFRMobileCommandBridge
{
    // Adapts the public LSPDFR lookup events without pinning the bridge to their delegate signature.
    internal sealed class LspdfrLookupSubscription : IDisposable
    {
        private readonly List<KeyValuePair<EventInfo, Delegate>> subscriptions = new List<KeyValuePair<EventInfo, Delegate>>();
        private readonly Action<string> log;
        private bool disposed;

        private LspdfrLookupSubscription(Action<string> logger) { log = logger; }

        internal static LspdfrLookupSubscription Attach(Type apiType, Action<string, object[]> callback, Action<string> logger)
        {
            LspdfrLookupSubscription result = new LspdfrLookupSubscription(logger);
            result.AttachEvent(apiType, "OnVehicleLookedUp", callback);
            result.AttachEvent(apiType, "OnPedLookedUp", callback);
            return result;
        }

        private void AttachEvent(Type apiType, string eventName, Action<string, object[]> callback)
        {
            try
            {
                EventInfo eventInfo = apiType.GetEvent(eventName, BindingFlags.Public | BindingFlags.Static);
                if (eventInfo == null || eventInfo.EventHandlerType == null)
                {
                    WriteLog("LSPDFR lookup event is unavailable: " + eventName);
                    return;
                }

                MethodInfo invoke = eventInfo.EventHandlerType.GetMethod("Invoke");
                ParameterInfo[] signature = invoke == null ? new ParameterInfo[0] : invoke.GetParameters();
                if (invoke == null || invoke.ReturnType != typeof(void))
                {
                    WriteLog("LSPDFR lookup event has an unsupported signature: " + eventName);
                    return;
                }
                ParameterExpression[] parameters = new ParameterExpression[signature.Length];
                List<Expression> values = new List<Expression>();
                for (int i = 0; i < signature.Length; i++)
                {
                    if (signature[i].ParameterType.IsByRef)
                    {
                        WriteLog("LSPDFR lookup event has an unsupported by-ref argument: " + eventName);
                        return;
                    }
                    parameters[i] = Expression.Parameter(signature[i].ParameterType, signature[i].Name);
                    values.Add(Expression.Convert(parameters[i], typeof(object)));
                }

                Action<object[]> adapter = delegate(object[] args)
                {
                    try { callback(eventName, args); }
                    catch (Exception ex) { WriteLog("LSPDFR lookup callback failed for " + eventName + ": " + ex.Message); }
                };
                NewArrayExpression argumentArray = Expression.NewArrayInit(typeof(object), values);
                MethodCallExpression body = Expression.Call(Expression.Constant(adapter), typeof(Action<object[]>).GetMethod("Invoke"), argumentArray);
                Delegate handler = Expression.Lambda(eventInfo.EventHandlerType, body, parameters).Compile();
                eventInfo.AddEventHandler(null, handler);
                subscriptions.Add(new KeyValuePair<EventInfo, Delegate>(eventInfo, handler));
                WriteLog("Subscribed to LSPDFR lookup event: " + eventName);
            }
            catch (Exception ex) { WriteLog("Could not subscribe to LSPDFR lookup event " + eventName + ": " + ex.Message); }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            foreach (KeyValuePair<EventInfo, Delegate> entry in subscriptions)
                try { entry.Key.RemoveEventHandler(null, entry.Value); } catch { }
            subscriptions.Clear();
        }

        private void WriteLog(string message)
        {
            if (log != null) try { log(message); } catch { }
        }
    }
}
