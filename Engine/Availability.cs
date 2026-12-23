using System;
namespace WeChatMessageNotifier {
    internal sealed class Availability {
        private DateTime? lost;
        private bool warned;
        internal bool Observe(MonitorScan scan,DateTime now){
            if(scan.State==ScanState.NotRunning || (scan.SessionCount>0 &&
                (scan.State==ScanState.Complete || scan.State==ScanState.Partial))){
                lost=null;warned=false;return false;
            }
            if(!lost.HasValue)lost=now;
            if(warned || now-lost.Value<TimeSpan.FromSeconds(25))return false;
            warned=true;return true;
        }
    }
}
