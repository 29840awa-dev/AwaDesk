import React, { useMemo, useState } from 'react';
import { Languages, Palette, Sparkles, Type } from 'lucide-react';
import type { AppConfig, LuminancePayload, LyricStyleConfig } from '../bridge/types';
import {
  hexAndAlphaToRgba,
  rgbaToHexAndAlpha,
  SectionCard,
  SegmentedControl,
  SettingRow,
  SliderRow,
  ToggleSwitch,
} from './components';

interface LyricTabProps {
  config: AppConfig;
  luminance: LuminancePayload;
  installedFonts: string[];
  onUpdateConfig: (mutator: (draft: AppConfig) => void, debounce?: boolean) => void;
}

const PREVIEW_FONT_SIZE: Record<LyricStyleConfig['fontSize'], number> = {
  extraSmall: 20,
  small: 23,
  medium: 27,
  large: 31,
};

export const LyricTab: React.FC<LyricTabProps> = ({
  config,
  luminance,
  installedFonts,
  onUpdateConfig,
}) => {
  const [previewLightBg, setPreviewLightBg] = useState(false);
  const style = config.lyric;

  const patchLyric = (patch: Partial<LyricStyleConfig>, debounce = false) => {
    onUpdateConfig((d) => {
      Object.assign(d.lyric, patch);
    }, debounce);
  };

  const fontOptions = useMemo(() => {
    const base =
      installedFonts.length > 0
        ? installedFonts
        : ['Microsoft YaHei UI', 'PingFang SC', 'HarmonyOS Sans SC', 'MiSans', 'Segoe UI'];
    if (style.primaryFont && !base.some((f) => f.toLowerCase() === style.primaryFont.toLowerCase())) {
      return [style.primaryFont, ...base];
    }
    return base;
  }, [installedFonts, style.primaryFont]);

  const customTextParsed = useMemo(
    () => rgbaToHexAndAlpha(style.customColor, '#ffffff'),
    [style.customColor]
  );
  const customShadowParsed = useMemo(
    () => rgbaToHexAndAlpha(style.customShadowColor, '#000000'),
    [style.customShadowColor]
  );

  const previewColors = useMemo(() => {
    const effectiveLightText =
      style.colorMode === 'white' ||
      (style.colorMode === 'auto' && !previewLightBg);
    if (style.colorMode === 'custom') {
      return {
        active: style.customColor,
        dim: `color-mix(in srgb, ${style.customColor} 42%, transparent)`,
        sub: `color-mix(in srgb, ${style.customColor} 72%, transparent)`,
        shadow: style.customShadowColor,
      };
    }
    if (effectiveLightText) {
      return {
        active: 'rgba(255, 255, 255, 1)',
        dim: 'rgba(255, 255, 255, 0.42)',
        sub: 'rgba(255, 255, 255, 0.74)',
        shadow: 'rgba(0, 0, 0, 0.82)',
      };
    }
    return {
      active: 'rgba(20, 24, 34, 1)',
      dim: 'rgba(20, 24, 34, 0.36)',
      sub: 'rgba(20, 24, 34, 0.64)',
      shadow: 'rgba(255, 255, 255, 0.92)',
    };
  }, [style.colorMode, style.customColor, style.customShadowColor, previewLightBg]);

  const previewPx = PREVIEW_FONT_SIZE[style.fontSize] ?? 22;
  const previewFontFamily = `"${style.primaryFont}", "${style.fallbackFont}", "Microsoft YaHei UI", sans-serif`;

  return (
    <div className="st-stack">
      {/* Real-time Mini Preview */}
      <SectionCard
        title="实时效果预览"
        subtitle="桌面歌词窗口已同步实时更新，此处可切换明暗底色检验对比度"
        icon={<Sparkles size={16} color="#e0a458" />}
        right={
          <SegmentedControl
            value={previewLightBg ? 'light' : 'dark'}
            options={[
              { value: 'dark', label: '深色壁纸' },
              { value: 'light', label: '浅色壁纸' },
            ]}
            onChange={(v) => setPreviewLightBg(v === 'light')}
          />
        }
      >
        <div
          className={`st-lyric-preview ${previewLightBg ? 'is-light-bg' : ''}`}
          style={{
            fontFamily: previewFontFamily,
            textAlign: style.textAlign,
            fontWeight: style.boldEnabled ? 700 : 500,
          }}
        >
          <div
            style={{
              fontSize: Math.round(previewPx * 0.88),
              color: previewColors.active,
              opacity: style.lyricBaseOpacity,
              filter: style.blurEffectEnabled ? 'blur(1.2px)' : 'none',
              textShadow: `0 2px 6px ${previewColors.shadow}`,
            }}
          >
            假如把犯得起的错 能错的都错过
          </div>
          <div
            style={{
              fontSize: previewPx,
              transform: style.scaleEffectEnabled ? 'scale(1.03)' : 'none',
              transformOrigin:
                style.textAlign === 'left'
                  ? 'left center'
                  : style.textAlign === 'right'
                  ? 'right center'
                  : 'center center',
              filter: `drop-shadow(0 2px 6px ${previewColors.shadow})`,
            }}
          >
            {style.karaokeLyricEnabled ? (
              <span
                style={{
                  backgroundImage: `linear-gradient(90deg, ${previewColors.active} 56%, ${previewColors.dim} 68%)`,
                  WebkitBackgroundClip: 'text',
                  backgroundClip: 'text',
                  color: 'transparent',
                }}
              >
                应该还来得及去悔过
              </span>
            ) : (
              <span style={{ color: previewColors.active }}>应该还来得及去悔过</span>
            )}
            {style.showTranslation && (
              <div
                style={{
                  marginTop: 3,
                  fontSize: Math.max(11, Math.round(previewPx * style.subLineFontSize)),
                  color: previewColors.sub,
                  opacity: Math.min(1, style.subLineOpacity + 0.35),
                  fontWeight: 400,
                }}
              >
                It might still be in time to regret
              </div>
            )}
          </div>
        </div>
      </SectionCard>

      {/* Typography */}
      <SectionCard
        title="字体与排版"
        subtitle="支持系统任意已安装中英文字体，实时生效"
        icon={<Type size={16} color="#e0a458" />}
      >
        <SettingRow title="主显示字体" description="优先渲染中英文歌词主体">
          <select
            className="st-select"
            style={{ width: 230 }}
            value={style.primaryFont}
            onChange={(e) => patchLyric({ primaryFont: e.target.value })}
          >
            {fontOptions.map((name) => (
              <option key={name} value={name}>
                {name}
              </option>
            ))}
          </select>
        </SettingRow>

        <SettingRow title="回退字体" description="当主字体缺少生僻字或日韩字符时兜底">
          <input
            type="text"
            className="st-input"
            style={{ width: 230 }}
            value={style.fallbackFont}
            onChange={(e) => patchLyric({ fallbackFont: e.target.value }, true)}
          />
        </SettingRow>

        <SettingRow title="字号档位" description="对应 24 / 28 / 33 / 39 px 四档字号">
          <SegmentedControl
            value={style.fontSize}
            options={[
              { value: 'extraSmall', label: '特小' },
              { value: 'small', label: '小' },
              { value: 'medium', label: '中' },
              { value: 'large', label: '大' },
            ]}
            onChange={(v) => patchLyric({ fontSize: v })}
          />
        </SettingRow>

        <SettingRow title="对齐方式" description="歌词与间奏圆点的水平对齐方向">
          <SegmentedControl
            value={style.textAlign}
            options={[
              { value: 'left', label: '左对齐' },
              { value: 'center', label: '居中' },
              { value: 'right', label: '右对齐' },
            ]}
            onChange={(v) => patchLyric({ textAlign: v })}
          />
        </SettingRow>

        <SettingRow title="字体加粗" description="增强歌词在高对比度桌面壁纸上的可读性">
          <ToggleSwitch
            checked={style.boldEnabled}
            onChange={(next) => patchLyric({ boldEnabled: next })}
          />
        </SettingRow>
      </SectionCard>

      {/* Color Mode */}
      <SectionCard
        title="色彩与背景适配"
        subtitle={`当前桌面亮度采样：${Math.round(luminance.luminance)} · 建议 ${
          luminance.theme === 'dark-text' ? '深色字' : '白色字'
        }`}
        icon={<Palette size={16} color="#e0a458" />}
      >
        <SettingRow title="颜色模式" description="自动模式根据歌词背后桌面像素亮度平滑切换黑白字色">
          <SegmentedControl
            value={style.colorMode}
            options={[
              { value: 'auto', label: '自动适配' },
              { value: 'white', label: '固定白色' },
              { value: 'dark', label: '固定深色' },
              { value: 'custom', label: '自定义' },
            ]}
            onChange={(v) => patchLyric({ colorMode: v })}
          />
        </SettingRow>

        {style.colorMode === 'custom' && (
          <>
            <div className="st-divider" />
            <SettingRow title="自定义主歌词颜色" description="未唱与翻译文字将基于该主色自动生成半透明层次">
              <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
                <input
                  type="color"
                  className="st-color-swatch"
                  value={customTextParsed.hex}
                  onChange={(e) =>
                    patchLyric({
                      customColor: hexAndAlphaToRgba(e.target.value, customTextParsed.alpha),
                    })
                  }
                />
                <input
                  type="range"
                  className="st-slider"
                  style={{ width: 110 }}
                  min={0.3}
                  max={1}
                  step={0.02}
                  value={customTextParsed.alpha}
                  onChange={(e) =>
                    patchLyric(
                      {
                        customColor: hexAndAlphaToRgba(customTextParsed.hex, Number(e.target.value)),
                      },
                      true
                    )
                  }
                />
                <span className="st-slider-val">{Math.round(customTextParsed.alpha * 100)}%</span>
              </div>
            </SettingRow>

            <SettingRow title="自定义文字阴影" description="提升复杂壁纸下的边缘轮廓清晰度">
              <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
                <input
                  type="color"
                  className="st-color-swatch"
                  value={customShadowParsed.hex}
                  onChange={(e) =>
                    patchLyric({
                      customShadowColor: hexAndAlphaToRgba(e.target.value, customShadowParsed.alpha),
                    })
                  }
                />
                <input
                  type="range"
                  className="st-slider"
                  style={{ width: 110 }}
                  min={0}
                  max={1}
                  step={0.02}
                  value={customShadowParsed.alpha}
                  onChange={(e) =>
                    patchLyric(
                      {
                        customShadowColor: hexAndAlphaToRgba(
                          customShadowParsed.hex,
                          Number(e.target.value)
                        ),
                      },
                      true
                    )
                  }
                />
                <span className="st-slider-val">{Math.round(customShadowParsed.alpha * 100)}%</span>
              </div>
            </SettingRow>
          </>
        )}
      </SectionCard>

      {/* Motion & Visual Effects */}
      <SectionCard
        title="苹果风动效与景深"
        subtitle="按需启用硬件加速动效；暂停时自动休眠零空转"
        icon={<Sparkles size={16} color="#e0a458" />}
      >
        <SettingRow title="逐字卡拉 OK 扫色" description="配合 YRC / KRC / QRC 逐字时间轴呈现平滑逐字渐变">
          <ToggleSwitch
            checked={style.karaokeLyricEnabled}
            onChange={(next) => patchLyric({ karaokeLyricEnabled: next })}
          />
        </SettingRow>

        <SettingRow title="弹簧阻尼错峰滚动" description="切行时各行带轻微物理延迟，营造 Apple Music 流动感">
          <ToggleSwitch
            checked={style.springAnimationEnabled}
            onChange={(next) => patchLyric({ springAnimationEnabled: next })}
          />
        </SettingRow>

        <SettingRow title="非当前行景深模糊" description="离当前唱句越远的行越柔和虚化，突出视觉焦点">
          <ToggleSwitch
            checked={style.blurEffectEnabled}
            onChange={(next) => patchLyric({ blurEffectEnabled: next })}
          />
        </SettingRow>

        <SettingRow title="当前行微缩放聚焦" description="唱到当前句时平滑放大，唱毕柔和回落">
          <ToggleSwitch
            checked={style.scaleEffectEnabled}
            onChange={(next) => patchLyric({ scaleEffectEnabled: next })}
          />
        </SettingRow>

        <SettingRow title="当前行发光增强" description="为活跃歌词叠加细腻柔光，增强层次感">
          <ToggleSwitch
            checked={style.currentLyricEnhanced}
            onChange={(next) => patchLyric({ currentLyricEnhanced: next })}
          />
        </SettingRow>

        <div className="st-divider" />

        <SliderRow
          title="非当前行基础透明度"
          description="控制前后邻近未唱句的明暗对比"
          value={style.lyricBaseOpacity}
          min={0.15}
          max={0.85}
          step={0.05}
          formatValue={(v) => `${Math.round(v * 100)}%`}
          onChange={(v) => patchLyric({ lyricBaseOpacity: v }, true)}
        />

        <SliderRow
          title="顶部渐隐遮罩范围"
          description="控制歌词区域上边缘柔和隐去的比例"
          value={style.topFadeRange}
          min={6}
          max={34}
          step={1}
          formatValue={(v) => `${v}%`}
          onChange={(v) => patchLyric({ topFadeRange: v }, true)}
        />

        <SliderRow
          title="底部渐隐遮罩范围"
          description="控制歌词区域下边缘柔和隐去的比例"
          value={style.bottomFadeRange}
          min={4}
          max={34}
          step={1}
          formatValue={(v) => `${v}%`}
          onChange={(v) => patchLyric({ bottomFadeRange: v }, true)}
        />
      </SectionCard>

      {/* Translation & Behavior */}
      <SectionCard
        title="双语翻译与无歌词行为"
        subtitle="支持外文歌人工中文翻译自动嫁接与纯音乐兜底"
        icon={<Languages size={16} color="#e0a458" />}
      >
        <SettingRow title="显示双语翻译" description="存在人工翻译时在主歌词下方显示译文">
          <ToggleSwitch
            checked={style.showTranslation}
            onChange={(next) => patchLyric({ showTranslation: next })}
          />
        </SettingRow>

        <SliderRow
          title="翻译字号比例"
          description="相对于主歌词字号的缩放比例"
          value={style.subLineFontSize}
          min={0.45}
          max={0.85}
          step={0.02}
          formatValue={(v) => `${Math.round(v * 100)}%`}
          onChange={(v) => patchLyric({ subLineFontSize: v }, true)}
        />

        <SliderRow
          title="非当前行翻译透明度"
          description="调节上下非活跃行的译文存在感"
          value={style.subLineOpacity}
          min={0.15}
          max={0.85}
          step={0.05}
          formatValue={(v) => `${Math.round(v * 100)}%`}
          onChange={(v) => patchLyric({ subLineOpacity: v }, true)}
        />

        <div className="st-divider" />

        <SettingRow title="无歌词时显示歌名与歌手" description="纯音乐或暂未匹配到歌词时居中展示曲目标题">
          <ToggleSwitch
            checked={style.showTitleWhenNoLyric}
            onChange={(next) => patchLyric({ showTitleWhenNoLyric: next })}
          />
        </SettingRow>

        <SettingRow title="暂停播放时自动隐藏歌词" description="播放器暂停后淡出歌词区域，恢复播放立即显现">
          <ToggleSwitch
            checked={style.hideOnPause}
            onChange={(next) => patchLyric({ hideOnPause: next })}
          />
        </SettingRow>

        <SettingRow title="纯音乐 / 无歌词提示文案" description="自定义无歌词状态下的副标题提示">
          <input
            type="text"
            className="st-input"
            style={{ width: 230 }}
            value={style.noLyricText}
            onChange={(e) => patchLyric({ noLyricText: e.target.value }, true)}
          />
        </SettingRow>
      </SectionCard>
    </div>
  );
};
