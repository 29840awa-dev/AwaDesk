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

export interface GeneralConfig {
  topCardsHidden: boolean;
  autoHideOnFullscreen: boolean;
  hideLyricOnFullscreen: boolean;
  autoStart: boolean;
  pinnedAudioDeviceId: string;
  cardStyle?: 'matte' | 'obsidian' | 'apple';
}

export interface AppConfig {
  schemaVersion: number;
  widgets: Record<string, WidgetInstanceConfig>;
  lyric: LyricStyleConfig;
  music: MusicConfig;
  general: GeneralConfig;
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
  'sensor:luminance': LuminancePayload;
  'sensor:audio': AudioSensorPayload;
  'sensor:battery': BluetoothBatteryPayload;
  'audio:devices': { pinnedDeviceId: string; devices: AudioDeviceInfo[] };
  'window:altMode': AltModePayload;
  'settings:systemInfo': SettingsSystemInfo;
  'settings:actionResult': SettingsActionResult;
}

export type IpcTopic = keyof IpcTopicMap;
