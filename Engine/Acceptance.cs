using System;
using System.IO;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;
namespace WeChatMessageNotifier {
 internal static class Acceptance {
    internal static int Watch(){
        var logger=new Logger();
        NotificationFilterSettings filters;
        if(!NotificationFilterSettings.TryParse(File.ReadAllText(new SettingsStore(logger).Path),out filters))return 3;
        var time=Stopwatch.StartNew();
        var stats=new RuntimeDiagnostics();
        var ids=new Dictionary<string,int>();
        int sent=0;
        using(var h=new ReaderHost(logger))
        using(var toast=new WindowsNotificationCenter((Action<ToastActivationRequest>)null,logger,false,true))
        using(var queue=new NotificationDeliveryQueue(delegate(ChatSession row,Action<DeliveryResult> failed){
            var res=toast.ShowMessage("acceptance-"+ids[row.SessionKey],row.Kind,"V4 验收 · "+(++sent),"检测到微信会话变化",false,false,row.NewMessageCount,failed);
            Console.WriteLine("toast="+sent+" result="+res.Status);return res;
        },delegate(ChatSession row){return true;},stats)){
            Console.WriteLine("service="+toast.RefreshServiceState());
            for(int i=0;time.Elapsed.TotalMinutes<5;i++){
                var scan=h.Scan();
                if(scan.Unconfirmed>0)Console.WriteLine("suppressed="+scan.Unconfirmed);
                if(i%6==0 || scan.Changes.Count>0)Console.WriteLine("t={0:F1} state={1} rows={2} events={3} ms={4:F0}",time.Elapsed.TotalSeconds,scan.State,scan.SessionCount,scan.Changes.Count,scan.Milliseconds);
                foreach(var row in scan.Changes){
                    if(!ids.ContainsKey(row.SessionKey))ids[row.SessionKey]=ids.Count+1;
                    var d=NotifierApplicationContext.EvaluateNotification(filters,row);
                    Console.WriteLine("channel="+ids[row.SessionKey]+" evidence="+row.ChangeEvidence+" selected="+row.IsSelected+" badge="+(row.UnreadCount>0)+" delta="+row.NewMessageCount+" allow="+d.ShouldDeliver);
                    if(d.ShouldDeliver){row.Kind=d.ResolvedKind;queue.Enqueue(row,DateTime.UtcNow);}
                }
                queue.Drain(DateTime.UtcNow,false);
                Console.Out.Flush();
                if(File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"stop-watch.flag")))break;
                Thread.Sleep(1300);
            }
        }
        return 0;
    }
 }
}
