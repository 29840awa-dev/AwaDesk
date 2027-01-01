export interface BentoPalette {
  surface: string;
  accent: string;
  text: string;
  subtext: string;
  track: string;
  glow: string;
}

/** Warm charcoal-matte default palette when Kuwo is idle or track has no cover */
export const DEFAULT_BENTO_PALETTE: BentoPalette = {
  surface: 'rgba(46, 44, 42, 0.92)',
  accent: '#d49b54',
  text: '#e4ddd3',
  subtext: 'rgba(228, 221, 211, 0.74)',
  track: 'rgba(228, 221, 211, 0.18)',
  glow: 'rgba(212, 155, 84, 0.22)',
};

function rgbToHsl(r: number, g: number, b: number): [number, number, number] {
  const rn = r / 255;
  const gn = g / 255;
  const bn = b / 255;
  const max = Math.max(rn, gn, bn);
  const min = Math.min(rn, gn, bn);
  const l = (max + min) / 2;
  if (max === min) return [0, 0, l];
  const d = max - min;
  const s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
  let h = 0;
  if (max === rn) h = ((gn - bn) / d + (gn < bn ? 6 : 0)) / 6;
  else if (max === gn) h = ((bn - rn) / d + 2) / 6;
  else h = ((rn - gn) / d + 4) / 6;
  return [h * 360, s, l];
}

function hslToRgb(hDeg: number, s: number, l: number): [number, number, number] {
  const h = (((hDeg % 360) + 360) % 360) / 360;
  if (s === 0) {
    const v = Math.round(l * 255);
    return [v, v, v];
  }
  const q = l < 0.5 ? l * (1 + s) : l + s - l * s;
  const p = 2 * l - q;
  const hue2rgb = (t: number) => {
    let tt = t;
    if (tt < 0) tt += 1;
    if (tt > 1) tt -= 1;
    if (tt < 1 / 6) return p + (q - p) * 6 * tt;
    if (tt < 1 / 2) return q;
    if (tt < 2 / 3) return p + (q - p) * (2 / 3 - tt) * 6;
    return p;
  };
  return [
    Math.round(hue2rgb(h + 1 / 3) * 255),
    Math.round(hue2rgb(h) * 255),
    Math.round(hue2rgb(h - 1 / 3) * 255),
  ];
}

function clamp(v: number, min: number, max: number): number {
  return Math.max(min, Math.min(max, v));
}

function toHex(r: number, g: number, b: number): string {
  const f = (n: number) => clamp(Math.round(n), 0, 255).toString(16).padStart(2, '0');
  return `#${f(r)}${f(g)}${f(b)}`;
}

/**
 * Retro-matte duotone palette extractor matching NowPlaying Profile A:
 * - --np-surface: mid-dark low-saturation matte tone (L ~0.235, S ~0.18-0.30, alpha 0.94)
 * - --np-accent:  warm/rich vintage highlight (L ~0.58-0.62, S ~0.52-0.70)
 * - --np-text:    soft same-hue off-white (L ~0.86, S ~0.16-0.24)
 * - --np-subtext: 74% alpha of --np-text
 */
export function extractBentoPalette(coverUrl: string): Promise<BentoPalette> {
  if (!coverUrl) {
    return Promise.resolve(DEFAULT_BENTO_PALETTE);
  }

  return new Promise((resolve) => {
    const img = new Image();
    img.crossOrigin = 'anonymous';

    const finishDefault = () => resolve(DEFAULT_BENTO_PALETTE);
    img.onerror = finishDefault;

    img.onload = () => {
      try {
        const size = 32;
        const canvas = document.createElement('canvas');
        canvas.width = size;
        canvas.height = size;
        const ctx = canvas.getContext('2d', { willReadFrequently: true });
        if (!ctx) {
          finishDefault();
          return;
        }

        ctx.drawImage(img, 0, 0, size, size);
        const { data } = ctx.getImageData(0, 0, size, size);

        // 24 hue buckets (15 deg each) for accurate dominant & accent hue separation
        const buckets = Array.from({ length: 24 }, () => ({
          weight: 0,
          r: 0,
          g: 0,
          b: 0,
          accentWeight: 0,
          ar: 0,
          ag: 0,
          ab: 0,
        }));

        let totalR = 0;
        let totalG = 0;
        let totalB = 0;
        let totalCount = 0;

        for (let i = 0; i < data.length; i += 4) {
          if (data[i + 3] < 180) continue;
          const r = data[i];
          const g = data[i + 1];
          const b = data[i + 2];

          totalR += r;
          totalG += g;
          totalB += b;
          totalCount++;

          const [h, s, l] = rgbToHsl(r, g, b);
          if (l < 0.08 || l > 0.94) continue;

          const idx = Math.floor(h / 15) % 24;
          const lumBell = 1 - Math.abs(l - 0.5) * 1.25;
          const primaryW = (0.3 + s * 1.65) * Math.max(0.18, lumBell);

          const bkt = buckets[idx];
          bkt.weight += primaryW;
          bkt.r += r * primaryW;
          bkt.g += g * primaryW;
          bkt.b += b * primaryW;

          if (s > 0.22 && l > 0.18 && l < 0.84) {
            const accW = s * s * (1 - Math.abs(l - 0.52) * 1.15);
            if (accW > 0) {
              bkt.accentWeight += accW;
              bkt.ar += r * accW;
              bkt.ag += g * accW;
              bkt.ab += b * accW;
            }
          }
        }

        if (totalCount === 0) {
          finishDefault();
          return;
        }

        let primaryBucket = buckets[0];
        let accentBucket = buckets[0];
        for (const bkt of buckets) {
          if (bkt.weight > primaryBucket.weight) primaryBucket = bkt;
          if (bkt.accentWeight > accentBucket.accentWeight) accentBucket = bkt;
        }

        let baseH = 34;
        let baseS = 0.20;
        if (primaryBucket.weight > 1.2) {
          const [ph, ps] = rgbToHsl(
            primaryBucket.r / primaryBucket.weight,
            primaryBucket.g / primaryBucket.weight,
            primaryBucket.b / primaryBucket.weight
          );
          baseH = ph;
          baseS = ps;
        } else {
          const [ah, as] = rgbToHsl(totalR / totalCount, totalG / totalCount, totalB / totalCount);
          baseH = ah;
          baseS = as;
        }

        let accH = baseH;
        let accS = baseS;
        if (accentBucket.accentWeight > 0.45) {
          const [h2, s2] = rgbToHsl(
            accentBucket.ar / accentBucket.accentWeight,
            accentBucket.ag / accentBucket.accentWeight,
            accentBucket.ab / accentBucket.accentWeight
          );
          accH = h2;
          accS = s2;
        }

        const isMonochrome = baseS < 0.09 && accS < 0.14;

        // 1. Matte mid-dark surface (never pure black): L 0.22~0.26, S 0.18~0.32
        const surfS = isMonochrome ? 0.06 : clamp(baseS * 0.56, 0.18, 0.30);
        const surfL = isMonochrome ? 0.22 : 0.238;
        const [sr, sg, sb] = hslToRgb(baseH, surfS, surfL);

        // 2. Vintage matte accent for waveform & full-width progress bar: L 0.56~0.64, S 0.52~0.72
        const finalAccS = isMonochrome ? 0.16 : clamp(Math.max(accS * 0.85, 0.54), 0.52, 0.70);
        const finalAccL = isMonochrome ? 0.64 : 0.585;
        const [ar, ag, ab] = hslToRgb(accH, finalAccS, finalAccL);

        // 3. Harmonious off-white / cream text tinted with album hue: L 0.84~0.88, S 0.16~0.26
        const textS = isMonochrome ? 0.04 : clamp(baseS * 0.42, 0.16, 0.24);
        const textL = 0.865;
        const [tr, tg, tb] = hslToRgb(baseH, textS, textL);

        resolve({
          surface: `rgba(${sr}, ${sg}, ${sb}, 0.94)`,
          accent: toHex(ar, ag, ab),
          text: toHex(tr, tg, tb),
          subtext: `rgba(${tr}, ${tg}, ${tb}, 0.74)`,
          track: `rgba(${tr}, ${tg}, ${tb}, 0.18)`,
          glow: `rgba(${ar}, ${ag}, ${ab}, 0.26)`,
        });
      } catch {
        finishDefault();
      }
    };

    img.src = coverUrl;
  });
}
