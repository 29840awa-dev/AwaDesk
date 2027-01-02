import React, { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { syncCustomFontFaces } from '../../bridge/customFonts';
import { ipcClient } from '../../bridge/ipc';
import type {
  AppConfig,
  LuminancePayload,
  LyricDocument,
  LyricStyleConfig,
  PlaybackClockPayload,
  TrackInfo,
} from '../../bridge/types';
import { InterludeDots, type InterludeDotsHandle } from './InterludeDots';
import { LyricLineItem, type LyricLineHandle } from './LyricLine';
import { useSpringScroll } from './useSpringScroll';

const DEFAULT_LYRIC_STYLE: LyricStyleConfig = {
  layoutMode: 'horizontal',
  primaryFont: 'Microsoft YaHei UI',
  fallbackFont: 'Segoe UI',
  fontSize: 'extraSmall',
  textAlign: 'center',
  boldEnabled: false,
  blurEffectEnabled: true,
  springAnimationEnabled: true,
  karaokeLyricEnabled: true,
  scaleEffectEnabled: true,
  currentLyricEnhanced: true,
  showTranslation: true,
  subLineMode: 'translation',
  romaOnlyActiveLine: false,
  showTitleWhenNoLyric: true,
  hideOnPause: false,
  topFadeRange: 16,
  bottomFadeRange: 16,
  lyricBaseOpacity: 0.5,
  subLineFontSize: 0.72,
  subLineOpacity: 0.86,
  colorMode: 'auto',
  customColor: 'rgba(255, 255, 255, 1)',
  customShadowColor: 'rgba(0, 0, 0, 0.78)',
  noLyricText: '纯音乐，请欣赏',
  globalOffsetMs: 0,
};

function resolveFontSizePx(size: LyricStyleConfig['fontSize']): number {
  switch (size) {
    case 'extraSmall':
      return 24;
    case 'small':
      return 28;
    case 'medium':
      return 33;
    case 'large':
      return 39;
    default:
      return 24;
  }
}

export const LyricWidget: React.FC = () => {
  const [config, setConfig] = useState<AppConfig | null>(null);
  const [track, setTrack] = useState<TrackInfo>({
    hasSong: false,
    title: '',
    author: '',
    album: '',
    coverUrl: '',
    durationMs: 0,
    source: 'kuwo',
  });
  const [lyricDoc, setLyricDoc] = useState<LyricDocument>({
    hasLyrics: false,
    isVerbatim: false,
    source: 'none',
    lines: [],
    noLyricText: '纯音乐，请欣赏',
  });
  const [luminance, setLuminance] = useState<LuminancePayload>({
    theme: 'light-text',
    luminance: 30,
    mode: 'auto',
  });
  const [isPaused, setIsPaused] = useState(true);
  const [activeIndex, setActiveIndex] = useState(-1);
  const [scrollFocusIndex, setScrollFocusIndex] = useState(-1);
  const [isActiveEnding, setIsActiveEnding] = useState(false);
  const [interludeAfterIndex, setInterludeAfterIndex] = useState<number | null>(null);
  const [targetScroll, setTargetScroll] = useState(0);
  const [docVersion, setDocVersion] = useState(0);

  const containerRef = useRef<HTMLDivElement | null>(null);
  const trackRef = useRef<HTMLDivElement | null>(null);
  const lineWrapperRefs = useRef<(HTMLDivElement | null)[]>([]);
  const lineHandles = useRef<(LyricLineHandle | null)[]>([]);
  const interludeRefs = useRef<Record<number, InterludeDotsHandle | null>>({});
  const interludeWrapRefs = useRef<Record<number, HTMLDivElement | null>>({});

  // High-frequency interpolated clock anchor (no React re-render per frame)
  const clockRef = useRef({
    positionMs: 0,
    isPaused: true,
    anchorPerfMs: performance.now(),
    offsetMs: 0,
  });

  const pausedSincePerfRef = useRef<number | null>(null);
  const ensureRafRef = useRef<(() => void) | null>(null);

  const activeIndexRef = useRef(-1);
  const scrollFocusIndexRef = useRef(-1);
  const isActiveEndingRef = useRef(false);
  const interludeStateRef = useRef<{
    afterIndex: number | null;
    startMs: number;
    endMs: number;
  }>({ afterIndex: null, startMs: 0, endMs: 0 });

  useEffect(() => {
    const unsubConfig = ipcClient.subscribe('config:full', (cfg) => setConfig(cfg));
    const unsubTrack = ipcClient.subscribe('music:track', (t) => setTrack(t));
    const unsubLyrics = ipcClient.subscribe('music:lyrics', (doc) => {
      lineWrapperRefs.current.length = doc.lines.length;
      lineHandles.current.length = doc.lines.length;
      interludeRefs.current = {};
      interludeWrapRefs.current = {};
      setLyricDoc(doc);
      setDocVersion((v) => v + 1);
      activeIndexRef.current = -1;
      setActiveIndex(-1);
      scrollFocusIndexRef.current = -1;
      setScrollFocusIndex(-1);
      isActiveEndingRef.current = false;
      setIsActiveEnding(false);
      interludeStateRef.current = { afterIndex: null, startMs: 0, endMs: 0 };
      setInterludeAfterIndex(null);
      pausedSincePerfRef.current = null;
      ensureRafRef.current?.();
    });
    const unsubLum = ipcClient.subscribe('sensor:luminance', (l) => setLuminance(l));
    const unsubCustomFonts = ipcClient.subscribe('fonts:custom', (payload) => {
      syncCustomFontFaces(payload?.fonts ?? []);
    });
    const unsubPlayback = ipcClient.subscribe('music:playback', (pb: PlaybackClockPayload) => {
      const nowPerf = performance.now();
      const prev = clockRef.current;
      const predictedPosMs = prev.isPaused
        ? prev.positionMs
        : prev.positionMs + Math.max(0, nowPerf - prev.anchorPerfMs);

      const pausedChanged = pb.isPaused !== prev.isPaused;
      const offsetChanged = pb.offsetMs !== prev.offsetMs;
      const resetToZero = pb.positionMs === 0 && predictedPosMs > 0;
      const driftMs = pb.positionMs - predictedPosMs;

      let nextPositionMs: number;
      if (pausedChanged || offsetChanged || resetToZero || pb.isPaused || Math.abs(driftMs) > 60) {
        nextPositionMs = pb.positionMs;
      } else {
        // Small IPC jitter (<= 60ms) while playing: gently nudge 20% and forbid backward step
        const nudged = predictedPosMs + driftMs * 0.2;
        nextPositionMs = Math.max(predictedPosMs, nudged);
      }

      const positionChanged = Math.abs(pb.positionMs - prev.positionMs) > 1;

      clockRef.current = {
        positionMs: nextPositionMs,
        isPaused: pb.isPaused,
        anchorPerfMs: nowPerf,
        offsetMs: pb.offsetMs,
      };

      if (pausedChanged) {
        setIsPaused(pb.isPaused);
      }

      if (!pb.isPaused || pausedChanged || offsetChanged || resetToZero || positionChanged) {
        pausedSincePerfRef.current = null;
        ensureRafRef.current?.();
      }
    });

    return () => {
      unsubConfig();
      unsubTrack();
      unsubLyrics();
      unsubLum();
      unsubCustomFonts();
      unsubPlayback();
    };
  }, []);

  const styleCfg = config?.lyric ?? DEFAULT_LYRIC_STYLE;
  const isVertical = styleCfg.layoutMode === 'vertical';
  const widgetCfg = config?.widgets?.lyric;
  const isUnlocked = widgetCfg ? !widgetCfg.locked : false;
  const fontSizePx = resolveFontSizePx(styleCfg.fontSize);

  const lines = lyricDoc.lines;

  // Precompute fixed interlude slots for the entire track (zero DOM mount/unmount layout jitter)
  const interludeSlots = useMemo(() => {
    const slots = new Set<number>();
    if (lines.length === 0) return slots;
    if (lines[0].startMs >= 6000) {
      slots.add(-1);
    }
    for (let i = 0; i < lines.length - 1; i++) {
      if (lines[i + 1].startMs - lines[i].endMs >= 8000) {
        slots.add(i);
      }
    }
    return slots;
  }, [lines]);

  // 60/120 FPS animation loop: interpolates playback clock, updates active line & karaoke sweep & interlude dots
  // Automatically parks itself 800ms after pause once word settle animations complete, waking on resume/seek/offset.
  useEffect(() => {
    if (!lyricDoc.hasLyrics || lines.length === 0) {
      ensureRafRef.current = null;
      return;
    }

    let rafId = 0;
    let running = false;

    const tick = () => {
      const clk = clockRef.current;
      const perfNow = performance.now();
      const elapsed = clk.isPaused ? 0 : perfNow - clk.anchorPerfMs;
      const nowMs = Math.max(0, clk.positionMs + elapsed + clk.offsetMs);

      // Binary search for latest line whose startMs <= nowMs
      let idx = -1;
      let lo = 0;
      let hi = lines.length - 1;
      while (lo <= hi) {
        const mid = (lo + hi) >> 1;
        if (lines[mid].startMs <= nowMs) {
          idx = mid;
          lo = mid + 1;
        } else {
          hi = mid - 1;
        }
      }

      if (idx !== activeIndexRef.current) {
        const prevIdx = activeIndexRef.current;
        if (prevIdx >= 0) {
          lineHandles.current[prevIdx]?.resetKaraoke(prevIdx < idx);
        }
        activeIndexRef.current = idx;
        setActiveIndex(idx);
        if (isActiveEndingRef.current) {
          isActiveEndingRef.current = false;
          setIsActiveEnding(false);
        }
      }

      // Detect long interlude gap: >= 6s intro before first line, or >= 8s interlude between lines
      let desiredInterlude: number | null = null;
      let interStart = 0;
      let interEnd = 0;

      if (idx === -1) {
        const firstStart = lines[0].startMs;
        if (firstStart >= 6000 && nowMs < firstStart - 550) {
          desiredInterlude = -1;
          interStart = 0;
          interEnd = firstStart - 550;
        }
      } else if (idx + 1 < lines.length) {
        const curLine = lines[idx];
        const nextLine = lines[idx + 1];
        const gap = nextLine.startMs - curLine.endMs;
        if (gap >= 8000 && nowMs >= curLine.endMs + 250 && nowMs < nextLine.startMs - 550) {
          desiredInterlude = idx;
          interStart = curLine.endMs + 250;
          interEnd = nextLine.startMs - 550;
        }
      }

      if (desiredInterlude !== interludeStateRef.current.afterIndex) {
        interludeStateRef.current = {
          afterIndex: desiredInterlude,
          startMs: interStart,
          endMs: interEnd,
        };
        setInterludeAfterIndex(desiredInterlude);
      }

      if (desiredInterlude !== null) {
        const span = Math.max(1, interEnd - interStart);
        const progress = (nowMs - interStart) / span;
        interludeRefs.current[desiredInterlude]?.setProgress(progress, clk.isPaused);
      }

      // Compute anticipatory scrollFocusIndex & line-ending state:
      // - Normal gap (< 8000ms): the instant current line finishes (or 100ms early on tight consecutive lines),
      //   immediately advance scrollFocusIndex to idx + 1 so finished line lifts away while next line glides into center.
      // - Long interlude (>= 8000ms): hold dots centered during interlude, then advance to idx + 1 once dots close 550ms early.
      let desiredEnding = false;
      let desiredScrollFocus = idx;

      if (idx >= 0) {
        const curLine = lines[idx];
        const hasNext = idx + 1 < lines.length;
        const nextLine = hasNext ? lines[idx + 1] : null;
        const gap = nextLine ? nextLine.startMs - curLine.endMs : Number.POSITIVE_INFINITY;
        const validSpan = curLine.endMs > curLine.startMs;

        if (!hasNext) {
          desiredScrollFocus = idx;
          desiredEnding = validSpan && nowMs >= curLine.endMs + 60;
        } else if (gap >= 8000) {
          // Long interlude: fade finished line out, center breathing dots, then pre-lift next line when dots close
          desiredEnding = validSpan && nowMs >= curLine.endMs;
          if (nowMs >= nextLine!.startMs - 550) {
            desiredScrollFocus = idx + 1;
          } else {
            desiredScrollFocus = idx;
          }
        } else {
          // Standard gap (< 8000ms): lift immediately upon line end (or up to 100ms early if tight consecutive lines)
          const liftThresholdMs =
            gap < 250 ? Math.max(curLine.startMs + 200, curLine.endMs - 100) : curLine.endMs;
          if (validSpan && nowMs >= liftThresholdMs) {
            desiredScrollFocus = idx + 1;
          } else {
            desiredScrollFocus = idx;
          }
          // Only fade finished line early when gap >= 350ms so tight consecutive lines don't double-flicker
          desiredEnding = gap >= 350 && validSpan && nowMs >= curLine.endMs && nowMs < nextLine!.startMs;
        }
      }

      if (desiredEnding !== isActiveEndingRef.current) {
        isActiveEndingRef.current = desiredEnding;
        setIsActiveEnding(desiredEnding);
      }

      if (desiredScrollFocus !== scrollFocusIndexRef.current) {
        scrollFocusIndexRef.current = desiredScrollFocus;
        setScrollFocusIndex(desiredScrollFocus);
      }

      // Update verbatim karaoke fill on active line
      if (idx >= 0) {
        lineHandles.current[idx]?.updateKaraoke(nowMs, desiredEnding);
      }

      if (clk.isPaused) {
        if (pausedSincePerfRef.current === null) {
          pausedSincePerfRef.current = perfNow;
        }
        if (perfNow - pausedSincePerfRef.current >= 800) {
          running = false;
          rafId = 0;
          return;
        }
      } else {
        pausedSincePerfRef.current = null;
      }

      rafId = requestAnimationFrame(tick);
    };

    const startLoop = () => {
      if (running) return;
      running = true;
      rafId = requestAnimationFrame(tick);
    };

    ensureRafRef.current = startLoop;
    pausedSincePerfRef.current = null;
    startLoop();

    return () => {
      ensureRafRef.current = null;
      running = false;
      if (rafId) cancelAnimationFrame(rafId);
    };
  }, [lyricDoc.hasLyrics, lines]);

  // Compute target position (Y for horizontal, X for vertical) to center focused line or active interlude dots
  const recomputeTargetScroll = useCallback(() => {
    const container = containerRef.current;
    if (!container || lines.length === 0) {
      setTargetScroll(0);
      return;
    }

    if (isVertical) {
      const viewportW = container.clientWidth;
      const anchorX = viewportW * 0.54;

      if (
        interludeAfterIndex !== null &&
        interludeAfterIndex >= 0 &&
        interludeAfterIndex === activeIndex
      ) {
        const dotsEl = interludeWrapRefs.current[interludeAfterIndex];
        if (dotsEl) {
          const dotsCenterX = dotsEl.offsetLeft + dotsEl.offsetWidth / 2;
          setTargetScroll(anchorX - dotsCenterX);
          return;
        }
      }

      const focusIndex = scrollFocusIndex >= 0 ? Math.min(lines.length - 1, scrollFocusIndex) : 0;
      const lineEl = lineWrapperRefs.current[focusIndex];
      if (!lineEl) {
        setTargetScroll(0);
        return;
      }

      const centerX = lineEl.offsetLeft + lineEl.offsetWidth / 2;
      setTargetScroll(anchorX - centerX);
      return;
    }

    const viewportH = container.clientHeight;
    const anchorY = viewportH * 0.38;

    // During a long interlude after the current line, align the breathing dots cleanly to anchorY
    if (
      interludeAfterIndex !== null &&
      interludeAfterIndex >= 0 &&
      interludeAfterIndex === activeIndex
    ) {
      const dotsEl = interludeWrapRefs.current[interludeAfterIndex];
      if (dotsEl) {
        const dotsCenter = dotsEl.offsetTop + dotsEl.offsetHeight / 2;
        setTargetScroll(anchorY - dotsCenter);
        return;
      }
    }

    const focusIndex = scrollFocusIndex >= 0 ? Math.min(lines.length - 1, scrollFocusIndex) : 0;
    const lineEl = lineWrapperRefs.current[focusIndex];
    if (!lineEl) {
      setTargetScroll(anchorY);
      return;
    }

    const lineCenter = lineEl.offsetTop + lineEl.offsetHeight / 2;
    setTargetScroll(anchorY - lineCenter);
  }, [isVertical, activeIndex, scrollFocusIndex, interludeAfterIndex, lines.length]);

  useLayoutEffect(() => {
    recomputeTargetScroll();
  }, [
    recomputeTargetScroll,
    isVertical,
    interludeAfterIndex,
    fontSizePx,
    styleCfg.showTranslation,
    styleCfg.subLineMode,
    styleCfg.subLineFontSize,
    styleCfg.boldEnabled,
    styleCfg.primaryFont,
  ]);

  useEffect(() => {
    const container = containerRef.current;
    if (!container) return;
    const ro = new ResizeObserver(() => recomputeTargetScroll());
    ro.observe(container);
    return () => ro.disconnect();
  }, [recomputeTargetScroll]);

  useSpringScroll(
    lineWrapperRefs,
    interludeWrapRefs,
    targetScroll,
    scrollFocusIndex,
    interludeAfterIndex,
    lines.length,
    docVersion,
    {
      enabled: styleCfg.springAnimationEnabled,
      axis: isVertical ? 'x' : 'y',
      stiffness: 66,
      damping: 13.0,
      mass: 1.0,
      staggerMs: 65,
      maxStaggerMs: 420,
      visibleRadius: 10,
    }
  );

  const themeClass = useMemo(() => {
    if (styleCfg.colorMode === 'white') return 'theme-light-text';
    if (styleCfg.colorMode === 'dark') return 'theme-dark-text';
    if (styleCfg.colorMode === 'custom') return 'theme-custom';
    return luminance.theme === 'dark-text' ? 'theme-dark-text' : 'theme-light-text';
  }, [styleCfg.colorMode, luminance.theme]);

  const rootStyle = useMemo<React.CSSProperties>(() => {
    const customVars: Record<string, string> = {
      fontFamily: `"${styleCfg.primaryFont}", "${styleCfg.fallbackFont}", "PingFang SC", "Microsoft YaHei UI", sans-serif`,
    };
    if (styleCfg.colorMode === 'custom') {
      customVars['--lyric-active'] = styleCfg.customColor;
      customVars['--lyric-dim'] = `color-mix(in srgb, ${styleCfg.customColor} 42%, transparent)`;
      customVars['--lyric-sub'] = `color-mix(in srgb, ${styleCfg.customColor} 94%, transparent)`;
      customVars['--lyric-shadow'] = styleCfg.customShadowColor;
    }
    return customVars as React.CSSProperties;
  }, [styleCfg.primaryFont, styleCfg.fallbackFont, styleCfg.colorMode, styleCfg.customColor, styleCfg.customShadowColor]);

  const maskStyle = useMemo<React.CSSProperties>(() => {
    if (isVertical) {
      const leftPct = Math.max(12, Math.min(36, styleCfg.bottomFadeRange));
      const rightPct = Math.max(12, Math.min(42, styleCfg.topFadeRange + 6));
      const grad = `linear-gradient(to right, transparent 0%, rgba(0, 0, 0, 0.22) 10%, black ${leftPct}%, black ${100 - rightPct}%, transparent 100%)`;
      return {
        WebkitMaskImage: grad,
        maskImage: grad,
        paddingTop: '0px',
        paddingBottom: '0px',
        paddingLeft: '0px',
        paddingRight: '0px',
      };
    }

    const topPct = Math.max(30, Math.min(48, styleCfg.topFadeRange + 14));
    const bottomPct = Math.max(0, Math.min(35, styleCfg.bottomFadeRange));
    const grad = `linear-gradient(to bottom, transparent 0%, rgba(0, 0, 0, 0.22) 12%, black ${topPct}%, black ${100 - bottomPct}%, transparent 100%)`;
    return {
      WebkitMaskImage: grad,
      maskImage: grad,
      paddingLeft: '46px',
      paddingRight: '46px',
    };
  }, [isVertical, styleCfg.topFadeRange, styleCfg.bottomFadeRange]);

  const handleDragMouseDown = (e: React.MouseEvent) => {
    if (!isUnlocked || e.button !== 0) return;
    e.preventDefault();
    ipcClient.send('window:startDrag', { widgetId: 'lyric' });
  };

  const shouldHideOnPause = styleCfg.hideOnPause && isPaused && track.hasSong;

  return (
    <div
      className={`lyric-root ${themeClass} ${isVertical ? 'is-vertical' : ''} ${isUnlocked ? 'is-unlocked' : ''} ${shouldHideOnPause ? 'is-hidden-pause' : ''}`}
      style={rootStyle}
      onMouseDown={handleDragMouseDown}
    >
      {isUnlocked && (
        <div className="lyric-drag-banner">
          <span>按住任意区域拖动歌词位置 · 托盘菜单可重新锁定</span>
        </div>
      )}

      <div ref={containerRef} className={`lyric-viewport ${isVertical ? 'is-vertical' : ''}`} style={maskStyle}>
        {!track.hasSong ? (
          <div className="lyric-empty-state" />
        ) : lyricDoc.hasLyrics && lines.length > 0 ? (
          <div ref={trackRef} className={`lyric-track ${isVertical ? 'is-vertical' : ''}`}>
            {interludeSlots.has(-1) && (
              <div
                key={`interlude-intro-${docVersion}`}
                ref={(el) => {
                  if (el) interludeWrapRefs.current[-1] = el;
                  else delete interludeWrapRefs.current[-1];
                }}
                className="lyric-interlude-slot"
              >
                <InterludeDots
                  ref={(h) => {
                    if (h) interludeRefs.current[-1] = h;
                    else delete interludeRefs.current[-1];
                  }}
                  visible={interludeAfterIndex === -1}
                  align={styleCfg.textAlign}
                  vertical={isVertical}
                />
              </div>
            )}

            {lines.map((line, index) => {
              const isActive = index === activeIndex;
              const isPassed = activeIndex >= 0 && index < activeIndex;
              const effectiveFocus = scrollFocusIndex >= 0 ? scrollFocusIndex : 0;
              const isPreFocused = !isActive && scrollFocusIndex >= 0 && index === scrollFocusIndex;
              const distance = Math.min(Math.abs(index - effectiveFocus), 8);

              return (
                <React.Fragment key={`${docVersion}-${line.startMs}-${index}`}>
                  <div
                    ref={(el) => {
                      lineWrapperRefs.current[index] = el;
                    }}
                    className="lyric-line-slot"
                  >
                    <LyricLineItem
                      ref={(h) => {
                        lineHandles.current[index] = h;
                      }}
                      line={line}
                      isActive={isActive}
                      isEnding={isActive && isActiveEnding}
                      isPreFocused={isPreFocused}
                      isPassed={isPassed}
                      distance={distance}
                      styleConfig={styleCfg}
                      fontSizePx={fontSizePx}
                      isVertical={isVertical}
                    />
                  </div>
                  {interludeSlots.has(index) && (
                    <div
                      ref={(el) => {
                        if (el) interludeWrapRefs.current[index] = el;
                        else delete interludeWrapRefs.current[index];
                      }}
                      className="lyric-interlude-slot"
                    >
                      <InterludeDots
                        ref={(h) => {
                          if (h) interludeRefs.current[index] = h;
                          else delete interludeRefs.current[index];
                        }}
                        visible={interludeAfterIndex === index}
                        align={styleCfg.textAlign}
                        vertical={isVertical}
                      />
                    </div>
                  )}
                </React.Fragment>
              );
            })}
          </div>
        ) : (
          <div
            className={`lyric-fallback-wrap ${isVertical ? 'is-vertical' : ''}`}
            style={{ textAlign: styleCfg.textAlign }}
          >
            {styleCfg.showTitleWhenNoLyric && (
              <div className="lyric-fallback-title" style={{ fontSize: `${fontSizePx + 1}px` }}>
                {track.title}
                {track.author ? ` - ${track.author}` : ''}
              </div>
            )}
            <div className="lyric-fallback-sub" style={{ fontSize: `${Math.max(14, fontSizePx - 4)}px` }}>
              {lyricDoc.source === 'loading' ? '正在匹配逐字歌词...' : lyricDoc.noLyricText || styleCfg.noLyricText}
            </div>
          </div>
        )}
      </div>
    </div>
  );
};
