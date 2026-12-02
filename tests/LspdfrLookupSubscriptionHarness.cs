using System;
using System.Collections.Generic;
using LSPDFRMobileCommandBridge;

internal static class LspdfrLookupSubscriptionHarness
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static int Main()
    {
        try
        {
            List<string> received = new List<string>();
            using (LspdfrLookupSubscription.Attach(typeof(FakeLookupEvents), (name, args) =>
            {
                received.Add(name + ":" + args.Length);
            }, null))
            {
                FakeLookupEvents.RaiseVehicleLookup();
                FakeLookupEvents.RaisePedLookup();
                Require(received.Count == 2, "Both lookup event handlers should reach the bridge callback.");
                Require(received.Contains("OnVehicleLookedUp:0"), "The zero-argument LSPDFR vehicle lookup event was not adapted.");
                Require(received.Contains("OnPedLookedUp:2"), "The event adapter did not preserve event arguments.");
            }
            FakeLookupEvents.RaiseVehicleLookup();
            FakeLookupEvents.RaisePedLookup();
            Require(received.Count == 2, "Disposing the subscription should remove every event handler.");
            Console.WriteLine("LSPDFR lookup event adapter: PASS; zero-argument event, event arguments, unsubscribe.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("LSPDFR lookup event adapter: FAIL - " + exception);
            return 1;
        }
    }

    private static class FakeLookupEvents
    {
        public static event Action OnVehicleLookedUp;
        public static event EventHandler OnPedLookedUp;

        internal static void RaiseVehicleLookup()
        {
            Action handler = OnVehicleLookedUp;
            if (handler != null) handler();
        }

        internal static void RaisePedLookup()
        {
            EventHandler handler = OnPedLookedUp;
            if (handler != null) handler(null, EventArgs.Empty);
        }
    }
}
