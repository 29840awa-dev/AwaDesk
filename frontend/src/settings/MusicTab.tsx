import React from 'react';
import {
  ArrowDown,
  ArrowUp,
  Clock,
  Database,
  FolderOpen,
  Play,
  Radio,
  RefreshCw,
  RotateCcw,
  Trash2,
} from 'lucide-react';
import type {
  AppConfig,
  LyricDocument,
  PlaybackClockPayload,
  SettingsSystemInfo,
  TrackInfo,
} from '../bridge/types';
import { ipcClient } from '../bridge/ipc';
import { SectionCard, SettingRow, SliderRow, ToggleSwitch } from './components';

interface MusicTabProps {
  config: AppConfig;
  track: TrackInfo;
  playback: PlaybackClockPayload;
  lyricDoc: LyricDocument;
  systemInfo: SettingsSystemInfo | null;
  onUpdateConfig: (mutator: (draft: AppConfig) => void, debounce?: boolean) => void;
}

const SOURCE_META: Record<string, { name: string; desc: string }> = {
  netease: { name: '网易云音乐 (Netease)', desc: 'YRC 真逐字时间轴 + 高质量人工中文翻译' },
  kugou: { name: '酷狗音乐 (Kugou)', desc: 'KRC 真逐字时间轴 + 丰富华语与欧美曲库' },
  qq: { name: 'QQ 音乐 (QQ Music)', desc: 'QRC 逐字 / LRC 歌词与官方译文' },
  lrclib: { name: 'LRCLIB (海外母带库)', desc: '海外原盘与 MV 加长母带精准时长对齐' },
};

const PROVIDERS: Array<{ id: string; title: string; desc: string; tag?: string }> = [
  {
    id: 'auto',
    title: '双引擎自动切换',
    desc: '同时监听 Spotify (SMTC) 与酷我音乐，谁在播放自动切到谁',
    tag: '推荐',
  },
  {
    id: 'spotify',
    title: '仅 Spotify (SMTC)',
    desc: '通过 Windows SMTC 获取精确时间轴与高清封面，忽略酷我',
  },
  {
    id: 'kuwo',
    title: '仅酷我音乐',
    desc: '仅监听酷我音乐桌面端窗口与 CoreAudio 音频会话',
  },
];

function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
}

function formatOffset(ms: number): string {
  if (ms === 0) return '0 ms';
  return ms > 0 ? `+${ms} ms` : `${ms} ms`;
}

export const MusicTab: React.FC<MusicTabProps> = ({
  config,
  track,
  playback,
  lyricDoc,
  systemInfo,
  onUpdateConfig,
}) => {
  const songOffsetMs =
    typeof playback.songOffsetMs === 'number'
      ? playback.songOffsetMs
      : playback.offsetMs - config.lyric.globalOffsetMs;

  const movePriority = (index: number, delta: -1 | 1) => {
    const target = index + delta;
    const list = [...config.music.lyricSourcePriority];
    if (target < 0 || target >= list.length) return;
    const [item] = list.splice(index, 1);
    list.splice(target, 0, item);
    onUpdateConfig((d) => {
      d.music.lyricSourcePriority = list;
    });
  };

  const resetPriority = () => {
    onUpdateConfig((d) => {
      d.music.lyricSourcePriority = ['netease', 'kugou', 'qq', 'lrclib'];
    });
  };

  return (
    <div className="st-stack">
      {/* Per-song Real-time Offset & Refetch */}
      <SectionCard
        title="当前歌曲时间轴校准"
        subtitle={
          track.hasSong
            ? `${track.title}${track.author ? ` - ${track.author}` : ''} · 词源：${
                lyricDoc.source || 'none'
              }${lyricDoc.isVerbatim ? '（逐字）' : ''}`
            : '播放任意歌曲后可在此进行单曲持久化微调（支持 Ctrl+Alt+[ / ]）'
        }
        icon={<Clock size={16} color="#e0a458" />}
        right={
          <button
            type="button"
            className="st-btn st-btn-sm"
            disabled={!track.hasSong}
            onClick={() => ipcClient.send('lyric:refetch')}
          >
            <RefreshCw size={13} />
            忽略缓存重抓
          </button>
        }
      >
        <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap', gap: 10 }}>
          <div>
            <div style={{ fontSize: 12, color: 'var(--st-subtext)' }}>当前单曲偏移（自动随歌记忆）</div>
            <div style={{ fontSize: 22, fontWeight: 700, fontVariantNumeric: 'tabular-nums', color: '#f6cf94' }}>
              {formatOffset(songOffsetMs)}
            </div>
          </div>
          <div style={{ display: 'flex', flexWrap: 'wrap', gap: 6 }}>
            {[-1000, -500, -200, 200, 500, 1000].map((delta) => (
              <button
                key={delta}
                type="button"
                className="st-btn st-btn-sm"
                disabled={!track.hasSong}
                onClick={() => ipcClient.send('lyric:adjustOffset', { deltaMs: delta })}
              >
                {delta > 0 ? `+${delta}` : delta} ms
              </button>
            ))}
            <button
              type="button"
              className="st-btn st-btn-sm"
              disabled={!track.hasSong || songOffsetMs === 0}
              onClick={() => ipcClient.send('lyric:resetOffset')}
            >
              <RotateCcw size={12} />
              归零
            </button>
          </div>
        </div>

        <SettingRow
          title="单曲滑块精调"
          description="正值让歌词提前出现（歌词慢了），负值让歌词延后（歌词快了）"
        >
          <div className="st-slider-wrap">
            <input
              type="range"
              className="st-slider"
              min={-5000}
              max={5000}
              step={50}
              disabled={!track.hasSong}
              value={Math.max(-5000, Math.min(5000, songOffsetMs))}
              onChange={(e) =>
                ipcClient.send('lyric:setSongOffset', { offsetMs: Number(e.target.value) })
              }
            />
            <span className="st-slider-val">{formatOffset(songOffsetMs)}</span>
          </div>
        </SettingRow>

        <div className="st-divider" />

        <SliderRow
          title="全局默认歌词偏移"
          description={`叠加到所有歌曲上（当前实际总偏移：${formatOffset(playback.offsetMs)}）`}
          value={config.lyric.globalOffsetMs}
          min={-3000}
          max={3000}
          step={50}
          formatValue={formatOffset}
          onChange={(v) =>
            onUpdateConfig((d) => {
              d.lyric.globalOffsetMs = v;
            }, true)
          }
        />
      </SectionCard>

      {/* Music Engine Mode */}
      <SectionCard
        title="音乐播放源引擎"
        subtitle="切换实时生效，无需重启 AwaDesk"
        icon={<Radio size={16} color="#e0a458" />}
      >
        <div className="st-grid-3">
          {PROVIDERS.map((p) => {
            const active = (config.music.provider || 'auto').toLowerCase() === p.id;
            return (
              <button
                key={p.id}
                type="button"
                className={`st-tile ${active ? 'is-active' : ''}`}
                onClick={() =>
                  onUpdateConfig((d) => {
                    d.music.provider = p.id;
                  })
                }
              >
                <div className="st-tile-title">
                  <span>{p.title}</span>
                  {p.tag && <span className="st-badge st-badge-gold">{p.tag}</span>}
                </div>
                <div className="st-tile-desc">{p.desc}</div>
              </button>
            );
          })}
        </div>
      </SectionCard>

      {/* Lyric Source Priority */}
      <SectionCard
        title="歌词源优先级"
        subtitle="多源并行竞速后，在同等匹配置信度与时长对齐条件下优先采纳排位靠前的词源"
        icon={<Database size={16} color="#e0a458" />}
        right={
          <button type="button" className="st-btn st-btn-sm" onClick={resetPriority}>
            <RotateCcw size={12} />
            恢复默认顺序
          </button>
        }
      >
        <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
          {config.music.lyricSourcePriority.map((src, idx) => {
            const meta = SOURCE_META[src.toLowerCase()] ?? { name: src, desc: '自定义扩展词源' };
            return (
              <div key={src} className="st-prio-item">
                <div style={{ display: 'flex', alignItems: 'center', gap: 11, minWidth: 0 }}>
                  <span className="st-prio-rank">{idx + 1}</span>
                  <div style={{ minWidth: 0 }}>
                    <div style={{ fontWeight: 600, fontSize: 13 }}>{meta.name}</div>
                    <div style={{ fontSize: 11.5, color: 'var(--st-subtext)' }}>{meta.desc}</div>
                  </div>
                </div>
                <div style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
                  <button
                    type="button"
                    className="st-btn st-btn-sm"
                    disabled={idx === 0}
                    onClick={() => movePriority(idx, -1)}
                    title="上移优先级"
                  >
                    <ArrowUp size={13} />
                  </button>
                  <button
                    type="button"
                    className="st-btn st-btn-sm"
                    disabled={idx === config.music.lyricSourcePriority.length - 1}
                    onClick={() => movePriority(idx, 1)}
                    title="下移优先级"
                  >
                    <ArrowDown size={13} />
                  </button>
                </div>
              </div>
            );
          })}
        </div>
      </SectionCard>

      {/* Kuwo Integration & Cache */}
      <SectionCard
        title="酷我音乐联动与本地词库缓存"
        subtitle="缓存版本 v13，含跨时长母带对齐与单曲偏移持久化"
        icon={<FolderOpen size={16} color="#e0a458" />}
      >
        <SettingRow title="启动 AwaDesk 时自动打开酷我音乐" description="启动后延迟 1.5 秒静默拉起，避免与界面抢占 I/O">
          <ToggleSwitch
            checked={config.music.autoLaunchKuwo}
            onChange={(next) =>
              onUpdateConfig((d) => {
                d.music.autoLaunchKuwo = next;
              })
            }
          />
        </SettingRow>

        <div style={{ display: 'flex', flexDirection: 'column', gap: 6 }}>
          <div className="st-row-title">酷我音乐可执行文件路径</div>
          <div style={{ display: 'flex', gap: 8 }}>
            <input
              type="text"
              className="st-input"
              style={{ flex: 1 }}
              value={config.music.kuwoExePath}
              onChange={(e) =>
                onUpdateConfig((d) => {
                  d.music.kuwoExePath = e.target.value;
                }, true)
              }
            />
            <button
              type="button"
              className="st-btn"
              onClick={() => ipcClient.send('app:pickKuwoExe')}
            >
              浏览...
            </button>
            <button
              type="button"
              className="st-btn st-btn-primary"
              onClick={() => ipcClient.send('app:launchKuwo')}
            >
              <Play size={13} />
              立即启动
            </button>
          </div>
        </div>

        <div className="st-divider" />

        <SettingRow
          title="本地歌词缓存"
          description={
            systemInfo
              ? `当前已缓存 ${systemInfo.cacheFileCount} 首曲目 · 共 ${formatBytes(
                  systemInfo.cacheTotalBytes
                )}`
              : '正在统计本地缓存...'
          }
        >
          <button
            type="button"
            className="st-btn st-btn-danger st-btn-sm"
            onClick={() => ipcClient.send('lyric:clearCache')}
          >
            <Trash2 size={13} />
            清空歌词缓存
          </button>
        </SettingRow>
      </SectionCard>
    </div>
  );
};
