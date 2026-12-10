using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SECMS.Domain;
using SECMS.Infrastructure.Storage;

namespace SECMS.Infrastructure.Tracking;

public sealed class RfidEdgeIngestionService : IRfidHardwareAdapter
{
    private readonly SecmsDatabaseInitializer _db;
    private readonly SecmsOptions _options;
    private readonly Channel<MovementEvent> _channel;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _dedupCache = new();
    private readonly ConcurrentDictionary<string, ZoneRuntimeCounter> _zoneCounters = new();
    private readonly ConcurrentDictionary<string, VenueZone> _zones = new();
    private readonly ConcurrentDictionary<string, RfidGate> _gates = new();

    private long _totalIngested;
    private long _totalDeduplicated;

    public string AdapterMode => "Dual-LLRP-WebSerial-Simulator";

    public event Func<IReadOnlyList<ZoneOccupancySnapshot>, Task>? OnSnapshotsUpdated;

    public RfidEdgeIngestionService(SecmsDatabaseInitializer db, IOptions<SecmsOptions> options)
    {
        _db = db;
        _options = options.Value;
        _channel = Channel.CreateBounded<MovementEvent>(new BoundedChannelOptions(200_000)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
    }

    public async Task WarmupMetadataAsync(CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);

        await using (var zCmd = conn.CreateCommand())
        {
            zCmd.CommandText = "SELECT zone_id, name, max_capacity, warning_threshold_pct, critical_threshold_pct, entry_stopped, entry_stop_reason FROM venue_zones;";
            await using var zr = await zCmd.ExecuteReaderAsync(ct);
            while (await zr.ReadAsync(ct))
            {
                var z = new VenueZone(
                    zr.GetString(0),
                    zr.GetString(1),
                    zr.GetInt32(2),
                    zr.GetInt32(3),
                    zr.GetInt32(4),
                    zr.GetInt32(5) == 1,
                    zr.IsDBNull(6) ? null : zr.GetString(6));
                _zones[z.ZoneId] = z;
                _zoneCounters.TryAdd(z.ZoneId, new ZoneRuntimeCounter());
            }
        }

        await using (var gCmd = conn.CreateCommand())
        {
            gCmd.CommandText = "SELECT gate_id, zone_id, name, default_direction, reader_protocol FROM rfid_gates;";
            await using var gr = await gCmd.ExecuteReaderAsync(ct);
            while (await gr.ReadAsync(ct))
            {
                var g = new RfidGate(
                    gr.GetString(0),
                    gr.GetString(1),
                    gr.GetString(2),
                    Enum.Parse<MovementDirection>(gr.GetString(3)),
                    gr.GetString(4));
                _gates[g.GateId] = g;
            }
        }

        // Hydrate zone counts from existing movement_events
        await using (var aggCmd = conn.CreateCommand())
        {
            aggCmd.CommandText = """
                SELECT zone_id,
                       SUM(CASE WHEN direction = 'In' THEN 1 ELSE 0 END) AS total_in,
                       SUM(CASE WHEN direction = 'Out' THEN 1 ELSE 0 END) AS total_out
                FROM movement_events
                GROUP BY zone_id;
                """;
            await using var ar = await aggCmd.ExecuteReaderAsync(ct);
            while (await ar.ReadAsync(ct))
            {
                var zid = ar.GetString(0);
                var totIn = ar.GetInt64(1);
                var totOut = ar.GetInt64(2);
                var counter = _zoneCounters.GetOrAdd(zid, _ => new ZoneRuntimeCounter());
                counter.SetTotals(totIn, totOut);
            }
        }
    }

    public async Task ReloadZonesAndGatesAsync(CancellationToken ct = default)
    {
        _zones.Clear();
        _gates.Clear();
        await WarmupMetadataAsync(ct);
    }

    public async Task<VenueZone?> SetZoneEntryControlAsync(string zoneId, bool stopEntry, string? reason, CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE venue_zones
            SET entry_stopped = $stopped, entry_stop_reason = $reason
            WHERE zone_id = $zid;
            """;
        cmd.Parameters.AddWithValue("$stopped", stopEntry ? 1 : 0);
        cmd.Parameters.AddWithValue("$reason", stopEntry ? (reason ?? "Stopped by Command & Control") : (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$zid", zoneId);
        var updated = await cmd.ExecuteNonQueryAsync(ct);
        if (updated == 0)
        {
            return null;
        }

        if (_zones.TryGetValue(zoneId, out var existing))
        {
            var next = existing with
            {
                EntryStopped = stopEntry,
                EntryStopReason = stopEntry ? (reason ?? "Stopped by Command & Control") : null
            };
            _zones[zoneId] = next;
            await NotifySnapshotsAsync();
            return next;
        }

        return null;
    }

    public Task<IReadOnlyList<MovementEvent>> NormalizeRawReadsAsync(
        IEnumerable<RawRfidRead> rawReads,
        CancellationToken ct = default)
    {
        var accepted = new List<MovementEvent>();
        var cooldown = TimeSpan.FromSeconds(_options.EdgeDedupCooldownSeconds);

        foreach (var raw in rawReads)
        {
            if (!_gates.TryGetValue(raw.GateId, out var gate))
            {
                continue;
            }

            if (gate.DefaultDirection == MovementDirection.In &&
                _zones.TryGetValue(gate.ZoneId, out var zone) &&
                zone.EntryStopped)
            {
                continue; // Zone entry halted by Command & Control
            }

            var dedupKey = $"{raw.GateId}|{raw.Tid}";
            if (_dedupCache.TryGetValue(dedupKey, out var lastSeen) &&
                (raw.ObservedAtUtc - lastSeen) < cooldown)
            {
                Interlocked.Increment(ref _totalDeduplicated);
                continue;
            }

            _dedupCache[dedupKey] = raw.ObservedAtUtc;
            accepted.Add(new MovementEvent(
                $"MOV-{Guid.NewGuid():N}"[..18],
                raw.ObservedAtUtc,
                gate.ZoneId,
                gate.GateId,
                gate.DefaultDirection,
                raw.Tid,
                "LIVE-SLOT",
                VisitorCategory.Domestic,
                raw.Protocol));
        }

        return Task.FromResult<IReadOnlyList<MovementEvent>>(accepted);
    }

    public async ValueTask<(int Accepted, int Deduplicated)> IngestEventsAsync(
        IEnumerable<MovementEvent> events,
        bool bypassDedup = false,
        CancellationToken ct = default)
    {
        var accepted = 0;
        var deduped = 0;
        var cooldown = TimeSpan.FromSeconds(_options.EdgeDedupCooldownSeconds);

        foreach (var ev in events)
        {
            if (ev.Direction == MovementDirection.In &&
                _zones.TryGetValue(ev.ZoneId, out var zone) &&
                zone.EntryStopped)
            {
                continue; // Entry blocked by Command & Control zone hold
            }

            if (!bypassDedup)
            {
                var dedupKey = $"{ev.GateId}|{ev.Tid}";
                if (_dedupCache.TryGetValue(dedupKey, out var lastSeen) &&
                    (ev.EventTimeUtc - lastSeen) < cooldown)
                {
                    deduped++;
                    Interlocked.Increment(ref _totalDeduplicated);
                    continue;
                }
                _dedupCache[dedupKey] = ev.EventTimeUtc;
            }

            var counter = _zoneCounters.GetOrAdd(ev.ZoneId, _ => new ZoneRuntimeCounter());
            counter.Apply(ev.Direction);
            Interlocked.Increment(ref _totalIngested);
            await _channel.Writer.WriteAsync(ev, ct);
            accepted++;
        }

        return (accepted, deduped);
    }

    public IReadOnlyList<ZoneOccupancySnapshot> GetLiveZoneSnapshots()
    {
        var now = DateTimeOffset.UtcNow;
        return _zones.Values
            .OrderBy(z => z.ZoneId)
            .Select(z =>
            {
                var c = _zoneCounters.GetOrAdd(z.ZoneId, _ => new ZoneRuntimeCounter());
                var (occ, totIn, totOut) = c.Snapshot();
                var pct = z.MaxCapacity > 0 ? Math.Round(occ * 100.0 / z.MaxCapacity, 2) : 0;
                var alert = z.EntryStopped ? "ENTRY_STOPPED"
                    : pct >= z.CriticalThresholdPct ? "CRITICAL"
                    : pct >= z.WarningThresholdPct ? "WARNING"
                    : "NORMAL";
                return new ZoneOccupancySnapshot(z.ZoneId, z.Name, occ, z.MaxCapacity, pct, alert, z.EntryStopped, z.EntryStopReason, totIn, totOut, now);
            })
            .ToList();
    }

    public IReadOnlyList<RfidGate> GetGates() => _gates.Values.OrderBy(g => g.GateId).ToList();

    public (long Ingested, long Deduplicated, int PendingInChannel) GetIngestionMetrics() =>
        (Interlocked.Read(ref _totalIngested), Interlocked.Read(ref _totalDeduplicated), _channel.Reader.Count);

    internal ChannelReader<MovementEvent> Reader => _channel.Reader;

    internal async Task NotifySnapshotsAsync()
    {
        if (OnSnapshotsUpdated is not null)
        {
            await OnSnapshotsUpdated.Invoke(GetLiveZoneSnapshots());
        }
    }

    private sealed class ZoneRuntimeCounter
    {
        private long _in;
        private long _out;

        public void SetTotals(long totIn, long totOut)
        {
            Interlocked.Exchange(ref _in, totIn);
            Interlocked.Exchange(ref _out, totOut);
        }

        public void Apply(MovementDirection dir)
        {
            if (dir == MovementDirection.In) Interlocked.Increment(ref _in);
            else Interlocked.Increment(ref _out);
        }

        public (int Occupancy, long In, long Out) Snapshot()
        {
            var i = Interlocked.Read(ref _in);
            var o = Interlocked.Read(ref _out);
            return ((int)Math.Max(0, i - o), i, o);
        }
    }
}

public sealed class MovementChannelConsumer : BackgroundService
{
    private readonly RfidEdgeIngestionService _ingestion;
    private readonly SecmsDatabaseInitializer _db;
    private readonly ILogger<MovementChannelConsumer> _logger;

    public MovementChannelConsumer(
        RfidEdgeIngestionService ingestion,
        SecmsDatabaseInitializer db,
        ILogger<MovementChannelConsumer> logger)
    {
        _ingestion = ingestion;
        _db = db;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var batch = new List<MovementEvent>(500);
        var lastBroadcast = DateTimeOffset.UtcNow;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(350));

                try
                {
                    while (batch.Count < 500 && await _ingestion.Reader.WaitToReadAsync(timeoutCts.Token))
                    {
                        while (batch.Count < 500 && _ingestion.Reader.TryRead(out var ev))
                        {
                            batch.Add(ev);
                        }
                    }
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    // Flush timer elapsed
                }

                if (batch.Count > 0)
                {
                    await PersistBatchAsync(batch, stoppingToken);
                    batch.Clear();
                }

                if ((DateTimeOffset.UtcNow - lastBroadcast) >= TimeSpan.FromMilliseconds(800))
                {
                    await _ingestion.NotifySnapshotsAsync();
                    lastBroadcast = DateTimeOffset.UtcNow;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error flushing movement event batch.");
                await Task.Delay(500, stoppingToken);
            }
        }
    }

    private async Task PersistBatchAsync(List<MovementEvent> batch, CancellationToken ct)
    {
        await using var conn = new SqliteConnection(_db.CoreAnalyticsConnectionString);
        await conn.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO movement_events (event_id, event_time_utc, zone_id, gate_id, direction, tid, slot_id, visitor_category, source)
            VALUES ($id, $time, $zone, $gate, $dir, $tid, $slot, $cat, $src);
            """;

        var pId = cmd.Parameters.Add("$id", SqliteType.Text);
        var pTime = cmd.Parameters.Add("$time", SqliteType.Text);
        var pZone = cmd.Parameters.Add("$zone", SqliteType.Text);
        var pGate = cmd.Parameters.Add("$gate", SqliteType.Text);
        var pDir = cmd.Parameters.Add("$dir", SqliteType.Text);
        var pTid = cmd.Parameters.Add("$tid", SqliteType.Text);
        var pSlot = cmd.Parameters.Add("$slot", SqliteType.Text);
        var pCat = cmd.Parameters.Add("$cat", SqliteType.Text);
        var pSrc = cmd.Parameters.Add("$src", SqliteType.Text);

        foreach (var ev in batch)
        {
            pId.Value = ev.EventId;
            pTime.Value = ev.EventTimeUtc.ToString("O");
            pZone.Value = ev.ZoneId;
            pGate.Value = ev.GateId;
            pDir.Value = ev.Direction.ToString();
            pTid.Value = ev.Tid;
            pSlot.Value = ev.SlotId;
            pCat.Value = ev.VisitorCategory.ToString();
            pSrc.Value = ev.Source;
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }
}
