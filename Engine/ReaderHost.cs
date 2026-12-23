using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Runtime.Serialization;
using System.Collections.Generic;
namespace WeChatMessageNotifier {
 internal sealed class ReaderHost : IDisposable {
    readonly Logger log;
    readonly SessionChangeDetector history = new SessionChangeDetector();
    Process child;
    string source;
    int empty, failures;
    readonly Stopwatch clock=Stopwatch.StartNew();
    long retry;
    internal ReaderHost(Logger logger){log=logger;}
    static string Encode<T>(T value){
        using(var stream=new MemoryStream()){
            new DataContractSerializer(typeof(T)).WriteObject(stream,value);
            return Convert.ToBase64String(stream.ToArray());
        }
    }
    static T Decode<T>(string data){
        using(var stream=new MemoryStream(Convert.FromBase64String(data)))
            return (T)new DataContractSerializer(typeof(T)).ReadObject(stream);
    }
    internal static int Run(int owner){
        try {
            var parent=Process.GetProcessById(owner);
            new Thread(delegate(){parent.WaitForExit();Environment.Exit(0);}){IsBackground=true}.Start();
            int result=0;
            var reader=new Thread(delegate(){
                try {
                    var ui=new WeChatMonitor(new Logger()){SnapshotOnly=true};
                    string cmd;
                    while((cmd=Console.ReadLine())!=null){
                        if(cmd=="scan"){ui.Poll();Console.WriteLine(Encode(ui.LastScan));}
                        else if(cmd=="timeout-test"){Thread.Sleep(3000);Console.WriteLine("ok");}
                        else if(cmd=="reset"){ui.Reconnect();Console.WriteLine("ok");}
                        else if(cmd=="structure"){ui.LogWindowStructure();Console.WriteLine("ok");}
                        else if(cmd.StartsWith("open ")){Console.WriteLine(ui.ActivateWeChat(Decode<ToastActivationRequest>(cmd.Substring(5)))?"ok":"no");}
                        else break;
                    }
                }catch{result=2;}
            });
            reader.SetApartmentState(ApartmentState.MTA);reader.Start();reader.Join();return result;
        }catch{return 1;}
    }
    string Exchange(string cmd,int limit){
        try{
            if(child==null || child.HasExited){
                Dispose();
                child=Process.Start(new ProcessStartInfo{
                    FileName=System.Reflection.Assembly.GetExecutingAssembly().Location,
                    Arguments="--reader-v4 "+Process.GetCurrentProcess().Id,
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true});
            }
            child.StandardInput.WriteLine(cmd);
            var read=child.StandardOutput.ReadLineAsync();
            if(!read.Wait(limit))throw new TimeoutException();
            if(read.Result==null)throw new EndOfStreamException();
            return read.Result;
        }catch{Dispose();throw;}
    }
    internal MonitorScan Scan(){
        if(clock.ElapsedMilliseconds<retry)return new MonitorScan{State=ScanState.Reconnecting};
        try{
            var s=Decode<MonitorScan>(Exchange("scan",6500));
            if(s.SessionCount>0 && (s.State==ScanState.Complete || s.State==ScanState.Partial)){
                if(source!=s.Source){history.Reset();source=s.Source;}
                var rows=s.Changes.GroupBy(x=>x.SessionKey).Select(g=>g.OrderByDescending(x=>x.UnreadCount).First()).ToList();
                s.Changes=history.Update(rows,DateTime.Now,s.Foreground,true);
                IncomingPolicy.Apply(s);
                s.Unchanged=history.LastUnchangedCount;
                empty=failures=0;
            }else{
                s.Changes=new ChatSession[0];
                if(++empty>=2){Dispose();empty=0;s.Connected=false;}
            }
            return s;
        }catch(Exception ex){
            Dispose();log.Error("Reader restart",ex);
            retry=clock.ElapsedMilliseconds+Math.Min(15000,500L<<Math.Min(5,failures++));
            return new MonitorScan{State=ScanState.Failed};
        }
    }
    internal void Reconnect(){Dispose();retry=0;failures=0;}
    internal void LogWindowStructure(){Exchange("structure",6500);}
    internal bool ActivateWeChat(ToastActivationRequest r){
        try{return Exchange("open "+Encode(r),8000)=="ok";}catch{return false;}
    }
    public void Dispose(){
        var p=child;child=null;
        if(p==null)return;
        try{if(!p.HasExited)p.Kill();p.WaitForExit(800);}catch(InvalidOperationException){}finally{p.Dispose();}
    }
    internal static int Verify(){
        using(var h=new ReaderHost(new Logger())){
            for(int i=0;i<6;i++){
                if(i==2 && h.child!=null){h.child.Kill();h.child.WaitForExit();}
                if(i==4){
                    try{h.Exchange("timeout-test",350);return 4;}catch(TimeoutException){Console.WriteLine("deadline enforced");}
                }
                var s=h.Scan();
                Console.WriteLine("pass={0} state={1} rows={2} changes={3} ms={4:F1} pid={5}",i,s.State,s.SessionCount,s.Changes.Count,s.Milliseconds,h.child==null?0:h.child.Id);
                if(s.SessionCount==0 || (i==0 && s.Changes.Count!=0))return 1;
                Thread.Sleep(1550);
            }
        }
        return 0;
    }
 }
}
