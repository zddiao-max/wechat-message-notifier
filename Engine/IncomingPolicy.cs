using System;
using System.Collections.Generic;
namespace WeChatMessageNotifier {
    // UIA row changes are observations. Do not promote a local edit or a read
    // transition in the open chat to a notification without unread evidence.
    internal sealed class IncomingPolicy {
        internal static bool Accept(ChatSession row){
            if(row.NewMessageCount.GetValueOrDefault()>0)return true;
            if(row.IsSelected && row.UnreadCount<=0)return false;
            if(row.UnreadCount==0)return false;
            return true;
        }
        internal static void Apply(MonitorScan scan){
            var incoming=new List<ChatSession>();
            foreach(var row in scan.Changes){
                if(Accept(row))incoming.Add(row);
                else scan.Unconfirmed++;
            }
            scan.Changes=incoming;
        }
    }
}
