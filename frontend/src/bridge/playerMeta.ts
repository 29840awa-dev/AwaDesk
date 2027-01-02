export interface SupportedPlayerBadge {
  sourceIds: string[];
  label: string;
}

const PLAYER_DISPLAY_NAMES: Record<string, string> = {
  spotify: 'Spotify',
  netease: '网易云音乐',
  qqmusic: 'QQ 音乐',
  kugou: '酷狗音乐',
  kuwo: '酷我音乐',
  kuwo_smtc: '酷我音乐 (SMTC)',
  sodamusic: '汽水音乐',
  applemusic: 'Apple Music',
  lxmusic: '洛雪音乐',
  yesplaymusic: 'YesPlayMusic',
  musicfree: 'MusicFree',
  foobar2000: 'Foobar2000',
  aimp: 'AIMP',
  musicbee: 'MusicBee',
  tidal: 'TIDAL',
  qobuz: 'Qobuz',
  ytmusic: 'YouTube Music',
  cider: 'Cider',
  harmonoid: 'Harmonoid',
  dopamine: 'Dopamine',
  hyplayer: 'HyPlayer',
  saltplayer: 'Salt Player',
  browser_chrome: 'Chrome 网页音乐',
  browser_edge: 'Edge 网页音乐',
  browser_firefox: 'Firefox 网页音乐',
  browser_brave: 'Brave 网页音乐',
  browser_arc: 'Arc 网页音乐',
  browser_opera: 'Opera 网页音乐',
  browser_vivaldi: 'Vivaldi 网页音乐',
  smtc: '主流播放器 (SMTC)',
};

export const NATIVE_SUPPORTED_PLAYERS: SupportedPlayerBadge[] = [
  { sourceIds: ['netease'], label: '网易云音乐' },
  { sourceIds: ['qqmusic'], label: 'QQ 音乐' },
  { sourceIds: ['kugou'], label: '酷狗音乐' },
  { sourceIds: ['sodamusic'], label: '汽水音乐' },
  { sourceIds: ['spotify'], label: 'Spotify' },
  { sourceIds: ['applemusic'], label: 'Apple Music' },
  { sourceIds: ['lxmusic'], label: '洛雪音乐' },
  { sourceIds: ['kuwo', 'kuwo_smtc'], label: '酷我音乐' },
  { sourceIds: ['yesplaymusic'], label: 'YesPlayMusic' },
  { sourceIds: ['musicfree'], label: 'MusicFree' },
  { sourceIds: ['foobar2000'], label: 'Foobar2000' },
  { sourceIds: ['aimp'], label: 'AIMP' },
  { sourceIds: ['musicbee'], label: 'MusicBee' },
  { sourceIds: ['tidal'], label: 'TIDAL' },
];

export function getPlayerDisplayName(source: string | undefined | null, fallback = '播放器'): string {
  const norm = (source || '').trim().toLowerCase();
  if (!norm) return fallback;
  return PLAYER_DISPLAY_NAMES[norm] ?? source!.trim();
}
