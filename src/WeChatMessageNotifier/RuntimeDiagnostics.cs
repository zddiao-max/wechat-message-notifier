using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;

namespace WeChatMessageNotifier
{
    internal enum ScanState { Waiting, Complete, Partial, Empty, ListUnavailable, Failed, NotRunning, Reconnecting, Suspended }

    [System.Serializable] internal sealed class MonitorScan
    {
        internal IList<ChatSession> Changes = new ChatSession[0];
        internal ScanState State; internal string Source;
        internal bool Connected, Foreground;
        internal int SessionCount, Unchanged, Unconfirmed;
        internal double Milliseconds;
    }

    internal sealed class MonotonicClock
    {
        private readonly DateTime origin = DateTime.UtcNow;
        private readonly Stopwatch elapsed = Stopwatch.StartNew();
        internal DateTime UtcNow { get { return origin + elapsed.Elapsed; } }
    }

    internal sealed class RuntimeDiagnostics
    {
        private readonly object sync = new object();
        private readonly Dictionary<string, long> counters = new Dictionary<string, long>();
        private readonly Queue<string> trace = new Queue<string>();
        private MonitorScan last = new MonitorScan { State = ScanState.Waiting };
        private DateTime lastSuccess, detailedUntil;
        private double scanTotal;
        private long scans;
        private int failures, waiting;
        private int deliveryFailures;
        private DateTime lastSummary;
        internal void Count(string name, int value)
        { lock (sync) { long count; counters.TryGetValue(name, out count); counters[name] = count + value; } }
        internal long Get(string name) { lock (sync) { long value; return counters.TryGetValue(name, out value) ? value : 0; } }
        internal void SetWaiting(int value) { lock (sync) waiting = value; }
        internal void RecordDelivery(bool failed) { lock (sync) deliveryFailures = failed ? deliveryFailures + 1 : 0; }
        internal void SetDetailed(bool enabled)
        { lock (sync) { detailedUntil = enabled ? DateTime.UtcNow.AddMinutes(10) : DateTime.MinValue; if (!enabled) trace.Clear(); } }
        internal void Trace(string id, string stage)
        {
            lock (sync)
            {
                if (DateTime.UtcNow >= detailedUntil) { trace.Clear(); return; }
                // Random run/event IDs only: no names, summary, content hashes,
                // stable contact hashes or UIA names in the trace.
                trace.Enqueue(DateTime.Now.ToString("HH:mm:ss.fff") + " " + (id ?? "scan") + " " + stage);
                while (trace.Count > 512) trace.Dequeue();
            }
        }
        internal void RecordScan(MonitorScan scan)
        {
            lock (sync)
            {
                // Never retain message objects in the diagnostics snapshot.
                last = new MonitorScan { State = scan.State, Connected = scan.Connected, SessionCount = scan.SessionCount, Milliseconds = scan.Milliseconds };
                scans++; scanTotal += scan.Milliseconds;
                failures = scan.State == ScanState.Failed ? failures + 1 : 0;
                if (scan.State == ScanState.Complete || scan.State == ScanState.Partial || scan.State == ScanState.Empty) lastSuccess = DateTime.Now;
                Count("Detected", scan.Changes.Count); Count("Unconfirmed",scan.Unconfirmed);
                Count("UnchangedObservations", scan.Unchanged);
                Trace(null, "Scan_" + scan.State + "_Rows" + scan.SessionCount);
                foreach (var message in scan.Changes) Trace(message.EventId, "Detected_" + message.ChangeEvidence);
            }
        }
        internal string Snapshot(string notificationState)
        {
            lock (sync)
            {
                var text = new StringBuilder();
                if (DateTime.UtcNow >= detailedUntil) trace.Clear();
                text.AppendLine("微信连接（最近扫描）：" + (last.Connected ? "已连接" : "未连接"));
                text.AppendLine("会话读取：" + ScanLabel(last.State) + " · 可读取行 " + last.SessionCount);
                text.AppendLine("最近成功扫描：" + (lastSuccess == DateTime.MinValue ? "尚无" : lastSuccess.ToString("yyyy-MM-dd HH:mm:ss")));
                text.AppendLine("平均扫描耗时：" + (scans == 0 ? 0 : scanTotal / scans).ToString("F1") + " ms · 最近 " + last.Milliseconds.ToString("F1") + " ms");
                text.AppendLine("Windows 通知服务：" + notificationState);
                text.AppendLine("连续失败：扫描 " + failures + " / 通知提交 " + deliveryFailures + " · 等待发送/重试：" + waiting);
                foreach (var item in counters.OrderBy(x => x.Key)) text.AppendLine(CounterLabel(item.Key) + "：" + item.Value);
                text.AppendLine("Submitted 表示系统接受提交；不能确认横幅已显示或用户已阅读。");
                text.AppendLine("Complete 仅指本次 UIA 暴露列表的完整读取，不代表全部历史会话。");
                text.AppendLine("详细诊断：" + (DateTime.UtcNow < detailedUntil ? "开启至 " + detailedUntil.ToLocalTime().ToString("HH:mm:ss") : "关闭"));
                foreach (var line in trace) text.AppendLine(line);
                return text.ToString();
            }
        }
        private static string ScanLabel(ScanState value)
        {
            switch (value)
            {
                case ScanState.Complete: return "完整读取本次暴露的列表";
                case ScanState.Partial: return "部分读取（有不可用行）";
                case ScanState.Empty: return "列表为空";
                case ScanState.ListUnavailable: return "当前页面未暴露会话列表";
                case ScanState.Failed: return "扫描异常";
                case ScanState.NotRunning: return "未检测到微信进程";
                case ScanState.Reconnecting: return "等待重新连接微信窗口";
                case ScanState.Suspended: return "等待解锁或恢复";
                default: return "等待首次扫描";
            }
        }
        private static string CounterLabel(string value)
        {
            switch (value)
            {
                case "Detected": return "识别消息事件";
                case "UnchangedObservations": return "去重：未变化的会话观察";
                case "EventDuplicates": return "去重：重复入队事件";
                case "Unconfirmed": return "未确认来信方向，已跳过";
                case "Filtered": return "规则过滤";
                case "Submitted": return "提交成功（横幅未确认，含重试提交）";
                case "Failed": return "提交失败（含异步失败）";
                case "Restricted": return "系统限制（不重试）";
                case "RetriesScheduled": return "安排重试";
                case "Exhausted": return "重试次数耗尽";
                case "Expired": return "待发送事件过期";
                case "QueueOverflow": return "队列已满未接收";
                case "Superseded": return "由更新的已提交摘要覆盖";
                default: return value;
            }
        }
        internal void Summarize(Logger logger)
        {
            lock (sync)
            {
                if (DateTime.UtcNow - lastSummary < TimeSpan.FromMinutes(1)) return;
                lastSummary = DateTime.UtcNow;
                logger.Info("RuntimeSummary Scans=" + scans + " AvgMs=" + (scans == 0 ? 0 : scanTotal / scans).ToString("F1") +
                    " State=" + last.State + " Detected=" + Get("Detected") + " Submitted=" + Get("Submitted") +
                    " Failed=" + Get("Failed") + " Restricted=" + Get("Restricted") + " Waiting=" + waiting);
                if (Get("QueueOverflow") + Get("Expired") + Get("Exhausted") > 0)
                    logger.Info("DeliveryLossSummary QueueOverflow=" + Get("QueueOverflow") + " Expired=" + Get("Expired") + " Exhausted=" + Get("Exhausted"));
            }
        }
    }
}
