import React from 'react';
import {
  Eye,
  EyeOff,
  Headphones,
  LayoutGrid,
  Lock,
  Monitor,
  Music2,
  RotateCcw,
  Unlock,
} from 'lucide-react';
import type {
  AppConfig,
  AudioSensorPayload,
  BluetoothBatteryPayload,
  TrackInfo,
  WidgetInstanceConfig,
} from '../bridge/types';
import { ipcClient } from '../bridge/ipc';
import { SectionCard, SegmentedControl, SettingRow, ToggleSwitch } from './components';

interface CardsTabProps {
  config: AppConfig;
  track: TrackInfo;
  audio: AudioSensorPayload;
  battery: BluetoothBatteryPayload;
  onUpdateConfig: (mutator: (draft: AppConfig) => void, debounce?: boolean) => void;
}

const WIDGET_META: Record<
  'song' | 'lyric',
  { title: string; subtitle: string; altDragHint?: string }
> = {
  song: {
    title: '顶部音乐与耳机 Bento 卡片',
    subtitle: '封面取色 · 曲目信息 · 蓝牙电量 · 17 段 WASAPI 声浪 · 实时音量与进度条',
    altDragHint: '锁定状态下也可按住 Alt 键直接拖移位置',
  },
  lyric: {
    title: '桌面逐字歌词',
    subtitle: '苹果风弹簧滚动 · 逐字卡拉 OK 扫色 · 自动景深模糊与背景亮度适配',
  },
};

export const CardsTab: React.FC<CardsTabProps> = ({
  config,
  track,
  audio,
  battery,
  onUpdateConfig,
}) => {
  const renderWidgetCard = (id: 'song' | 'lyric') => {
    const w: WidgetInstanceConfig | undefined = config.widgets[id];
    if (!w) return null;
    const meta = WIDGET_META[id];

    const patchWidget = (patch: Partial<WidgetInstanceConfig>, debounce = false) => {
      onUpdateConfig((draft) => {
        if (draft.widgets[id]) {
          Object.assign(draft.widgets[id], patch);
        }
      }, debounce);
    };

    const handleNumber = (field: 'x' | 'y' | 'width' | 'height', raw: string) => {
      const val = Number(raw);
      if (!Number.isFinite(val)) return;
      const clamped =
        field === 'width'
          ? Math.max(120, Math.min(3840, Math.round(val)))
          : field === 'height'
          ? Math.max(60, Math.min(2160, Math.round(val)))
          : Math.max(-3840, Math.min(7680, Math.round(val)));
      patchWidget({ [field]: clamped }, true);
    };

    return (
      <SectionCard
        key={id}
        title={meta.title}
        subtitle={meta.subtitle}
        icon={<LayoutGrid size={16} color="#e0a458" />}
        right={
          <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
            <button
              type="button"
              className="st-btn st-btn-sm"
              onClick={() => ipcClient.send('window:resetPositions', { widgetId: id })}
            >
              <RotateCcw size={13} />
              重置坐标
            </button>
            <ToggleSwitch
              checked={w.visible}
              onChange={(next) => patchWidget({ visible: next })}
              ariaLabel={`显示${meta.title}`}
            />
          </div>
        }
      >
        {id === 'song' && (
          <SettingRow
            title="卡片视觉风格"
            description="经典哑光为原始纯色质感；黑金微光带紧致微高光；原生苹果为大圆角通透玻璃质感"
          >
            <SegmentedControl<'matte' | 'obsidian' | 'apple'>
              value={
                config.general.cardStyle === 'apple'
                  ? 'apple'
                  : config.general.cardStyle === 'matte'
                  ? 'matte'
                  : 'obsidian'
              }
              options={[
                { value: 'matte', label: '经典哑光' },
                { value: 'obsidian', label: '黑金微光' },
                { value: 'apple', label: '原生苹果' },
              ]}
              onChange={(v) =>
                onUpdateConfig((draft) => {
                  draft.general.cardStyle = v;
                })
              }
            />
          </SettingRow>
        )}

        <SettingRow
          title="锁定位置"
          description={
            w.locked
              ? meta.altDragHint ?? '已锁定防误触；解锁后可直接拖动调整位置'
              : '当前已解锁，桌面卡片可直接拖拽移动'
          }
        >
          <button
            type="button"
            className={`st-btn st-btn-sm ${!w.locked ? 'st-btn-primary' : ''}`}
            onClick={() => patchWidget({ locked: !w.locked })}
          >
            {w.locked ? <Lock size={13} /> : <Unlock size={13} />}
            {w.locked ? '已锁定（点击解锁）' : '已解锁（点击锁定）'}
          </button>
        </SettingRow>

        <SettingRow
          title="鼠标穿透（Click-Through）"
          description="锁定时点击卡片区域直接穿透到底层窗口，不遮挡操作"
        >
          <ToggleSwitch
            checked={w.clickThrough}
            onChange={(next) => patchWidget({ clickThrough: next })}
          />
        </SettingRow>

        <SettingRow
          title="鼠标悬停自动隐身"
          description="光标移入卡片范围时平滑淡出，移出后自动恢复显示"
        >
          <ToggleSwitch
            checked={w.hoverAutoHide}
            onChange={(next) => patchWidget({ hoverAutoHide: next })}
          />
        </SettingRow>

        <SettingRow
          title="跟随顶栏快捷隐藏"
          description="按下 Ctrl+Alt+H 隐藏顶部卡片时同步隐身"
        >
          <ToggleSwitch
            checked={w.hideWithTopCards}
            onChange={(next) => patchWidget({ hideWithTopCards: next })}
          />
        </SettingRow>

        <div className="st-divider" />

        <div className="st-grid-4">
          <div className="st-bound-field">
            <span className="st-bound-label">X 坐标 (px)</span>
            <input
              type="number"
              className="st-input st-num-input"
              style={{ width: '100%' }}
              value={Math.round(w.x)}
              onChange={(e) => handleNumber('x', e.target.value)}
            />
          </div>
          <div className="st-bound-field">
            <span className="st-bound-label">Y 坐标 (px)</span>
            <input
              type="number"
              className="st-input st-num-input"
              style={{ width: '100%' }}
              value={Math.round(w.y)}
              onChange={(e) => handleNumber('y', e.target.value)}
            />
          </div>
          <div className="st-bound-field">
            <span className="st-bound-label">宽度 (px)</span>
            <input
              type="number"
              className="st-input st-num-input"
              style={{ width: '100%' }}
              value={Math.round(w.width)}
              onChange={(e) => handleNumber('width', e.target.value)}
            />
          </div>
          <div className="st-bound-field">
            <span className="st-bound-label">高度 (px)</span>
            <input
              type="number"
              className="st-input st-num-input"
              style={{ width: '100%' }}
              value={Math.round(w.height)}
              onChange={(e) => handleNumber('height', e.target.value)}
            />
          </div>
        </div>
      </SectionCard>
    );
  };

  const sourceLabel =
    track.source === 'spotify'
      ? 'Spotify SMTC'
      : track.source === 'kuwo'
      ? '酷我音乐'
      : track.source || '等待中';

  return (
    <div className="st-stack">
      {/* Live Status Overview */}
      <div className="st-grid-2">
        <div className="st-card" style={{ gap: 8 }}>
          <div style={{ display: 'flex', alignItems: 'center', gap: 12 }}>
            <div className="st-sidebar-cover" style={{ width: 48, height: 48, flex: '0 0 48px', borderRadius: 10 }}>
              {track.coverUrl ? (
                <img src={track.coverUrl} alt="" />
              ) : (
                <Music2 size={20} color="#e0a458" />
              )}
            </div>
            <div style={{ minWidth: 0, flex: 1 }}>
              <div style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
                <span className="st-badge st-badge-gold">{sourceLabel}</span>
              </div>
              <div
                style={{
                  fontSize: 14.5,
                  fontWeight: 700,
                  marginTop: 4,
                  whiteSpace: 'nowrap',
                  overflow: 'hidden',
                  textOverflow: 'ellipsis',
                }}
              >
                {track.hasSong ? track.title : '当前未检测到播放曲目'}
              </div>
              <div
                style={{
                  fontSize: 12,
                  color: 'var(--st-subtext)',
                  whiteSpace: 'nowrap',
                  overflow: 'hidden',
                  textOverflow: 'ellipsis',
                }}
              >
                {track.hasSong ? track.author || '未知艺术家' : '支持 Spotify / 酷我音乐自动接管'}
              </div>
            </div>
          </div>
        </div>

        <div className="st-card" style={{ gap: 8, justifyContent: 'center' }}>
          <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between' }}>
            <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
              <Headphones size={16} color="#e0a458" />
              <span style={{ fontWeight: 700, fontSize: 14 }}>{audio.shortName || '系统音频设备'}</span>
            </div>
            {battery.available && battery.percent >= 0 && (
              <span className="st-badge st-badge-ok">电量 {battery.percent}%</span>
            )}
          </div>
          <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', fontSize: 12.5, color: 'var(--st-subtext)' }}>
            <span>当前音量：{audio.isMuted ? '已静音' : `${Math.round(audio.volume * 100)}%`}</span>
            <button
              type="button"
              className="st-btn st-btn-sm"
              onClick={() => ipcClient.send('window:resetPositions', { widgetId: 'all' })}
            >
              <RotateCcw size={12} />
              一键重置全部坐标
            </button>
          </div>
        </div>
      </div>

      {/* Quick Visibility & Fullscreen Avoidance */}
      <SectionCard
        title="快捷显示与全屏避让"
        subtitle="随时切换沉浸模式或在游戏/全屏视频时自动退避"
        icon={<Monitor size={16} color="#e0a458" />}
      >
        <SettingRow
          title="隐藏顶部卡片（仅保留歌词）"
          description="等同于全局快捷键 Ctrl+Alt+H 或双击系统托盘图标"
        >
          <button
            type="button"
            className={`st-btn st-btn-sm ${config.general.topCardsHidden ? 'st-btn-primary' : ''}`}
            onClick={() =>
              onUpdateConfig((d) => {
                d.general.topCardsHidden = !d.general.topCardsHidden;
              })
            }
          >
            {config.general.topCardsHidden ? <EyeOff size={13} /> : <Eye size={13} />}
            {config.general.topCardsHidden ? '顶栏已隐藏' : '顶栏显示中'}
          </button>
        </SettingRow>

        <SettingRow
          title="全屏应用自动隐藏顶部卡片"
          description="检测到独占全屏游戏或全屏视频时自动淡出顶部 Bento 卡片"
        >
          <ToggleSwitch
            checked={config.general.autoHideOnFullscreen}
            onChange={(next) =>
              onUpdateConfig((d) => {
                d.general.autoHideOnFullscreen = next;
              })
            }
          />
        </SettingRow>

        <SettingRow
          title="全屏时同时隐藏桌面歌词"
          description="开启后全屏看电影或打游戏时连同桌面歌词一起隐藏"
        >
          <ToggleSwitch
            checked={config.general.hideLyricOnFullscreen}
            onChange={(next) =>
              onUpdateConfig((d) => {
                d.general.hideLyricOnFullscreen = next;
              })
            }
          />
        </SettingRow>
      </SectionCard>

      {renderWidgetCard('song')}
      {renderWidgetCard('lyric')}
    </div>
  );
};
