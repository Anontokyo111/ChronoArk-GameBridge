using System;
using System.Collections.Generic;

namespace ChronoArkGameBridge
{
    /// <summary>
    /// Structured event record for Phase 1.4 observability and prediction auditing.
    /// </summary>
    internal sealed class BridgeEventDto
    {
        public long eventId;
        public long sequence;
        public long timestamp;
        public string eventType;
        public string relatedCommandId;
        public string beforeStateHash;
        public string afterStateHash;
        public string source;
        public string integrityStatus;
        public string summary;

        internal BridgeEventDto Clone()
        {
            return new BridgeEventDto
            {
                eventId = eventId,
                sequence = sequence,
                timestamp = timestamp,
                eventType = eventType,
                relatedCommandId = relatedCommandId,
                beforeStateHash = beforeStateHash,
                afterStateHash = afterStateHash,
                source = source,
                integrityStatus = integrityStatus,
                summary = summary
            };
        }
    }

    internal sealed class EventFeedDto
    {
        public int protocolVersion = BridgeProtocol.ProtocolVersion;
        public long latestEventId;
        public List<BridgeEventDto> events = new List<BridgeEventDto>();
    }

    /// <summary>
    /// Thread-safe bounded ring buffer of key battle/command lifecycle events.
    /// </summary>
    internal sealed class BridgeEventLog
    {
        private const int MaxEvents = 300;
        private const long UnixEpochTicks = 621355968000000000L;

        private readonly object gate = new object();
        private readonly Queue<BridgeEventDto> buffer = new Queue<BridgeEventDto>();
        private long nextEventId;

        internal BridgeEventDto Record(
            long sequence,
            string eventType,
            string relatedCommandId,
            string beforeStateHash,
            string afterStateHash,
            string source,
            string integrityStatus,
            string summary)
        {
            lock (gate)
            {
                long id = ++nextEventId;
                var ev = new BridgeEventDto
                {
                    eventId = id,
                    sequence = sequence,
                    timestamp = (DateTime.UtcNow.Ticks - UnixEpochTicks) / 10000L,
                    eventType = eventType,
                    relatedCommandId = relatedCommandId,
                    beforeStateHash = beforeStateHash,
                    afterStateHash = afterStateHash,
                    source = source,
                    integrityStatus = integrityStatus ?? "OK",
                    summary = summary
                };
                buffer.Enqueue(ev);
                while (buffer.Count > MaxEvents)
                {
                    buffer.Dequeue();
                }
                return ev.Clone();
            }
        }

        internal EventFeedDto GetSince(long sinceEventId, long sinceSequence)
        {
            lock (gate)
            {
                var feed = new EventFeedDto
                {
                    latestEventId = nextEventId
                };
                foreach (BridgeEventDto ev in buffer)
                {
                    if (ev.eventId > sinceEventId && ev.sequence >= sinceSequence)
                    {
                        feed.events.Add(ev.Clone());
                    }
                }
                return feed;
            }
        }
    }
}
