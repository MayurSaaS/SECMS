using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using SECMS.Domain;

namespace SECMS.Infrastructure.Tracking;

public sealed class CrowdSimulatorService : BackgroundService
{
    private readonly RfidEdgeIngestionService _ingestion;
    private volatile bool _streamRunning;
    private int _eventsPerSecond = 250;

    public CrowdSimulatorService(RfidEdgeIngestionService ingestion)
    {
        _ingestion = ingestion;
    }

    public bool IsStreamRunning => _streamRunning;
    public int EventsPerSecond => _eventsPerSecond;

    public void SetStreamState(bool enabled, int? eventsPerSecond = null)
    {
        if (eventsPerSecond.HasValue)
        {
            _eventsPerSecond = Math.Clamp(eventsPerSecond.Value, 10, 10000);
        }
        _streamRunning = enabled;
    }

    public async Task<object> RunBurstAsync(int eventCount, CancellationToken ct = default)
    {
        var count = Math.Clamp(eventCount, 10, 50_000);
        var gates = _ingestion.GetGates();
        if (gates.Count == 0)
        {
            return new { accepted = 0, deduplicated = 0, elapsedMs = 0 };
        }

        var sw = Stopwatch.StartNew();
        var batch = new List<MovementEvent>(count);
        var now = DateTimeOffset.UtcNow;
        var rng = Random.Shared;

        for (var i = 0; i < count; i++)
        {
            var gate = gates[rng.Next(gates.Count)];
            var tagIndex = rng.Next(1, 100_000);
            var tid = $"E2801170SIM{tagIndex:D8}";
            var cat = rng.Next(100) < 12 ? VisitorCategory.Nri : VisitorCategory.Domestic;
            batch.Add(new MovementEvent(
                $"SIM-{Guid.NewGuid():N}"[..18],
                now,
                gate.ZoneId,
                gate.GateId,
                gate.DefaultDirection,
                tid,
                $"{DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5)):yyyyMMdd}-S{rng.Next(1, 6)}",
                cat,
                "CROWD-SIMULATOR"));
        }

        var (accepted, deduped) = await _ingestion.IngestEventsAsync(batch, bypassDedup: true, ct);
        sw.Stop();
        var eps = sw.Elapsed.TotalSeconds > 0 ? Math.Round(accepted / sw.Elapsed.TotalSeconds, 0) : accepted;

        return new
        {
            requested = count,
            accepted,
            deduplicated = deduped,
            elapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
            throughputEventsPerSec = eps
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (_streamRunning)
            {
                var tickCount = Math.Max(1, _eventsPerSecond / 2);
                await RunBurstAsync(tickCount, stoppingToken);
                await Task.Delay(500, stoppingToken);
            }
            else
            {
                await Task.Delay(600, stoppingToken);
            }
        }
    }
}
