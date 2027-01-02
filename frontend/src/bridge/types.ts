export interface WidgetInstanceConfig {
  visible: boolean;
  x: number;
  y: number;
  width: number;
  height: number;
  locked: boolean;
  clickThrough: boolean;
  hoverAutoHide: boolean;
  hideWithTopCards: boolean;
}

export interface LyricStyleConfig {
  primaryFont: string;
  fallbackFont: string;
  fontSize: 'extraSmall' | 'small' | 'medium' | 'large';
  textAlign: 'left' | 'center' | 'right';
  boldEnabled: boolean;
  blurEffectEnabled: boolean;
  springAnimationEnabled: boolean;
  karaokeLyricEnabled: boolean;
  scaleEffectEnabled: boolean;
  currentLyricEnhanced: boolean;
  showTranslation: boolean;
  subLineMode?: 'off' | 'translation' | 'romanization' | 'both';
  showTitleWhenNoLyric: boolean;
  hideOnPause: boolean;
  topFadeRange: number;
  bottomFadeRange: number;
  lyricBaseOpacity: number;
  subLineFontSize: number;
  subLineOpacity: number;
  colorMode: 'auto' | 'white' | 'dark' | 'custom';
  customColor: string;
  customShadowColor: string;
  noLyricText: string;
  globalOffsetMs: number;
}

export interface MusicConfig {
  provider: string;
  kuwoExePath: string;
  autoLaunchKuwo: boolean;
  lyricSourcePriority: string[];
}

export type TopCardMode = 'bento' | 'island';
export type IslandDockStyle = 'floating' | 'notch';

export interface GeneralConfig {
  topCardsHidden: boolean;
  autoHideOnFullscreen: boolean;
  hideLyricOnFullscreen: boolean;
  autoStart: boolean;
  pinnedAudioDeviceId: string;
  cardStyle?: 'matte' | 'obsidian' | 'apple';
  topCardMode?: TopCardMode;
}

export interface IslandConfig {
  dockStyle: IslandDockStyle;
  monitorDeviceName: string;
  horizontalOffsetPx: number;
  hoverDwellMs: number;
  collapseDelayMs: number;
  notifyOnTrackChange: boolean;
  notifyOnVolumeChange: boolean;
  notifyOnBluetooth: boolean;
  showMediaControls: boolean;
}

export interface AppConfig {
  schemaVersion: number;
  widgets: Record<string, WidgetInstanceConfig>;
  lyric: LyricStyleConfig;
  music: MusicConfig;
  general: GeneralConfig;
  island?: IslandConfig;
}

export interface MediaControlCapabilities {
  canControl: boolean;
  canPlayPause: boolean;
  canPrevious: boolean;
  canNext: boolean;
  canSeek: boolean;
  canFocusPlayer: boolean;
  activeSource: string;
}

export interface MonitorInfo {
  deviceName: string;
  label: string;
  isPrimary: boolean;
  width: number;
  height: number;
}

export interface IslandHoverPayload {
  expanded: boolean;
  forceHidden: boolean;
}

export interface TrackInfo {
  hasSong: boolean;
  title: string;
  author: string;
  album: string;
  coverUrl: string;
  durationMs: number;
  source: string;
}

export interface PlaybackClockPayload {
  isPaused: boolean;
  positionMs: number;
  timestampMs: number;
  offsetMs: number;
  durationMs: number;
  songOffsetMs?: number;
}

export interface LyricWord {
  startMs: number;
  durationMs: number;
  text: string;
}

export interface LyricLine {
  startMs: number;
  endMs: number;
  text: string;
  translation: string | null;
  words: LyricWord[] | null;
  romanization?: string | null;
}

export interface LyricDocument {
  hasLyrics: boolean;
  isVerbatim: boolean;
  source: string;
  lines: LyricLine[];
  noLyricText: string;
}

export interface LuminancePayload {
  theme: 'light-text' | 'dark-text' | 'custom';
  luminance: number;
  mode: string;
}

export interface AudioDeviceInfo {
  id: string;
  name: string;
  shortName: string;
  isCurrent: boolean;
}

export interface AudioSensorPayload {
  deviceId: string;
  deviceName: string;
  shortName: string;
  volume: number;
  isMuted: boolean;
  peakLeft: number;
  peakRight: number;
  peakMaster: number;
  bars: number[];
}

export interface BluetoothBatteryPayload {
  available: boolean;
  percent: number;
  name: string;
}

export interface AltModePayload {
  active: boolean;
}

export interface SettingsSystemInfo {
  dataDirectory: string;
  configPath: string;
  cacheFileCount: number;
  cacheTotalBytes: number;
  autoStartRegistered: boolean;
  appVersion: string;
  installedFonts: string[];
}

export interface SettingsActionResult {
  action: string;
  ok: boolean;
  message: string;
}

export interface IpcTopicMap {
  'config:full': AppConfig;
  'music:track': TrackInfo;
  'music:playback': PlaybackClockPayload;
  'music:lyrics': LyricDocument;
  'music:capabilities': MediaControlCapabilities;
  'sensor:luminance': LuminancePayload;
  'sensor:audio': AudioSensorPayload;
  'sensor:battery': BluetoothBatteryPayload;
  'audio:devices': { pinnedDeviceId: string; devices: AudioDeviceInfo[] };
  'display:monitors': { monitors: MonitorInfo[] };
  'island:hover': IslandHoverPayload;
  'window:altMode': AltModePayload;
  'settings:systemInfo': SettingsSystemInfo;
  'settings:actionResult': SettingsActionResult;
}

export type IpcTopic = keyof IpcTopicMap;
