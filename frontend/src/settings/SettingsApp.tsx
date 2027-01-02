import React, { useCallback, useEffect, useRef, useState } from 'react';
import {
  CheckCircle2,
  AlertCircle,
  LayoutGrid,
  Music2,
  Sliders,
  Sparkles,
  Wrench,
} from 'lucide-react';
import { syncCustomFontFaces } from '../bridge/customFonts';
import { ipcClient } from '../bridge/ipc';
import type {
  AppConfig,
  AudioDeviceInfo,
  AudioSensorPayload,
  BluetoothBatteryPayload,
  ImportedFontInfo,
  LuminancePayload,
  LyricDocument,
  MonitorInfo,
  PlaybackClockPayload,
  SettingsActionResult,
  SettingsSystemInfo,
  TrackInfo,
} from '../bridge/types';
import { CardsTab } from './CardsTab';
import { LyricTab } from './LyricTab';
import { MusicTab } from './MusicTab';
import { OnboardingWizard } from './OnboardingWizard';
import { SystemTab } from './SystemTab';
import './settings.css';

type TabId = 'cards' | 'lyric' | 'music' | 'system';

const TABS: Array<{
  id: TabId;
  label: string;
  pageTitle: string;
  pageDesc: string;
  icon: React.FC<{ size?: number }>;
}> = [
  {
    id: 'cards',
    label: '卡片与布局',
    pageTitle: '卡片与桌面布局',
    pageDesc: '切换常驻 Bento / 顶部灵动岛形态，管理桌面歌词显隐、外观与布局',
    icon: LayoutGrid,
  },
  {
    id: 'lyric',
    label: '歌词外观',
    pageTitle: '歌词外观与苹果风动效',
    pageDesc: '调节字体字号、背景亮度色彩适配、景深模糊、逐字扫色与双语翻译',
    icon: Sparkles,
  },
  {
    id: 'music',
    label: '词源与时间轴',
    pageTitle: '时间轴校准与音乐词源',
    pageDesc: '单曲与全局偏移校准、主流播放器与酷我自动接管、歌词源优先级排序与缓存清理',
    icon: Sliders,
  },
  {
    id: 'system',
    label: '音频与系统',
    pageTitle: '音频设备与系统集成',
    pageDesc: '锁定声浪与音量监听设备、配置开机自启、查看全局快捷键与数据目录',
    icon: Wrench,
  },
];

export const SettingsApp: React.FC = () => {
  const [activeTab, setActiveTab] = useState<TabId>('cards');
  const [showOnboarding, setShowOnboarding] = useState(false);
  const [config, setConfig] = useState<AppConfig | null>(null);
  const [track, setTrack] = useState<TrackInfo>({
    hasSong: false,
    title: '',
    author: '',
    album: '',
    coverUrl: '',
    durationMs: 0,
    source: 'kuwo',
  });
  const [playback, setPlayback] = useState<PlaybackClockPayload>({
    isPaused: true,
    positionMs: 0,
    timestampMs: 0,
    offsetMs: 0,
    durationMs: 0,
    songOffsetMs: 0,
  });
  const [lyricDoc, setLyricDoc] = useState<LyricDocument>({
    hasLyrics: false,
    isVerbatim: false,
    source: 'none',
    lines: [],
    noLyricText: '纯音乐，请欣赏',
  });
  const [luminance, setLuminance] = useState<LuminancePayload>({
    theme: 'light-text',
    luminance: 30,
    mode: 'auto',
  });
  const [audio, setAudio] = useState<AudioSensorPayload>({
    deviceId: '',
    deviceName: '',
    shortName: '系统音频',
    volume: 0.5,
    isMuted: false,
    peakLeft: 0,
    peakRight: 0,
    peakMaster: 0,
    bars: [],
  });
  const [battery, setBattery] = useState<BluetoothBatteryPayload>({
    available: false,
    percent: -1,
    name: '',
  });
  const [audioDevices, setAudioDevices] = useState<AudioDeviceInfo[]>([]);
  const [monitors, setMonitors] = useState<MonitorInfo[]>([]);
  const [systemInfo, setSystemInfo] = useState<SettingsSystemInfo | null>(null);
  const [importedFonts, setImportedFonts] = useState<ImportedFontInfo[]>([]);
  const [toast, setToast] = useState<{ ok: boolean; message: string } | null>(null);

  const debounceTimerRef = useRef<number | null>(null);
  const toastTimerRef = useRef<number | null>(null);

  const showToast = useCallback((message: string, ok = true) => {
    setToast({ ok, message });
    if (toastTimerRef.current !== null) {
      window.clearTimeout(toastTimerRef.current);
    }
    toastTimerRef.current = window.setTimeout(() => {
      setToast(null);
      toastTimerRef.current = null;
    }, 2600);
  }, []);

  const refreshSystemData = useCallback(() => {
    ipcClient.send('audio:listDevices');
    ipcClient.send('display:listMonitors');
    ipcClient.send('settings:getSystemInfo');
  }, []);

  useEffect(() => {
    document.title = 'AwaDesk 设置中心';
    const unsubs = [
      ipcClient.subscribe('config:full', (cfg) => setConfig(cfg)),
      ipcClient.subscribe('music:track', (t) => setTrack(t)),
      ipcClient.subscribe('music:playback', (pb) => setPlayback(pb)),
      ipcClient.subscribe('music:lyrics', (doc) => setLyricDoc(doc)),
      ipcClient.subscribe('sensor:luminance', (l) => setLuminance(l)),
      ipcClient.subscribe('sensor:audio', (a) => setAudio(a)),
      ipcClient.subscribe('sensor:battery', (b) => setBattery(b)),
      ipcClient.subscribe('audio:devices', (d) => setAudioDevices(d.devices || [])),
      ipcClient.subscribe('display:monitors', (d) => setMonitors(d.monitors || [])),
      ipcClient.subscribe('settings:systemInfo', (info) => setSystemInfo(info)),
      ipcClient.subscribe('fonts:custom', (payload) => {
        const list = payload?.fonts ?? [];
        setImportedFonts(list);
        syncCustomFontFaces(list);
      }),
      ipcClient.subscribe('settings:actionResult', (res: SettingsActionResult) => {
        showToast(res.message, res.ok);
      }),
    ];

    refreshSystemData();
    const retry = window.setTimeout(refreshSystemData, 350);

    return () => {
      window.clearTimeout(retry);
      if (debounceTimerRef.current !== null) window.clearTimeout(debounceTimerRef.current);
      if (toastTimerRef.current !== null) window.clearTimeout(toastTimerRef.current);
      unsubs.forEach((u) => u());
    };
  }, [refreshSystemData, showToast]);

  const handleUpdateConfig = useCallback(
    (mutator: (draft: AppConfig) => void, debounce = false) => {
      setConfig((prev) => {
        if (!prev) return prev;
        const next: AppConfig = JSON.parse(JSON.stringify(prev));
        mutator(next);

        if (debounce) {
          if (debounceTimerRef.current !== null) {
            window.clearTimeout(debounceTimerRef.current);
          }
          debounceTimerRef.current = window.setTimeout(() => {
            ipcClient.send('config:update', next);
            debounceTimerRef.current = null;
          }, 90);
        } else {
          if (debounceTimerRef.current !== null) {
            window.clearTimeout(debounceTimerRef.current);
            debounceTimerRef.current = null;
          }
          ipcClient.send('config:update', next);
        }
        return next;
      });
    },
    []
  );

  const handleFinishOnboarding = useCallback(() => {
    handleUpdateConfig((draft) => {
      draft.general.onboardingCompleted = true;
    });
    setShowOnboarding(false);
  }, [handleUpdateConfig]);

  const isOnboardingVisible = Boolean(
    config && (config.general.onboardingCompleted === false || showOnboarding)
  );

  const currentTabMeta = TABS.find((t) => t.id === activeTab) ?? TABS[0];

  if (isOnboardingVisible && config) {
    return (
      <div className="settings-shell">
        <OnboardingWizard
          config={config}
          installedFonts={systemInfo?.installedFonts ?? []}
          onUpdateConfig={handleUpdateConfig}
          onFinish={handleFinishOnboarding}
        />
        {toast && (
          <div className={`st-toast ${toast.ok ? '' : 'is-error'}`} role="status">
            {toast.ok ? (
              <CheckCircle2 size={15} color="#5cd69b" />
            ) : (
              <AlertCircle size={15} color="#ef6b6b" />
            )}
            <span>{toast.message}</span>
          </div>
        )}
      </div>
    );
  }

  return (
    <div className="settings-shell">
      {/* Left Navigation Sidebar */}
      <aside className="st-sidebar">
        <div className="st-brand">
          <div className="st-brand-mark" aria-hidden="true">
            <span className="st-brand-bar" style={{ height: 8 }} />
            <span className="st-brand-bar" style={{ height: 15 }} />
            <span className="st-brand-bar" style={{ height: 10 }} />
          </div>
          <div>
            <div className="st-brand-title">AwaDesk</div>
            <div className="st-brand-sub">可视化设置中心</div>
          </div>
        </div>

        <nav className="st-nav" aria-label="设置分组">
          {TABS.map((tab) => {
            const Icon = tab.icon;
            const active = tab.id === activeTab;
            return (
              <button
                key={tab.id}
                type="button"
                className={`st-nav-item ${active ? 'is-active' : ''}`}
                onClick={() => {
                  setActiveTab(tab.id);
                  if (tab.id === 'cards') {
                    ipcClient.send('display:listMonitors');
                  } else if (tab.id === 'system' || tab.id === 'music') {
                    refreshSystemData();
                  }
                }}
              >
                <Icon size={16} />
                <span>{tab.label}</span>
              </button>
            );
          })}
        </nav>

        {/* Bottom Mini Now Playing Status */}
        <div className="st-sidebar-now">
          <div className="st-sidebar-cover">
            {track.coverUrl ? (
              <img src={track.coverUrl} alt="" />
            ) : (
              <Music2 size={16} />
            )}
          </div>
          <div className="st-sidebar-meta">
            <div className="st-sidebar-song">
              {track.hasSong ? track.title : '等待播放...'}
            </div>
            <div className="st-sidebar-artist">
              {track.hasSong
                ? `${playback.isPaused ? '已暂停 · ' : ''}${track.author || '未知歌手'}`
                : '主流播放器 / 酷我自动接管'}
            </div>
          </div>
        </div>

        <div className="st-sidebar-foot">
          <span className="st-live-dot">实时生效</span>
          <span>v{systemInfo?.appVersion || '1.2.0'}</span>
        </div>
      </aside>

      {/* Right Scrollable Content */}
      <main className="st-main">
        <header className="st-topbar">
          <div>
            <h1 className="st-page-title">{currentTabMeta.pageTitle}</h1>
            <p className="st-page-desc">{currentTabMeta.pageDesc}</p>
          </div>
          <span className="st-badge st-badge-gold">改动即时保存至 config.json</span>
        </header>

        <div className="st-scroll">
          {!config ? (
            <div style={{ color: 'var(--st-subtext)', padding: '40px 0', textAlign: 'center' }}>
              正在连接 AwaDesk 原生宿主并加载配置...
            </div>
          ) : activeTab === 'cards' ? (
            <CardsTab
              config={config}
              track={track}
              audio={audio}
              battery={battery}
              monitors={monitors}
              onRefreshMonitors={() => ipcClient.send('display:listMonitors')}
              onUpdateConfig={handleUpdateConfig}
            />
          ) : activeTab === 'lyric' ? (
            <LyricTab
              config={config}
              luminance={luminance}
              installedFonts={systemInfo?.installedFonts ?? []}
              importedFonts={importedFonts}
              onUpdateConfig={handleUpdateConfig}
            />
          ) : activeTab === 'music' ? (
            <MusicTab
              config={config}
              track={track}
              playback={playback}
              lyricDoc={lyricDoc}
              systemInfo={systemInfo}
              onUpdateConfig={handleUpdateConfig}
            />
          ) : (
            <SystemTab
              config={config}
              audioDevices={audioDevices}
              systemInfo={systemInfo}
              onRefreshDevices={() => ipcClient.send('audio:listDevices')}
              onOpenOnboarding={() => setShowOnboarding(true)}
              onUpdateConfig={handleUpdateConfig}
            />
          )}
        </div>

        {toast && (
          <div className={`st-toast ${toast.ok ? '' : 'is-error'}`} role="status">
            {toast.ok ? (
              <CheckCircle2 size={15} color="#5cd69b" />
            ) : (
              <AlertCircle size={15} color="#ef6b6b" />
            )}
            <span>{toast.message}</span>
          </div>
        )}
      </main>
    </div>
  );
};
