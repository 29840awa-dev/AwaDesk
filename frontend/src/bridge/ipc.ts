import type { IpcTopic, IpcTopicMap } from './types';

interface WebView2Host {
  postMessage: (message: unknown) => void;
  addEventListener: (type: 'message', listener: (ev: { data: unknown }) => void) => void;
  removeEventListener: (type: 'message', listener: (ev: { data: unknown }) => void) => void;
}

declare global {
  interface Window {
    chrome?: {
      webview?: WebView2Host;
    };
  }
}

type Listener<T> = (payload: T) => void;

class AwaDeskIpcClient {
  private listeners = new Map<string, Set<Listener<unknown>>>();
  private latestValues = new Map<string, unknown>();
  private initialized = false;
  private attached = false;

  public get isHostConnected(): boolean {
    return typeof window !== 'undefined' && Boolean(window.chrome?.webview);
  }

  public init(): void {
    if (this.initialized) return;
    this.initialized = true;

    if (this.tryAttachWebView()) {
      return;
    }

    const isLocalBrowserDev =
      import.meta.env.DEV &&
      (window.location.hostname === 'localhost' || window.location.hostname === '127.0.0.1');

    if (isLocalBrowserDev) {
      this.startBrowserDevMock();
      return;
    }

    // Production virtual host (awadesk.local): never fall back to mock data;
    // retry briefly in case window.chrome.webview is injected asynchronously.
    let attempts = 0;
    const retryTimer = window.setInterval(() => {
      attempts++;
      if (this.tryAttachWebView() || attempts >= 20) {
        window.clearInterval(retryTimer);
      }
    }, 50);
  }

  private tryAttachWebView(): boolean {
    if (this.attached) return true;
    const webview = window.chrome?.webview;
    if (!webview) return false;

    this.attached = true;
    webview.addEventListener('message', (ev) => {
      this.handleRaw(ev.data);
    });
    this.send('bridge:ready', { ts: Date.now() });
    return true;
  }

  public subscribe<K extends IpcTopic>(topic: K, listener: Listener<IpcTopicMap[K]>): () => void {
    this.init();
    let set = this.listeners.get(topic);
    if (!set) {
      set = new Set();
      this.listeners.set(topic, set);
    }
    const fn = listener as Listener<unknown>;
    set.add(fn);

    if (this.latestValues.has(topic)) {
      fn(this.latestValues.get(topic));
    }

    return () => {
      set?.delete(fn);
    };
  }

  public send(type: string, payload: unknown = {}): void {
    const webview = window.chrome?.webview;
    if (!webview) {
      // Support interactive local Vite dev preview when running outside WebView2
      if (import.meta.env.DEV) {
        if (type === 'config:update' && payload && typeof payload === 'object') {
          this.emit('config:full', payload);
        } else if (type === 'audio:listDevices') {
          const cfg = this.latestValues.get('config:full') as { general?: { pinnedAudioDeviceId?: string } } | undefined;
          this.emit('audio:devices', {
            pinnedDeviceId: cfg?.general?.pinnedAudioDeviceId ?? '',
            devices: [
              { id: 'mock-airpods', name: '耳机 (AirPods Pro)', shortName: 'AirPods Pro', isCurrent: true },
              { id: 'mock-speakers', name: '扬声器 (Realtek Audio)', shortName: 'Realtek Audio', isCurrent: false },
            ],
          });
        } else if (type === 'display:listMonitors') {
          this.emit('display:monitors', {
            monitors: [
              { deviceName: '\\\\.\\DISPLAY1', label: '显示器 1（主屏 · 2560×1440）', isPrimary: true, width: 2560, height: 1440 },
              { deviceName: '\\\\.\\DISPLAY2', label: '显示器 2（1920×1080）', isPrimary: false, width: 1920, height: 1080 },
            ],
          });
        } else if (type === 'settings:getSystemInfo') {
          this.emit('settings:systemInfo', {
            dataDirectory: 'C:\\Users\\awa\\AppData\\Local\\AwaDesk',
            configPath: 'C:\\Users\\awa\\AppData\\Local\\AwaDesk\\config.json',
            cacheFileCount: 28,
            cacheTotalBytes: 245760,
            autoStartRegistered: false,
            appVersion: '0.3.0',
            installedFonts: ['Microsoft YaHei UI', 'PingFang SC', 'HarmonyOS Sans SC', 'MiSans', 'Segoe UI'],
          });
        }
      }
      return;
    }
    try {
      webview.postMessage({ type, payload });
    } catch {
      // Ignore post errors if window is closing
    }
  }

  private handleRaw(data: unknown): void {
    try {
      const parsed = typeof data === 'string' ? JSON.parse(data) : data;
      if (!parsed || typeof parsed !== 'object') return;
      const msg = parsed as { type?: string; payload?: unknown };
      if (!msg.type) return;

      this.emit(msg.type, msg.payload);
    } catch {
      // Ignore malformed IPC payloads
    }
  }

  private emit(type: string, payload: unknown): void {
    this.latestValues.set(type, payload);
    const set = this.listeners.get(type);
    if (!set) return;
    for (const fn of set) {
      try {
        fn(payload);
      } catch {
        // Keep other listeners alive
      }
    }
  }

  private startBrowserDevMock(): void {
    // Lightweight mock data for `npm run dev` preview outside WebView2
    this.emit('config:full', {
      schemaVersion: 4,
      widgets: {
        lyric: {
          visible: true,
          x: 1975,
          y: 205,
          width: 565,
          height: 920,
          locked: true,
          clickThrough: true,
          hoverAutoHide: false,
          hideWithTopCards: false,
        },
        song: {
          visible: true,
          x: 1975,
          y: 35,
          width: 565,
          height: 140,
          locked: true,
          clickThrough: true,
          hoverAutoHide: true,
          hideWithTopCards: true,
        },
      },
      lyric: {
        primaryFont: 'Microsoft YaHei UI',
        fallbackFont: 'Segoe UI',
        fontSize: 'extraSmall',
        textAlign: 'center',
        boldEnabled: false,
        blurEffectEnabled: true,
        springAnimationEnabled: true,
        karaokeLyricEnabled: true,
        scaleEffectEnabled: true,
        currentLyricEnhanced: true,
        showTranslation: true,
        showTitleWhenNoLyric: true,
        hideOnPause: false,
        topFadeRange: 16,
        bottomFadeRange: 16,
        lyricBaseOpacity: 0.5,
        subLineFontSize: 0.62,
        subLineOpacity: 0.45,
        colorMode: 'auto',
        customColor: 'rgba(255, 255, 255, 1)',
        customShadowColor: 'rgba(0, 0, 0, 0.78)',
        noLyricText: '纯音乐，请欣赏',
        globalOffsetMs: 0,
      },
      music: {
        provider: 'auto',
        kuwoExePath: 'D:\\酷我音乐\\kuwo\\kuwomusic\\9.3.9.0_BD1\\bin\\kwmusic.exe',
        autoLaunchKuwo: false,
        lyricSourcePriority: ['netease', 'kugou', 'qq', 'lrclib'],
      },
      general: {
        topCardsHidden: false,
        autoHideOnFullscreen: true,
        hideLyricOnFullscreen: false,
        autoStart: false,
        pinnedAudioDeviceId: '',
        cardStyle: 'obsidian',
        topCardMode: 'bento',
      },
      island: {
        dockStyle: 'floating',
        monitorDeviceName: '',
        horizontalOffsetPx: 0,
        hoverDwellMs: 180,
        collapseDelayMs: 320,
        notifyOnTrackChange: true,
        notifyOnVolumeChange: true,
        notifyOnBluetooth: true,
        showMediaControls: true,
      },
    });

    this.emit('island:hover', { expanded: false, forceHidden: false });
    this.emit('music:capabilities', {
      canControl: true,
      canPlayPause: true,
      canPrevious: true,
      canNext: true,
      canFocusPlayer: true,
      activeSource: 'spotify',
    });

    this.emit('sensor:luminance', { theme: 'light-text', luminance: 30, mode: 'auto' });
    this.emit('sensor:battery', { available: true, percent: 85, name: 'AirPods Pro' });
    this.emit('sensor:audio', {
      deviceId: 'mock-device',
      deviceName: '耳机 (AirPods Pro)',
      shortName: 'AirPods Pro',
      volume: 0.42,
      isMuted: false,
      peakLeft: 0.35,
      peakRight: 0.38,
      peakMaster: 0.38,
      bars: [0.35, 0.58, 0.72, 0.85, 0.68, 0.52, 0.30],
    });
    this.emit('music:track', {
      hasSong: true,
      title: '可惜没如果',
      author: '林俊杰',
      album: '新地球',
      coverUrl: '',
      durationMs: 298000,
      source: 'mock',
    });
    this.emit('music:lyrics', {
      hasLyrics: true,
      isVerbatim: true,
      source: 'mock',
      noLyricText: '纯音乐，请欣赏',
      lines: [
        {
          startMs: 5000,
          endMs: 9200,
          text: '假如把犯得起的错 能错的都错过',
          translation: 'If we missed all the mistakes we could afford to make',
          words: [
            { startMs: 5000, durationMs: 420, text: '假' },
            { startMs: 5420, durationMs: 400, text: '如' },
            { startMs: 5820, durationMs: 360, text: '把' },
            { startMs: 6180, durationMs: 380, text: '犯' },
            { startMs: 6560, durationMs: 300, text: '得' },
            { startMs: 6860, durationMs: 340, text: '起' },
            { startMs: 7200, durationMs: 280, text: '的' },
            { startMs: 7480, durationMs: 520, text: '错 ' },
            { startMs: 8000, durationMs: 300, text: '能' },
            { startMs: 8300, durationMs: 300, text: '错' },
            { startMs: 8600, durationMs: 300, text: '的' },
            { startMs: 8900, durationMs: 300, text: '都错过' },
          ],
        },
        {
          startMs: 9400,
          endMs: 13200,
          text: '应该还来得及去悔过',
          translation: 'It might still be in time to regret',
          words: [
            { startMs: 9400, durationMs: 450, text: '应' },
            { startMs: 9850, durationMs: 450, text: '该' },
            { startMs: 10300, durationMs: 400, text: '还' },
            { startMs: 10700, durationMs: 450, text: '来' },
            { startMs: 11150, durationMs: 380, text: '得' },
            { startMs: 11530, durationMs: 420, text: '及' },
            { startMs: 11950, durationMs: 350, text: '去' },
            { startMs: 12300, durationMs: 450, text: '悔' },
            { startMs: 12750, durationMs: 450, text: '过' },
          ],
        },
      ],
    });

    const start = Date.now();
    setInterval(() => {
      this.emit('music:playback', {
        isPaused: false,
        positionMs: (Date.now() - start) % 16000,
        timestampMs: Date.now(),
        offsetMs: 0,
        songOffsetMs: 0,
        durationMs: 298000,
      });
    }, 200);
  }
}

export const ipcClient = new AwaDeskIpcClient();
