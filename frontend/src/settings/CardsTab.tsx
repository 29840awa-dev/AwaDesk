import React, { useEffect, useState } from 'react';
import {
  AlignCenterHorizontal,
  AlignHorizontalJustifyEnd,
  AlignHorizontalJustifyStart,
  Eye,
  EyeOff,
  GripVertical,
  Headphones,
  LayoutGrid,
  Lock,
  Monitor,
  Move,
  Music2,
  RefreshCw,
  RotateCcw,
  Sparkles,
  Unlock,
} from 'lucide-react';
import type {
  AppConfig,
  AudioSensorPayload,
  BluetoothBatteryPayload,
  IslandConfig,
  IslandDockStyle,
  IslandLayoutDensity,
  IslandPickStatePayload,
  IslandPositionMode,
  MonitorInfo,
  TopCardMode,
  TrackInfo,
  WidgetInstanceConfig,
} from '../bridge/types';
import { ipcClient } from '../bridge/ipc';
import { getPlayerDisplayName } from '../bridge/playerMeta';
import { DEFAULT_ISLAND_CONFIG } from '../widgets/island/useIslandStateMachine';
import { SectionCard, SegmentedControl, SettingRow, SliderRow, ToggleSwitch } from './components';

interface CardsTabProps {
  config: AppConfig;
  track: TrackInfo;
  audio: AudioSensorPayload;
  battery: BluetoothBatteryPayload;
  monitors: MonitorInfo[];
  onRefreshMonitors: () => void;
  onUpdateConfig: (mutator: (draft: AppConfig) => void, debounce?: boolean) => void;
}

export const CardsTab: React.FC<CardsTabProps> = ({
  config,
  track,
  audio,
  battery,
  monitors,
  onRefreshMonitors,
  onUpdateConfig,
}) => {
  const topCardMode: TopCardMode =
    config.general.topCardMode === 'island' ? 'island' : 'bento';
  const isIslandMode = topCardMode === 'island';
  const islandCfg: IslandConfig = {
    ...DEFAULT_ISLAND_CONFIG,
    ...(config.island ?? {}),
  };
  const layoutDensity: IslandLayoutDensity =
    islandCfg.layoutDensity === 'compact' ? 'compact' : 'spacious';
  const positionMode: IslandPositionMode =
    islandCfg.positionMode === 'free' ? 'free' : 'top';
  const isFreePosition = positionMode === 'free';
  const topEdgeTriggerOnly = Boolean(islandCfg.topEdgeTriggerOnly);

  const [pickState, setPickState] = useState<IslandPickStatePayload>({
    active: false,
    outside: false,
  });

  useEffect(() => {
    return ipcClient.subscribe('settings:islandPickState', (payload) => {
      setPickState(payload);
    });
  }, []);

  const patchWidget = (
    id: 'song' | 'lyric',
    patch: Partial<WidgetInstanceConfig>,
    debounce = false
  ) => {
    onUpdateConfig((draft) => {
      if (draft.widgets[id]) {
        Object.assign(draft.widgets[id], patch);
      }
    }, debounce);
  };

  const patchIsland = (patch: Partial<IslandConfig>, debounce = false) => {
    onUpdateConfig((draft) => {
      draft.island = {
        ...DEFAULT_ISLAND_CONFIG,
        ...(draft.island ?? {}),
        ...patch,
      };
    }, debounce);
  };

  const handleNumber = (
    id: 'song' | 'lyric',
    field: 'x' | 'y' | 'width' | 'height',
    raw: string
  ) => {
    const val = Number(raw);
    if (!Number.isFinite(val)) return;
    const clamped =
      field === 'width'
        ? Math.max(120, Math.min(3840, Math.round(val)))
        : field === 'height'
        ? Math.max(60, Math.min(2160, Math.round(val)))
        : Math.max(-3840, Math.min(7680, Math.round(val)));
    patchWidget(id, { [field]: clamped }, true);
  };

  const renderTopCardSection = () => {
    const w = config.widgets.song;
    if (!w) return null;

    const offsetRounded = Math.round(islandCfg.horizontalOffsetPx || 0);
    const offsetStatusText =
      offsetRounded === 0
        ? '当前顶部居中'
        : `当前水平偏移 ${offsetRounded > 0 ? `+${offsetRounded}` : offsetRounded} px`;
    const hasFreeAnchor =
      typeof islandCfg.freeAnchorX === 'number' &&
      Number.isFinite(islandCfg.freeAnchorX) &&
      typeof islandCfg.freeAnchorY === 'number' &&
      Number.isFinite(islandCfg.freeAnchorY);

    const handleStartPickPosition = (e: React.MouseEvent) => {
      if (e.button !== 0) return;
      e.preventDefault();
      ipcClient.send('island:startPickPosition');
    };

    return (
      <SectionCard
        title={isIslandMode ? '顶部灵动岛' : '顶部音乐与耳机 Bento 卡片'}
        subtitle={
          isIslandMode
            ? '屏幕顶部胶囊 / 刘海 · 60Hz 局部热区穿透 · 自动轻通知 · 悬停弹簧展开为控制面板'
            : '封面取色 · 曲目信息 · 蓝牙电量 · 17 段 WASAPI 声浪 · 实时音量与进度条'
        }
        icon={
          isIslandMode ? (
            <Sparkles size={16} color="#e0a458" />
          ) : (
            <LayoutGrid size={16} color="#e0a458" />
          )
        }
        right={
          <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
            {!isIslandMode && (
              <button
                type="button"
                className="st-btn st-btn-sm"
                onClick={() => ipcClient.send('window:resetPositions', { widgetId: 'song' })}
              >
                <RotateCcw size={13} />
                重置坐标
              </button>
            )}
            <ToggleSwitch
              checked={w.visible}
              onChange={(next) => patchWidget('song', { visible: next })}
              ariaLabel="显示顶部音乐卡片"
            />
          </div>
        }
      >
        {/* Top Card Mode Switcher: Bento vs Dynamic Island */}
        <SettingRow
          title="顶部卡片形态"
          description="常驻 Bento 保持固定位置平铺展示；顶部灵动岛常驻轻巧胶囊，悬停弹簧展开"
        >
          <SegmentedControl<TopCardMode>
            value={topCardMode}
            options={[
              { value: 'bento', label: '常驻 Bento' },
              { value: 'island', label: '顶部灵动岛' },
            ]}
            onChange={(v) =>
              onUpdateConfig((draft) => {
                draft.general.topCardMode = v;
              })
            }
          />
        </SettingRow>

        {/* Shared Visual Material Style */}
        <SettingRow
          title="卡片视觉风格"
          description="常驻 Bento 与顶部灵动岛实时共享：经典哑光 / 黑金微光 / 原生苹果液态玻璃"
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

        {isIslandMode ? (
          <>
            <div className="st-divider" />

            <SettingRow
              title="灵动岛版型尺寸"
              description="舒展（默认）：展开面板更大更透气，大幅减少长歌名与蓝牙耳机名称截断；紧凑：保留原版小巧紧凑比例"
            >
              <SegmentedControl<IslandLayoutDensity>
                value={layoutDensity}
                options={[
                  { value: 'spacious', label: '舒展（默认）' },
                  { value: 'compact', label: '紧凑' },
                ]}
                onChange={(v) => patchIsland({ layoutDensity: v })}
              />
            </SettingRow>

            <SettingRow
              title="定位模式"
              description="顶部停靠紧贴屏幕上沿；或直接按住右侧灵动岛图标拖出窗口外，松手即可自由放置"
            >
              <SegmentedControl<IslandPositionMode>
                value={positionMode}
                options={[
                  { value: 'top', label: '顶部停靠（默认居上）' },
                  { value: 'free', label: '自由模式' },
                ]}
                onChange={(v) => patchIsland({ positionMode: v })}
              />
              <button
                type="button"
                className={`st-island-pick-handle ${pickState.active ? 'is-picking' : ''} ${
                  pickState.active && pickState.outside ? 'is-outside' : ''
                }`}
                draggable={false}
                onMouseDown={handleStartPickPosition}
                title="按住拖出设置窗口外，松手即放置灵动岛"
                aria-label="按住拖出设置窗口外，松手即放置灵动岛"
              >
                <GripVertical size={12} className="st-island-pick-grip" />
                <span className="st-island-pick-pill" aria-hidden="true">
                  <span className="st-island-pick-dot" />
                  <span className="st-island-pick-bars">
                    <span style={{ height: 4 }} />
                    <span style={{ height: 7 }} />
                    <span style={{ height: 5 }} />
                  </span>
                </span>
                <span className="st-island-pick-label">
                  {pickState.active ? (pickState.outside ? '松手放置' : '拖出窗外') : '拖出放置'}
                </span>
              </button>
            </SettingRow>

            {pickState.active && (
              <div
                className={`st-island-pick-banner ${pickState.outside ? 'is-outside' : ''}`}
              >
                <Move size={13} />
                <span>
                  {pickState.outside
                    ? '松开鼠标即可放置到当前位置 · 拖回设置窗内或按 Esc 取消'
                    : '保持按住并拖出设置窗口外，松手即可将灵动岛放置到光标处 · Esc 取消'}
                </span>
              </div>
            )}

            {isFreePosition ? (
              <>
                <div className="st-island-free-card">
                  <div className="st-island-free-card-head">
                    <span className="st-badge st-badge-gold">
                      {hasFreeAnchor
                        ? `自由锚点：X ${Math.round(islandCfg.freeAnchorX!)} px · Y ${Math.round(
                            islandCfg.freeAnchorY!
                          )} px`
                        : '尚未设定自由坐标（当前临时顶部居中）'}
                    </span>
                    <button
                      type="button"
                      className="st-btn st-btn-sm"
                      onClick={() => patchIsland({ positionMode: 'top' })}
                    >
                      <AlignCenterHorizontal size={12} />
                      切回顶部停靠
                    </button>
                  </div>
                  <div className="st-island-free-card-desc">
                    可随时按住上方灵动岛图标拖出窗口重新定位，或按住 Alt 键直接自由拖移；切回「顶部停靠」即恢复居上。自由模式下自动以悬浮胶囊渲染，不显示贴顶刘海耳翼。
                  </div>
                </div>

                <div className="st-row-disabled" aria-disabled="true">
                  <SettingRow
                    title="贴边风格"
                    description="仅顶部停靠模式生效 · 自由模式自动使用悬浮胶囊形态"
                  >
                    <SegmentedControl<IslandDockStyle>
                      value="floating"
                      options={[
                        { value: 'floating', label: '顶部悬浮胶囊' },
                        { value: 'notch', label: '贴顶刘海' },
                      ]}
                      onChange={() => {}}
                    />
                  </SettingRow>
                </div>

                <div className="st-row-disabled" aria-disabled="true">
                  <SettingRow
                    title="仅贴顶边缘触发展开"
                    description="仅顶部停靠模式生效 · 自由模式按胶囊内悬停直接展开"
                  >
                    <ToggleSwitch checked={topEdgeTriggerOnly} onChange={() => {}} />
                  </SettingRow>
                </div>
              </>
            ) : (
              <>
                <SettingRow
                  title="贴边风格"
                  description="悬浮胶囊顶部保留 8px 呼吸间隙；贴顶刘海紧贴屏幕顶边并附内凹圆角耳翼"
                >
                  <SegmentedControl<IslandDockStyle>
                    value={islandCfg.dockStyle === 'notch' ? 'notch' : 'floating'}
                    options={[
                      { value: 'floating', label: '顶部悬浮胶囊' },
                      { value: 'notch', label: '贴顶刘海' },
                    ]}
                    onChange={(v) => patchIsland({ dockStyle: v })}
                  />
                </SettingRow>

                <SettingRow
                  title="所在显示器"
                  description="多屏环境下可指定灵动岛停靠的显示器（自由模式支持跨屏拖放）"
                >
                  <select
                    className="st-select"
                    style={{ maxWidth: 250 }}
                    value={islandCfg.monitorDeviceName || ''}
                    onChange={(e) => patchIsland({ monitorDeviceName: e.target.value })}
                    aria-label="选择灵动岛所在显示器"
                  >
                    <option value="">自动跟随主显示器</option>
                    {monitors.map((m) => (
                      <option key={m.deviceName} value={m.deviceName}>
                        {m.label}
                      </option>
                    ))}
                  </select>
                  <button
                    type="button"
                    className="st-btn st-btn-sm"
                    onClick={onRefreshMonitors}
                    title="刷新显示器列表"
                    aria-label="刷新显示器列表"
                  >
                    <RefreshCw size={12} />
                  </button>
                </SettingRow>

                <SettingRow
                  title="快捷水平位置"
                  description={`左偏/右偏可避开华为超级中转站与居中标签栏，亦支持 Alt 水平微调（${offsetStatusText}）`}
                >
                  <button
                    type="button"
                    className={`st-btn st-btn-sm ${offsetRounded < -80 ? 'st-btn-primary' : ''}`}
                    onClick={() =>
                      ipcClient.send('island:setHorizontalPreset', { preset: 'left' })
                    }
                  >
                    <AlignHorizontalJustifyStart size={13} />
                    左偏
                  </button>
                  <button
                    type="button"
                    className={`st-btn st-btn-sm ${offsetRounded === 0 ? 'st-btn-primary' : ''}`}
                    onClick={() =>
                      ipcClient.send('island:setHorizontalPreset', { preset: 'center' })
                    }
                  >
                    <AlignCenterHorizontal size={13} />
                    居中
                  </button>
                  <button
                    type="button"
                    className={`st-btn st-btn-sm ${offsetRounded > 80 ? 'st-btn-primary' : ''}`}
                    onClick={() =>
                      ipcClient.send('island:setHorizontalPreset', { preset: 'right' })
                    }
                  >
                    <AlignHorizontalJustifyEnd size={13} />
                    右偏
                  </button>
                </SettingRow>

                <SettingRow
                  title="仅贴顶边缘触发展开"
                  description="开启后需将鼠标推至屏幕最顶边（≤ 4px）才展开，点击浏览器标签页/顶栏按钮不误触"
                >
                  <ToggleSwitch
                    checked={topEdgeTriggerOnly}
                    onChange={(next) => patchIsland({ topEdgeTriggerOnly: next })}
                  />
                </SettingRow>
              </>
            )}

            <div className="st-divider" />

            <SettingRow
              title="切歌自动弹出通知"
              description="切换到新歌曲时弹出 2.6 秒轻通知胶囊（同曲目封面补全不重复打扰）"
            >
              <ToggleSwitch
                checked={islandCfg.notifyOnTrackChange}
                onChange={(next) => patchIsland({ notifyOnTrackChange: next })}
              />
            </SettingRow>

            <SettingRow
              title="音量调节自动弹出通知"
              description="系统音量或静音状态变化时弹出 1.5 秒音量胶囊（展开态手动调音不回退）"
            >
              <ToggleSwitch
                checked={islandCfg.notifyOnVolumeChange}
                onChange={(next) => patchIsland({ notifyOnVolumeChange: next })}
              />
            </SettingRow>

            <SettingRow
              title="蓝牙连接与低电预警弹出"
              description="蓝牙耳机新连接、切换音频设备或电量跌破 20% / 10% 时弹出提醒"
            >
              <ToggleSwitch
                checked={islandCfg.notifyOnBluetooth}
                onChange={(next) => patchIsland({ notifyOnBluetooth: next })}
              />
            </SettingRow>

            <SettingRow
              title="展开态显示媒体控制栏"
              description="在展开态底部展示播放源徽标、切歌/暂停控制与快捷设置入口"
            >
              <ToggleSwitch
                checked={islandCfg.showMediaControls}
                onChange={(next) => patchIsland({ showMediaControls: next })}
              />
            </SettingRow>

            <div className="st-divider" />

            <SliderRow
              title="悬停展开延时"
              description="鼠标停留在胶囊内满该时长才展开，防止快速划过屏幕顶部误触发"
              value={Math.max(80, Math.min(400, islandCfg.hoverDwellMs))}
              min={80}
              max={400}
              step={10}
              formatValue={(v) => `${v} ms`}
              onChange={(v) => patchIsland({ hoverDwellMs: v }, true)}
            />

            <SliderRow
              title="移出收起延迟"
              description="光标移出展开态后立即恢复周边穿透，停留满该时长平滑收起"
              value={Math.max(150, Math.min(600, islandCfg.collapseDelayMs))}
              min={150}
              max={600}
              step={10}
              formatValue={(v) => `${v} ms`}
              onChange={(v) => patchIsland({ collapseDelayMs: v }, true)}
            />
          </>
        ) : (
          <>
            <SettingRow
              title="锁定位置"
              description={
                w.locked
                  ? '锁定状态下也可按住 Alt 键直接拖移位置'
                  : '当前已解锁，桌面卡片可直接拖拽移动'
              }
            >
              <button
                type="button"
                className={`st-btn st-btn-sm ${!w.locked ? 'st-btn-primary' : ''}`}
                onClick={() => patchWidget('song', { locked: !w.locked })}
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
                onChange={(next) => patchWidget('song', { clickThrough: next })}
              />
            </SettingRow>

            <SettingRow
              title="鼠标悬停自动隐身"
              description="光标移入卡片范围时平滑淡出，移出后自动恢复显示"
            >
              <ToggleSwitch
                checked={w.hoverAutoHide}
                onChange={(next) => patchWidget('song', { hoverAutoHide: next })}
              />
            </SettingRow>

            <SettingRow
              title="跟随顶栏快捷隐藏"
              description="按下 Ctrl+Alt+H 隐藏顶部卡片时同步隐身"
            >
              <ToggleSwitch
                checked={w.hideWithTopCards}
                onChange={(next) => patchWidget('song', { hideWithTopCards: next })}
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
                  onChange={(e) => handleNumber('song', 'x', e.target.value)}
                />
              </div>
              <div className="st-bound-field">
                <span className="st-bound-label">Y 坐标 (px)</span>
                <input
                  type="number"
                  className="st-input st-num-input"
                  style={{ width: '100%' }}
                  value={Math.round(w.y)}
                  onChange={(e) => handleNumber('song', 'y', e.target.value)}
                />
              </div>
              <div className="st-bound-field">
                <span className="st-bound-label">宽度 (px)</span>
                <input
                  type="number"
                  className="st-input st-num-input"
                  style={{ width: '100%' }}
                  value={Math.round(w.width)}
                  onChange={(e) => handleNumber('song', 'width', e.target.value)}
                />
              </div>
              <div className="st-bound-field">
                <span className="st-bound-label">高度 (px)</span>
                <input
                  type="number"
                  className="st-input st-num-input"
                  style={{ width: '100%' }}
                  value={Math.round(w.height)}
                  onChange={(e) => handleNumber('song', 'height', e.target.value)}
                />
              </div>
            </div>
          </>
        )}
      </SectionCard>
    );
  };

  const renderLyricCardSection = () => {
    const w = config.widgets.lyric;
    if (!w) return null;

    return (
      <SectionCard
        title="桌面逐字歌词"
        subtitle="苹果风弹簧滚动 · 逐字卡拉 OK 扫色 · 自动景深模糊与背景亮度适配"
        icon={<LayoutGrid size={16} color="#e0a458" />}
        right={
          <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
            <button
              type="button"
              className="st-btn st-btn-sm"
              onClick={() => ipcClient.send('window:resetPositions', { widgetId: 'lyric' })}
            >
              <RotateCcw size={13} />
              重置坐标
            </button>
            <ToggleSwitch
              checked={w.visible}
              onChange={(next) => patchWidget('lyric', { visible: next })}
              ariaLabel="显示桌面逐字歌词"
            />
          </div>
        }
      >
        <SettingRow
          title="锁定位置"
          description={
            w.locked
              ? '已锁定防误触；解锁后可直接拖动调整位置'
              : '当前已解锁，桌面卡片可直接拖拽移动'
          }
        >
          <button
            type="button"
            className={`st-btn st-btn-sm ${!w.locked ? 'st-btn-primary' : ''}`}
            onClick={() => patchWidget('lyric', { locked: !w.locked })}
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
            onChange={(next) => patchWidget('lyric', { clickThrough: next })}
          />
        </SettingRow>

        <SettingRow
          title="鼠标悬停自动隐身"
          description="光标移入卡片范围时平滑淡出，移出后自动恢复显示"
        >
          <ToggleSwitch
            checked={w.hoverAutoHide}
            onChange={(next) => patchWidget('lyric', { hoverAutoHide: next })}
          />
        </SettingRow>

        <SettingRow
          title="跟随顶栏快捷隐藏"
          description="按下 Ctrl+Alt+H 隐藏顶部卡片时同步隐身"
        >
          <ToggleSwitch
            checked={w.hideWithTopCards}
            onChange={(next) => patchWidget('lyric', { hideWithTopCards: next })}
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
              onChange={(e) => handleNumber('lyric', 'x', e.target.value)}
            />
          </div>
          <div className="st-bound-field">
            <span className="st-bound-label">Y 坐标 (px)</span>
            <input
              type="number"
              className="st-input st-num-input"
              style={{ width: '100%' }}
              value={Math.round(w.y)}
              onChange={(e) => handleNumber('lyric', 'y', e.target.value)}
            />
          </div>
          <div className="st-bound-field">
            <span className="st-bound-label">宽度 (px)</span>
            <input
              type="number"
              className="st-input st-num-input"
              style={{ width: '100%' }}
              value={Math.round(w.width)}
              onChange={(e) => handleNumber('lyric', 'width', e.target.value)}
            />
          </div>
          <div className="st-bound-field">
            <span className="st-bound-label">高度 (px)</span>
            <input
              type="number"
              className="st-input st-num-input"
              style={{ width: '100%' }}
              value={Math.round(w.height)}
              onChange={(e) => handleNumber('lyric', 'height', e.target.value)}
            />
          </div>
        </div>
      </SectionCard>
    );
  };

  const sourceLabel = track.hasSong
    ? getPlayerDisplayName(track.source, '等待中')
    : '等待中';

  return (
    <div className="st-stack">
      {/* Live Status Overview */}
      <div className="st-grid-2">
        <div className="st-card" style={{ gap: 8 }}>
          <div style={{ display: 'flex', alignItems: 'center', gap: 12 }}>
            <div
              className="st-sidebar-cover"
              style={{ width: 48, height: 48, flex: '0 0 48px', borderRadius: 10 }}
            >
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
                {track.hasSong ? track.author || '未知艺术家' : '支持网易云 / QQ / Spotify / 酷我等主流播放器'}
              </div>
            </div>
          </div>
        </div>

        <div className="st-card" style={{ gap: 8, justifyContent: 'center' }}>
          <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between' }}>
            <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
              <Headphones size={16} color="#e0a458" />
              <span style={{ fontWeight: 700, fontSize: 14 }}>
                {audio.shortName || '系统音频设备'}
              </span>
            </div>
            {battery.available && battery.percent >= 0 && (
              <span className="st-badge st-badge-ok">电量 {battery.percent}%</span>
            )}
          </div>
          <div
            style={{
              display: 'flex',
              alignItems: 'center',
              justifyContent: 'space-between',
              fontSize: 12.5,
              color: 'var(--st-subtext)',
            }}
          >
            <span>
              当前音量：{audio.isMuted ? '已静音' : `${Math.round(audio.volume * 100)}%`}
            </span>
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
        subtitle="随时切换沉浸模式或在游戏/全屏视频时自动退避（多屏独立判定）"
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
          description="检测到所在屏幕运行独占全屏游戏或全屏视频时自动淡出顶部 Bento / 灵动岛"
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

      {renderTopCardSection()}
      {renderLyricCardSection()}
    </div>
  );
};
