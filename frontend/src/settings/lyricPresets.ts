import type { CustomLyricPreset, LyricStyleConfig } from '../bridge/types';

export type LyricPresetId =
  | 'apple-immersive'
  | 'editorial-right'
  | 'ktv-clean'
  | 'poetic-serif'
  | 'vertical-poetic'
  | 'vertical-anime';

export const MAX_CUSTOM_PRESETS = 8;
export const MAX_CUSTOM_PRESET_NAME_LENGTH = 24;
export const DEFAULT_CUSTOM_SUBLINE_OPACITY = 0.86;

export function normalizeLayoutMode(mode?: string): 'horizontal' | 'vertical' {
  return mode === 'vertical' ? 'vertical' : 'horizontal';
}

export function normalizeSubLineOpacity(value?: number): number {
  if (typeof value !== 'number' || !Number.isFinite(value) || value <= 0) {
    return DEFAULT_CUSTOM_SUBLINE_OPACITY;
  }
  return Math.min(1.0, Math.max(0.2, value));
}

/**
 * Only layout, typography, motion, fade range and base/subline opacity fields are allowed
 * in a preset patch. User-owned preferences (colorMode, customColor, subLineMode,
 * showTranslation, globalOffsetMs, noLyricText, hideOnPause, etc.) are excluded
 * at the type level so presets can never overwrite them.
 */
export type LyricPresetStylePatch = Pick<
  LyricStyleConfig,
  | 'fontSize'
  | 'textAlign'
  | 'boldEnabled'
  | 'blurEffectEnabled'
  | 'springAnimationEnabled'
  | 'karaokeLyricEnabled'
  | 'scaleEffectEnabled'
  | 'currentLyricEnhanced'
  | 'lyricBaseOpacity'
  | 'subLineFontSize'
  | 'subLineOpacity'
  | 'topFadeRange'
  | 'bottomFadeRange'
> & {
  layoutMode: 'horizontal' | 'vertical';
};

export interface LyricStylePreset {
  id: LyricPresetId;
  name: string;
  tagline: string;
  badge: string;
  preferredFonts: readonly string[];
  fallbackFont: string;
  patch: LyricPresetStylePatch;
}

export const DEFAULT_PRESET_PRIMARY_FONT = 'Microsoft YaHei UI';

export const LYRIC_STYLE_PRESETS: readonly LyricStylePreset[] = [
  {
    id: 'apple-immersive',
    name: 'Apple Music 沉浸',
    tagline: '左对齐现代几何黑体 · 柔焦景深与弹簧错峰流动',
    badge: '经典沉浸',
    preferredFonts: [
      'MiSans',
      'PingFang SC',
      'HarmonyOS Sans SC',
      'Segoe UI Variable Display',
      'Microsoft YaHei UI',
    ],
    fallbackFont: 'Segoe UI',
    patch: {
      layoutMode: 'horizontal',
      fontSize: 'medium',
      textAlign: 'left',
      boldEnabled: true,
      blurEffectEnabled: true,
      springAnimationEnabled: true,
      karaokeLyricEnabled: true,
      scaleEffectEnabled: true,
      currentLyricEnhanced: true,
      lyricBaseOpacity: 0.45,
      subLineFontSize: 0.72,
      subLineOpacity: 0.86,
      topFadeRange: 18,
      bottomFadeRange: 18,
    },
  },
  {
    id: 'editorial-right',
    name: '右侧极简画报',
    tagline: '右对齐纤细轻盈字重 · 留白克制的杂志排印感',
    badge: '极简留白',
    preferredFonts: [
      'Noto Sans SC Light',
      'DengXian Light',
      'Microsoft YaHei UI Light',
      'Noto Sans SC',
      'DengXian',
    ],
    fallbackFont: 'Segoe UI Light',
    patch: {
      layoutMode: 'horizontal',
      fontSize: 'small',
      textAlign: 'right',
      boldEnabled: false,
      blurEffectEnabled: true,
      springAnimationEnabled: true,
      karaokeLyricEnabled: true,
      scaleEffectEnabled: true,
      currentLyricEnhanced: true,
      lyricBaseOpacity: 0.38,
      subLineFontSize: 0.64,
      subLineOpacity: 0.72,
      topFadeRange: 16,
      bottomFadeRange: 14,
    },
  },
  {
    id: 'ktv-clean',
    name: '温润楷书通透',
    tagline: '居中楷书清晰无模糊 · 温润笔锋与高可读翻译兼得',
    badge: '楷书通透',
    preferredFonts: [
      'LXGW WenKai',
      '霞鹜文楷',
      'STKaiti',
      'KaiTi',
      'KaiTi_GB2312',
      'Microsoft YaHei UI',
    ],
    fallbackFont: 'Georgia',
    patch: {
      layoutMode: 'horizontal',
      fontSize: 'medium',
      textAlign: 'center',
      boldEnabled: false,
      blurEffectEnabled: false,
      springAnimationEnabled: true,
      karaokeLyricEnabled: true,
      scaleEffectEnabled: true,
      currentLyricEnhanced: true,
      lyricBaseOpacity: 0.56,
      subLineFontSize: 0.74,
      subLineOpacity: 0.9,
      topFadeRange: 14,
      bottomFadeRange: 14,
    },
  },
  {
    id: 'poetic-serif',
    name: '电影感人文宋体',
    tagline: '居中现代明朝衬线 · 柔和渐隐与电影原声呼吸感',
    badge: '人文衬线',
    preferredFonts: [
      'Noto Serif SC',
      'Source Han Serif SC',
      'STZhongsong',
      'STSong',
      'SimSun',
    ],
    fallbackFont: 'Georgia',
    patch: {
      layoutMode: 'horizontal',
      fontSize: 'small',
      textAlign: 'center',
      boldEnabled: false,
      blurEffectEnabled: true,
      springAnimationEnabled: true,
      karaokeLyricEnabled: true,
      scaleEffectEnabled: true,
      currentLyricEnhanced: true,
      lyricBaseOpacity: 0.4,
      subLineFontSize: 0.66,
      subLineOpacity: 0.74,
      topFadeRange: 22,
      bottomFadeRange: 22,
    },
  },
  {
    id: 'vertical-poetic',
    name: '墨韵古风竖排',
    tagline: '从右往左仿宋书卷 · 自上而下逐字扫色，绝配国风壁纸',
    badge: '古风竖排',
    preferredFonts: [
      'STFangsong',
      'FZFangSong-Z02',
      'FangSong',
      'FangSong_GB2312',
      'Noto Serif SC',
      'STSong',
      'SimSun',
    ],
    fallbackFont: 'Georgia',
    patch: {
      layoutMode: 'vertical',
      fontSize: 'small',
      textAlign: 'center',
      boldEnabled: false,
      blurEffectEnabled: true,
      springAnimationEnabled: true,
      karaokeLyricEnabled: true,
      scaleEffectEnabled: true,
      currentLyricEnhanced: true,
      lyricBaseOpacity: 0.4,
      subLineFontSize: 0.64,
      subLineOpacity: 0.74,
      topFadeRange: 18,
      bottomFadeRange: 18,
    },
  },
  {
    id: 'vertical-anime',
    name: '日系动漫竖排',
    tagline: '日系游黑体顶齐垂落 · 新海诚 PV 风格，绝配二次元壁纸',
    badge: '日系 PV',
    preferredFonts: [
      'Yu Gothic UI',
      'Yu Gothic',
      'Meiryo UI',
      'Noto Sans SC',
      'Microsoft YaHei UI',
    ],
    fallbackFont: 'Segoe UI',
    patch: {
      layoutMode: 'vertical',
      fontSize: 'medium',
      textAlign: 'left',
      boldEnabled: false,
      blurEffectEnabled: true,
      springAnimationEnabled: true,
      karaokeLyricEnabled: true,
      scaleEffectEnabled: true,
      currentLyricEnhanced: true,
      lyricBaseOpacity: 0.44,
      subLineFontSize: 0.68,
      subLineOpacity: 0.8,
      topFadeRange: 18,
      bottomFadeRange: 18,
    },
  },
] as const;

/**
 * Resolves the highest-priority installed system font from preferredFonts
 * (case-insensitive), preserving the original casing in installedFonts.
 * Falls back to 'Microsoft YaHei UI' when none match.
 */
export function resolvePresetFont(
  preferredFonts: readonly string[],
  installedFonts: readonly string[]
): string {
  if (installedFonts.length === 0) {
    return DEFAULT_PRESET_PRIMARY_FONT;
  }

  const installedByLower = new Map<string, string>();
  for (const fontName of installedFonts) {
    const key = fontName.trim().toLowerCase();
    if (key && !installedByLower.has(key)) {
      installedByLower.set(key, fontName);
    }
  }

  for (const candidate of preferredFonts) {
    const matched = installedByLower.get(candidate.trim().toLowerCase());
    if (matched) {
      return matched;
    }
  }

  return DEFAULT_PRESET_PRIMARY_FONT;
}

export function buildLyricPresetPatch(
  preset: LyricStylePreset,
  installedFonts: readonly string[]
): Partial<LyricStyleConfig> {
  return {
    ...preset.patch,
    primaryFont: resolvePresetFont(preset.preferredFonts, installedFonts),
    fallbackFont: preset.fallbackFont,
  };
}

export function isLyricPresetActive(
  style: LyricStyleConfig,
  preset: LyricStylePreset,
  resolvedPrimaryFont: string
): boolean {
  return (
    normalizeLayoutMode(style.layoutMode) === preset.patch.layoutMode &&
    style.fontSize === preset.patch.fontSize &&
    style.textAlign === preset.patch.textAlign &&
    style.boldEnabled === preset.patch.boldEnabled &&
    style.blurEffectEnabled === preset.patch.blurEffectEnabled &&
    style.primaryFont.trim().toLowerCase() === resolvedPrimaryFont.trim().toLowerCase()
  );
}

export interface PresetConflict {
  kind: 'builtin' | 'custom';
  name: string;
}

export function generateCustomPresetId(): string {
  return `custom-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 7)}`;
}

export function sanitizeCustomPresetName(raw: string, fallback = '自定义方案'): string {
  const trimmed = raw.trim();
  const effective = trimmed.length > 0 ? trimmed : fallback;
  return effective.slice(0, MAX_CUSTOM_PRESET_NAME_LENGTH).trim();
}

export function getNextCustomPresetDefaultName(
  existing: readonly CustomLyricPreset[]
): string {
  const used = new Set<string>([
    ...LYRIC_STYLE_PRESETS.map((p) => p.name.trim().toLowerCase()),
    ...existing.map((p) => p.name.trim().toLowerCase()),
  ]);
  let idx = existing.length + 1;
  while (used.has(`自定义方案 ${idx}`.toLowerCase())) {
    idx += 1;
  }
  return `自定义方案 ${idx}`;
}

export function findDuplicatePresetName(
  rawName: string,
  customPresets: readonly CustomLyricPreset[],
  excludeId?: string
): PresetConflict | null {
  const norm = rawName.trim().slice(0, MAX_CUSTOM_PRESET_NAME_LENGTH).trim().toLowerCase();
  if (!norm) return null;

  for (const builtin of LYRIC_STYLE_PRESETS) {
    if (builtin.name.trim().toLowerCase() === norm) {
      return { kind: 'builtin', name: builtin.name };
    }
  }

  for (const custom of customPresets) {
    if (excludeId && custom.id === excludeId) continue;
    if (custom.name.trim().toLowerCase() === norm) {
      return { kind: 'custom', name: custom.name };
    }
  }

  return null;
}

function isBuiltinPresetStyleExactMatch(
  style: LyricStyleConfig,
  preset: LyricStylePreset,
  installedFonts: readonly string[]
): boolean {
  const resolvedPrimaryFont = resolvePresetFont(preset.preferredFonts, installedFonts);
  return (
    normalizeLayoutMode(style.layoutMode) === preset.patch.layoutMode &&
    style.primaryFont.trim().toLowerCase() === resolvedPrimaryFont.trim().toLowerCase() &&
    style.fallbackFont.trim().toLowerCase() === preset.fallbackFont.trim().toLowerCase() &&
    style.fontSize === preset.patch.fontSize &&
    style.textAlign === preset.patch.textAlign &&
    style.boldEnabled === preset.patch.boldEnabled &&
    style.blurEffectEnabled === preset.patch.blurEffectEnabled &&
    style.springAnimationEnabled === preset.patch.springAnimationEnabled &&
    style.karaokeLyricEnabled === preset.patch.karaokeLyricEnabled &&
    style.scaleEffectEnabled === preset.patch.scaleEffectEnabled &&
    style.currentLyricEnhanced === preset.patch.currentLyricEnhanced &&
    Math.abs(style.lyricBaseOpacity - preset.patch.lyricBaseOpacity) < 0.005 &&
    Math.abs(style.subLineFontSize - preset.patch.subLineFontSize) < 0.005 &&
    Math.abs(normalizeSubLineOpacity(style.subLineOpacity) - preset.patch.subLineOpacity) < 0.005 &&
    Math.abs(style.topFadeRange - preset.patch.topFadeRange) < 0.1 &&
    Math.abs(style.bottomFadeRange - preset.patch.bottomFadeRange) < 0.1
  );
}

export function findDuplicatePresetStyle(
  style: LyricStyleConfig,
  customPresets: readonly CustomLyricPreset[],
  installedFonts: readonly string[],
  excludeId?: string
): PresetConflict | null {
  for (const custom of customPresets) {
    if (excludeId && custom.id === excludeId) continue;
    if (isCustomPresetActive(style, custom)) {
      return { kind: 'custom', name: custom.name };
    }
  }

  for (const builtin of LYRIC_STYLE_PRESETS) {
    if (isBuiltinPresetStyleExactMatch(style, builtin, installedFonts)) {
      return { kind: 'builtin', name: builtin.name };
    }
  }

  return null;
}

export function createCustomPresetFromStyle(
  style: LyricStyleConfig,
  name: string,
  id?: string
): CustomLyricPreset {
  return {
    id: id?.trim() || generateCustomPresetId(),
    name: sanitizeCustomPresetName(name),
    layoutMode: normalizeLayoutMode(style.layoutMode),
    primaryFont: style.primaryFont.trim() || DEFAULT_PRESET_PRIMARY_FONT,
    fallbackFont: style.fallbackFont.trim() || 'Segoe UI',
    fontSize: style.fontSize,
    textAlign: style.textAlign,
    boldEnabled: style.boldEnabled,
    blurEffectEnabled: style.blurEffectEnabled,
    springAnimationEnabled: style.springAnimationEnabled,
    karaokeLyricEnabled: style.karaokeLyricEnabled,
    scaleEffectEnabled: style.scaleEffectEnabled,
    currentLyricEnhanced: style.currentLyricEnhanced,
    lyricBaseOpacity: style.lyricBaseOpacity,
    subLineFontSize: style.subLineFontSize,
    subLineOpacity: normalizeSubLineOpacity(style.subLineOpacity),
    topFadeRange: style.topFadeRange,
    bottomFadeRange: style.bottomFadeRange,
  };
}

export function buildCustomPresetPatch(
  preset: CustomLyricPreset
): Partial<LyricStyleConfig> {
  return {
    layoutMode: normalizeLayoutMode(preset.layoutMode),
    primaryFont: preset.primaryFont,
    fallbackFont: preset.fallbackFont,
    fontSize: preset.fontSize,
    textAlign: preset.textAlign,
    boldEnabled: preset.boldEnabled,
    blurEffectEnabled: preset.blurEffectEnabled,
    springAnimationEnabled: preset.springAnimationEnabled,
    karaokeLyricEnabled: preset.karaokeLyricEnabled,
    scaleEffectEnabled: preset.scaleEffectEnabled,
    currentLyricEnhanced: preset.currentLyricEnhanced,
    lyricBaseOpacity: preset.lyricBaseOpacity,
    subLineFontSize: preset.subLineFontSize,
    subLineOpacity: normalizeSubLineOpacity(preset.subLineOpacity),
    topFadeRange: preset.topFadeRange,
    bottomFadeRange: preset.bottomFadeRange,
  };
}

export function isCustomPresetActive(
  style: LyricStyleConfig,
  preset: CustomLyricPreset
): boolean {
  return (
    normalizeLayoutMode(style.layoutMode) === normalizeLayoutMode(preset.layoutMode) &&
    style.primaryFont.trim().toLowerCase() === preset.primaryFont.trim().toLowerCase() &&
    style.fallbackFont.trim().toLowerCase() === preset.fallbackFont.trim().toLowerCase() &&
    style.fontSize === preset.fontSize &&
    style.textAlign === preset.textAlign &&
    style.boldEnabled === preset.boldEnabled &&
    style.blurEffectEnabled === preset.blurEffectEnabled &&
    style.springAnimationEnabled === preset.springAnimationEnabled &&
    style.karaokeLyricEnabled === preset.karaokeLyricEnabled &&
    style.scaleEffectEnabled === preset.scaleEffectEnabled &&
    style.currentLyricEnhanced === preset.currentLyricEnhanced &&
    Math.abs(style.lyricBaseOpacity - preset.lyricBaseOpacity) < 0.005 &&
    Math.abs(style.subLineFontSize - preset.subLineFontSize) < 0.005 &&
    Math.abs(
      normalizeSubLineOpacity(style.subLineOpacity) - normalizeSubLineOpacity(preset.subLineOpacity)
    ) < 0.005 &&
    Math.abs(style.topFadeRange - preset.topFadeRange) < 0.1 &&
    Math.abs(style.bottomFadeRange - preset.bottomFadeRange) < 0.1
  );
}
