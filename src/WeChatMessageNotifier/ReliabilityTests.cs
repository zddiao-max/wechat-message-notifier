using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace WeChatMessageNotifier
{
    internal static class ReliabilityTests
    {
        private static int checks;
        private static void Check(bool condition, string name, ICollection<string> failures)
        { checks++; if (!condition) failures.Add("Reliability: " + name); }
        private static ChatSession Row(string preview, int unread, string time = "10:00", int position = 0, string id = "a")
        {
            return SessionParser.Parse("test\n" + preview + "\n" + time + (unread < 0 ? "" : "\n[" + unread + "条]"), position, "session_item_" + id);
        }
        internal static void Run(ICollection<string> failures)
        {
            checks = 0;
            var outage=new Availability();
            var missing=new MonitorScan{State=ScanState.Reconnecting};
            var at=DateTime.UtcNow;
            Check(!outage.Observe(missing,at) && outage.Observe(missing,at.AddSeconds(26)) && !outage.Observe(missing,at.AddMinutes(1)),"one warning per outage",failures);
            outage.Observe(new MonitorScan{SessionCount=3,State=ScanState.Complete},at.AddMinutes(2));
            Check(!outage.Observe(missing,at.AddMinutes(3)) && outage.Observe(missing,at.AddMinutes(4)),"rearm after recovery",failures);
            var openRow=Row("reply",-1);
            openRow.IsSelected=true;
            Check(!IncomingPolicy.Accept(openRow),"selected reply",failures);
            openRow.NewMessageCount=1;
            Check(IncomingPolicy.Accept(openRow),"confirmed unread",failures);
            Check(!IncomingPolicy.Accept(Row("read",0)),"clear unread",failures);
            var prefixed = new SessionChangeDetector();
            var stamp = DateTime.Now;
            var rowA = SessionParser.Parse("demo\n[2条] 相同\n10:00",0,"session_item_demo");
            var rowB = SessionParser.Parse("demo\n[3条]相同\n10:00",0,"session_item_demo");
            var rowC = SessionParser.Parse("demo\n相同\n10:00",0,"session_item_demo");
            Check(rowA.Preview=="相同" && rowA.UnreadCount==2,"inline badge",failures);
            prefixed.Update(new[]{rowA},stamp);
            Check(prefixed.Update(new[]{rowB},stamp.AddSeconds(2)).Count==1,"inline repeat",failures);
            Check(prefixed.Update(new[]{rowC},stamp.AddSeconds(4)).Count==0,"read must not notify",failures);
            var now = new DateTime(2026, 11, 24, 10, 0, 0);
            foreach (var text in new[] { "same", "[图片]", "[动画表情]", "[文件]", "我：对方原文", "You: incoming" })
            {
                var detector = new SessionChangeDetector();
                detector.Update(new[] { Row(text, 0) }, now);
                var one = detector.Update(new[] { Row(text, 1) }, now.AddSeconds(1));
                var two = detector.Update(new[] { Row(text, 2) }, now.AddSeconds(2));
                Check(one.Count == 1 && two.Count == 1 && one[0].EventId != two[0].EventId,
                    "identical content event " + text, failures);
                Check(two[0].NewMessageCount == 1 && detector.Update(new[] { Row(text, 2) }, now.AddSeconds(3)).Count == 0,
                    "stable observation dedup", failures);
            }
            foreach (var counts in new[] { new[] { -1, -1 }, new[] { 2, 2 }, new[] { 3, 1 }, new[] { 0, 0 } })
            {
                var detector = new SessionChangeDetector(); detector.Update(new[] { Row("old", counts[0]) }, now);
                var result = detector.Update(new[] { Row("new", counts[1]) }, now.AddSeconds(1), true);
                Check(result.Count == 1 && !result[0].NewMessageCount.HasValue, "unknown/stale/nonincreasing badge + new summary", failures);
            }
            var delayed = new SessionChangeDetector();
            delayed.Update(new[] { Row("old", 0) }, now);
            Check(delayed.Update(new[] { Row("new", 0) }, now.AddSeconds(1)).Count == 1, "summary before badge", failures);
            Check(delayed.Update(new[] { Row("new", 1) }, now.AddSeconds(2)).Count == 1,
                "independent badge increase must not be swallowed by a lag heuristic", failures);
            var omitted = new SessionChangeDetector(); omitted.Update(new[] { Row("same", 1) }, now);
            omitted.Update(new[] { Row("same", -1) }, now.AddSeconds(1));
            Check(omitted.Update(new[] { Row("same", 2) }, now.AddSeconds(2)).Count == 1, "missing badge retains last explicit count", failures);
            var returningText = new SessionChangeDetector(); returningText.Update(new[] { Row("A", -1) }, now);
            Check(returningText.Update(new[] { Row("B", -1) }, now.AddSeconds(1)).Count == 1 &&
                returningText.Update(new[] { Row("A", -1) }, now.AddSeconds(2)).Count == 1, "A/B/A content is three distinct observations", failures);
            var selected = new SessionChangeDetector(); var selectedOld = Row("old", 0); selectedOld.IsSelected = true;
            selected.Update(new[] { selectedOld }, now, true);
            var selectedNew = Row("You: incoming", 0); selectedNew.IsSelected = true;
            Check(selected.Update(new[] { selectedNew }, now.AddSeconds(1), true).Count == 1, "selected foreground prefix is not proof of outgoing", failures);
            var pinned = new SessionChangeDetector(); pinned.Update(new[] { Row("same", 1, "10:00", 0) }, now);
            Check(pinned.Update(new[] { Row("same", 2, "10:00", 0) }, now.AddSeconds(1)).Count == 1, "pinned row need not move", failures);
            var virtualized = new SessionChangeDetector(); virtualized.Update(new[] { Row("old", 2) }, now);
            virtualized.Update(new ChatSession[0], now.AddSeconds(1));
            virtualized.Update(new[] { Row("other", 9, "昨天", 8, "b") }, now.AddSeconds(2));
            Check(virtualized.Update(new[] { Row("old", 2) }, now.AddSeconds(3)).Count == 0, "scroll/empty scan did not replay", failures);
            Check(virtualized.Update(new[] { Row("new", 1, "10:01", 50, "new") }, now.AddMinutes(1)).Count == 1,
                "new chat below third position", failures);
            Check(virtualized.Update(new[] { Row("fresh unknown badge", -1, "10:01", 50, "unknown-badge") }, now.AddMinutes(1).AddSeconds(10)).Count == 1,
                "new recent row with unknown badge", failures);
            Check(virtualized.Update(new[] { Row("historical", 8, "昨天", 0, "history") }, now.AddMinutes(1)).Count == 0,
                "unseen stale unread is baseline only", failures);
            virtualized.Reset();
            Check(virtualized.Update(new[] { Row("new after restart", 99) }, now.AddMinutes(2)).Count == 0, "restart establishes fresh baseline", failures);
            var time = new SessionChangeDetector(); time.Update(new[] { Row("[图片]", -1, "刚刚") }, now);
            Check(time.Update(new[] { Row("[图片]", -1, "10:00") }, now.AddSeconds(2)).Count == 0, "timestamp presentation only", failures);
            Check(time.Update(new[] { Row("[图片]", -1, "10:01") }, now.AddMinutes(1)).Count == 1, "same image with advancing message time", failures);
            var wake = new SessionChangeDetector(); wake.Update(new[] { Row("same", 1) }, now);
            Check(wake.Update(new[] { Row("same", 4) }, now.AddHours(2)).Count == 1, "resume observes unread delta", failures);
            var bounded = new SessionChangeDetector(); var many = new List<ChatSession>();
            for (var i = 0; i < 700; i++) many.Add(Row("old", 2, "昨天", i, "id" + i));
            bounded.Update(many, now);
            Check(bounded.RetainedSessionCount <= 500, "detector memory bound", failures);

            foreach (var raw in new[] { "test\n[2条]\nhello\n10:01", "test\n10:01\nhello\n[2条]", "test\nhello\n[2条]\n10:01" })
            {
                var row = SessionParser.Parse(raw, 0);
                Check(row.UnreadCount == 2 && row.Preview == "hello" && row.Timestamp == "10:01", "parser field permutation", failures);
            }
            var capped = SessionParser.Parse("test\n10:01\nhello\n[99+条]", 0);
            Check(capped.UnreadCount == -1 && capped.Preview == "hello", "capped badge must not create precise count", failures);
            QueueTests(now, failures);
            Check(WeChatMonitor.ClassifyWindow(new WeChatWindowSnapshot { IsIconic = true, HasStableSessionIdentity = true }, false) == WeChatWindowRole.MainShell,
                "minimized shell identity does not depend on icon rectangle", failures);
            Check(WeChatMonitor.ClassifyWindow(new WeChatWindowSnapshot { IsVisible = false, HasStableSessionIdentity = true }, false) == WeChatWindowRole.MainShell,
                "hidden/small shell with stable session identity", failures);
            Check(WeChatMonitor.ClassifyWindow(new WeChatWindowSnapshot { HasBackButton = true }, false) == WeChatWindowRole.DetachedChat,
                "detached conversation is not a main shell", failures);
            Console.WriteLine("RELIABILITY CHECKS=" + checks + " (synthetic; live WeChat coverage separate)");
        }
        private static ChatSession Event(string id)
        { var result = Row("private body", 1); result.EventId = id; return result; }
        private static void QueueTests(DateTime now, ICollection<string> failures)
        {
            var diag = new RuntimeDiagnostics(); int attempts = 0;
            using (var queue = new NotificationDeliveryQueue(delegate(ChatSession row, Action<DeliveryResult> callback)
            { attempts++; return DeliveryResult.Of(attempts < 4 ? DeliveryStatus.TransientFailure : DeliveryStatus.Submitted); }, row => true, diag))
            {
                queue.Enqueue(Event("retry"), now); queue.Drain(now, false);
                queue.Drain(now.AddMilliseconds(999), false);
                Check(attempts == 1, "retry not early", failures);
                queue.Drain(now.AddSeconds(1), false); queue.Drain(now.AddSeconds(3), false);
                Check(attempts == 2, "second retry waits three seconds", failures);
                queue.Drain(now.AddSeconds(4), false); queue.Drain(now.AddSeconds(13), false);
                Check(attempts == 3, "third retry waits ten seconds", failures);
                queue.Drain(now.AddSeconds(14), false);
                Check(attempts == 4 && queue.WaitingCount == 0 && diag.Get("Submitted") == 1, "retry eventually submitted once", failures);
                Check(!queue.Enqueue(Event("retry"), now.AddSeconds(15)), "same event cannot enqueue twice", failures);
            }
            attempts = 0;
            using (var queue = new NotificationDeliveryQueue((row, callback) => { attempts++; return DeliveryResult.Of(DeliveryStatus.TransientFailure); }, row => true, new RuntimeDiagnostics()))
            {
                queue.Enqueue(Event("exhaust"), now);
                foreach (var seconds in new[] { 0, 1, 4, 14, 60 }) queue.Drain(now.AddSeconds(seconds), false);
                Check(attempts == 4 && queue.WaitingCount == 0, "finite retries", failures);
            }
            foreach (var status in new[] { DeliveryStatus.SystemRestricted, DeliveryStatus.PermanentFailure, DeliveryStatus.Submitted })
            {
                attempts = 0;
                using (var queue = new NotificationDeliveryQueue((row, callback) => { attempts++; return DeliveryResult.Of(status); }, row => true, new RuntimeDiagnostics()))
                {
                    queue.Enqueue(Event("terminal"), now); queue.Drain(now, false); queue.Drain(now.AddSeconds(30), false);
                    Check(attempts == 1, "no retry for " + status + " (including DND accepted submission)", failures);
                }
            }
            Action<DeliveryResult> failed = null; attempts = 0;
            using (var queue = new NotificationDeliveryQueue((row, callback) => { attempts++; failed = callback; return DeliveryResult.Of(DeliveryStatus.Submitted); }, row => true, diag))
            {
                queue.Enqueue(Event("async"), now); queue.Drain(now, false);
                var oldCallback = failed;
                failed(DeliveryResult.Of(DeliveryStatus.TransientFailure)); failed(DeliveryResult.Of(DeliveryStatus.TransientFailure));
                queue.Drain(now.AddMilliseconds(100), false);
                Check(queue.WaitingCount == 1, "asynchronous Failed creates one retry", failures);
                queue.Drain(now.AddMilliseconds(1100), false);
                oldCallback(DeliveryResult.Of(DeliveryStatus.TransientFailure)); queue.Drain(now.AddSeconds(2), false);
                Check(attempts == 2 && queue.WaitingCount == 0, "late callback from old attempt ignored", failures);
                queue.ClearSession("a"); Check(queue.RetainedCount == 0, "activation clears pending/accepted references", failures);
            }
            using (var queue = new NotificationDeliveryQueue((row, callback) => DeliveryResult.Of(DeliveryStatus.Submitted), row => true, diag))
            {
                for (var i = 0; i < 129; i++) queue.Enqueue(Event("capacity" + i), now);
                Check(queue.WaitingCount == 128 && diag.Get("QueueOverflow") == 1, "queue bounded and overflow visible", failures);
                queue.Drain(now, true); Check(queue.WaitingCount == 128, "pause stops submissions", failures);
                queue.Drain(now.AddMinutes(3), false); Check(queue.RetainedCount == 0, "expiry releases message references", failures);
            }
            using (var queue = new NotificationDeliveryQueue((row, callback) => DeliveryResult.Of(DeliveryStatus.Submitted), row => true, diag))
            {
                for (var batch = 0; batch < 4; batch++)
                {
                    for (var i = 0; i < 128; i++) queue.Enqueue(Event("accepted" + batch + "-" + i), now);
                    queue.Drain(now, false);
                }
                Check(queue.RetainedCount <= 128, "accepted callback tracking bounded across bursts", failures);
            }
            attempts = 0;
            using (var queue = new NotificationDeliveryQueue((row, callback) => { attempts++; return DeliveryResult.Of(DeliveryStatus.Submitted); }, row => false, diag))
            { queue.Enqueue(Event("rule"), now); queue.Drain(now, false); Check(attempts == 0, "rules reevaluated before delivery", failures); }
            Action<DeliveryResult> stale = null; var previews = new List<string>();
            using (var queue = new NotificationDeliveryQueue((row, callback) =>
            { previews.Add(row.Preview); if (row.EventId == "older") stale = callback; return DeliveryResult.Of(DeliveryStatus.Submitted); }, row => true, diag))
            {
                var older = Event("older"); older.Preview = "older";
                var newer = Event("newer"); newer.Preview = "newer";
                queue.Enqueue(older, now); queue.Drain(now, false);
                stale(DeliveryResult.Of(DeliveryStatus.TransientFailure)); queue.Drain(now.AddMilliseconds(1), false);
                queue.Enqueue(newer, now.AddMilliseconds(2)); queue.Drain(now.AddMilliseconds(2), false);
                queue.Drain(now.AddSeconds(2), false);
                Check(previews.Count == 2 && previews[1] == "newer", "old retry cannot overwrite newer accepted preview", failures);
            }
            Check(DeliveryResult.FromException(new COMException("sensitive", unchecked((int)0x800706BA))).Status == DeliveryStatus.TransientFailure,
                "RPC unavailable is transient", failures);
            Check(DeliveryResult.FromException(new COMException("sensitive", unchecked((int)0x80070422))).Status == DeliveryStatus.SystemRestricted,
                "disabled service is not retried", failures);
            diag.SetDetailed(true); diag.Trace("random-event", "Allowed");
            Check(!diag.Snapshot("Ready").Contains("private body") && diag.Snapshot("Ready").Contains("random-event"), "anonymous diagnostics", failures);
            diag.SetDetailed(false); Check(!diag.Snapshot("Ready").Contains("random-event"), "disabling detail clears ring", failures);
        }
    }
}
