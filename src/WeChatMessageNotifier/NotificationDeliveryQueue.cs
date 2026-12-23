using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace WeChatMessageNotifier
{
    internal enum DeliveryStatus { Submitted, TransientFailure, SystemRestricted, PermanentFailure }

    internal sealed class DeliveryResult
    {
        internal DeliveryStatus Status;
        internal int ErrorCode;
        internal static DeliveryResult Of(DeliveryStatus status, int code = 0)
        { return new DeliveryResult { Status = status, ErrorCode = code }; }

        internal static DeliveryResult FromException(Exception error)
        {
            var code = System.Runtime.InteropServices.Marshal.GetHRForException(error);
            // Only known temporary transport failures are retried. Policy,
            // malformed XML, access denial and unknown failures are terminal.
            var transient = code == unchecked((int)0x800706BA) || code == unchecked((int)0x800706BE) ||
                code == unchecked((int)0x8001010A) || code == unchecked((int)0x800705B4) ||
                code == unchecked((int)0x803E0105) || code == unchecked((int)0x8007000E);
            var restricted = code == unchecked((int)0x80070422);
            return Of(restricted ? DeliveryStatus.SystemRestricted : transient ? DeliveryStatus.TransientFailure :
                DeliveryStatus.PermanentFailure, code);
        }
    }

    // Owned by the tray thread. Native callbacks enqueue outcomes, never mutate
    // queue state from WinRT callback threads. No message data is persisted.
    internal sealed class NotificationDeliveryQueue : IDisposable
    {
        internal const int Capacity = 128;
        internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
        private static readonly int[] RetrySeconds = { 1, 3, 10 };
        private readonly Dictionary<string, Item> items = new Dictionary<string, Item>(StringComparer.Ordinal);
        private readonly ConcurrentQueue<Outcome> outcomes = new ConcurrentQueue<Outcome>();
        private readonly Dictionary<string, DateTime> seenEvents = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly Func<ChatSession, Action<DeliveryResult>, DeliveryResult> submit;
        private readonly Func<ChatSession, bool> allow;
        private readonly RuntimeDiagnostics diagnostics;
        private volatile bool disposed;
        private long sequence;
        internal int WaitingCount { get { return items.Values.Count(x => !x.Submitted); } }
        internal int RetainedCount { get { return items.Count; } }

        internal NotificationDeliveryQueue(Func<ChatSession, Action<DeliveryResult>, DeliveryResult> submit,
            Func<ChatSession, bool> allow, RuntimeDiagnostics diagnostics)
        { this.submit = submit; this.allow = allow; this.diagnostics = diagnostics; }

        internal bool Enqueue(ChatSession session, DateTime now)
        {
            if (disposed) return false;
            Prune(now);
            if (items.ContainsKey(session.EventId) || seenEvents.ContainsKey(session.EventId))
            { diagnostics.Count("EventDuplicates", 1); return false; }
            if (WaitingCount >= Capacity)
            { diagnostics.Count("QueueOverflow", 1); diagnostics.Trace(session.EventId, "QueueFull"); return false; }
            seenEvents[session.EventId] = now;
            foreach (var id in seenEvents.OrderByDescending(x => x.Value).Skip(512).Select(x => x.Key).ToArray()) seenEvents.Remove(id);
            items.Add(session.EventId, new Item { Session = session.Copy(), Created = now, Due = now, Sequence = ++sequence });
            diagnostics.Trace(session.EventId, "Queued");
            diagnostics.SetWaiting(WaitingCount);
            return true;
        }

        internal void Drain(DateTime now, bool paused)
        {
            if (disposed) return;
            Outcome outcome;
            while (outcomes.TryDequeue(out outcome))
            {
                Item item;
                if (items.TryGetValue(outcome.Id, out item) && item.Attempt == outcome.Attempt && !item.FailureHandled)
                    Apply(item, outcome.Result, now);
            }
            Prune(now);
            if (!paused)
            {
                foreach (var item in items.Values.Where(x => !x.Submitted && x.Due <= now).OrderBy(x => x.Sequence).ToArray())
                {
                    if (item.Attempt > 0 && items.Values.Any(x => x.Submitted && x.Sequence > item.Sequence && x.Session.SessionKey == item.Session.SessionKey))
                    { items.Remove(item.Session.EventId); diagnostics.Count("Superseded", 1); diagnostics.Trace(item.Session.EventId, "CoveredByNewerSubmission"); continue; }
                    if (!allow(item.Session))
                    { items.Remove(item.Session.EventId); diagnostics.Count("Filtered", 1); diagnostics.Trace(item.Session.EventId, "FilteredAtRetry"); continue; }
                    item.Attempt++;
                    item.FailureHandled = false;
                    var attempt = item.Attempt;
                    DeliveryResult result;
                    try
                    {
                        result = submit(item.Session, delegate(DeliveryResult callback)
                        {
                            if (!disposed) outcomes.Enqueue(new Outcome { Id = item.Session.EventId, Attempt = attempt, Result = callback });
                        });
                    }
                    catch (Exception error) { result = DeliveryResult.FromException(error); }
                    Apply(item, result, now);
                }
            }
            diagnostics.SetWaiting(WaitingCount);
        }

        private void Apply(Item item, DeliveryResult result, DateTime now)
        {
            if (result.Status == DeliveryStatus.Submitted)
            {
                item.Submitted = true;
                // Accepted callback tracking is bounded separately from the
                // 128 pending entries, including a burst drained in one tick.
                foreach (var key in items.Where(x => x.Value.Submitted).OrderByDescending(x => x.Value.Sequence)
                    .Skip(Capacity).Select(x => x.Key).ToArray()) items.Remove(key);
                diagnostics.RecordDelivery(false);
                diagnostics.Count("Submitted", 1);
                diagnostics.Trace(item.Session.EventId, "Submitted_BannerUnconfirmed");
                return;
            }
            item.FailureHandled = true;
            diagnostics.RecordDelivery(true);
            item.Submitted = false;
            diagnostics.Count(result.Status == DeliveryStatus.SystemRestricted ? "Restricted" : "Failed", 1);
            diagnostics.Trace(item.Session.EventId, result.Status + "_" + result.ErrorCode.ToString("X8"));
            if (result.Status == DeliveryStatus.TransientFailure && item.Attempt <= RetrySeconds.Length)
            {
                item.Due = now.AddSeconds(RetrySeconds[item.Attempt - 1]);
                diagnostics.Count("RetriesScheduled", 1);
                diagnostics.Trace(item.Session.EventId, "RetryIn" + RetrySeconds[item.Attempt - 1] + "s");
            }
            else
            {
                items.Remove(item.Session.EventId);
                if (result.Status == DeliveryStatus.TransientFailure) diagnostics.Count("Exhausted", 1);
            }
        }

        private void Prune(DateTime now)
        {
            foreach (var id in seenEvents.Where(x => now - x.Value > TimeSpan.FromMinutes(10)).Select(x => x.Key).ToArray()) seenEvents.Remove(id);
            foreach (var item in items.Values.Where(x => now - x.Created >= Lifetime).ToArray())
            {
                items.Remove(item.Session.EventId);
                if (!item.Submitted) { diagnostics.Count("Expired", 1); diagnostics.Trace(item.Session.EventId, "Expired"); }
            }
        }

        internal void ClearSession(string key)
        {
            foreach (var item in items.Values.Where(x => x.Session.SessionKey == key).ToArray())
                items.Remove(item.Session.EventId);
            diagnostics.SetWaiting(WaitingCount);
        }
        public void Dispose() { disposed = true; items.Clear(); seenEvents.Clear(); Outcome ignored; while (outcomes.TryDequeue(out ignored)) { } }
        private sealed class Item
        {
            internal ChatSession Session;
            internal DateTime Created, Due;
            internal int Attempt;
            internal long Sequence;
            internal bool Submitted, FailureHandled;
        }
        private sealed class Outcome { internal string Id; internal int Attempt; internal DeliveryResult Result; }
    }
}
