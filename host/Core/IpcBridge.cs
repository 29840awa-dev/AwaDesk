using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace AwaDesk.Core;

public interface IIpcTarget
{
    string WidgetId { get; }
    IReadOnlyCollection<string> SubscribedTopics { get; }
    bool IsWebViewReady { get; }
    void PostMessageJson(string json);
}

public sealed class IpcBridge
{
    private readonly ConcurrentDictionary<string, IIpcTarget> _targets = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _stickyPayloads = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Action<string, JsonElement>> _commandHandlers = new(StringComparer.OrdinalIgnoreCase);

    public event Action<string>? TargetReady;

    public void RegisterTarget(IIpcTarget target)
    {
        _targets[target.WidgetId] = target;
    }

    public void UnregisterTarget(string widgetId)
    {
        _targets.TryRemove(widgetId, out _);
    }

    public void RegisterCommand(string type, Action<string, JsonElement> handler)
    {
        _commandHandlers[type] = handler;
    }

    public bool HasReadySubscriber(string topic)
    {
        foreach (var target in _targets.Values)
        {
            if (target.IsWebViewReady && ShouldDeliver(target, topic))
                return true;
        }
        return false;
    }

    public void Publish(string type, object payload, bool sticky = false)
    {
        string json = SerializeEnvelope(type, payload);
        if (sticky)
        {
            _stickyPayloads[type] = json;
        }

        foreach (var target in _targets.Values)
        {
            if (!target.IsWebViewReady) continue;
            if (!ShouldDeliver(target, type)) continue;
            target.PostMessageJson(json);
        }
    }

    public void SendTo(string widgetId, string type, object payload)
    {
        if (!_targets.TryGetValue(widgetId, out var target) || !target.IsWebViewReady) return;
        target.PostMessageJson(SerializeEnvelope(type, payload));
    }

    public void ReplayStickyTo(string widgetId)
    {
        if (!_targets.TryGetValue(widgetId, out var target) || !target.IsWebViewReady) return;

        foreach (var kv in _stickyPayloads)
        {
            if (ShouldDeliver(target, kv.Key))
            {
                target.PostMessageJson(kv.Value);
            }
        }
    }

    public void HandleIncomingMessage(string widgetId, string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson)) return;
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp)) return;
            string? type = typeProp.GetString();
            if (string.IsNullOrWhiteSpace(type)) return;

            JsonElement payload = root.TryGetProperty("payload", out var payloadProp)
                ? payloadProp.Clone()
                : default;

            if (string.Equals(type, "bridge:ready", StringComparison.OrdinalIgnoreCase))
            {
                ReplayStickyTo(widgetId);
                TargetReady?.Invoke(widgetId);
                return;
            }

            if (_commandHandlers.TryGetValue(type, out var handler))
            {
                handler(widgetId, payload);
            }
        }
        catch
        {
            // Ignore malformed messages from frontend
        }
    }

    private static bool ShouldDeliver(IIpcTarget target, string topic)
    {
        if (string.Equals(topic, "config:full", StringComparison.OrdinalIgnoreCase))
            return true;
        if (target.SubscribedTopics.Count == 0)
            return true;

        foreach (var sub in target.SubscribedTopics)
        {
            if (sub == "*" || string.Equals(sub, topic, StringComparison.OrdinalIgnoreCase))
                return true;
            if (sub.EndsWith(":*", StringComparison.Ordinal) &&
                topic.StartsWith(sub[..^1], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    private static string SerializeEnvelope(string type, object payload)
    {
        return JsonSerializer.Serialize(new { type, payload }, CompactJsonOptions);
    }
}
