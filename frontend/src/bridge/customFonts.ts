import type { ImportedFontInfo } from './types';

const STYLE_ELEMENT_ID = 'awadesk-custom-fonts';

const ALLOWED_FORMATS = new Set(['truetype', 'opentype', 'woff2', 'woff']);

let lastCssSignature = '';

function escapeCssString(value: string): string {
  return value
    .replace(/\\/g, '\\\\')
    .replace(/"/g, '\\"')
    .replace(/[\r\n\f]/g, ' ');
}

function buildFontFaceCss(fonts: readonly ImportedFontInfo[]): string {
  if (!fonts.length) return '';

  const rules: string[] = [];
  for (const font of fonts) {
    const family = font.family?.trim();
    const url = font.url?.trim();
    if (!family || !url) continue;

    const escapedFamily = escapeCssString(family);
    const escapedUrl = escapeCssString(url);
    const normalizedFormat = (font.format ?? '').trim().toLowerCase();
    const formatClause = ALLOWED_FORMATS.has(normalizedFormat)
      ? ` format("${normalizedFormat}")`
      : '';

    rules.push(
      `@font-face {\n` +
        `  font-family: "${escapedFamily}";\n` +
        `  src: url("${escapedUrl}")${formatClause};\n` +
        `  font-display: swap;\n` +
        `}`
    );
  }

  return rules.join('\n\n');
}

/**
 * Synchronizes user-imported custom fonts into a dedicated `<style id="awadesk-custom-fonts">`
 * element in `document.head` so every WebView2 window immediately renders imported fonts.
 */
export function syncCustomFontFaces(fonts: readonly ImportedFontInfo[]): void {
  if (typeof document === 'undefined' || !document.head) return;

  const list = Array.isArray(fonts) ? fonts : [];
  const css = buildFontFaceCss(list);
  if (css === lastCssSignature && document.getElementById(STYLE_ELEMENT_ID)) {
    return;
  }
  lastCssSignature = css;

  let styleEl = document.getElementById(STYLE_ELEMENT_ID) as HTMLStyleElement | null;
  if (!styleEl) {
    styleEl = document.createElement('style');
    styleEl.id = STYLE_ELEMENT_ID;
    document.head.appendChild(styleEl);
  }

  styleEl.textContent = css;

  // Proactively warm up imported font faces in the browser FontFaceSet for instant rendering
  if (typeof document.fonts?.load === 'function') {
    for (const font of list) {
      const family = font.family?.trim();
      if (!family) continue;
      const escapedFamily = escapeCssString(family);
      document.fonts.load(`16px "${escapedFamily}"`).catch(() => {
        // Ignore transient font load failures
      });
    }
  }
}
