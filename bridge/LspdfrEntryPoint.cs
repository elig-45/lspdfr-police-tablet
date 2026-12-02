using System;
using LSPD_First_Response.Mod.API;
using LSPDFRMobileCommandBridge;

namespace LSPDFRMobileCommandLspdfr
{
    public sealed class Main : Plugin
    {
        private static LspdfrLookupSubscription lookupSubscription;

        public override void Initialize()
        {
            Functions.OnOnDutyStateChanged += OnDutyStateChanged;
            Functions.PlayerWentOnDutyFinishedSelection += OnSelectionFinished;
            lookupSubscription = LspdfrLookupSubscription.Attach(typeof(Events), Bridge.QueueLspdfrLookup, Bridge.Log);
            AppDomain.CurrentDomain.DomainUnload += OnDomainUnload;
            Bridge.Start();
        }

        public override void Finally()
        {
            // LSPDFR calls Finally when going off duty and retains this instance.
            Bridge.SetDutyState(false);
        }

        private static void OnDutyStateChanged(bool onDuty)
        {
            Bridge.SetDutyState(onDuty);
        }

        private static void OnSelectionFinished()
        {
            Bridge.SetDutyState(true);
        }

        private static void OnDomainUnload(object sender, EventArgs args)
        {
            Functions.OnOnDutyStateChanged -= OnDutyStateChanged;
            Functions.PlayerWentOnDutyFinishedSelection -= OnSelectionFinished;
            LspdfrLookupSubscription subscription = lookupSubscription;
            lookupSubscription = null;
            if (subscription != null) subscription.Dispose();
            Bridge.Stop();
        }
    }
}
