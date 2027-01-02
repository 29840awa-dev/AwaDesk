import { useCallback, useEffect, useRef, useState } from 'react';
import type {
  AudioSensorPayload,
  BluetoothBatteryPayload,
  IslandConfig,
  IslandLayoutDensity,
  TrackInfo,
} from '../../bridge/types';

export type IslandToastKind = 'toast:track' | 'toast:battery' | 'toast:volume';

export type IslandVisualState =
  | 'idle'
  | 'compact'
  | IslandToastKind
  | 'expanded';

export type BatteryToastReason = 'connected' | 'device' | 'low20' | 'low10';

export interface BatteryToastMeta {
  reason: BatteryToastReason;
  deviceName: string;
  percent: number;
  available: boolean;
}

export const DEFAULT_ISLAND_CONFIG: IslandConfig = {
  dockStyle: 'floating',
  monitorDeviceName: '',
  horizontalOffsetPx: 0,
  hoverDwellMs: 180,
  collapseDelayMs: 320,
  notifyOnTrackChange: true,
  notifyOnVolumeChange: true,
  notifyOnBluetooth: true,
  showMediaControls: true,
  layoutDensity: 'spacious',
  positionMode: 'top',
  freeAnchorX: null,
  freeAnchorY: null,
  topEdgeTriggerOnly: false,
};

const PAUSE_SLEEP_MS = 8000;

const TOAST_PRIORITY: Record<IslandToastKind, number> = {
  'toast:track': 1,
  'toast:battery': 2,
  'toast:volume': 3,
};

const TOAST_DURATION_MS: Record<IslandToastKind, number> = {
  'toast:track': 2600,
  'toast:battery': 2800,
  'toast:volume': 1500,
};

export function getIslandTargetDimensions(
  state: IslandVisualState,
  showMediaControls: boolean,
  density: IslandLayoutDensity = 'spacious'
): { width: number; height: number } {
  if (density === 'compact') {
    switch (state) {
      case 'idle':
        return { width: 124, height: 28 };
      case 'compact':
        return { width: 216, height: 34 };
      case 'toast:track':
        return { width: 320, height: 52 };
      case 'toast:battery':
        return { width: 300, height: 48 };
      case 'toast:volume':
        return { width: 280, height: 44 };
      case 'expanded':
        return { width: 576, height: showMediaControls ? 188 : 144 };
    }
  }

  switch (state) {
    case 'idle':
      return { width: 136, height: 28 };
    case 'compact':
      return { width: 256, height: 32 };
    case 'toast:track':
      return { width: 352, height: 54 };
    case 'toast:battery':
      return { width: 324, height: 48 };
    case 'toast:volume':
      return { width: 300, height: 44 };
    case 'expanded':
      return { width: 688, height: showMediaControls ? 230 : 178 };
  }
}

interface UseIslandStateMachineParams {
  hasSong: boolean;
  isPaused: boolean;
  hoverExpanded: boolean;
  forceHidden: boolean;
  islandConfig: IslandConfig;
}

export function useIslandStateMachine({
  hasSong,
  isPaused,
  hoverExpanded,
  forceHidden,
  islandConfig,
}: UseIslandStateMachineParams) {
  const [activeToast, setActiveToast] = useState<IslandToastKind | null>(null);
  const [pauseSleeping, setPauseSleeping] = useState(false);
  const [batteryToastMeta, setBatteryToastMeta] = useState<BatteryToastMeta>({
    reason: 'connected',
    deviceName: '蓝牙设备',
    percent: -1,
    available: false,
  });

  // Live refs so IPC event handlers read fresh flags synchronously without resubscribing
  const hoverExpandedRef = useRef(hoverExpanded);
  hoverExpandedRef.current = hoverExpanded;
  const forceHiddenRef = useRef(forceHidden);
  forceHiddenRef.current = forceHidden;
  const islandConfigRef = useRef(islandConfig);
  islandConfigRef.current = islandConfig;

  const activeToastRef = useRef<IslandToastKind | null>(null);
  const toastTimerRef = useRef<number | null>(null);

  // Sticky first-frame suppression guards
  const trackInitRef = useRef(false);
  const prevTrackKeyRef = useRef('');

  const audioInitRef = useRef(false);
  const prevVolPctRef = useRef(0);
  const prevMutedRef = useRef(false);
  const prevDeviceIdRef = useRef('');
  const lastAudioDeviceNameRef = useRef('音频设备');

  const batteryInitRef = useRef(false);
  const prevBatteryRef = useRef<BluetoothBatteryPayload>({
    available: false,
    percent: -1,
    name: '',
  });
  // Low-battery hysteresis flags (prevent 20<->21 or 10<->11 oscillation spam)
  const warned20Ref = useRef(false);
  const warned10Ref = useRef(false);

  const clearToast = useCallback(() => {
    if (toastTimerRef.current !== null) {
      window.clearTimeout(toastTimerRef.current);
      toastTimerRef.current = null;
    }
    if (activeToastRef.current !== null) {
      activeToastRef.current = null;
      setActiveToast(null);
    }
  }, []);

  const triggerToast = useCallback((kind: IslandToastKind) => {
    if (forceHiddenRef.current || hoverExpandedRef.current) {
      return;
    }
    const cur = activeToastRef.current;
    if (cur !== null && TOAST_PRIORITY[kind] < TOAST_PRIORITY[cur]) {
      return;
    }

    if (toastTimerRef.current !== null) {
      window.clearTimeout(toastTimerRef.current);
      toastTimerRef.current = null;
    }

    activeToastRef.current = kind;
    setActiveToast(kind);

    toastTimerRef.current = window.setTimeout(() => {
      toastTimerRef.current = null;
      activeToastRef.current = null;
      setActiveToast(null);
    }, TOAST_DURATION_MS[kind]);
  }, []);

  // Clear L1 toast immediately when expanding to L2 or entering forceHidden
  useEffect(() => {
    if (hoverExpanded || forceHidden) {
      clearToast();
    }
  }, [hoverExpanded, forceHidden, clearToast]);

  // Cleanup timer on unmount
  useEffect(() => {
    return () => {
      if (toastTimerRef.current !== null) {
        window.clearTimeout(toastTimerRef.current);
      }
    };
  }, []);

  // Soft sleep to idle after 8s of pause
  useEffect(() => {
    if (!hasSong || !isPaused) {
      setPauseSleeping(false);
      return;
    }

    const timer = window.setTimeout(() => {
      setPauseSleeping(true);
    }, PAUSE_SLEEP_MS);

    return () => window.clearTimeout(timer);
  }, [hasSong, isPaused]);

  const handleTrackFrame = useCallback(
    (t: TrackInfo) => {
      const nextKey = t.hasSong ? `${t.title}|${t.author}` : '';
      if (!trackInitRef.current) {
        trackInitRef.current = true;
        prevTrackKeyRef.current = nextKey;
        return;
      }

      if (t.hasSong && nextKey !== prevTrackKeyRef.current) {
        prevTrackKeyRef.current = nextKey;
        setPauseSleeping(false);
        if (islandConfigRef.current.notifyOnTrackChange) {
          triggerToast('toast:track');
        }
      } else if (!t.hasSong) {
        prevTrackKeyRef.current = '';
      }
    },
    [triggerToast]
  );

  const handleAudioFrame = useCallback(
    (a: AudioSensorPayload) => {
      const volPct = Math.round(Math.max(0, Math.min(1, a.volume)) * 100);
      const devId = a.deviceId || '';
      const devName = a.shortName || a.deviceName || '音频设备';
      lastAudioDeviceNameRef.current = devName;

      if (!audioInitRef.current) {
        audioInitRef.current = true;
        prevVolPctRef.current = volPct;
        prevMutedRef.current = a.isMuted;
        prevDeviceIdRef.current = devId;
        return;
      }

      const deviceChanged =
        Boolean(devId) && Boolean(prevDeviceIdRef.current) && devId !== prevDeviceIdRef.current;
      const volChanged = volPct !== prevVolPctRef.current || a.isMuted !== prevMutedRef.current;

      prevVolPctRef.current = volPct;
      prevMutedRef.current = a.isMuted;
      prevDeviceIdRef.current = devId;

      if (deviceChanged) {
        // When output device switches, Windows often changes volume simultaneously;
        // prioritize device-switch notification instead of letting toast:volume overwrite it.
        if (islandConfigRef.current.notifyOnBluetooth) {
          const prevBat = prevBatteryRef.current;
          setBatteryToastMeta({
            reason: 'device',
            deviceName: devName,
            percent: prevBat.available ? prevBat.percent : -1,
            available: prevBat.available,
          });
          triggerToast('toast:battery');
        }
        return;
      }

      if (volChanged && islandConfigRef.current.notifyOnVolumeChange) {
        triggerToast('toast:volume');
      }
    },
    [triggerToast]
  );

  const handleBatteryFrame = useCallback(
    (b: BluetoothBatteryPayload) => {
      if (!batteryInitRef.current) {
        batteryInitRef.current = true;
        prevBatteryRef.current = { available: b.available, percent: b.percent, name: b.name };
        warned20Ref.current = b.available && b.percent >= 0 && b.percent <= 20;
        warned10Ref.current = b.available && b.percent >= 0 && b.percent <= 10;
        return;
      }

      const prev = prevBatteryRef.current;
      prevBatteryRef.current = { available: b.available, percent: b.percent, name: b.name };

      const displayName = b.name || lastAudioDeviceNameRef.current || '蓝牙耳机';

      if (!b.available) {
        warned20Ref.current = false;
        warned10Ref.current = false;
        return;
      }

      // 1. Newly connected Bluetooth device
      if (!prev.available && b.available) {
        warned20Ref.current = b.percent >= 0 && b.percent <= 20;
        warned10Ref.current = b.percent >= 0 && b.percent <= 10;
        if (islandConfigRef.current.notifyOnBluetooth) {
          setBatteryToastMeta({
            reason: 'connected',
            deviceName: displayName,
            percent: b.percent,
            available: true,
          });
          triggerToast('toast:battery');
        }
        return;
      }

      // 2. Bluetooth device name changed
      if (b.name && b.name !== prev.name) {
        warned20Ref.current = b.percent >= 0 && b.percent <= 20;
        warned10Ref.current = b.percent >= 0 && b.percent <= 10;
        if (islandConfigRef.current.notifyOnBluetooth) {
          setBatteryToastMeta({
            reason: 'device',
            deviceName: displayName,
            percent: b.percent,
            available: true,
          });
          triggerToast('toast:battery');
        }
        return;
      }

      // 3. Low-battery threshold crossings with hysteresis (re-arm at >=23% / >=13%)
      if (b.percent >= 0) {
        if (b.percent >= 23) warned20Ref.current = false;
        if (b.percent >= 13) warned10Ref.current = false;

        if (!warned10Ref.current && prev.available && prev.percent > 10 && b.percent <= 10) {
          warned10Ref.current = true;
          warned20Ref.current = true;
          if (islandConfigRef.current.notifyOnBluetooth) {
            setBatteryToastMeta({
              reason: 'low10',
              deviceName: displayName,
              percent: b.percent,
              available: true,
            });
            triggerToast('toast:battery');
          }
          return;
        }

        if (!warned20Ref.current && prev.available && prev.percent > 20 && b.percent <= 20) {
          warned20Ref.current = true;
          if (islandConfigRef.current.notifyOnBluetooth) {
            setBatteryToastMeta({
              reason: 'low20',
              deviceName: displayName,
              percent: b.percent,
              available: true,
            });
            triggerToast('toast:battery');
          }
          return;
        }
      }

      // If a battery/device toast is already visible, silently refresh its live battery %
      if (activeToastRef.current === 'toast:battery') {
        setBatteryToastMeta((cur) => ({
          ...cur,
          deviceName: b.name || cur.deviceName,
          percent: b.percent,
          available: b.available,
        }));
      }
    },
    [triggerToast]
  );

  const l0State: 'idle' | 'compact' = hasSong && (!isPaused || !pauseSleeping) ? 'compact' : 'idle';

  const visualState: IslandVisualState = forceHidden
    ? l0State
    : hoverExpanded
    ? 'expanded'
    : activeToast ?? l0State;

  return {
    visualState,
    batteryToastMeta,
    handleTrackFrame,
    handleAudioFrame,
    handleBatteryFrame,
  };
}
