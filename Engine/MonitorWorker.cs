using System;
using System.Collections.Generic;
using System.Threading;

namespace WeChatMessageNotifier
{
    // Only serialized snapshots cross the private child process pipe. The tray STA never
    // waits for a provider call, including click-to-chat navigation calls.
    internal sealed class MonitorWorker : IDisposable
    {
        private readonly Queue<Action<ReaderHost>> commands = new Queue<Action<ReaderHost>>();
        private readonly AutoResetEvent signal = new AutoResetEvent(false);
        private readonly Thread thread;
        private readonly SynchronizationContext ui;
        private readonly Logger logger;
        private volatile bool stopping;
        private int scanPending;

        internal MonitorWorker(Logger logger, SynchronizationContext ui)
        {
            this.logger = logger; this.ui = ui;
            thread = new Thread(Run) { IsBackground = true, Name = "WeChat UIA monitor" };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }
        internal bool RequestScan(Action<MonitorScan> completed)
        {
            if (Interlocked.CompareExchange(ref scanPending, 1, 0) != 0) return false;
            if (!Post(delegate(ReaderHost monitor)
            {
                var scan = monitor.Scan();
                ui.Post(delegate
                {
                    try { if (!stopping) completed(scan); }
                    finally { Interlocked.Exchange(ref scanPending, 0); }
                }, null);
            })) { Interlocked.Exchange(ref scanPending, 0); return false; }
            return true;
        }
        internal void Activate(ToastActivationRequest request, Action<bool> completed)
        {
            Post(delegate(ReaderHost monitor)
            {
                var success = monitor.ActivateWeChat(request);
                ui.Post(delegate { if (!stopping) completed(success); }, null);
            });
        }
        internal void Reconnect() { Post(delegate(ReaderHost monitor) { monitor.Reconnect(); }); }
        internal void LogStructure() { Post(delegate(ReaderHost monitor) { monitor.LogWindowStructure(); }); }
        private bool Post(Action<ReaderHost> command)
        {
            lock (commands)
            {
                if (stopping || commands.Count >= 16) return false;
                commands.Enqueue(command); signal.Set(); return true;
            }
        }
        private void Run()
        {
            try
            {
                using (var monitor = new ReaderHost(logger))
                while (!stopping)
                {
                    signal.WaitOne();
                    while (!stopping)
                    {
                        Action<ReaderHost> command;
                        lock (commands) { if (commands.Count == 0) break; command = commands.Dequeue(); }
                        try { command(monitor); }
                        catch (Exception error) { Interlocked.Exchange(ref scanPending, 0); logger.Error("UIA worker command failed", error); }
                    }
                }
            }
            finally { signal.Dispose(); }
        }
        public void Dispose()
        {
            lock (commands) { if (stopping) return; stopping = true; commands.Clear(); signal.Set(); }
            // An unresponsive out-of-process UIA provider cannot be safely
            // aborted. Bound shutdown latency; the background thread exits
            // with this process, without blocking tray exit.
            thread.Join(500);
        }
    }
}
