import React, { useState } from 'react';
import {
  Check,
  FileJson,
  FolderOpen,
  Headphones,
  Keyboard,
  Power,
  RefreshCw,
  RotateCcw,
  Sparkles,
} from 'lucide-react';
import type { AppConfig, AudioDeviceInfo, SettingsSystemInfo } from '../bridge/types';
import { ipcClient } from '../bridge/ipc';
import { SectionCard, SettingRow, ToggleSwitch } from './components';

interface SystemTabProps {
  config: AppConfig;
  audioDevices: AudioDeviceInfo[];
  systemInfo: SettingsSystemInfo | null;
  onRefreshDevices: () => void;
  onOpenOnboarding: () => void;
  onUpdateConfig: (mutator: (draft: AppConfig) => void, debounce?: boolean) => void;
}

export const SystemTab: React.FC<SystemTabProps> = ({
  config,
  audioDevices,
  systemInfo,
  onRefreshDevices,
  onOpenOnboarding,
  onUpdateConfig,
}) => {
  const [confirmReset, setConfirmReset] = useState(false);
  const pinnedId = config.general.pinnedAudioDeviceId || '';

  const pinDevice = (deviceId: string) => {
    onUpdateConfig((d) => {
      d.general.pinnedAudioDeviceId = deviceId;
    });
  };

  return (
    <div className="st-stack">
      {/* Audio Output Device Pinning */}
      <SectionCard
        title="音频输出设备监听"
        subtitle="指定顶部卡片的实时音量、蓝牙电量与 17 段 WASAPI FFT 声浪来源"
        icon={<Headphones size={16} color="#e0a458" />}
        right={
          <button type="button" className="st-btn st-btn-sm" onClick={onRefreshDevices}>
            <RefreshCw size={12} />
            刷新设备
          </button>
        }
      >
        <div style={{ display: 'flex', flexDirection: 'column', gap: 7 }}>
          <button
            type="button"
            className={`st-device-item ${pinnedId === '' ? 'is-selected' : ''}`}
            onClick={() => pinDevice('')}
          >
            <div>
              <div style={{ fontWeight: 600, fontSize: 13 }}>自动跟随 Windows 默认输出设备</div>
              <div style={{ fontSize: 11.5, color: 'var(--st-subtext)' }}>
                切换耳机或音箱时无缝跟随，适合日常使用
              </div>
            </div>
            {pinnedId === '' && <Check size={16} color="#e0a458" />}
          </button>

          {audioDevices.map((dev) => {
            const selected = pinnedId.toLowerCase() === dev.id.toLowerCase();
            return (
              <button
                key={dev.id}
                type="button"
                className={`st-device-item ${selected ? 'is-selected' : ''}`}
                onClick={() => pinDevice(dev.id)}
              >
                <div style={{ minWidth: 0 }}>
                  <div style={{ display: 'flex', alignItems: 'center', gap: 7 }}>
                    <span style={{ fontWeight: 600, fontSize: 13 }}>{dev.name}</span>
                    {dev.isCurrent && <span className="st-badge st-badge-ok">当前活跃</span>}
                  </div>
                  <div style={{ fontSize: 11.5, color: 'var(--st-subtext)' }}>
                    简名：{dev.shortName}
                  </div>
                </div>
                {selected && <Check size={16} color="#e0a458" />}
              </button>
            );
          })}
        </div>
      </SectionCard>

      {/* Startup & System */}
      <SectionCard
        title="系统启动与行为"
        subtitle="基于当前用户注册表项（HKCU Run），无需管理员权限"
        icon={<Power size={16} color="#e0a458" />}
      >
        <SettingRow
          title="开机自动启动 AwaDesk"
          description={
            systemInfo?.autoStartRegistered
              ? '已注册到当前 Windows 用户的登录启动项'
              : '登录桌面时自动静默拉起桌面歌词与顶部卡片 / 灵动岛'
          }
        >
          <ToggleSwitch
            checked={config.general.autoStart}
            onChange={(next) => {
              onUpdateConfig((d) => {
                d.general.autoStart = next;
              });
              window.setTimeout(() => ipcClient.send('settings:getSystemInfo'), 250);
            }}
          />
        </SettingRow>

        <SettingRow
          title="全屏应用自动隐藏顶部卡片"
          description="进入全屏游戏或全屏播放时自动避让顶部卡片"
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
          description="全屏模式下连同歌词一并淡出"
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

        <div className="st-divider" />

        <SettingRow
          title="欢迎使用向导"
          description="随时重温 3 步引导，快速挑好顶部形态、歌词预设与双语阅读习惯"
        >
          <button
            type="button"
            className="st-btn st-btn-sm"
            onClick={onOpenOnboarding}
          >
            <Sparkles size={13} color="#e0a458" />
            重新打开向导
          </button>
        </SettingRow>
      </SectionCard>

      {/* Shortcuts */}
      <SectionCard
        title="全局快捷键与交互手势"
        subtitle="无需切换窗口即可随时控制桌面组件与歌词时间轴"
        icon={<Keyboard size={16} color="#e0a458" />}
      >
        <SettingRow title="隐藏 / 显示顶部卡片 / 灵动岛（保留歌词）">
          <span className="st-kbd">Ctrl + Alt + H</span>
        </SettingRow>
        <SettingRow title="当前歌曲歌词延后 200 ms（歌词快了）">
          <span className="st-kbd">Ctrl + Alt + [</span>
        </SettingRow>
        <SettingRow title="当前歌曲歌词提前 200 ms（歌词慢了）">
          <span className="st-kbd">Ctrl + Alt + ]</span>
        </SettingRow>
        <SettingRow title="锁定状态下临时拖动顶部卡片 / 灵动岛位置">
          <span className="st-kbd">按住 Alt + 鼠标拖动</span>
        </SettingRow>
        <SettingRow title="打开可视化设置中心">
          <span className="st-kbd">左键双击系统托盘图标</span>
        </SettingRow>
      </SectionCard>

      {/* Data Directory & Factory Reset */}
      <SectionCard
        title="配置文件与数据维护"
        subtitle="所有配置与缓存均保存在本地用户目录，完全离线可控"
        icon={<FolderOpen size={16} color="#e0a458" />}
      >
        <div
          className="st-selectable"
          style={{
            padding: '8px 11px',
            borderRadius: 8,
            background: '#131319',
            border: '1px solid var(--st-border)',
            fontFamily: 'Consolas, monospace',
            fontSize: 12,
            color: 'var(--st-subtext)',
            wordBreak: 'break-all',
          }}
        >
          {systemInfo?.dataDirectory || '%LocalAppData%\\AwaDesk'}
        </div>

        <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8, justifyContent: 'space-between', alignItems: 'center' }}>
          <div style={{ display: 'flex', gap: 8 }}>
            <button
              type="button"
              className="st-btn"
              onClick={() => ipcClient.send('app:openDataDir')}
            >
              <FolderOpen size={13} />
              打开数据目录
            </button>
            <button
              type="button"
              className="st-btn"
              onClick={() => ipcClient.send('app:openConfigFile')}
            >
              <FileJson size={13} />
              打开 config.json
            </button>
          </div>

          {!confirmReset ? (
            <button
              type="button"
              className="st-btn st-btn-danger"
              onClick={() => setConfirmReset(true)}
            >
              <RotateCcw size={13} />
              恢复全部默认配置
            </button>
          ) : (
            <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
              <span style={{ fontSize: 12, color: '#ffb4b4' }}>确定重置全部设置？</span>
              <button
                type="button"
                className="st-btn st-btn-danger st-btn-sm"
                onClick={() => {
                  ipcClient.send('config:resetDefaults');
                  setConfirmReset(false);
                }}
              >
                确认重置
              </button>
              <button
                type="button"
                className="st-btn st-btn-sm"
                onClick={() => setConfirmReset(false)}
              >
                取消
              </button>
            </div>
          )}
        </div>
      </SectionCard>
    </div>
  );
};
