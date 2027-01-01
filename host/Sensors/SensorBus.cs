using System;
using System.Collections.Generic;
using System.Threading;
using AwaDesk.Core;

namespace AwaDesk.Sensors;

public sealed class SensorBus : IDisposable
{
    private sealed class SensorEntry : IDisposable
    {
        public required ISensorPlugin Plugin { get; init; }
        public System.Threading.Timer? Timer { get; set; }
        public int Busy;

        public void Dispose()
        {
            try { Timer?.Dispose(); } catch { }
            try { Plugin.Dispose(); } catch { }
        }
    }

    private readonly IpcBridge _ipc;
    private readonly List<SensorEntry> _entries = new();
    private bool _started;
    private bool _disposed;

    public SensorBus(IpcBridge ipc)
    {
        _ipc = ipc;
    }

    public void Register(ISensorPlugin plugin)
    {
        var entry = new SensorEntry { Plugin = plugin };
        _entries.Add(entry);
        if (_started && !_disposed)
        {
            StartEntry(entry);
        }
    }

    public void Start()
    {
        if (_started || _disposed) return;
        _started = true;
        foreach (var entry in _entries)
        {
            StartEntry(entry);
        }
    }

    public void TriggerImmediate(string topic)
    {
        if (_disposed) return;
        foreach (var entry in _entries)
        {
            if (string.Equals(entry.Plugin.Topic, topic, StringComparison.OrdinalIgnoreCase))
            {
                ThreadPool.QueueUserWorkItem(_ => TickEntry(entry));
            }
        }
    }

    private void StartEntry(SensorEntry entry)
    {
        int periodMs = Math.Max(16, (int)entry.Plugin.Interval.TotalMilliseconds);
        entry.Timer = new System.Threading.Timer(_ => TickEntry(entry), null, 120, periodMs);
    }

    private void TickEntry(SensorEntry entry)
    {
        if (_disposed) return;
        if (Interlocked.CompareExchange(ref entry.Busy, 1, 0) != 0) return;

        try
        {
            object? payload = entry.Plugin.Sample();
            if (payload is not null)
            {
                _ipc.Publish(entry.Plugin.Topic, payload, sticky: entry.Plugin.IsSticky);
            }
        }
        catch
        {
            // Isolate faulty sensors
        }
        finally
        {
            Interlocked.Exchange(ref entry.Busy, 0);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var entry in _entries)
        {
            entry.Dispose();
        }
        _entries.Clear();
    }
}
