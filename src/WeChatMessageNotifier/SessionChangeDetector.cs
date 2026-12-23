using System;
using System.Collections.Generic;
using System.Linq;

namespace WeChatMessageNotifier
{
    // UIA exposes observations, not WeChat message IDs. Deduplicate unchanged
    // observations per conversation; never blacklist message text for a period.
    internal sealed class SessionChangeDetector
    {
        internal static readonly TimeSpan MissingSessionRetention = TimeSpan.FromHours(6);
        internal const int MaximumRetainedSessions = 500;
        private readonly Dictionary<string, State> previous = new Dictionary<string, State>(StringComparer.Ordinal);
        private readonly string runId = Guid.NewGuid().ToString("N");
        private long sequence;
        private bool initialized;
        private DateTime baselineTime;
        internal int LastOutgoingSuppressedCount { get { return 0; } }
        internal int LastUnchangedCount { get; private set; }
        internal int RetainedSessionCount { get { return previous.Count; } }

        internal void Reset()
        {
            previous.Clear();
            initialized = false;
        }

        internal IList<ChatSession> Update(IList<ChatSession> current, DateTime now)
        {
            return Update(current, now, false);
        }

        internal IList<ChatSession> Update(IList<ChatSession> current, DateTime now, bool isWeChatForeground)
        {
            return Update(current, now, isWeChatForeground, true);
        }

        internal IList<ChatSession> Update(IList<ChatSession> current, DateTime now,
            bool isWeChatForeground, bool allowNewSessions)
        {
            var result = new List<ChatSession>();
            LastUnchangedCount = 0;
            // Clock fields have minute precision, so compare new rows against
            // a minute watermark rather than discarding same-minute arrivals.
            if (!initialized && current.Count > 0) baselineTime = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMinute));
            foreach (var session in current)
            {
                State old;
                var known = previous.TryGetValue(session.SessionKey, out old);
                var summaryChanged = known && !string.Equals(old.Session.Signature, session.Signature, StringComparison.Ordinal);
                var delta = known && old.LastKnownUnread >= 0 && session.UnreadCount >= 0
                    ? session.UnreadCount - old.LastKnownUnread : 0;
                var timeAdvanced = known && TimestampAdvanced(old.Session.Timestamp, session.Timestamp, now);
                DateTime timestamp;
                var newAndFresh = !known && allowNewSessions && session.UnreadCount != 0 &&
                    SessionParser.TryGetTimestamp(session.Timestamp, now, out timestamp) &&
                    timestamp >= baselineTime && timestamp <= now.AddMinutes(1);
                var changed = known ? delta > 0 || summaryChanged || timeAdvanced : newAndFresh;
                if (initialized && changed)
                {
                    // Neither selection nor a text prefix proves message direction.
                    var notification = session.Copy();
                    notification.EventId = runId + "-" + (++sequence).ToString();
                    notification.NewMessageCount = delta > 0 ? (int?)delta : null;
                    notification.ChangeEvidence = !known ? "NewRecentUnread" :
                        delta > 0 ? "UnreadIncrease" : summaryChanged ? "SummaryChanged" : "TimeAdvanced";
                    result.Add(notification);
                }
                else if (known && !changed) LastUnchangedCount++;
                previous[session.SessionKey] = new State
                {
                    Session = session.Copy(), LastSeen = now,
                    LastKnownUnread = session.UnreadCount >= 0 ? session.UnreadCount : known ? old.LastKnownUnread : -1
                };
            }
            // Empty/partial scans preserve baselines for virtualized rows.
            foreach (var key in previous.Where(x => now - x.Value.LastSeen > MissingSessionRetention)
                .Select(x => x.Key).ToArray()) previous.Remove(key);
            foreach (var key in previous.OrderByDescending(x => x.Value.LastSeen)
                .Skip(MaximumRetainedSessions).Select(x => x.Key).ToArray()) previous.Remove(key);
            if (current.Count > 0) initialized = true;
            return result.OrderBy(x => x.Position).ToList();
        }

        private static bool TimestampAdvanced(string oldValue, string value, DateTime now)
        {
            // "刚刚" -> HH:mm is a presentation transition, not a new message.
            DateTime oldTime, newTime;
            return !string.Equals(oldValue, "刚刚", StringComparison.Ordinal) &&
                !string.Equals(oldValue, value, StringComparison.Ordinal) &&
                SessionParser.TryGetTimestamp(oldValue, now, out oldTime) &&
                SessionParser.TryGetTimestamp(value, now, out newTime) && newTime > oldTime &&
                newTime <= now.AddMinutes(1) && now - newTime <= TimeSpan.FromMinutes(3);
        }

        private sealed class State
        {
            internal ChatSession Session;
            internal DateTime LastSeen;
            internal int LastKnownUnread;
        }
    }
}
