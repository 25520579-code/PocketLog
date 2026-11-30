using System.Collections.Concurrent;
using System.Net;
using PocketLog.Shared;

namespace PocketLog.Server.Linux
{
    public enum PacketRateDecision
    {
        Allow,
        DropThrottled,
        DisconnectFlooder
    }

    /// <summary>
    /// Thread-safe connection cap and sliding-window anti-spam limiter designed for low-memory Linux VMs.
    /// </summary>
    public sealed class ServerRateLimiter
    {
        private sealed class WindowBucket
        {
            public readonly object Sync = new();
            public readonly Queue<long> TimestampsMs = new();
            public long LastSeenMs;
            public int StrikeCount;
        }

        private readonly int maxTotalConnections;
        private readonly int maxConnectionsPerIp;
        private readonly ConcurrentDictionary<string, int> activePerIp = new();
        private readonly ConcurrentDictionary<string, WindowBucket> buckets = new();
        private int totalActiveConnections;
        private int cleanupTick;

        public ServerRateLimiter(int? maxTotalConnections = null, int? maxConnectionsPerIp = null)
        {
            this.maxTotalConnections = maxTotalConnections
                ?? ReadEnvPositiveInt("POCKETLOG_MAX_CONN", 200);
            this.maxConnectionsPerIp = maxConnectionsPerIp
                ?? ReadEnvPositiveInt("POCKETLOG_MAX_CONN_PER_IP", 16);
        }

        private static int ReadEnvPositiveInt(string name, int fallback)
        {
            return int.TryParse(Environment.GetEnvironmentVariable(name), out int val) && val > 0 ? val : fallback;
        }

        public static string NormalizeIp(IPAddress? ip)
        {
            if (ip == null) return "unknown";
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            return ip.ToString();
        }

        public bool TryAcquireConnection(string ip)
        {
            long now = Environment.TickCount64;
            SweepIfNeeded(now);

            // Prevent tight-loop reconnect / TLS-handshake CPU floods from a single IP (e.g. > 30 accepts / 10s)
            if (!CheckWindow($"accept:{ip}", limit: 30, windowMs: 10_000, nowMs: now, out _))
            {
                return false;
            }

            if (buckets.TryGetValue($"hs_fail:{ip}", out var hsBucket))
            {
                lock (hsBucket.Sync)
                {
                    PruneExpired(hsBucket, now, 30_000);
                    if (hsBucket.TimestampsMs.Count >= 20)
                    {
                        return false;
                    }
                }
            }

            int nextTotal = Interlocked.Increment(ref totalActiveConnections);
            if (nextTotal > maxTotalConnections)
            {
                Interlocked.Decrement(ref totalActiveConnections);
                return false;
            }

            int perIp = activePerIp.AddOrUpdate(ip, 1, (_, cur) => cur + 1);
            if (perIp > maxConnectionsPerIp)
            {
                ReleaseConnection(ip);
                return false;
            }
            return true;
        }

        public bool RecordHandshakeFailureShouldLog(string ip)
        {
            long now = Environment.TickCount64;
            CheckWindow($"hs_fail:{ip}", limit: 20, windowMs: 30_000, nowMs: now, out _);
            return CheckWindow($"hs_log:{ip}", limit: 3, windowMs: 15_000, nowMs: now, out _);
        }

        public bool ShouldLogReject(string ip)
        {
            long now = Environment.TickCount64;
            return CheckWindow($"rej_log:{ip}", limit: 1, windowMs: 10_000, nowMs: now, out _);
        }

        public void ReleaseConnection(string ip)
        {
            if (Interlocked.Decrement(ref totalActiveConnections) < 0)
            {
                Interlocked.Exchange(ref totalActiveConnections, 0);
            }

            while (activePerIp.TryGetValue(ip, out int current))
            {
                if (current <= 1)
                {
                    if (activePerIp.TryRemove(new KeyValuePair<string, int>(ip, current)))
                        break;
                }
                else
                {
                    if (activePerIp.TryUpdate(ip, current - 1, current))
                        break;
                }
            }
        }

        public bool AllowAuthAttempt(string ip, bool isRegister)
        {
            long now = Environment.TickCount64;
            SweepIfNeeded(now);

            if (isRegister)
            {
                return CheckWindow($"reg:{ip}", limit: 12, windowMs: 300_000, nowMs: now, out _);
            }

            // Soft burst guard against credential stuffing
            return CheckWindow($"auth_try:{ip}", limit: 35, windowMs: 60_000, nowMs: now, out _);
        }

        public void RecordAuthFailure(string ip)
        {
            long now = Environment.TickCount64;
            CheckWindow($"auth_fail:{ip}", limit: 20, windowMs: 60_000, nowMs: now, out _);
        }

        public bool IsAuthFailureBlocked(string ip)
        {
            long now = Environment.TickCount64;
            if (!buckets.TryGetValue($"auth_fail:{ip}", out var bucket)) return false;
            lock (bucket.Sync)
            {
                PruneExpired(bucket, now, 60_000);
                return bucket.TimestampsMs.Count >= 20;
            }
        }

        public bool AllowUdpDiscovery(string ip)
        {
            long now = Environment.TickCount64;
            SweepIfNeeded(now);
            if (!CheckWindow("udp:global", limit: 40, windowMs: 5_000, nowMs: now, out _))
                return false;
            return CheckWindow($"udp:{ip}", limit: 10, windowMs: 5_000, nowMs: now, out _);
        }

        public PacketRateDecision CheckPacketRate(string connKey, int userId, string packetType)
        {
            long now = Environment.TickCount64;
            SweepIfNeeded(now);

            // Global per-connection packet flood ceiling: max 80 packets / 10s
            if (!CheckWindow($"conn:{connKey}", limit: 80, windowMs: 10_000, nowMs: now, out int strikes))
            {
                return strikes >= 3 ? PacketRateDecision.DisconnectFlooder : PacketRateDecision.DropThrottled;
            }

            if (userId <= 0) return PacketRateDecision.Allow;

            (string bucketName, int limit, int windowMs) = packetType switch
            {
                PacketType.SEND_CHAT_REQ => ("chat", 12, 10_000),
                PacketType.CREATE_POST_REQ or PacketType.UPLOAD_PROOF_REQ or PacketType.UPDATE_PROFILE_REQ => ("media", 6, 60_000),
                PacketType.SYNC_REQ => ("sync", 15, 10_000),
                PacketType.MARK_CHAT_READ_REQ => ("read", 40, 10_000),
                _ => ("action", 25, 15_000)
            };

            if (!CheckWindow($"u:{userId}:{bucketName}", limit, windowMs, now, out int uStrikes))
            {
                return uStrikes >= 15 ? PacketRateDecision.DisconnectFlooder : PacketRateDecision.DropThrottled;
            }

            return PacketRateDecision.Allow;
        }

        public void RemoveConnectionBuckets(string connKey)
        {
            buckets.TryRemove($"conn:{connKey}", out _);
        }

        private bool CheckWindow(string key, int limit, int windowMs, long nowMs, out int strikes)
        {
            var bucket = buckets.GetOrAdd(key, _ => new WindowBucket());
            lock (bucket.Sync)
            {
                PruneExpired(bucket, nowMs, windowMs);
                bucket.LastSeenMs = nowMs;

                if (bucket.TimestampsMs.Count >= limit)
                {
                    bucket.StrikeCount++;
                    strikes = bucket.StrikeCount;
                    return false;
                }

                bucket.TimestampsMs.Enqueue(nowMs);
                if (bucket.StrikeCount > 0 && bucket.TimestampsMs.Count <= limit / 2)
                {
                    bucket.StrikeCount = Math.Max(0, bucket.StrikeCount - 1);
                }
                strikes = bucket.StrikeCount;
                return true;
            }
        }

        private static void PruneExpired(WindowBucket bucket, long nowMs, int windowMs)
        {
            long cutoff = nowMs - windowMs;
            while (bucket.TimestampsMs.Count > 0 && bucket.TimestampsMs.Peek() < cutoff)
            {
                bucket.TimestampsMs.Dequeue();
            }
        }

        private void SweepIfNeeded(long nowMs)
        {
            if ((Interlocked.Increment(ref cleanupTick) & 0xFF) != 0) return;

            foreach (var kv in buckets)
            {
                lock (kv.Value.Sync)
                {
                    if (nowMs - kv.Value.LastSeenMs > 360_000)
                    {
                        buckets.TryRemove(kv.Key, out _);
                    }
                }
            }
        }
    }
}
