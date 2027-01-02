import React, { useEffect, useMemo, useRef, useState } from 'react';
import {
  AlertCircle,
  AlertTriangle,
  Check,
  Info,
  Languages,
  Layers,
  Palette,
  Pencil,
  Plus,
  RefreshCw,
  Sparkles,
  Trash2,
  Type,
  Upload,
  X,
} from 'lucide-react';
import { ipcClient } from '../bridge/ipc';
import type {
  AppConfig,
  CustomLyricPreset,
  ImportedFontInfo,
  LuminancePayload,
  LyricStyleConfig,
} from '../bridge/types';
import {
  buildFontCatalog,
  getFontFriendlyLabel,
  getShortFontLabel,
} from './fontCatalog';
import {
  buildCustomPresetPatch,
  buildLyricPresetPatch,
  createCustomPresetFromStyle,
  findDuplicatePresetName,
  findDuplicatePresetStyle,
  getNextCustomPresetDefaultName,
  isCustomPresetActive,
  isLyricPresetActive,
  LYRIC_STYLE_PRESETS,
  MAX_CUSTOM_PRESET_NAME_LENGTH,
  MAX_CUSTOM_PRESETS,
  normalizeLayoutMode,
  resolvePresetFont,
  sanitizeCustomPresetName,
} from './lyricPresets';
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
  importedFonts?: ImportedFontInfo[];
  onUpdateConfig: (mutator: (draft: AppConfig) => void, debounce?: boolean) => void;
}

function formatFontFileSize(bytes: number): string {
  if (!Number.isFinite(bytes) || bytes <= 0) return '';
  if (bytes >= 1024 * 1024) {
    return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
  }
  return `${Math.max(1, Math.round(bytes / 1024))} KB`;
}

const PREVIEW_FONT_SIZE: Record<LyricStyleConfig['fontSize'], number> = {
  extraSmall: 19,
  small: 22,
  medium: 25,
  large: 28,
};

const PREVIEW_VERT_FONT_SIZE: Record<LyricStyleConfig['fontSize'], number> = {
  extraSmall: 14,
  small: 15.5,
  medium: 17,
  large: 18,
};

type PreviewLang = 'ja' | 'zh' | 'en';

interface PreviewSampleLine {
  role: 'prev' | 'active' | 'next';
  text: string;
  roma?: string;
  trans?: string;
}

const PREVIEW_SAMPLES: Record<PreviewLang, readonly PreviewSampleLine[]> = {
  ja: [
    {
      role: 'prev',
      text: '君が持ってきた漫画',
      roma: 'ki mi ga mo tte ki ta ma n ga',
      trans: '你带来的漫画',
    },
    {
      role: 'active',
      text: 'くれた知らない名前のお花',
      roma: 'ku re ta shi ra na i na ma e no o ha na',
      trans: '送了我不知名的花朵',
    },
    {
      role: 'next',
      text: '今日はまだ来ないかな',
      roma: 'kyo u wa ma da ko na i ka na',
      trans: '今天还没到来吗',
    },
  ],
  zh: [
    { role: 'prev', text: '晚风轻踩着云朵' },
    { role: 'active', text: '月色在窗前落笔成诗' },
    { role: 'next', text: '把未说完的心事寄给银河' },
  ],
  en: [
    {
      role: 'prev',
      text: 'Waiting for your touch',
      trans: '静候着你的再度触碰',
    },
    {
      role: 'active',
      text: 'Lost inside the quiet night',
      trans: '迷失在静谧的夜色之中',
    },
    {
      role: 'next',
      text: 'Holding onto fading light',
      trans: '紧握住渐逝的微光',
    },
  ],
};

const ALIGN_LABEL: Record<LyricStyleConfig['textAlign'], string> = {
  left: '左对齐',
  center: '居中',
  right: '右对齐',
};

const VERTICAL_ALIGN_LABEL: Record<LyricStyleConfig['textAlign'], string> = {
  left: '顶齐',
  center: '居中',
  right: '底齐',
};

const SIZE_LABEL: Record<LyricStyleConfig['fontSize'], string> = {
  extraSmall: '特小',
  small: '小',
  medium: '中',
  large: '大',
};

export const LyricTab: React.FC<LyricTabProps> = ({
  config,
  luminance,
  installedFonts,
  importedFonts = [],
  onUpdateConfig,
}) => {
  const [previewLightBg, setPreviewLightBg] = useState(false);
  const [previewLang, setPreviewLang] = useState<PreviewLang>('ja');
  const [isCreatingPreset, setIsCreatingPreset] = useState(false);
  const [newPresetName, setNewPresetName] = useState('');
  const [confirmDuplicateStyle, setConfirmDuplicateStyle] = useState(false);
  const [renamingPresetId, setRenamingPresetId] = useState<string | null>(null);
  const [renamingName, setRenamingName] = useState('');
  const [justUpdatedPresetId, setJustUpdatedPresetId] = useState<string | null>(null);
  const [presetFeedback, setPresetFeedback] = useState<{
    tone: 'ok' | 'info' | 'warning';
    message: string;
  } | null>(null);

  const createInputRef = useRef<HTMLInputElement | null>(null);
  const renameInputRef = useRef<HTMLInputElement | null>(null);
  const updatedFlashTimerRef = useRef<number | null>(null);
  const feedbackTimerRef = useRef<number | null>(null);

  const style = config.lyric;
  const isVertical = style.layoutMode === 'vertical';
  const customPresets = style.customPresets ?? [];
  const isAtCustomLimit = customPresets.length >= MAX_CUSTOM_PRESETS;

  const styleSignature = useMemo(
    () =>
      JSON.stringify([
        normalizeLayoutMode(style.layoutMode),
        style.primaryFont.trim().toLowerCase(),
        style.fallbackFont.trim().toLowerCase(),
        style.fontSize,
        style.textAlign,
        style.boldEnabled,
        style.blurEffectEnabled,
        style.springAnimationEnabled,
        style.karaokeLyricEnabled,
        style.scaleEffectEnabled,
        style.currentLyricEnhanced,
        style.lyricBaseOpacity,
        style.subLineFontSize,
        style.subLineOpacity,
        style.topFadeRange,
        style.bottomFadeRange,
      ]),
    [
      style.layoutMode,
      style.primaryFont,
      style.fallbackFont,
      style.fontSize,
      style.textAlign,
      style.boldEnabled,
      style.blurEffectEnabled,
      style.springAnimationEnabled,
      style.karaokeLyricEnabled,
      style.scaleEffectEnabled,
      style.currentLyricEnhanced,
      style.lyricBaseOpacity,
      style.subLineFontSize,
      style.subLineOpacity,
      style.topFadeRange,
      style.bottomFadeRange,
    ]
  );

  const defaultNewPresetName = useMemo(
    () => getNextCustomPresetDefaultName(customPresets),
    [customPresets]
  );

  const createNameConflict = useMemo(() => {
    const candidate = sanitizeCustomPresetName(newPresetName, defaultNewPresetName);
    return findDuplicatePresetName(candidate, customPresets);
  }, [newPresetName, defaultNewPresetName, customPresets]);

  const createStyleConflict = useMemo(
    () => findDuplicatePresetStyle(style, customPresets, installedFonts),
    [style, customPresets, installedFonts]
  );

  const renameNameConflict = useMemo(() => {
    if (!renamingPresetId) return null;
    if (!renamingName.trim()) return null;
    return findDuplicatePresetName(renamingName, customPresets, renamingPresetId);
  }, [renamingPresetId, renamingName, customPresets]);

  useEffect(() => {
    if (isCreatingPreset) {
      createInputRef.current?.focus();
    }
  }, [isCreatingPreset]);

  useEffect(() => {
    setConfirmDuplicateStyle(false);
  }, [styleSignature, isCreatingPreset]);

  useEffect(() => {
    if (renamingPresetId) {
      renameInputRef.current?.focus();
      renameInputRef.current?.select();
    }
  }, [renamingPresetId]);

  useEffect(() => {
    return () => {
      if (updatedFlashTimerRef.current !== null) {
        window.clearTimeout(updatedFlashTimerRef.current);
      }
      if (feedbackTimerRef.current !== null) {
        window.clearTimeout(feedbackTimerRef.current);
      }
    };
  }, []);

  const showPresetFeedback = (
    message: string,
    tone: 'ok' | 'info' | 'warning' = 'ok'
  ) => {
    setPresetFeedback({ tone, message });
    if (feedbackTimerRef.current !== null) {
      window.clearTimeout(feedbackTimerRef.current);
    }
    feedbackTimerRef.current = window.setTimeout(() => {
      setPresetFeedback(null);
      feedbackTimerRef.current = null;
    }, 2500);
  };

  const patchLyric = (patch: Partial<LyricStyleConfig>, debounce = false) => {
    onUpdateConfig((d) => {
      Object.assign(d.lyric, patch);
    }, debounce);
  };

  const openCreateForm = () => {
    if (isAtCustomLimit) return;
    setRenamingPresetId(null);
    setNewPresetName('');
    setConfirmDuplicateStyle(false);
    setIsCreatingPreset(true);
  };

  const closeCreateForm = () => {
    setIsCreatingPreset(false);
    setNewPresetName('');
    setConfirmDuplicateStyle(false);
  };

  const handleSaveNewPreset = () => {
    if (isAtCustomLimit) return;
    const finalName = sanitizeCustomPresetName(newPresetName, defaultNewPresetName);
    if (findDuplicatePresetName(finalName, customPresets)) {
      return;
    }

    if (createStyleConflict && !confirmDuplicateStyle) {
      setConfirmDuplicateStyle(true);
      return;
    }

    const nextPreset = createCustomPresetFromStyle(style, finalName);

    onUpdateConfig((d) => {
      const list = Array.isArray(d.lyric.customPresets) ? [...d.lyric.customPresets] : [];
      if (list.length >= MAX_CUSTOM_PRESETS) return;
      if (findDuplicatePresetName(nextPreset.name, list)) return;
      list.push(nextPreset);
      d.lyric.customPresets = list;
    });
    closeCreateForm();
  };

  const handleOverwriteCustomPreset = (preset: CustomLyricPreset) => {
    if (isCustomPresetActive(style, preset)) {
      showPresetFeedback(`「${preset.name}」已与当前样式一致，无需更新`, 'info');
      return;
    }

    const otherSame = findDuplicatePresetStyle(style, customPresets, installedFonts, preset.id);
    const updated = createCustomPresetFromStyle(style, preset.name, preset.id);
    onUpdateConfig((d) => {
      const list = Array.isArray(d.lyric.customPresets) ? [...d.lyric.customPresets] : [];
      d.lyric.customPresets = list.map((item) => (item.id === preset.id ? updated : item));
    });
    setJustUpdatedPresetId(preset.id);
    if (updatedFlashTimerRef.current !== null) {
      window.clearTimeout(updatedFlashTimerRef.current);
    }
    updatedFlashTimerRef.current = window.setTimeout(() => {
      setJustUpdatedPresetId(null);
      updatedFlashTimerRef.current = null;
    }, 1200);

    if (otherSame) {
      showPresetFeedback(
        `已更新「${preset.name}」（提示：当前样式与「${otherSame.name}」相同）`,
        'warning'
      );
    } else {
      showPresetFeedback(`已用当前样式更新「${preset.name}」`, 'ok');
    }
  };

  const handleStartRename = (preset: CustomLyricPreset) => {
    setIsCreatingPreset(false);
    setConfirmDuplicateStyle(false);
    setRenamingPresetId(preset.id);
    setRenamingName(preset.name);
  };

  const handleCancelRename = () => {
    setRenamingPresetId(null);
    setRenamingName('');
  };

  const handleCommitRename = (preset: CustomLyricPreset) => {
    const nextName = sanitizeCustomPresetName(renamingName, preset.name);
    if (findDuplicatePresetName(nextName, customPresets, preset.id)) {
      return;
    }
    onUpdateConfig((d) => {
      const list = Array.isArray(d.lyric.customPresets) ? [...d.lyric.customPresets] : [];
      if (findDuplicatePresetName(nextName, list, preset.id)) return;
      d.lyric.customPresets = list.map((item) =>
        item.id === preset.id ? { ...item, name: nextName } : item
      );
    });
    handleCancelRename();
  };

  const handleDeleteCustomPreset = (presetId: string) => {
    if (renamingPresetId === presetId) {
      handleCancelRename();
    }
    onUpdateConfig((d) => {
      const list = Array.isArray(d.lyric.customPresets) ? d.lyric.customPresets : [];
      d.lyric.customPresets = list.filter((item) => item.id !== presetId);
    });
  };

  const fontCatalog = useMemo(
    () => buildFontCatalog(installedFonts, style.primaryFont, importedFonts),
    [installedFonts, style.primaryFont, importedFonts]
  );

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
        sub: `color-mix(in srgb, ${style.customColor} 94%, transparent)`,
        shadow: style.customShadowColor,
      };
    }
    if (effectiveLightText) {
      return {
        active: 'rgba(255, 255, 255, 1)',
        dim: 'rgba(255, 255, 255, 0.42)',
        sub: 'rgba(255, 255, 255, 0.96)',
        shadow: 'rgba(0, 0, 0, 0.82)',
      };
    }
    return {
      active: 'rgba(20, 24, 34, 1)',
      dim: 'rgba(20, 24, 34, 0.36)',
      sub: 'rgba(20, 24, 34, 0.92)',
      shadow: 'rgba(255, 255, 255, 0.92)',
    };
  }, [style.colorMode, style.customColor, style.customShadowColor, previewLightBg]);

  const presetItems = useMemo(
    () =>
      LYRIC_STYLE_PRESETS.map((preset) => {
        const resolvedFont = resolvePresetFont(preset.preferredFonts, installedFonts);
        return {
          preset,
          resolvedFont,
          active: isLyricPresetActive(style, preset, resolvedFont),
        };
      }),
    [
      installedFonts,
      style.layoutMode,
      style.fontSize,
      style.textAlign,
      style.boldEnabled,
      style.blurEffectEnabled,
      style.primaryFont,
    ]
  );

  const customPresetItems = useMemo(
    () =>
      customPresets.map((preset) => ({
        preset,
        active: isCustomPresetActive(style, preset),
      })),
    [customPresets, style]
  );

  const hasAnyActivePreset =
    presetItems.some((item) => item.active) ||
    customPresetItems.some((item) => item.active);

  const effectiveSubMode = style.subLineMode ?? (style.showTranslation ? 'translation' : 'off');
  const hidePreviewInactiveRoma = Boolean(style.romaOnlyActiveLine);
  const previewActiveSubOpacity = Math.min(1, Math.max(0.35, style.subLineOpacity + 0.2));
  const previewInactiveSubOpacity = Math.min(0.95, Math.max(0.28, style.subLineOpacity * 0.85));
  const previewPx = PREVIEW_FONT_SIZE[style.fontSize] ?? 22;
  const previewSubPx = Math.max(10, Math.round(previewPx * style.subLineFontSize));
  const previewVertPx = PREVIEW_VERT_FONT_SIZE[style.fontSize] ?? 15.5;
  const previewVertSubPx = Math.max(10, Math.round(previewVertPx * style.subLineFontSize));
  const previewVertRomaPx = Math.max(9, Math.round(previewVertSubPx * 0.78));
  const previewFontFamily = `"${style.primaryFont}", "${style.fallbackFont}", "Microsoft YaHei UI", sans-serif`;
  const previewLines = PREVIEW_SAMPLES[previewLang];

  const previewStageMaskStyle = useMemo<React.CSSProperties>(() => {
    if (isVertical) {
      const leftPct = Math.max(4, Math.min(34, style.bottomFadeRange));
      const rightPct = Math.max(6, Math.min(34, style.topFadeRange));
      const leftMid = Math.round(leftPct * 0.45);
      const rightMid = 100 - Math.round(rightPct * 0.45);
      const grad = `linear-gradient(to right, transparent 0%, rgba(0, 0, 0, 0.28) ${leftMid}%, black ${leftPct}%, black ${100 - rightPct}%, rgba(0, 0, 0, 0.28) ${rightMid}%, transparent 100%)`;
      return {
        WebkitMaskImage: grad,
        maskImage: grad,
      };
    }
    const topPct = Math.max(6, Math.min(34, style.topFadeRange));
    const bottomPct = Math.max(4, Math.min(34, style.bottomFadeRange));
    const topMid = Math.round(topPct * 0.45);
    const bottomMid = 100 - Math.round(bottomPct * 0.45);
    const grad = `linear-gradient(to bottom, transparent 0%, rgba(0, 0, 0, 0.28) ${topMid}%, black ${topPct}%, black ${100 - bottomPct}%, rgba(0, 0, 0, 0.28) ${bottomMid}%, transparent 100%)`;
    return {
      WebkitMaskImage: grad,
      maskImage: grad,
    };
  }, [isVertical, style.topFadeRange, style.bottomFadeRange]);

  const previewRootVars = useMemo(
    () =>
      ({
        fontFamily: previewFontFamily,
        fontWeight: style.boldEnabled ? 700 : 500,
        '--pv-active': previewColors.active,
        '--pv-dim': previewColors.dim,
      }) as React.CSSProperties,
    [previewFontFamily, style.boldEnabled, previewColors.active, previewColors.dim]
  );

  return (
    <div className="st-stack">
      {/* Real-time Mini Preview */}
      <SectionCard
        title="实时效果预览"
        subtitle="1:1 实时同步桌面排版、景深缩放、遮罩与折扇音译，可切换示例语种与壁纸明暗"
        icon={<Sparkles size={16} color="#e0a458" />}
        right={
          <div className="st-preview-controls">
            <SegmentedControl<PreviewLang>
              value={previewLang}
              options={[
                { value: 'ja', label: '日文' },
                { value: 'zh', label: '中文' },
                { value: 'en', label: '英文' },
              ]}
              onChange={(v) => setPreviewLang(v)}
            />
            <SegmentedControl
              value={previewLightBg ? 'light' : 'dark'}
              options={[
                { value: 'dark', label: '深色壁纸' },
                { value: 'light', label: '浅色壁纸' },
              ]}
              onChange={(v) => setPreviewLightBg(v === 'light')}
            />
          </div>
        }
      >
        <div
          className={`st-lyric-preview ${isVertical ? 'is-vertical' : ''} ${
            previewLightBg ? 'is-light-bg' : ''
          }`}
          style={previewRootVars}
        >
          <div
            className={`st-lyric-preview-stage ${isVertical ? 'is-vertical' : ''}`}
            style={{
              ...previewStageMaskStyle,
              textAlign: isVertical ? undefined : style.textAlign,
            }}
          >
            {previewLines.map((line) => {
              const isActive = line.role === 'active';
              const isPrev = line.role === 'prev';
              const romaText = line.roma?.trim() || null;
              const transText = line.trans?.trim() || null;

              const showRoma =
                (effectiveSubMode === 'romanization' || effectiveSubMode === 'both') &&
                Boolean(romaText);
              const showTrans =
                (effectiveSubMode === 'translation' && Boolean(transText)) ||
                (effectiveSubMode === 'both' && Boolean(transText)) ||
                (effectiveSubMode === 'romanization' && !romaText && Boolean(transText));

              const collapseRoma = hidePreviewInactiveRoma && !isActive;

              const lineScale = style.scaleEffectEnabled
                ? isVertical
                  ? isActive
                    ? 1.14
                    : 0.86
                  : isActive
                    ? 1.08
                    : 0.92
                : 1.0;

              const lineBlurPx = style.blurEffectEnabled
                ? isActive
                  ? 0
                  : isPrev
                    ? 1.6
                    : 1.2
                : 0;

              const lineOpacity = isActive
                ? 1
                : isVertical
                  ? isPrev
                    ? style.lyricBaseOpacity * 0.62
                    : style.lyricBaseOpacity * 0.8
                  : isPrev
                    ? style.lyricBaseOpacity * 0.78
                    : style.lyricBaseOpacity;

              const subOpacity = isActive ? previewActiveSubOpacity : previewInactiveSubOpacity;
              const romaOpacity = collapseRoma
                ? 0
                : isVertical && !isActive
                  ? Math.max(0.2, subOpacity * 0.76)
                  : subOpacity;

              const lineFilter =
                lineBlurPx > 0
                  ? `blur(${lineBlurPx}px) drop-shadow(0 2px 6px ${previewColors.shadow})`
                  : `drop-shadow(0 2px 6px ${previewColors.shadow})`;

              if (isVertical) {
                return (
                  <div
                    key={`${previewLang}-${line.role}`}
                    className={`st-lyric-preview-vcol ${isActive ? 'is-active' : 'is-inactive'}`}
                    style={{
                      textAlign: style.textAlign,
                      fontSize: previewVertPx,
                      opacity: lineOpacity,
                      transform: `scale(${lineScale})`,
                      transformOrigin: 'center center',
                      filter: lineFilter,
                    }}
                  >
                    <div className="st-lyric-preview-vmain">
                      {isActive && style.karaokeLyricEnabled ? (
                        <span className="st-lyric-preview-karaoke">{line.text}</span>
                      ) : (
                        <span style={{ color: previewColors.active }}>{line.text}</span>
                      )}
                    </div>

                    {showRoma && (
                      <div
                        className={`st-lyric-preview-vroma ${
                          collapseRoma ? 'is-roma-collapsed' : ''
                        }`}
                        aria-hidden={collapseRoma || undefined}
                        style={{
                          fontSize: previewVertRomaPx,
                          color: previewColors.sub,
                          opacity: romaOpacity,
                        }}
                      >
                        {romaText}
                      </div>
                    )}

                    {showTrans && (
                      <div
                        className="st-lyric-preview-vsub"
                        style={{
                          fontSize: previewVertSubPx,
                          color: previewColors.sub,
                          opacity: subOpacity,
                        }}
                      >
                        {transText}
                      </div>
                    )}
                  </div>
                );
              }

              const hOrigin =
                style.textAlign === 'left'
                  ? 'left center'
                  : style.textAlign === 'right'
                    ? 'right center'
                    : 'center center';

              return (
                <div
                  key={`${previewLang}-${line.role}`}
                  className={`st-lyric-preview-hline ${isActive ? 'is-active' : 'is-inactive'}`}
                  style={{
                    fontSize: previewPx,
                    opacity: lineOpacity,
                    transform: `scale(${lineScale})`,
                    transformOrigin: hOrigin,
                    filter: lineFilter,
                  }}
                >
                  <div className="st-lyric-preview-hmain">
                    {isActive && style.karaokeLyricEnabled ? (
                      <span className="st-lyric-preview-karaoke">{line.text}</span>
                    ) : (
                      <span style={{ color: previewColors.active }}>{line.text}</span>
                    )}
                  </div>

                  {showRoma && (
                    <div
                      className={`st-lyric-preview-hroma ${
                        collapseRoma ? 'is-roma-collapsed' : ''
                      }`}
                      aria-hidden={collapseRoma || undefined}
                      style={{
                        fontSize: previewSubPx,
                        color: previewColors.sub,
                        opacity: romaOpacity,
                      }}
                    >
                      {romaText}
                    </div>
                  )}

                  {showTrans && (
                    <div
                      className="st-lyric-preview-hsub"
                      style={{
                        fontSize: previewSubPx,
                        color: previewColors.sub,
                        opacity: subOpacity,
                      }}
                    >
                      {transText}
                    </div>
                  )}
                </div>
              );
            })}
          </div>
        </div>
      </SectionCard>

      {/* One-click Style Presets */}
      <SectionCard
        title="一键风格预设"
        subtitle="开箱一秒切换横/竖排视觉气质，支持保存最多 8 套自定义方案；不改动色彩、双语与时间轴偏移"
        icon={<Layers size={16} color="#e0a458" />}
        right={
          <div className="st-preset-header-actions">
            {!hasAnyActivePreset && (
              <span className="st-badge st-preset-custom-state">当前：自定义调参</span>
            )}
            <button
              type="button"
              className="st-btn st-btn-sm"
              disabled={isAtCustomLimit}
              title={
                isAtCustomLimit
                  ? `已达 ${MAX_CUSTOM_PRESETS} 套自定义预设上限，请先删除或覆盖已有方案`
                  : '将当前歌词样式保存为自定义预设'
              }
              onClick={openCreateForm}
            >
              <Plus size={13} />
              保存为自定义
            </button>
          </div>
        }
      >
        {isCreatingPreset && (
          <div className="st-preset-create-panel">
            <div className={`st-preset-create-bar ${createNameConflict ? 'is-error' : ''}`}>
              <input
                ref={createInputRef}
                type="text"
                className={`st-input st-preset-create-input ${createNameConflict ? 'is-error' : ''}`}
                maxLength={MAX_CUSTOM_PRESET_NAME_LENGTH}
                placeholder={`例如：我的桌面专属（留空自动命名为「${defaultNewPresetName}」）`}
                value={newPresetName}
                onChange={(e) => setNewPresetName(e.target.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') {
                    e.preventDefault();
                    if (!createNameConflict) {
                      handleSaveNewPreset();
                    }
                  } else if (e.key === 'Escape') {
                    e.preventDefault();
                    closeCreateForm();
                  }
                }}
              />
              <button
                type="button"
                className={`st-btn st-btn-sm ${
                  confirmDuplicateStyle && createStyleConflict
                    ? 'st-btn-warn'
                    : 'st-btn-primary'
                }`}
                disabled={Boolean(createNameConflict)}
                onClick={handleSaveNewPreset}
              >
                {confirmDuplicateStyle && createStyleConflict ? '仍要另存' : '保存'}
              </button>
              <button
                type="button"
                className="st-btn st-btn-sm"
                onClick={closeCreateForm}
              >
                取消
              </button>
            </div>

            {createNameConflict && (
              <div className="st-preset-notice is-error" role="alert">
                <AlertCircle size={13} />
                <span>已存在同名预设「{createNameConflict.name}」，请换一个名称</span>
              </div>
            )}

            {createStyleConflict && (
              <div className="st-preset-notice is-warning" role="status">
                <AlertTriangle size={13} />
                <span>
                  当前样式与{createStyleConflict.kind === 'builtin' ? '内置' : '自定义'}预设「
                  {createStyleConflict.name}」完全一致，无需重复保存
                  {confirmDuplicateStyle ? '；再次点击「仍要另存」将强制保存副本' : ''}
                </span>
              </div>
            )}
          </div>
        )}

        <div className="st-grid-2">
          {presetItems.map(({ preset, resolvedFont, active }) => {
            const presetVertical = preset.patch.layoutMode === 'vertical';
            const alignClass =
              preset.patch.textAlign === 'left'
                ? 'is-left'
                : preset.patch.textAlign === 'right'
                ? 'is-right'
                : 'is-center';
            const weightClass = preset.patch.boldEnabled ? 'is-bold' : 'is-light';
            const blurClass = preset.patch.blurEffectEnabled ? 'has-blur' : 'no-blur';
            const sizeClass = `is-${preset.patch.fontSize}`;
            const tagFontFamily = `"${resolvedFont}", "${preset.fallbackFont}", "Microsoft YaHei UI", sans-serif`;
            const alignText = presetVertical
              ? VERTICAL_ALIGN_LABEL[preset.patch.textAlign]
              : ALIGN_LABEL[preset.patch.textAlign];

            return (
              <button
                key={preset.id}
                type="button"
                aria-pressed={active}
                className={`st-tile st-preset-tile ${active ? 'is-active' : ''}`}
                onClick={() => patchLyric(buildLyricPresetPatch(preset, installedFonts))}
              >
                <div className="st-tile-title">
                  <span className="st-preset-name-text">{preset.name}</span>
                  {active ? (
                    <span className="st-badge st-badge-gold">
                      <Check size={11} />
                      已应用
                    </span>
                  ) : (
                    <span className="st-badge">{preset.badge}</span>
                  )}
                </div>

                <div
                  className={`st-preset-visual ${presetVertical ? 'is-vertical' : ''} ${alignClass} ${weightClass} ${blurClass} ${sizeClass}`}
                  aria-hidden="true"
                >
                  <span className="st-preset-line is-prev" />
                  <span className="st-preset-line is-curr" />
                  <span className="st-preset-line is-next" />
                </div>

                <div className="st-tile-desc">{preset.tagline}</div>

                <div className="st-preset-meta">
                  <span
                    className="st-preset-font-tag"
                    style={{ fontFamily: tagFontFamily }}
                    title={`本机命中字体：${getFontFriendlyLabel(resolvedFont)}`}
                  >
                    {getShortFontLabel(resolvedFont)}
                  </span>
                  <span className="st-preset-specs">
                    {presetVertical ? '竖排' : '横排'} · {alignText} ·{' '}
                    {SIZE_LABEL[preset.patch.fontSize]} ·{' '}
                    {preset.patch.blurEffectEnabled ? '景深' : '清晰'}
                  </span>
                </div>
              </button>
            );
          })}

          {customPresetItems.map(({ preset, active }) => {
            const isRenaming = renamingPresetId === preset.id;
            const justUpdated = justUpdatedPresetId === preset.id;
            const presetVertical = normalizeLayoutMode(preset.layoutMode) === 'vertical';
            const alignClass =
              preset.textAlign === 'left'
                ? 'is-left'
                : preset.textAlign === 'right'
                ? 'is-right'
                : 'is-center';
            const weightClass = preset.boldEnabled ? 'is-bold' : 'is-light';
            const blurClass = preset.blurEffectEnabled ? 'has-blur' : 'no-blur';
            const sizeClass = `is-${preset.fontSize}`;
            const tagFontFamily = `"${preset.primaryFont}", "${preset.fallbackFont}", "Microsoft YaHei UI", sans-serif`;
            const alignText = presetVertical
              ? VERTICAL_ALIGN_LABEL[preset.textAlign]
              : ALIGN_LABEL[preset.textAlign];

            return (
              <div
                key={preset.id}
                role="button"
                tabIndex={0}
                aria-pressed={active}
                className={`st-tile st-preset-tile ${active ? 'is-active' : ''}`}
                onClick={() => {
                  if (isRenaming) return;
                  patchLyric(buildCustomPresetPatch(preset));
                }}
                onKeyDown={(e) => {
                  if (isRenaming) return;
                  if (e.key === 'Enter' || e.key === ' ') {
                    e.preventDefault();
                    patchLyric(buildCustomPresetPatch(preset));
                  }
                }}
              >
                <div className="st-tile-title">
                  {isRenaming ? (
                    <div
                      className="st-preset-rename-box"
                      onClick={(e) => e.stopPropagation()}
                    >
                      <div className="st-preset-rename-wrap">
                        <input
                          ref={renameInputRef}
                          type="text"
                          className={`st-input st-preset-rename-input ${
                            renameNameConflict ? 'is-error' : ''
                          }`}
                          maxLength={MAX_CUSTOM_PRESET_NAME_LENGTH}
                          value={renamingName}
                          onChange={(e) => setRenamingName(e.target.value)}
                          onKeyDown={(e) => {
                            e.stopPropagation();
                            if (e.key === 'Enter') {
                              e.preventDefault();
                              if (!renameNameConflict) {
                                handleCommitRename(preset);
                              }
                            } else if (e.key === 'Escape') {
                              e.preventDefault();
                              handleCancelRename();
                            }
                          }}
                        />
                        <button
                          type="button"
                          className="st-preset-icon-btn is-confirm"
                          disabled={Boolean(renameNameConflict)}
                          title={
                            renameNameConflict
                              ? `已存在同名预设「${renameNameConflict.name}」`
                              : '确认重命名'
                          }
                          aria-label="确认重命名"
                          onClick={(e) => {
                            e.stopPropagation();
                            handleCommitRename(preset);
                          }}
                        >
                          <Check size={12} />
                        </button>
                        <button
                          type="button"
                          className="st-preset-icon-btn"
                          title="取消重命名"
                          aria-label="取消重命名"
                          onClick={(e) => {
                            e.stopPropagation();
                            handleCancelRename();
                          }}
                        >
                          <X size={12} />
                        </button>
                      </div>
                      {renameNameConflict && (
                        <div className="st-preset-rename-error">
                          已存在同名预设「{renameNameConflict.name}」，请换一个名称
                        </div>
                      )}
                    </div>
                  ) : (
                    <>
                      <span className="st-preset-name-text" title={preset.name}>
                        {preset.name}
                      </span>
                      {active ? (
                        <span className="st-badge st-badge-gold">
                          <Check size={11} />
                          已应用
                        </span>
                      ) : (
                        <span className="st-badge">自定义</span>
                      )}
                    </>
                  )}
                </div>

                <div
                  className={`st-preset-visual ${presetVertical ? 'is-vertical' : ''} ${alignClass} ${weightClass} ${blurClass} ${sizeClass}`}
                  aria-hidden="true"
                >
                  <span className="st-preset-line is-prev" />
                  <span className="st-preset-line is-curr" />
                  <span className="st-preset-line is-next" />
                </div>

                <div className="st-tile-desc">
                  {presetVertical ? '竖排' : '横排'} · {alignText} · {SIZE_LABEL[preset.fontSize]}{' '}
                  · {preset.boldEnabled ? '加粗' : '常规'} ·{' '}
                  {preset.blurEffectEnabled ? '景深' : '清晰'}
                </div>

                <div className="st-preset-meta">
                  <span
                    className="st-preset-font-tag"
                    style={{ fontFamily: tagFontFamily }}
                    title={`字体：${getFontFriendlyLabel(preset.primaryFont)}（回退：${preset.fallbackFont}）`}
                  >
                    {getShortFontLabel(preset.primaryFont)}
                  </span>
                  <div
                    className="st-preset-actions"
                    onClick={(e) => e.stopPropagation()}
                  >
                    <button
                      type="button"
                      className="st-preset-icon-btn"
                      title="重命名此自定义预设"
                      aria-label={`重命名 ${preset.name}`}
                      onClick={(e) => {
                        e.stopPropagation();
                        handleStartRename(preset);
                      }}
                    >
                      <Pencil size={12} />
                    </button>
                    <button
                      type="button"
                      className={`st-preset-icon-btn ${justUpdated ? 'is-confirm' : ''}`}
                      title={justUpdated ? '已用当前样式更新' : '用当前样式更新此预设'}
                      aria-label={`用当前样式更新 ${preset.name}`}
                      onClick={(e) => {
                        e.stopPropagation();
                        handleOverwriteCustomPreset(preset);
                      }}
                    >
                      {justUpdated ? <Check size={12} /> : <RefreshCw size={12} />}
                    </button>
                    <button
                      type="button"
                      className="st-preset-icon-btn is-danger"
                      title="删除此自定义预设"
                      aria-label={`删除 ${preset.name}`}
                      onClick={(e) => {
                        e.stopPropagation();
                        handleDeleteCustomPreset(preset.id);
                      }}
                    >
                      <Trash2 size={12} />
                    </button>
                  </div>
                </div>
              </div>
            );
          })}
        </div>

        {presetFeedback && (
          <div className={`st-preset-feedback is-${presetFeedback.tone}`} role="status">
            {presetFeedback.tone === 'warning' ? (
              <AlertTriangle size={13} />
            ) : presetFeedback.tone === 'info' ? (
              <Info size={13} />
            ) : (
              <Check size={13} />
            )}
            <span>{presetFeedback.message}</span>
          </div>
        )}
      </SectionCard>

      {/* Typography */}
      <SectionCard
        title="字体与排版"
        subtitle="支持系统任意已安装中英文字体与横竖排切换，实时生效"
        icon={<Type size={16} color="#e0a458" />}
      >
        <SettingRow
          title="排布方向"
          description="横排为经典上下滚动；竖排为古风/日系从右往左换列，列内从上往下逐字扫色"
        >
          <SegmentedControl<'horizontal' | 'vertical'>
            value={isVertical ? 'vertical' : 'horizontal'}
            options={[
              { value: 'horizontal', label: '横排' },
              { value: 'vertical', label: '竖排（古风/日系）' },
            ]}
            onChange={(v) => patchLyric({ layoutMode: v })}
          />
        </SettingRow>

        <SettingRow
          title="主显示字体"
          description={
            importedFonts.length === 0
              ? '优先渲染中英文歌词主体；支持导入本地 .ttf / .otf / .woff2 字体，免安装即刻生效'
              : '优先渲染中英文歌词主体'
          }
        >
          <select
            className="st-select st-font-select"
            value={fontCatalog.selectedValue}
            onChange={(e) => patchLyric({ primaryFont: e.target.value })}
          >
            {fontCatalog.fallbackOption && (
              <option value={fontCatalog.fallbackOption.family}>
                {fontCatalog.fallbackOption.label}
              </option>
            )}
            {fontCatalog.groups.map((group) => (
              <optgroup key={group.id} label={group.label}>
                {group.options.map((item) => (
                  <option key={item.family} value={item.family}>
                    {item.label}
                  </option>
                ))}
              </optgroup>
            ))}
          </select>
          <button
            type="button"
            className="st-btn st-btn-sm st-font-import-btn"
            title="导入本地 .ttf / .otf / .woff2 / .woff 字体文件（免管理员权限）"
            onClick={() => ipcClient.send('fonts:import', {})}
          >
            <Upload size={13} />
            导入字体...
          </button>
        </SettingRow>

        {importedFonts.length > 0 && (
          <div className="st-imported-fonts-box">
            <span className="st-imported-fonts-label">已导入字体</span>
            <div className="st-imported-fonts-list">
              {importedFonts.map((font) => {
                const isActive =
                  style.primaryFont.trim().toLowerCase() === font.family.trim().toLowerCase();
                const sizeText = formatFontFileSize(font.sizeBytes);
                const metaTitle = sizeText
                  ? `点击切换应用 · ${font.format.toUpperCase()} · ${sizeText}`
                  : `点击切换应用 · ${font.format.toUpperCase()}`;

                return (
                  <div
                    key={font.id}
                    className={`st-imported-font-chip ${isActive ? 'is-active' : ''}`}
                  >
                    <button
                      type="button"
                      className="st-imported-font-pick"
                      style={{
                        fontFamily: `"${font.family}", "Microsoft YaHei UI", sans-serif`,
                      }}
                      title={metaTitle}
                      onClick={() => patchLyric({ primaryFont: font.family })}
                    >
                      {font.family}
                    </button>
                    <button
                      type="button"
                      className="st-imported-font-del"
                      title={`删除已导入字体「${font.family}」`}
                      aria-label={`删除已导入字体 ${font.family}`}
                      onClick={(e) => {
                        e.stopPropagation();
                        ipcClient.send('fonts:delete', { id: font.id });
                      }}
                    >
                      <X size={11} />
                    </button>
                  </div>
                );
              })}
            </div>
          </div>
        )}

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

        <SettingRow
          title="对齐方式"
          description={
            isVertical
              ? '竖排列内歌词与间奏圆点的垂直对齐方向'
              : '歌词与间奏圆点的水平对齐方向'
          }
        >
          <SegmentedControl
            value={style.textAlign}
            options={
              isVertical
                ? [
                    { value: 'left', label: '顶部对齐' },
                    { value: 'center', label: '居中' },
                    { value: 'right', label: '底部对齐' },
                  ]
                : [
                    { value: 'left', label: '左对齐' },
                    { value: 'center', label: '居中' },
                    { value: 'right', label: '右对齐' },
                  ]
            }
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
          title={isVertical ? '右侧退场渐隐范围' : '顶部渐隐遮罩范围'}
          description={
            isVertical
              ? '控制右侧已唱完退场歌词柔和隐去的比例'
              : '控制歌词区域上边缘柔和隐去的比例'
          }
          value={style.topFadeRange}
          min={6}
          max={34}
          step={1}
          formatValue={(v) => `${v}%`}
          onChange={(v) => patchLyric({ topFadeRange: v }, true)}
        />

        <SliderRow
          title={isVertical ? '左侧入场渐隐范围' : '底部渐隐遮罩范围'}
          description={
            isVertical
              ? '控制左侧即将入场歌词柔和显现的过渡比例'
              : '控制歌词区域下边缘柔和隐去的比例'
          }
          value={style.bottomFadeRange}
          min={4}
          max={34}
          step={1}
          formatValue={(v) => `${v}%`}
          onChange={(v) => patchLyric({ bottomFadeRange: v }, true)}
        />
      </SectionCard>

      {/* Translation, Romanization & Behavior */}
      <SectionCard
        title="双语与音译"
        subtitle="支持外文歌人工中文翻译、日韩音译（罗马音）自动匹配与纯音乐兜底"
        icon={<Languages size={16} color="#e0a458" />}
      >
        <SettingRow
          title="副歌词显示"
          description="选音译时若歌曲无罗马音将自动回落显示翻译"
        >
          <SegmentedControl
            value={effectiveSubMode}
            options={[
              { value: 'off', label: '关闭' },
              { value: 'translation', label: '中文翻译' },
              { value: 'romanization', label: '音译' },
              { value: 'both', label: '译+音' },
            ]}
            onChange={(v) => patchLyric({ subLineMode: v, showTranslation: v !== 'off' })}
          />
        </SettingRow>

        {(effectiveSubMode === 'romanization' || effectiveSubMode === 'both') && (
          <SettingRow
            title="仅当前行显示音译"
            description="开启后横竖排均仅在当前唱句淡入音译，避免多行叠加显得杂乱"
          >
            <ToggleSwitch
              checked={Boolean(style.romaOnlyActiveLine)}
              onChange={(next) => patchLyric({ romaOnlyActiveLine: next })}
            />
          </SettingRow>
        )}

        <SliderRow
          title="副歌词字号比例"
          description="相对于主歌词字号的缩放比例"
          value={style.subLineFontSize}
          min={0.45}
          max={0.9}
          step={0.02}
          formatValue={(v) => `${Math.round(v * 100)}%`}
          onChange={(v) => patchLyric({ subLineFontSize: v }, true)}
        />

        <SliderRow
          title="副歌词深浅（透明度）"
          description="实时调节当前行与非当前行副歌词的清晰度与存在感"
          value={style.subLineOpacity}
          min={0.2}
          max={1.0}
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
