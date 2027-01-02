import type { ImportedFontInfo } from '../bridge/types';

export interface FontOptionItem {
  /** Original installed font family name (used as <option value>) */
  family: string;
  /** Chinese-friendly display label */
  label: string;
}

export interface FontCatalogGroup {
  id: string;
  label: string;
  options: FontOptionItem[];
}

export interface FontCatalogResult {
  /** Top fallback option when current primaryFont is not in any group */
  fallbackOption: FontOptionItem | null;
  /** Non-empty aesthetic groups + "Other Installed Fonts (A–Z)" */
  groups: FontCatalogGroup[];
  /** Exact <option value> matching currentFont (case-insensitively) */
  selectedValue: string;
}

interface CuratedFontSpec {
  family: string;
  label: string;
}

interface CuratedGroupSpec {
  id: string;
  label: string;
  entries: readonly CuratedFontSpec[];
}

export const CURATED_FONT_GROUPS: readonly CuratedGroupSpec[] = [
  {
    id: 'modern-sans',
    label: '现代无衬线 · 苹果 / 极简',
    entries: [
      { family: 'MiSans', label: 'MiSans（小米兰亭）' },
      { family: 'PingFang SC', label: '苹方 (PingFang SC)' },
      { family: 'HarmonyOS Sans SC', label: '鸿蒙黑体 (HarmonyOS Sans SC)' },
      { family: 'Noto Sans SC', label: '思源黑体 (Noto Sans SC)' },
      { family: 'Noto Sans SC Medium', label: '思源黑体 中粗 (Noto Sans SC Medium)' },
      { family: 'Noto Sans SC Light', label: '思源黑体 纤细 (Noto Sans SC Light)' },
      { family: 'Source Han Sans SC', label: '思源黑体 (Source Han Sans SC)' },
      { family: 'DengXian Light', label: '等线 细体 (DengXian Light)' },
      { family: 'DengXian', label: '等线 (DengXian)' },
      { family: 'Microsoft YaHei UI', label: '微软雅黑 (Microsoft YaHei UI)' },
      { family: 'Microsoft YaHei UI Light', label: '微软雅黑 细体' },
      { family: 'Segoe UI Variable Display', label: 'Segoe UI Variable' },
    ],
  },
  {
    id: 'humanist-serif',
    label: '人文衬线 · 电影 / 诗意',
    entries: [
      { family: 'Noto Serif SC', label: '思源宋体 (Noto Serif SC)' },
      { family: 'Noto Serif SC SemiBold', label: '思源宋体 半粗' },
      { family: 'Source Han Serif SC', label: '思源宋体 (Source Han Serif SC)' },
      { family: 'STZhongsong', label: '华文中宋 (STZhongsong)' },
      { family: 'FZXiaoBiaoSong-B05S', label: '方正小标宋' },
      { family: 'STSong', label: '华文宋体 (STSong)' },
      { family: 'STFangsong', label: '华文仿宋 (STFangsong)' },
      { family: 'FZFangSong-Z02', label: '方正仿宋' },
      { family: 'FangSong', label: '仿宋 (FangSong)' },
      { family: 'SimSun', label: '宋体 (SimSun)' },
      { family: 'Georgia', label: 'Georgia（经典西文衬线）' },
    ],
  },
  {
    id: 'calligraphy-round',
    label: '书法与圆润 · 楷书 / 古风',
    entries: [
      { family: 'LXGW WenKai', label: '霞鹜文楷 (LXGW WenKai)' },
      { family: '霞鹜文楷', label: '霞鹜文楷' },
      { family: 'STKaiti', label: '华文楷体 (STKaiti)' },
      { family: 'KaiTi', label: '楷体 (KaiTi)' },
      { family: 'STXingkai', label: '华文行楷 (STXingkai)' },
      { family: 'STLiti', label: '华文隶书 (STLiti)' },
      { family: 'STXinwei', label: '华文新魏 (STXinwei)' },
      { family: 'YouYuan', label: '幼圆 (YouYuan)' },
    ],
  },
  {
    id: 'cjk-special',
    label: '日韩与特色 · 日系 PV / 外文',
    entries: [
      { family: 'Yu Gothic UI', label: '游黑体 · 日系 (Yu Gothic UI)' },
      { family: 'Yu Gothic', label: '游黑体 (Yu Gothic)' },
      { family: 'Meiryo UI', label: '明瞭体 · 日系 (Meiryo UI)' },
      { family: 'Malgun Gothic', label: '清黑体 · 韩系 (Malgun Gothic)' },
      { family: 'Inter', label: 'Inter（现代西文）' },
      { family: 'Consolas', label: 'Consolas（等宽代码风）' },
    ],
  },
] as const;

export const IMPORTED_FONTS_GROUP_ID = 'imported-custom';
export const IMPORTED_FONTS_GROUP_LABEL = '我导入的字体';
export const OTHER_FONTS_GROUP_ID = 'other-installed';
export const OTHER_FONTS_GROUP_LABEL = '其他已安装字体 (A–Z)';

const DEFAULT_FALLBACK_FONTS: readonly string[] = [
  'Microsoft YaHei UI',
  'PingFang SC',
  'HarmonyOS Sans SC',
  'MiSans',
  'Segoe UI',
];

/**
 * Regex blacklist excluding system symbol/icon/rare script fonts unsuitable for lyrics.
 */
export const EXCLUDED_SYSTEM_FONT_PATTERN =
  /Wingdings|Webdings|Symbol|Marlett|HoloLens|MDL2|Fluent Icons|Emoji|^MT Extra$|Bookshelf|MS Outlook|MS Reference Specialty|Microsoft Himalaya|Microsoft Yi Baiti|Microsoft PhagsPa|Microsoft New Tai Lue|Microsoft Tai Le|Microsoft Uighur|Sylfaen|Ebrima|Gadugi|Javanese|Leelawadee|Myanmar|Nirmala|Mongolian|Mv Boli/i;

const CURATED_LABEL_BY_LOWER = new Map<string, string>();
for (const group of CURATED_FONT_GROUPS) {
  for (const entry of group.entries) {
    const key = entry.family.trim().toLowerCase();
    if (!CURATED_LABEL_BY_LOWER.has(key)) {
      CURATED_LABEL_BY_LOWER.set(key, entry.label);
    }
  }
}

/**
 * Returns the full friendly label if the font is in the curated catalog,
 * otherwise returns the original family name.
 */
export function getFontFriendlyLabel(family: string): string {
  const key = family.trim().toLowerCase();
  return CURATED_LABEL_BY_LOWER.get(key) ?? family;
}

/**
 * Returns a concise display label suitable for compact badges such as preset font tags
 * (e.g. "Microsoft YaHei UI" -> "微软雅黑", "MiSans" -> "MiSans").
 */
export function getShortFontLabel(family: string): string {
  const full = getFontFriendlyLabel(family);
  if (full === family) {
    return family;
  }
  const stripped = full
    .replace(/\s*\([^)]*\)\s*$/, '')
    .replace(/\s*（[^）]*）\s*$/, '')
    .trim();
  return stripped || full;
}

/**
 * Builds grouped `<optgroup>` data for the lyric primary font selector from installed system fonts.
 * Preserves original casing from `installedFonts` as option values, filters out icon/symbol/script
 * fonts from the fallback A-Z group, and guarantees `currentFont` is always selectable.
 */
export function buildFontCatalog(
  installedFonts: readonly string[],
  currentFont?: string,
  importedFonts: readonly ImportedFontInfo[] = []
): FontCatalogResult {
  const sourceFonts =
    installedFonts.length > 0 ? installedFonts : DEFAULT_FALLBACK_FONTS;

  // Map lowercase key -> original casing from installedFonts
  const installedByLower = new Map<string, string>();
  for (const raw of sourceFonts) {
    const trimmed = raw.trim();
    if (!trimmed) continue;
    const key = trimmed.toLowerCase();
    if (!installedByLower.has(key)) {
      installedByLower.set(key, raw);
    }
  }

  const claimedKeys = new Set<string>();
  const groups: FontCatalogGroup[] = [];

  // 0. User-imported custom fonts (placed at the very top when non-empty)
  if (importedFonts.length > 0) {
    const importedOptions: FontOptionItem[] = [];
    for (const font of importedFonts) {
      const family = font.family?.trim();
      if (!family) continue;
      const key = family.toLowerCase();
      if (claimedKeys.has(key)) continue;

      claimedKeys.add(key);
      importedOptions.push({
        family,
        label: `${family}（已导入）`,
      });
    }

    if (importedOptions.length > 0) {
      groups.push({
        id: IMPORTED_FONTS_GROUP_ID,
        label: IMPORTED_FONTS_GROUP_LABEL,
        options: importedOptions,
      });
    }
  }

  // 1..4 Curated aesthetic groups
  for (const spec of CURATED_FONT_GROUPS) {
    const options: FontOptionItem[] = [];
    for (const entry of spec.entries) {
      const key = entry.family.trim().toLowerCase();
      if (claimedKeys.has(key)) continue;
      const actualFamily = installedByLower.get(key);
      if (!actualFamily) continue;

      claimedKeys.add(key);
      options.push({
        family: actualFamily,
        label: entry.label,
      });
    }

    if (options.length > 0) {
      groups.push({
        id: spec.id,
        label: spec.label,
        options,
      });
    }
  }

  // 5. Other installed fonts (A-Z), excluding blacklisted icon/symbol/script fonts
  const otherOptions: FontOptionItem[] = [];
  for (const [key, actualFamily] of installedByLower.entries()) {
    if (claimedKeys.has(key)) continue;
    if (EXCLUDED_SYSTEM_FONT_PATTERN.test(actualFamily)) continue;
    otherOptions.push({
      family: actualFamily,
      label: actualFamily,
    });
  }

  otherOptions.sort((a, b) =>
    a.family.localeCompare(b.family, 'en', { sensitivity: 'base' })
  );

  if (otherOptions.length > 0) {
    groups.push({
      id: OTHER_FONTS_GROUP_ID,
      label: OTHER_FONTS_GROUP_LABEL,
      options: otherOptions,
    });
  }

  // Safety fallback: ensure currentFont is always represented and selectable
  const rawCurrent = currentFont ?? '';
  const currentKey = rawCurrent.trim().toLowerCase();
  let matchedFamily: string | null = null;

  if (currentKey) {
    for (const group of groups) {
      const found = group.options.find(
        (opt) => opt.family.trim().toLowerCase() === currentKey
      );
      if (found) {
        matchedFamily = found.family;
        break;
      }
    }
  }

  let fallbackOption: FontOptionItem | null = null;
  if (currentKey && !matchedFamily) {
    const friendly = getFontFriendlyLabel(rawCurrent);
    fallbackOption = {
      family: rawCurrent,
      label: friendly === rawCurrent ? `${rawCurrent}（当前使用）` : `${friendly}（当前使用）`,
    };
  }

  return {
    fallbackOption,
    groups,
    selectedValue: matchedFamily ?? rawCurrent,
  };
}
