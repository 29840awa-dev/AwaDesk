import React, { useEffect, useImperativeHandle, useRef } from 'react';
import type { LyricLine as LyricLineData, LyricStyleConfig } from '../../bridge/types';

export interface LyricLineHandle {
  updateKaraoke: (nowMs: number, isEnding?: boolean) => void;
  resetKaraoke: (isPassed: boolean) => void;
}

interface LyricLineProps {
  line: LyricLineData;
  isActive: boolean;
  isEnding: boolean;
  isPreFocused: boolean;
  isPassed: boolean;
  distance: number;
  styleConfig: LyricStyleConfig;
  fontSizePx: number;
  isVertical: boolean;
}

export const LyricLineItem = React.memo(
  React.forwardRef<LyricLineHandle, LyricLineProps>(
    (
      { line, isActive, isEnding, isPreFocused, isPassed, distance, styleConfig, fontSizePx, isVertical },
      ref
    ) => {
      const wordRefs = useRef<(HTMLSpanElement | null)[]>([]);
      const currentYBufRef = useRef<Float32Array>(new Float32Array(0));
      const currentHoldBufRef = useRef<Float32Array>(new Float32Array(0));
      const lastPerfMsRef = useRef<number>(0);
      const wasActiveRef = useRef(isActive);
      const isEndingRef = useRef(isEnding);
      const isVerticalRef = useRef(isVertical);
      isEndingRef.current = isEnding;
      isVerticalRef.current = isVertical;

      // Only enable word-by-word karaoke sweep when backend provides true verbatim timestamps (YRC/KRC/QRC).
      // Plain LRC lines render as a whole line with gentle float so timing never feels off-beat.
      const realWords = line.words && line.words.length > 0 ? line.words : null;
      const useVerbatim = Boolean(styleConfig.karaokeLyricEnabled && realWords);

      // Smoothly settle lifted words back to 0px AFTER `.is-inactive` transition is committed
      useEffect(() => {
        if (!useVerbatim || !realWords) {
          wasActiveRef.current = isActive;
          return;
        }

        if (wasActiveRef.current && !isActive) {
          currentYBufRef.current.fill(0);
          currentHoldBufRef.current.fill(0);
          lastPerfMsRef.current = 0;

          const rafId = requestAnimationFrame(() => {
            for (let i = 0; i < realWords.length; i++) {
              const el = wordRefs.current[i];
              if (!el) continue;
              el.style.transform = '';
            }
          });
          wasActiveRef.current = isActive;
          return () => cancelAnimationFrame(rafId);
        }

        if (!isActive) {
          currentYBufRef.current.fill(0);
          currentHoldBufRef.current.fill(0);
          lastPerfMsRef.current = 0;

          for (let i = 0; i < realWords.length; i++) {
            const el = wordRefs.current[i];
            if (!el) continue;
            el.style.setProperty('--p', isPassed ? '1' : '0');
            el.style.transform = '';
          }
        } else {
          lastPerfMsRef.current = performance.now();
        }

        wasActiveRef.current = isActive;
      }, [isActive, isPassed, useVerbatim, realWords]);

      // Clear stale per-word transforms when switching horizontal <-> vertical
      useEffect(() => {
        if (!useVerbatim || !realWords) return;
        currentYBufRef.current.fill(0);
        currentHoldBufRef.current.fill(0);
        for (let i = 0; i < realWords.length; i++) {
          const el = wordRefs.current[i];
          if (el) el.style.transform = '';
        }
      }, [isVertical, useVerbatim, realWords]);

      useImperativeHandle(
        ref,
        () => ({
          updateKaraoke(nowMs: number, isEndingArg?: boolean) {
            if (!useVerbatim || !realWords) return;
            const count = realWords.length;
            if (count === 0) return;

            let yBuf = currentYBufRef.current;
            if (yBuf.length < count) {
              yBuf = new Float32Array(count);
              currentYBufRef.current = yBuf;
            }
            let holdBuf = currentHoldBufRef.current;
            if (holdBuf.length < count) {
              holdBuf = new Float32Array(count);
              currentHoldBufRef.current = holdBuf;
            }

            const perfNow = performance.now();
            const dtSec =
              lastPerfMsRef.current > 0
                ? Math.min(0.05, Math.max(0.001, (perfNow - lastPerfMsRef.current) / 1000))
                : 0.016;
            lastPerfMsRef.current = perfNow;

            // Exponential damping (~210ms time constant -> ~600ms serene buoyant rise/settle)
            const liftAlpha = 1 - Math.exp(-dtSec / 0.21);
            const holdAlpha = 1 - Math.exp(-dtSec / 0.2);
            const endingNow = isEndingArg ?? isEndingRef.current;

            for (let i = 0; i < count; i++) {
              const el = wordRefs.current[i];
              if (!el) continue;

              const w = realWords[i];
              const dur = Math.max(1, w.durationMs);
              const raw = (nowMs - w.startMs) / dur;
              const p = raw <= 0 ? 0 : raw >= 1 ? 1 : raw;

              // Karaoke sweep progress strictly tracks live singing time
              el.style.setProperty('--p', p.toFixed(4));

              if (styleConfig.currentLyricEnhanced) {
                const isLongNote = w.durationMs >= 600;

                // Subtle restrained buoyance height (no per-word filter to avoid nested compositor flicker):
                // - Unsung (p <= 0) or line ending: smoothly settles to 0px
                // - Singing / sung: gently lifts to -1.6px
                // - Long-held note (>= 600ms): softly buoys up to -2.0px with <= 1.012 micro-scale
                let targetY = 0;
                let targetHold = 0;

                if (!endingNow && p > 0) {
                  targetY = -1.6;
                  if (isLongNote && p < 1) {
                    const holdWave = Math.sin(p * Math.PI);
                    targetY = -1.6 - 0.4 * holdWave;
                    targetHold = holdWave;
                  }
                }

                let curY = yBuf[i] + (targetY - yBuf[i]) * liftAlpha;
                if (Math.abs(targetY - curY) < 0.01) curY = targetY;
                yBuf[i] = curY;

                let curHold = holdBuf[i] + (targetHold - holdBuf[i]) * holdAlpha;
                if (Math.abs(targetHold - curHold) < 0.008) curHold = targetHold;
                holdBuf[i] = curHold;

                const verticalNow = isVerticalRef.current;
                if (curHold > 0.015) {
                  const microScale = 1 + 0.012 * curHold;
                  el.style.transform = verticalNow
                    ? `translate3d(${(-curY).toFixed(2)}px, 0, 0) scale(${microScale.toFixed(4)})`
                    : `translate3d(0, ${curY.toFixed(2)}px, 0) scale(${microScale.toFixed(4)})`;
                } else {
                  el.style.transform =
                    Math.abs(curY) > 0.01
                      ? verticalNow
                        ? `translate3d(${(-curY).toFixed(2)}px, 0, 0)`
                        : `translate3d(0, ${curY.toFixed(2)}px, 0)`
                      : '';
                }
              } else {
                if (el.style.transform) el.style.transform = '';
              }
            }
          },
          resetKaraoke(passed: boolean) {
            if (!useVerbatim || !realWords) return;
            const targetP = passed ? '1' : '0';
            for (let i = 0; i < realWords.length; i++) {
              const el = wordRefs.current[i];
              if (!el) continue;
              el.style.setProperty('--p', targetP);
            }
          },
        }),
        [useVerbatim, realWords, styleConfig.currentLyricEnhanced, isVertical]
      );

      const isFullActive = isActive && !isEnding;
      const scale = styleConfig.scaleEffectEnabled
        ? isVertical
          ? isFullActive
            ? 1.18
            : isPreFocused
              ? 1.0
              : 0.86
          : isFullActive
            ? 1.14
            : isPreFocused
              ? 1.04
              : 0.94
        : 1.0;
      const wholeLineFloat =
        !useVerbatim && isFullActive && styleConfig.currentLyricEnhanced ? -1.4 : 0;
      const lineTransform =
        wholeLineFloat !== 0
          ? isVertical
            ? `translate3d(${(-wholeLineFloat).toFixed(2)}px, 0, 0) scale(${scale})`
            : `translate3d(0, ${wholeLineFloat}px, 0) scale(${scale})`
          : `scale(${scale})`;

      const baseOpacity = isActive
        ? isEnding
          ? 0.26
          : 1
        : isPreFocused
          ? useVerbatim
            ? 1
            : 0.56
          : isPassed
            ? Math.max(0.03, 0.24 * Math.pow(0.6, Math.max(0, distance - 1)))
            : useVerbatim
              ? Math.max(0.24, 0.94 * Math.pow(0.82, Math.max(0, distance - 1)))
              : Math.max(0.12, 0.42 * Math.pow(0.82, Math.max(0, distance - 1)));
      const opacity = isVertical && !isActive ? baseOpacity * 0.72 : baseOpacity;
      const blurPx = styleConfig.blurEffectEnabled
        ? isActive
          ? isEnding
            ? 1.6
            : 0
          : isPreFocused
            ? 0
            : isPassed
              ? Math.min(4.8, 1.25 + distance * 1.05)
              : Math.min(4.2, Math.pow(distance, 1.15) * 0.95)
        : 0;

      const isNear = distance <= 5;
      const isFarOffscreen = distance > 7;

      const filterValue = isFarOffscreen
        ? 'none'
        : blurPx > 0.05
          ? `blur(${blurPx.toFixed(2)}px) drop-shadow(0 var(--lyric-shadow-y) var(--lyric-shadow-blur) var(--lyric-shadow))`
          : `drop-shadow(0 var(--lyric-shadow-y) var(--lyric-shadow-blur) var(--lyric-shadow))`;

      const transformOrigin = isVertical
        ? 'center center'
        : styleConfig.textAlign === 'left'
          ? 'left center'
          : styleConfig.textAlign === 'right'
            ? 'right center'
            : 'center center';

      const subFontSizePx = Math.max(11, Math.round(fontSizePx * styleConfig.subLineFontSize));
      const romaFontSizePx = isVertical
        ? Math.max(10, Math.round(subFontSizePx * 0.78))
        : subFontSizePx;
      const effectiveSubMode =
        styleConfig.subLineMode ?? (styleConfig.showTranslation ? 'translation' : 'off');
      const romaText = line.romanization?.trim() || null;
      const transText = line.translation?.trim() || null;

      const showRoma =
        (effectiveSubMode === 'romanization' || effectiveSubMode === 'both') && Boolean(romaText);
      const showTrans =
        (effectiveSubMode === 'translation' && Boolean(transText)) ||
        (effectiveSubMode === 'both' && Boolean(transText)) ||
        (effectiveSubMode === 'romanization' && !romaText && Boolean(transText));

      const hideInactiveRoma = Boolean(styleConfig.romaOnlyActiveLine) && !isActive;

      const activeSubOpacity = Math.min(1, Math.max(0.35, styleConfig.subLineOpacity + 0.2));
      const inactiveSubOpacity = Math.min(0.95, Math.max(0.28, styleConfig.subLineOpacity * 0.85));
      const subOpacity = isFullActive ? activeSubOpacity : inactiveSubOpacity;
      const romaOpacity = hideInactiveRoma
        ? 0
        : isVertical && !isFullActive
          ? Math.max(0.2, subOpacity * 0.76)
          : subOpacity;

      return (
        <div
          className={`lyric-line ${isVertical ? 'is-vertical' : ''} ${isActive ? 'is-active' : 'is-inactive'} ${isPassed ? 'is-passed' : ''} ${isNear ? 'is-near' : ''}`}
          style={{
            opacity,
            transform: lineTransform,
            transformOrigin,
            filter: filterValue,
            visibility: isFarOffscreen ? 'hidden' : undefined,
            textAlign: styleConfig.textAlign,
            fontSize: `${fontSizePx}px`,
            fontWeight: styleConfig.boldEnabled ? 700 : 600,
          }}
        >
          <div className="lyric-main-text">
            {useVerbatim && realWords ? (
              realWords.map((w, idx) => (
                <span
                  key={`${w.startMs}-${idx}`}
                  ref={(el) => {
                    wordRefs.current[idx] = el;
                  }}
                  className="karaoke-word"
                  style={{ '--p': isPassed ? '1' : '0' } as React.CSSProperties}
                >
                  {w.text}
                </span>
              ))
            ) : (
              <span className={isActive ? 'lyric-solid-active' : 'lyric-solid-dim'}>
                {line.text}
              </span>
            )}
          </div>

          {showRoma && (
            <div
              className={`lyric-roma-text ${hideInactiveRoma ? 'is-roma-collapsed' : ''}`}
              aria-hidden={hideInactiveRoma || undefined}
              style={{
                fontSize: `${romaFontSizePx}px`,
                opacity: romaOpacity,
              }}
            >
              {romaText}
            </div>
          )}

          {showTrans && (
            <div
              className="lyric-sub-text"
              style={{
                fontSize: `${subFontSizePx}px`,
                opacity: subOpacity,
              }}
            >
              {transText}
            </div>
          )}
        </div>
      );
    }
  )
);

LyricLineItem.displayName = 'LyricLineItem';
