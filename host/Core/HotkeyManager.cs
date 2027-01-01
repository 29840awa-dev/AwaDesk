using System;
using System.Collections.Generic;
using System.Windows.Interop;
using AwaDesk.Windowing;

namespace AwaDesk.Core;

public sealed class HotkeyManager : IDisposable
{
    private readonly HwndSource _hwndSource;
    private readonly Dictionary<int, Action> _handlers = new();
    private int _nextId = 0x5100;
    private bool _disposed;

    public HotkeyManager()
    {
        var p = new HwndSourceParameters("AwaDesk_HotkeySink")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0
        };
        _hwndSource = new HwndSource(p);
        _hwndSource.AddHook(WndProc);
    }

    public bool TryRegister(uint modifiers, uint virtualKey, Action callback, out int registeredId)
    {
        registeredId = 0;
        if (_disposed) return false;

        int id = _nextId++;
        bool ok = NativeMethods.RegisterHotKey(
            _hwndSource.Handle,
            id,
            modifiers | NativeMethods.MOD_NOREPEAT,
            virtualKey);

        if (ok)
        {
            _handlers[id] = callback;
            registeredId = id;
        }
        return ok;
    }

    public void Unregister(int id)
    {
        if (_disposed || id == 0) return;
        if (_handlers.Remove(id))
        {
            NativeMethods.UnregisterHotKey(_hwndSource.Handle, id);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (_handlers.TryGetValue(id, out var cb))
            {
                try { cb(); } catch { }
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (int id in _handlers.Keys)
        {
            try { NativeMethods.UnregisterHotKey(_hwndSource.Handle, id); } catch { }
        }
        _handlers.Clear();
        try
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
        }
        catch { }
    }
}
