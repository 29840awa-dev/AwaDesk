using System;

namespace AwaDesk.Sensors;

/// <summary>
/// Standard extension point for all AwaDesk background sensors.
/// Implement this interface and register in SensorBus to stream data to any frontend widget.
/// </summary>
public interface ISensorPlugin : IDisposable
{
    /// <summary>
    /// IPC topic name, e.g. "sensor:luminance", "sensor:audio", "sensor:battery", "sensor:sysmon".
    /// </summary>
    string Topic { get; }

    /// <summary>
    /// Polling interval.
    /// </summary>
    TimeSpan Interval { get; }

    /// <summary>
    /// Whether the latest payload should be cached and replayed to newly opened widgets.
    /// </summary>
    bool IsSticky => true;

    /// <summary>
    /// Executed on a background thread. Return null to skip publishing on this tick.
    /// </summary>
    object? Sample();
}
