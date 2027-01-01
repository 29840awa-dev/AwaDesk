using System;
using System.Collections.Generic;
using System.Text;
using AwaDesk.Windowing;

namespace AwaDesk.Sensors;

public sealed record BluetoothBatteryPayload(
    bool Available,
    int Percent,
    string Name);

/// <summary>
/// Fast native Bluetooth headset battery sensor using cfgmgr32.dll.
/// Scans ONLY BTHENUM and BTHLE enumerators for DEVPKEY_Bluetooth_Battery (< 2 ms)
/// and prefers matching the currently active audio output device name.
/// </summary>
public sealed class BluetoothBatterySensor : ISensorPlugin
{
    private sealed record RawBatteryDevice(string Name, int Percent, bool IsStarted);

    private static readonly DEVPROPKEY DEVPKEY_Bluetooth_Battery = new()
    {
        fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"),
        pid = 2
    };

    private static readonly DEVPROPKEY DEVPKEY_Device_FriendlyName = new()
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 14
    };

    private static readonly DEVPROPKEY DEVPKEY_NAME = new()
    {
        fmtid = new Guid("B725F130-47EF-101A-A5F1-02608C9EEBAC"),
        pid = 10
    };

    private readonly Func<string> _activeAudioDeviceNameProvider;
    private readonly object _lock = new();
    private BluetoothBatteryPayload? _lastEmitted;

    public event Action<BluetoothBatteryPayload>? BatteryChanged;

    public string Topic => "sensor:battery";
    public TimeSpan Interval => TimeSpan.FromSeconds(5);
    public bool IsSticky => true;

    public BluetoothBatterySensor(Func<string> activeAudioDeviceNameProvider)
    {
        _activeAudioDeviceNameProvider = activeAudioDeviceNameProvider;
    }

    public BluetoothBatteryPayload LatestPayload
    {
        get
        {
            lock (_lock)
            {
                return _lastEmitted ?? new BluetoothBatteryPayload(false, -1, "");
            }
        }
    }

    public object? Sample()
    {
        string audioDeviceName = _activeAudioDeviceNameProvider() ?? "";
        var best = FindBestForAudioDevice(audioDeviceName);

        var next = best is not null
            ? new BluetoothBatteryPayload(true, best.Percent, best.Name)
            : new BluetoothBatteryPayload(false, -1, "");

        bool changed;
        lock (_lock)
        {
            changed = _lastEmitted is null ||
                      _lastEmitted.Available != next.Available ||
                      _lastEmitted.Percent != next.Percent ||
                      !string.Equals(_lastEmitted.Name, next.Name, StringComparison.Ordinal);
            if (changed)
            {
                _lastEmitted = next;
            }
        }

        if (!changed) return null;

        BatteryChanged?.Invoke(next);
        return next;
    }

    private static RawBatteryDevice? FindBestForAudioDevice(string audioDeviceName)
    {
        var all = new List<RawBatteryDevice>();
        ScanEnumerator("BTHENUM", all);
        ScanEnumerator("BTHLE", all);
        if (all.Count == 0) return null;

        string shortAudio = ExtractShortName(audioDeviceName).ToLowerInvariant();
        string fullAudio = (audioDeviceName ?? "").ToLowerInvariant();

        // 1. Prefer started device whose name matches the active audio output device
        RawBatteryDevice? bestMatch = null;
        foreach (var item in all)
        {
            string n = (item.Name ?? "").ToLowerInvariant();
            bool matches = (!string.IsNullOrEmpty(shortAudio) && (n.Contains(shortAudio) || shortAudio.Contains(n))) ||
                           (!string.IsNullOrEmpty(fullAudio) && n.Contains(fullAudio));
            if (matches)
            {
                if (item.IsStarted) return item;
                bestMatch ??= item;
            }
        }
        if (bestMatch is not null) return bestMatch;

        // If an active audio device name is known (e.g. wired headphones / speakers) and doesn't match
        // any Bluetooth device, do not blindly fall back to an unrelated paired Bluetooth device's battery.
        if (!string.IsNullOrWhiteSpace(shortAudio) || !string.IsNullOrWhiteSpace(fullAudio))
        {
            return null;
        }

        // 2. Fall back only when active audio device name is empty/unknown
        foreach (var item in all)
        {
            if (item.IsStarted) return item;
        }
        return all[0];
    }

    private static void ScanEnumerator(string enumerator, List<RawBatteryDevice> results)
    {
        try
        {
            const uint flags = NativeMethods.CM_GETIDLIST_FILTER_ENUMERATOR | NativeMethods.CM_GETIDLIST_FILTER_PRESENT;
            if (NativeMethods.CM_Get_Device_ID_List_SizeW(out uint len, enumerator, flags) != 0 || len <= 1)
                return;

            char[] buf = new char[len];
            if (NativeMethods.CM_Get_Device_ID_ListW(enumerator, buf, len, flags) != 0)
                return;

            int start = 0;
            for (int i = 0; i < buf.Length; i++)
            {
                if (buf[i] != '\0') continue;
                if (i == start) break;
                string instanceId = new string(buf, start, i - start);
                start = i + 1;

                if (NativeMethods.CM_Locate_DevNodeW(out uint devInst, instanceId, NativeMethods.CM_LOCATE_DEVNODE_NORMAL) != 0)
                    continue;

                if (!TryReadByteProperty(devInst, DEVPKEY_Bluetooth_Battery, out int battery))
                    continue;
                if (battery < 0 || battery > 100)
                    continue;

                bool isStarted = false;
                if (NativeMethods.CM_Get_DevNode_Status(out uint status, out _, devInst, 0) == 0)
                {
                    isStarted = (status & NativeMethods.DN_STARTED) != 0;
                }

                string? name = ReadStringProperty(devInst, DEVPKEY_Device_FriendlyName);
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = ReadStringProperty(devInst, DEVPKEY_NAME);
                }
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = "蓝牙耳机";
                }

                results.Add(new RawBatteryDevice(name, battery, isStarted));
            }
        }
        catch { }
    }

    private static bool TryReadByteProperty(uint devInst, DEVPROPKEY key, out int value)
    {
        value = -1;
        uint size = 4;
        byte[] buf = new byte[4];
        if (NativeMethods.CM_Get_DevNode_PropertyW(devInst, ref key, out uint propType, buf, ref size, 0) == 0 &&
            propType == NativeMethods.DEVPROP_TYPE_BYTE &&
            size >= 1)
        {
            value = buf[0];
            return true;
        }
        return false;
    }

    private static string? ReadStringProperty(uint devInst, DEVPROPKEY key)
    {
        uint size = 0;
        NativeMethods.CM_Get_DevNode_PropertyW(devInst, ref key, out uint propType, null, ref size, 0);
        if (size == 0 || size > 4096) return null;

        byte[] buf = new byte[size];
        if (NativeMethods.CM_Get_DevNode_PropertyW(devInst, ref key, out propType, buf, ref size, 0) == 0 &&
            propType == NativeMethods.DEVPROP_TYPE_STRING)
        {
            return Encoding.Unicode.GetString(buf).TrimEnd('\0');
        }
        return null;
    }

    private static string ExtractShortName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        int l = name.IndexOf('(');
        int r = name.LastIndexOf(')');
        string s = (l >= 0 && r > l + 1) ? name.Substring(l + 1, r - l - 1).Trim() : name.Trim();
        s = s.Replace("Hands-Free AG", "", StringComparison.OrdinalIgnoreCase)
             .Replace("Hands-Free", "", StringComparison.OrdinalIgnoreCase)
             .Trim();
        return s;
    }

    public void Dispose()
    {
        // Nothing unmanaged to hold
    }
}
