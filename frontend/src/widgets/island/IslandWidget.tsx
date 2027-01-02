import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  Disc3,
  ExternalLink,
  Headphones,
  Lock,
  Music2,
  Pause,
  Play,
  Settings,
  SkipBack,
  SkipForward,
  Unlock,
  Volume2,
  VolumeX,
} from 'lucide-react';
import { ipcClient } from '../../bridge/ipc';
import { getPlayerDisplayName } from '../../bridge/playerMeta';
import type {
  AppConfig,
  AudioSensorPayload,
  BluetoothBatteryPayload,
  IslandConfig,
  MediaControlCapabilities,
  PlaybackClockPayload,
  TrackInfo,
} from '../../bridge/types';
import {
  DEFAULT_BENTO_PALETTE,
  extractBentoPalette,
  type BentoPalette,
} from '../song-card/colorExtract';
import {
  DEFAULT_ISLAND_CONFIG,
  getIslandTargetDimensions,
  useIslandStateMachine,
} from './useIslandStateMachine';
import './island.css';

const EXPANDED_WAVE_COUNT = 17;
const EXPANDED_WAVE_MIN_PX = 4;
const EXPANDED_WAVE_MAX_PX = 25;

const MINI_WAVE_COUNT = 7;
const MINI_WAVE_MIN_PX = 3;
const MINI_WAVE_MAX_PX = 16;

// Downsample mapping from backend's 17 logarithmic WASAPI FFT bands to 7 compact bands
const MINI_BAND_GROUPS: number[][] = [
  [0, 1],
  [2, 3, 4],
  [5, 6],
  [7, 8, 9],
  [10, 11],
  [12, 13, 14],
  [15, 16],
];

function formatMs(ms: number): string {
  if (!Number.isFinite(ms) || ms <= 0) return '00:00';
  const totalSec = Math.floor(ms / 1000);
  const mins = Math.floor(totalSec / 60);
  const secs = totalSec % 60;
  return `${String(mins).padStart(2, '0')}:${String(secs).padStart(2, '0')}`;
}

function isSpeakerDevice(name: string): boolean {
  const lower = (name || '').toLowerCase();
  return (
    lower.includes('扬声器') ||
    lower.includes('speaker') ||
    (lower.includes('realtek') && !lower.includes('headphone') && !lower.includes('耳机'))
  );
}

function getBatteryDotColor(percent: number): string {
  if (percent > 40) return '#7bc89c';
  if (percent > 20) return '#dfb468';
  return '#de8484';
}

function getSourceDisplayName(source: string): string {
  return getPlayerDisplayName(source, '播放器');
}

export const IslandWidget: React.FC = () => {
  const [config, setConfig] = useState<AppConfig | null>(null);
  const [altInteractive, setAltInteractive] = useState(false);
  const [hoverExpanded, setHoverExpanded] = useState(false);
  const [forceHidden, setForceHidden] = useState(false);
  const [isPickingPosition, setIsPickingPosition] = useState(false);

  const [track, setTrack] = useState<TrackInfo>({
    hasSong: false,
    title: '',
    author: '',
    album: '',
    coverUrl: '',
    durationMs: 0,
    source: '',
  });
  const [isPaused, setIsPaused] = useState(true);
  const [durationMs, setDurationMs] = useState(0);

  const [capabilities, setCapabilities] = useState<MediaControlCapabilities>({
    canControl: false,
    canPlayPause: false,
    canPrevious: false,
    canNext: false,
    canSeek: false,
    canFocusPlayer: false,
    activeSource: '',
  });

  // Optimistic play/pause icon override (~1.5s) to absorb debounce lag on controllable players
  const [optimisticPaused, setOptimisticPaused] = useState<boolean | null>(null);
  const optimisticTimerRef = useRef<number | null>(null);

  const [palette, setPalette] = useState<BentoPalette>(DEFAULT_BENTO_PALETTE);
  const [coverLoadedUrl, setCoverLoadedUrl] = useState('');

  const [audioStatic, setAudioStatic] = useState<{
    deviceName: string;
    shortName: string;
    volume: number;
    isMuted: boolean;
  }>({
    deviceName: '音频设备',
    shortName: '音频设备',
    volume: 0,
    isMuted: false,
  });

  const [battery, setBattery] = useState<BluetoothBatteryPayload>({
    available: false,
    percent: -1,
    name: '',
  });

  // Interactive volume dragging state
  const [draggingVolume, setDraggingVolume] = useState<number | null>(null);
  const volDraggingRef = useRef(false);
  const lastVolSendPerfRef = useRef(0);
  const pendingVolRef = useRef<number | null>(null);
  const volThrottleTimerRef = useRef<number | null>(null);
  const latestVolumeRef = useRef(0);

  // Interactive seekbar scrubbing & hover preview state
  const [isScrubbing, setIsScrubbing] = useState(false);
  const [isHoveringProgress, setIsHoveringProgress] = useState(false);
  const [isHoveringReadonlyProgress, setIsHoveringReadonlyProgress] = useState(false);
  const scrubbingRef = useRef(false);
  const scrubRatioRef = useRef(0);
  const seekLockUntilPerfRef = useRef(0);
  const seekLockTargetMsRef = useRef(0);
  const lastTrackKeyRef = useRef('');

  // Playback clock & direct DOM refs (expanded progress bar)
  const hasSongRef = useRef(false);
  const clockRef = useRef({
    positionMs: 0,
    durationMs: 0,
    isPaused: true,
    anchorPerfMs: performance.now(),
  });
  const progressFillRef = useRef<HTMLDivElement | null>(null);
  const progressThumbRef = useRef<HTMLDivElement | null>(null);
  const seekTooltipRef = useRef<HTMLDivElement | null>(null);
  const elapsedTextRef = useRef<HTMLSpanElement | null>(null);
  const lastElapsedSecRef = useRef(-1);

  // Event-driven WASAPI FFT spectrum direct DOM refs (zero rAF)
  const expandedWaveBarRefs = useRef<(HTMLDivElement | null)[]>([]);
  const expandedWaveLevelsRef = useRef<number[]>(new Array(EXPANDED_WAVE_COUNT).fill(0));

  const miniWaveBarRefs = useRef<(HTMLDivElement | null)[]>([]);
  const miniWaveLevelsRef = useRef<number[]>(new Array(MINI_WAVE_COUNT).fill(0));

  // Title overflow measurement for marquee in expanded mode
  const titleWrapRef = useRef<HTMLDivElement | null>(null);
  const titleMeasureRef = useRef<HTMLSpanElement | null>(null);
  const [titleOverflowPx, setTitleOverflowPx] = useState(0);

  const islandConfig: IslandConfig = config?.island ?? DEFAULT_ISLAND_CONFIG;
  const layoutDensity = islandConfig.layoutDensity === 'compact' ? 'compact' : 'spacious';
  const isFreeMode = islandConfig.positionMode === 'free';
  const dockStyle =
    isFreeMode || isPickingPosition
      ? 'floating'
      : islandConfig.dockStyle === 'notch'
      ? 'notch'
      : 'floating';
  const showMediaControls = islandConfig.showMediaControls !== false;

  const {
    visualState,
    batteryToastMeta,
    handleTrackFrame,
    handleAudioFrame,
    handleBatteryFrame,
  } = useIslandStateMachine({
    hasSong: track.hasSong,
    isPaused,
    hoverExpanded,
    forceHidden,
    islandConfig,
  });

  const applyProgressVisual = useCallback((ratio: number, posMs: number, hasSong: boolean) => {
    const clampedRatio = Math.max(0, Math.min(1, ratio));
    const pctStr = `${(clampedRatio * 100).toFixed(3)}%`;

    if (progressFillRef.current) {
      if (clampedRatio <= 0.0005) {
        progressFillRef.current.style.width = '0%';
        progressFillRef.current.style.minWidth = '0px';
      } else {
        progressFillRef.current.style.width = pctStr;
        progressFillRef.current.style.minWidth = '7px';
      }
    }

    if (progressThumbRef.current) {
      progressThumbRef.current.style.left = `clamp(5px, ${pctStr}, calc(100% - 5px))`;
    }

    const curSec = hasSong ? Math.floor(Math.max(0, posMs) / 1000) : -1;
    if (curSec !== lastElapsedSecRef.current) {
      lastElapsedSecRef.current = curSec;
      if (elapsedTextRef.current) {
        elapsedTextRef.current.textContent = hasSong ? formatMs(posMs) : '00:00';
      }
    }
  }, []);

  const syncProgressDom = useCallback(() => {
    if (scrubbingRef.current) return;

    const clk = clockRef.current;
    const hasSong = hasSongRef.current;

    let posMs = 0;
    if (hasSong) {
      const elapsed = clk.isPaused ? 0 : performance.now() - clk.anchorPerfMs;
      posMs = Math.max(0, clk.positionMs + elapsed);
      if (clk.durationMs > 0) {
        posMs = Math.min(posMs, clk.durationMs);
      }
    }

    const ratio =
      hasSong && clk.durationMs > 0 ? Math.max(0, Math.min(1, posMs / clk.durationMs)) : 0;

    applyProgressVisual(ratio, posMs, hasSong);
  }, [applyProgressVisual]);

  const sendVolumeThrottled = useCallback((vol: number, immediate = false) => {
    const clamped = Math.max(0, Math.min(1, vol));
    latestVolumeRef.current = clamped;

    const flush = (v: number) => {
      lastVolSendPerfRef.current = performance.now();
      pendingVolRef.current = null;
      ipcClient.send('audio:setVolume', { volume: Math.round(v * 1000) / 1000 });
    };

    if (immediate) {
      if (volThrottleTimerRef.current !== null) {
        window.clearTimeout(volThrottleTimerRef.current);
        volThrottleTimerRef.current = null;
      }
      flush(clamped);
      return;
    }

    const now = performance.now();
    const elapsed = now - lastVolSendPerfRef.current;
    if (elapsed >= 30) {
      flush(clamped);
    } else {
      pendingVolRef.current = clamped;
      if (volThrottleTimerRef.current === null) {
        volThrottleTimerRef.current = window.setTimeout(() => {
          volThrottleTimerRef.current = null;
          if (pendingVolRef.current !== null) {
            flush(pendingVolRef.current);
          }
        }, Math.max(8, 30 - elapsed));
      }
    }
  }, []);

  // Core IPC subscriptions
  useEffect(() => {
    const unsubConfig = ipcClient.subscribe('config:full', (cfg) => setConfig(cfg));
    const unsubAlt = ipcClient.subscribe('window:altMode', (payload) => {
      setAltInteractive(Boolean(payload?.active));
    });
    const unsubHover = ipcClient.subscribe('island:hover', (payload) => {
      setHoverExpanded(Boolean(payload?.expanded));
      setForceHidden(Boolean(payload?.forceHidden));
      setIsPickingPosition(Boolean(payload?.picking));
    });
    const unsubCaps = ipcClient.subscribe('music:capabilities', (caps) => {
      setCapabilities(caps);
    });
    const unsubTrack = ipcClient.subscribe('music:track', (t) => {
      const nextKey = t.hasSong ? `${t.title}|${t.author}` : '';
      if (nextKey !== lastTrackKeyRef.current) {
        lastTrackKeyRef.current = nextKey;
        seekLockUntilPerfRef.current = 0;
      }
      hasSongRef.current = t.hasSong;
      setTrack(t);
      if (t.durationMs > 0) {
        setDurationMs(t.durationMs);
        clockRef.current.durationMs = t.durationMs;
      } else if (!t.hasSong) {
        setDurationMs(0);
        clockRef.current.durationMs = 0;
        clockRef.current.positionMs = 0;
      }
      handleTrackFrame(t);
      syncProgressDom();
    });
    const unsubPlayback = ipcClient.subscribe('music:playback', (pb: PlaybackClockPayload) => {
      const nowPerf = performance.now();
      const nextDur = pb.durationMs > 0 ? pb.durationMs : clockRef.current.durationMs;
      const inSeekLock = nowPerf < seekLockUntilPerfRef.current;

      if (inSeekLock && Math.abs(pb.positionMs - seekLockTargetMsRef.current) > 1500) {
        // Ignore stale pre-seek position frame while optimistic seek lock is active
        clockRef.current.durationMs = nextDur;
        clockRef.current.isPaused = pb.isPaused;
      } else {
        if (inSeekLock && Math.abs(pb.positionMs - seekLockTargetMsRef.current) <= 1500) {
          seekLockUntilPerfRef.current = 0;
        }
        clockRef.current = {
          positionMs: pb.positionMs,
          durationMs: nextDur,
          isPaused: pb.isPaused,
          anchorPerfMs: nowPerf,
        };
      }

      setIsPaused(pb.isPaused);
      setOptimisticPaused((cur) => (cur !== null && cur === pb.isPaused ? null : cur));
      if (pb.durationMs > 0) {
        setDurationMs(pb.durationMs);
      }
      syncProgressDom();
    });
    const unsubBattery = ipcClient.subscribe('sensor:battery', (b) => {
      setBattery(b);
      handleBatteryFrame(b);
    });
    const unsubAudio = ipcClient.subscribe('sensor:audio', (a: AudioSensorPayload) => {
      const src = Array.isArray(a.bars) && a.bars.length > 0 ? a.bars : [];
      const lastSrcIdx = Math.max(0, src.length - 1);

      // Update 17-bar expanded FFT refs if mounted
      const isDirect17 = src.length === EXPANDED_WAVE_COUNT;
      for (let i = 0; i < EXPANDED_WAVE_COUNT; i++) {
        const el = expandedWaveBarRefs.current[i];
        if (!el) continue;

        let target = 0;
        if (!a.isMuted && src.length > 0) {
          if (isDirect17) {
            target = Math.max(0, Math.min(1, src[i] ?? 0));
          } else {
            const u = (i / (EXPANDED_WAVE_COUNT - 1)) * lastSrcIdx;
            const lo = Math.floor(u);
            const hi = Math.min(lastSrcIdx, lo + 1);
            const frac = u - lo;
            target = Math.max(
              0,
              Math.min(1, (src[lo] ?? 0) * (1 - frac) + (src[hi] ?? 0) * frac)
            );
          }
        }

        const prev = expandedWaveLevelsRef.current[i];
        const next = target > prev ? prev + (target - prev) * 0.72 : prev + (target - prev) * 0.34;
        const clamped = next < 0.006 ? 0 : next;
        expandedWaveLevelsRef.current[i] = clamped;

        const h = EXPANDED_WAVE_MIN_PX + clamped * (EXPANDED_WAVE_MAX_PX - EXPANDED_WAVE_MIN_PX);
        el.style.height = `${h.toFixed(1)}px`;
        el.style.opacity = a.isMuted ? '0.26' : (0.34 + 0.66 * clamped).toFixed(2);
      }

      // Update 7-bar mini FFT refs (compact & toast:track) if mounted
      for (let i = 0; i < MINI_WAVE_COUNT; i++) {
        const el = miniWaveBarRefs.current[i];
        if (!el) continue;

        let target = 0;
        if (!a.isMuted && src.length > 0) {
          if (src.length >= EXPANDED_WAVE_COUNT) {
            const group = MINI_BAND_GROUPS[i];
            let sum = 0;
            let peak = 0;
            for (const idx of group) {
              const v = Math.max(0, Math.min(1, src[idx] ?? 0));
              sum += v;
              if (v > peak) peak = v;
            }
            const avg = sum / group.length;
            target = peak * 0.65 + avg * 0.35;
          } else {
            const u = (i / (MINI_WAVE_COUNT - 1)) * lastSrcIdx;
            const lo = Math.floor(u);
            const hi = Math.min(lastSrcIdx, lo + 1);
            const frac = u - lo;
            target = Math.max(
              0,
              Math.min(1, (src[lo] ?? 0) * (1 - frac) + (src[hi] ?? 0) * frac)
            );
          }
        }

        const prev = miniWaveLevelsRef.current[i];
        const next = target > prev ? prev + (target - prev) * 0.72 : prev + (target - prev) * 0.34;
        const clamped = next < 0.008 ? 0 : next;
        miniWaveLevelsRef.current[i] = clamped;

        const h = MINI_WAVE_MIN_PX + clamped * (MINI_WAVE_MAX_PX - MINI_WAVE_MIN_PX);
        el.style.height = `${h.toFixed(1)}px`;
        el.style.opacity = a.isMuted ? '0.26' : (0.42 + 0.58 * clamped).toFixed(2);
      }

      handleAudioFrame(a);

      const nextVol = Math.round(Math.max(0, Math.min(1, a.volume)) * 100) / 100;
      if (!volDraggingRef.current) {
        latestVolumeRef.current = nextVol;
      }

      setAudioStatic((prev) => {
        if (
          prev.deviceName === a.deviceName &&
          prev.shortName === a.shortName &&
          prev.volume === nextVol &&
          prev.isMuted === a.isMuted
        ) {
          return prev;
        }
        return {
          deviceName: a.deviceName,
          shortName: a.shortName,
          volume: nextVol,
          isMuted: a.isMuted,
        };
      });
    });

    return () => {
      unsubConfig();
      unsubAlt();
      unsubHover();
      unsubCaps();
      unsubTrack();
      unsubPlayback();
      unsubBattery();
      unsubAudio();
      if (optimisticTimerRef.current !== null) window.clearTimeout(optimisticTimerRef.current);
      if (volThrottleTimerRef.current !== null) window.clearTimeout(volThrottleTimerRef.current);
      if (volDraggingRef.current || scrubbingRef.current) {
        volDraggingRef.current = false;
        scrubbingRef.current = false;
        ipcClient.send('island:pointerCapture', { active: false });
      }
    };
  }, [handleAudioFrame, handleBatteryFrame, handleTrackFrame, syncProgressDom]);

  const isSeekable =
    capabilities.canSeek && track.hasSong && durationMs > 0 && !altInteractive;
  const showReadonlySeekHint =
    track.hasSong && !isSeekable && !altInteractive;

  useEffect(() => {
    if (forceHidden || visualState !== 'expanded' || !showReadonlySeekHint) {
      setIsHoveringReadonlyProgress(false);
    }
  }, [forceHidden, visualState, showReadonlySeekHint]);

  // Release pointer capture safety net if forced hidden or collapsed mid-drag
  useEffect(() => {
    if (forceHidden || visualState !== 'expanded') {
      const hadCapture = volDraggingRef.current || scrubbingRef.current;
      if (volDraggingRef.current) {
        volDraggingRef.current = false;
        setDraggingVolume(null);
      }
      if (scrubbingRef.current) {
        scrubbingRef.current = false;
        setIsScrubbing(false);
      }
      setIsHoveringProgress(false);
      if (hadCapture) {
        ipcClient.send('island:pointerCapture', { active: false });
      }
    }
  }, [forceHidden, visualState]);

  // Cancel active seek scrub if seekability drops (e.g. switched to Kuwo or Alt-drag)
  useEffect(() => {
    if (!isSeekable) {
      if (scrubbingRef.current) {
        scrubbingRef.current = false;
        setIsScrubbing(false);
        if (!volDraggingRef.current) {
          ipcClient.send('island:pointerCapture', { active: false });
        }
        syncProgressDom();
      }
      setIsHoveringProgress(false);
    }
  }, [isSeekable, syncProgressDom]);

  // Extract album color palette (reusing SongCard color extractor)
  useEffect(() => {
    let cancelled = false;
    if (!track.hasSong) {
      setPalette(DEFAULT_BENTO_PALETTE);
      setCoverLoadedUrl('');
      return;
    }
    if (!track.coverUrl) {
      setCoverLoadedUrl('');
      return;
    }
    extractBentoPalette(track.coverUrl).then((nextPalette) => {
      if (!cancelled) {
        setPalette(nextPalette);
      }
    });
    return () => {
      cancelled = true;
    };
  }, [track.hasSong, track.coverUrl]);

  // Report target-state hitbox immediately on mount, state/dockStyle/showMediaControls/layoutDensity changes, and resize
  const targetDims = getIslandTargetDimensions(visualState, showMediaControls, layoutDensity);
  const reportTargetHitbox = useCallback(() => {
    const viewportWidth = window.innerWidth || 760;
    const viewportHeight = window.innerHeight || 300;
    const x = Math.max(0, Math.round((viewportWidth - targetDims.width) / 2));
    const y = dockStyle === 'floating' ? 8 : 0;

    ipcClient.send('island:hitbox', {
      x,
      y,
      width: targetDims.width,
      height: targetDims.height,
      viewportWidth,
      viewportHeight,
    });
  }, [dockStyle, targetDims.height, targetDims.width]);

  useEffect(() => {
    reportTargetHitbox();
  }, [reportTargetHitbox]);

  useEffect(() => {
    const onResize = () => reportTargetHitbox();
    window.addEventListener('resize', onResize);
    return () => window.removeEventListener('resize', onResize);
  }, [reportTargetHitbox]);

  // Measure title overflow only when expanded
  useEffect(() => {
    if (visualState !== 'expanded') {
      setTitleOverflowPx(0);
      return;
    }
    const measure = () => {
      const wrap = titleWrapRef.current;
      const span = titleMeasureRef.current;
      if (!wrap || !span) {
        setTitleOverflowPx(0);
        return;
      }
      const diff = Math.ceil(span.scrollWidth - wrap.clientWidth);
      setTitleOverflowPx(diff > 6 ? diff : 0);
    };
    measure();
    const raf = requestAnimationFrame(measure);
    return () => cancelAnimationFrame(raf);
  }, [visualState, track.title, track.hasSong, layoutDensity]);

  // Strictly gated 60 FPS progress bar rAF:
  // ONLY runs when expanded && track.hasSong && !isPaused. Completely stopped in every other state.
  useEffect(() => {
    if (visualState !== 'expanded') {
      lastElapsedSecRef.current = -1;
      return;
    }

    lastElapsedSecRef.current = -1;
    syncProgressDom();

    if (!track.hasSong || isPaused) {
      return;
    }

    let rafId = 0;
    const tick = () => {
      syncProgressDom();
      rafId = requestAnimationFrame(tick);
    };

    rafId = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(rafId);
  }, [visualState, track.hasSong, isPaused, syncProgressDom]);

  const cardStyle = config?.general?.cardStyle;
  const styleVariantClass =
    cardStyle === 'apple'
      ? ' island-style-apple'
      : cardStyle === 'matte'
      ? ' island-style-matte'
      : '';

  const shellStateClass =
    visualState === 'expanded'
      ? 'state-expanded'
      : visualState.startsWith('toast:')
      ? 'state-toast'
      : visualState === 'compact'
      ? 'state-compact'
      : 'state-idle';

  const rootStyle = useMemo<React.CSSProperties>(
    () =>
      ({
        '--np-surface': palette.surface,
        '--np-accent': palette.accent,
        '--np-text': palette.text,
        '--np-subtext': palette.subtext,
        '--np-track': palette.track,
        '--np-glow': palette.glow,
      }) as React.CSSProperties,
    [palette]
  );

  // Alt horizontal drag handler
  const handleShellMouseDown = (e: React.MouseEvent) => {
    if (e.button !== 0 || !altInteractive) return;
    e.preventDefault();
    ipcClient.send('window:startDrag', { widgetId: 'island' });
  };

  // Interactive seekbar pointer handlers (Block 6 middle progress bar)
  const computeProgressRatio = (el: HTMLDivElement, clientX: number): number => {
    const rect = el.getBoundingClientRect();
    if (rect.width <= 0) return 0;
    return Math.max(0, Math.min(1, (clientX - rect.left) / rect.width));
  };

  const updateSeekTooltipDom = (ratio: number) => {
    const dur = clockRef.current.durationMs || durationMs;
    const tipEl = seekTooltipRef.current;
    if (!tipEl || dur <= 0) return;
    const pct = `${(Math.max(0, Math.min(1, ratio)) * 100).toFixed(2)}%`;
    tipEl.style.left = `clamp(24px, ${pct}, calc(100% - 24px))`;
    tipEl.textContent = formatMs(ratio * dur);
  };

  const handleProgressPointerEnter = (e: React.PointerEvent<HTMLDivElement>) => {
    if (isSeekable) {
      setIsHoveringProgress(true);
      const ratio = computeProgressRatio(e.currentTarget, e.clientX);
      updateSeekTooltipDom(ratio);
      return;
    }
    if (showReadonlySeekHint) {
      setIsHoveringReadonlyProgress(true);
    }
  };

  const handleProgressPointerLeave = () => {
    setIsHoveringReadonlyProgress(false);
    if (scrubbingRef.current) return;
    setIsHoveringProgress(false);
  };

  const handleProgressPointerDown = (e: React.PointerEvent<HTMLDivElement>) => {
    if (e.button !== 0 || !isSeekable) return;
    e.stopPropagation();
    e.preventDefault();
    e.currentTarget.setPointerCapture(e.pointerId);

    scrubbingRef.current = true;
    setIsScrubbing(true);
    setIsHoveringProgress(true);
    ipcClient.send('island:pointerCapture', { active: true });

    const ratio = computeProgressRatio(e.currentTarget, e.clientX);
    scrubRatioRef.current = ratio;
    const dur = clockRef.current.durationMs || durationMs;
    const targetMs = ratio * dur;
    applyProgressVisual(ratio, targetMs, true);
    updateSeekTooltipDom(ratio);
  };

  const handleProgressPointerMove = (e: React.PointerEvent<HTMLDivElement>) => {
    if (!isSeekable && !scrubbingRef.current) return;
    const ratio = computeProgressRatio(e.currentTarget, e.clientX);

    if (scrubbingRef.current) {
      e.stopPropagation();
      scrubRatioRef.current = ratio;
      const dur = clockRef.current.durationMs || durationMs;
      const targetMs = ratio * dur;
      applyProgressVisual(ratio, targetMs, true);
      updateSeekTooltipDom(ratio);
      return;
    }

    if (!isHoveringProgress) {
      setIsHoveringProgress(true);
    }
    updateSeekTooltipDom(ratio);
  };

  const finishProgressScrub = (
    e: React.PointerEvent<HTMLDivElement>,
    commit: boolean
  ) => {
    if (!scrubbingRef.current) return;
    e.stopPropagation();
    scrubbingRef.current = false;
    setIsScrubbing(false);

    const dur = clockRef.current.durationMs || durationMs;
    const ratio = commit
      ? computeProgressRatio(e.currentTarget, e.clientX)
      : scrubRatioRef.current;

    if (commit && dur > 0) {
      const targetMs = Math.max(0, Math.min(dur, Math.round(ratio * dur)));
      const nowPerf = performance.now();
      seekLockUntilPerfRef.current = nowPerf + 650;
      seekLockTargetMsRef.current = targetMs;
      clockRef.current.positionMs = targetMs;
      clockRef.current.anchorPerfMs = nowPerf;
      applyProgressVisual(targetMs / dur, targetMs, true);
      ipcClient.send('media:seek', { positionMs: targetMs });
    } else {
      syncProgressDom();
    }

    if (!volDraggingRef.current) {
      ipcClient.send('island:pointerCapture', { active: false });
    }

    try {
      if (e.currentTarget.hasPointerCapture(e.pointerId)) {
        e.currentTarget.releasePointerCapture(e.pointerId);
      }
    } catch {
      // Ignore if capture already released
    }

    const rect = e.currentTarget.getBoundingClientRect();
    const inside =
      e.clientX >= rect.left &&
      e.clientX <= rect.right &&
      e.clientY >= rect.top &&
      e.clientY <= rect.bottom;
    if (!inside) {
      setIsHoveringProgress(false);
    }
  };

  // Interactive volume bar pointer & wheel handlers
  const computeRatioFromPointer = (el: HTMLDivElement, clientX: number): number => {
    const rect = el.getBoundingClientRect();
    if (rect.width <= 0) return latestVolumeRef.current;
    return Math.max(0, Math.min(1, (clientX - rect.left) / rect.width));
  };

  const handleVolumePointerDown = (e: React.PointerEvent<HTMLDivElement>) => {
    if (e.button !== 0 || altInteractive) return;
    e.stopPropagation();
    e.preventDefault();
    e.currentTarget.setPointerCapture(e.pointerId);
    volDraggingRef.current = true;
    ipcClient.send('island:pointerCapture', { active: true });

    const nextVol = computeRatioFromPointer(e.currentTarget, e.clientX);
    setDraggingVolume(nextVol);
    sendVolumeThrottled(nextVol, true);
  };

  const handleVolumePointerMove = (e: React.PointerEvent<HTMLDivElement>) => {
    if (!volDraggingRef.current) return;
    e.stopPropagation();
    const nextVol = computeRatioFromPointer(e.currentTarget, e.clientX);
    setDraggingVolume(nextVol);
    sendVolumeThrottled(nextVol, false);
  };

  const finishVolumeDrag = (e: React.PointerEvent<HTMLDivElement>) => {
    if (!volDraggingRef.current) return;
    e.stopPropagation();
    volDraggingRef.current = false;
    const finalVol = computeRatioFromPointer(e.currentTarget, e.clientX);
    setDraggingVolume(null);
    sendVolumeThrottled(finalVol, true);
    ipcClient.send('island:pointerCapture', { active: false });
    try {
      if (e.currentTarget.hasPointerCapture(e.pointerId)) {
        e.currentTarget.releasePointerCapture(e.pointerId);
      }
    } catch {
      // Ignore if capture already released
    }
  };

  const handleVolumeWheel = (e: React.WheelEvent<HTMLDivElement>) => {
    if (altInteractive) return;
    e.stopPropagation();
    e.preventDefault();
    const delta = e.deltaY < 0 ? 0.04 : -0.04;
    const base = draggingVolume ?? latestVolumeRef.current;
    const nextVol = Math.max(0, Math.min(1, Math.round((base + delta) * 100) / 100));
    sendVolumeThrottled(nextVol, false);
  };

  // Media control handlers
  const effectivePaused = optimisticPaused !== null ? optimisticPaused : isPaused;

  const handleTogglePlayPause = (e: React.MouseEvent) => {
    e.stopPropagation();
    if (!capabilities.canPlayPause) return;
    const nextExpected = !effectivePaused;
    setOptimisticPaused(nextExpected);
    if (optimisticTimerRef.current !== null) {
      window.clearTimeout(optimisticTimerRef.current);
    }
    optimisticTimerRef.current = window.setTimeout(() => {
      optimisticTimerRef.current = null;
      setOptimisticPaused(null);
    }, 1500);
    ipcClient.send('media:control', { action: 'togglePlayPause' });
  };

  const handlePrevious = (e: React.MouseEvent) => {
    e.stopPropagation();
    if (!capabilities.canPrevious) return;
    ipcClient.send('media:control', { action: 'previous' });
  };

  const handleNext = (e: React.MouseEvent) => {
    e.stopPropagation();
    if (!capabilities.canNext) return;
    ipcClient.send('media:control', { action: 'next' });
  };

  const handleFocusPlayer = (e: React.MouseEvent) => {
    e.stopPropagation();
    if (altInteractive || !capabilities.canFocusPlayer) return;
    ipcClient.send('media:focusPlayer');
  };

  const lyricVisible = config?.widgets?.lyric?.visible !== false;
  const lyricLocked = config?.widgets?.lyric?.locked !== false;

  const handleToggleLyricLock = (e: React.MouseEvent) => {
    e.stopPropagation();
    if (altInteractive) return;
    ipcClient.send('window:setLocked', { widgetId: 'lyric', locked: !lyricLocked });
  };

  const handleOpenSettings = (e: React.MouseEvent) => {
    e.stopPropagation();
    if (altInteractive) return;
    ipcClient.send('app:openSettings');
  };

  const displayedVolume = draggingVolume !== null ? draggingVolume : audioStatic.volume;
  const volPercent = Math.round(displayedVolume * 100);
  const showBattery = battery.available && battery.percent >= 0 && battery.percent <= 100;
  const batteryDotColor = showBattery ? getBatteryDotColor(battery.percent) : '#7bc89c';
  const useSpeakerIcon = !showBattery && isSpeakerDevice(audioStatic.deviceName);
  const fallbackStatusLabel = useSpeakerIcon ? '扬声器' : '已连接';
  const hasCover = track.hasSong && Boolean(track.coverUrl);
  const coverIsReady = hasCover && coverLoadedUrl === track.coverUrl;

  const activeSourceId = (capabilities.activeSource || track.source || '').toLowerCase();
  const sourceDisplayName = getSourceDisplayName(activeSourceId);

  const marqueeDurationSec =
    titleOverflowPx > 0 ? Math.max(7, Math.min(18, titleOverflowPx / 20 + 4.5)) : 0;

  // Battery toast subtitle copy
  const batteryToastSubtitle = (() => {
    switch (batteryToastMeta.reason) {
      case 'connected':
        return '蓝牙设备已连接';
      case 'low10':
        return '电量极低，请尽快充电';
      case 'low20':
        return '电量低于 20%';
      case 'device':
      default:
        return batteryToastMeta.available ? '音频输出已切换' : '当前输出设备已切换';
    }
  })();

  const isBatteryToastLow =
    batteryToastMeta.reason === 'low10' ||
    batteryToastMeta.reason === 'low20' ||
    (batteryToastMeta.available && batteryToastMeta.percent >= 0 && batteryToastMeta.percent <= 20);

  return (
    <div
      className={`island-viewport dock-${dockStyle} island-density-${layoutDensity}${styleVariantClass}${
        isFreeMode ? ' is-free-mode' : ''
      }${altInteractive ? ' is-alt-drag' : ''}`}
      style={rootStyle}
      onContextMenu={(e) => e.preventDefault()}
    >
      <div className={`island-stage ${visualState === 'expanded' ? 'is-expanded' : ''}`}>
        {dockStyle === 'notch' && (
          <svg
            className="island-notch-wing is-left"
            viewBox="0 0 14 14"
            aria-hidden="true"
          >
            <path d="M 14 0 L 0 0 A 14 14 0 0 1 14 14 Z" fill="currentColor" />
          </svg>
        )}

        <div
          className={`island-shell ${shellStateClass}`}
          style={{
            width: `${targetDims.width}px`,
            height: `${targetDims.height}px`,
          }}
          onMouseDown={handleShellMouseDown}
        >
          {/* L0-A: Idle Minimal Pill */}
          {visualState === 'idle' && (
            <div key="idle" className="island-layer">
              <div className="island-idle-inner">
                <div className="island-idle-dot-slot">
                  <span className="island-idle-dot" />
                </div>
                <div className="island-idle-bars" aria-hidden="true">
                  <span className="island-idle-bar" style={{ height: 5 }} />
                  <span className="island-idle-bar" style={{ height: 9 }} />
                  <span className="island-idle-bar" style={{ height: 6 }} />
                </div>
              </div>
            </div>
          )}

          {/* L0-B: Compact Playing Pill (22x22 cover + 7-bar mini WASAPI FFT) */}
          {visualState === 'compact' && (
            <div key="compact" className="island-layer">
              <div className="island-compact-inner">
                <div className="island-compact-left">
                  <div className="island-mini-cover">
                    {hasCover ? (
                      <img src={track.coverUrl} alt="" draggable={false} />
                    ) : (
                      <Disc3 size={13} strokeWidth={1.8} />
                    )}
                  </div>
                  <span className={`island-compact-title ${isPaused ? 'is-paused' : ''}`}>
                    {track.title || '正在播放'}
                  </span>
                </div>

                <div className="island-mini-wave">
                  {Array.from({ length: MINI_WAVE_COUNT }).map((_, i) => (
                    <div
                      key={i}
                      ref={(el) => {
                        miniWaveBarRefs.current[i] = el;
                      }}
                      className={`island-mini-wave-bar ${audioStatic.isMuted ? 'is-muted' : ''}`}
                      style={{ height: `${MINI_WAVE_MIN_PX}px` }}
                    />
                  ))}
                </div>
              </div>
            </div>
          )}

          {/* L1: Track Change Toast */}
          {visualState === 'toast:track' && (
            <div key="toast-track" className="island-layer">
              <div className="island-toast-track">
                <div className="island-toast-cover">
                  {hasCover ? (
                    <img src={track.coverUrl} alt="" draggable={false} />
                  ) : (
                    <Music2 size={16} strokeWidth={1.8} />
                  )}
                </div>
                <div className="island-toast-meta">
                  <div className="island-toast-title">{track.title || '未知歌曲'}</div>
                  <div className="island-toast-sub">{track.author || '未知歌手'}</div>
                </div>
                <div className="island-mini-wave">
                  {Array.from({ length: MINI_WAVE_COUNT }).map((_, i) => (
                    <div
                      key={i}
                      ref={(el) => {
                        miniWaveBarRefs.current[i] = el;
                      }}
                      className={`island-mini-wave-bar ${audioStatic.isMuted ? 'is-muted' : ''}`}
                      style={{ height: `${MINI_WAVE_MIN_PX}px` }}
                    />
                  ))}
                </div>
              </div>
            </div>
          )}

          {/* L1: Bluetooth Connection / Device Switch / Low Battery Toast */}
          {visualState === 'toast:battery' && (
            <div key="toast-battery" className="island-layer">
              <div className="island-toast-battery">
                <div
                  className={`island-toast-icon-badge ${
                    isBatteryToastLow
                      ? 'is-low'
                      : batteryToastMeta.reason === 'connected'
                      ? 'is-ok'
                      : ''
                  }`}
                >
                  {isSpeakerDevice(batteryToastMeta.deviceName) && !batteryToastMeta.available ? (
                    <Volume2 size={15} />
                  ) : (
                    <Headphones size={15} />
                  )}
                </div>
                <div className="island-toast-meta">
                  <div className="island-toast-title">
                    {batteryToastMeta.deviceName || audioStatic.shortName || '音频设备'}
                  </div>
                  <div className="island-toast-sub">{batteryToastSubtitle}</div>
                </div>
                {batteryToastMeta.available && batteryToastMeta.percent >= 0 && (
                  <div className="island-toast-bat-pill">
                    <span
                      className="bento-bat-dot"
                      style={{ backgroundColor: getBatteryDotColor(batteryToastMeta.percent) }}
                    />
                    <span>{batteryToastMeta.percent}%</span>
                  </div>
                )}
              </div>
            </div>
          )}

          {/* L1: Volume Change Toast */}
          {visualState === 'toast:volume' && (
            <div key="toast-volume" className="island-layer">
              <div className="island-toast-volume">
                <span
                  className={`island-toast-vol-icon ${audioStatic.isMuted ? 'is-muted' : ''}`}
                >
                  {audioStatic.isMuted ? <VolumeX size={16} /> : <Volume2 size={16} />}
                </span>
                <div className="island-toast-vol-track">
                  <div
                    className={`island-toast-vol-fill ${audioStatic.isMuted ? 'is-muted' : ''}`}
                    style={{ width: `${Math.max(0, Math.min(100, volPercent))}%` }}
                  />
                </div>
                <span
                  className={`island-toast-vol-pct ${audioStatic.isMuted ? 'is-muted' : ''}`}
                >
                  {audioStatic.isMuted ? '静音' : `${volPercent}%`}
                </span>
              </div>
            </div>
          )}

          {/* L2: Expanded Plan B (6-Block Bento + Independent Media Control Bar) */}
          {visualState === 'expanded' && (
            <div key="expanded" className="island-layer">
              <div className="island-expanded-inner">
                <div className="island-expanded-bento">
                  {/* Top Row: 110x110 Cover + 2x2 Bento Grid */}
                  <div className="bento-top-row">
                    {/* Block 1: Album Cover (click to focus player) */}
                    <div
                      className={`bento-cover-block ${track.hasSong && isPaused ? 'is-paused' : ''} ${
                        capabilities.canFocusPlayer && !altInteractive ? 'island-cover-clickable' : ''
                      }`}
                      title={capabilities.canFocusPlayer ? `点击切回 ${sourceDisplayName}` : undefined}
                      onClick={handleFocusPlayer}
                    >
                      {hasCover ? (
                        <img
                          key={track.coverUrl}
                          src={track.coverUrl}
                          crossOrigin="anonymous"
                          alt=""
                          draggable={false}
                          className={`bento-cover-img ${coverIsReady ? 'is-loaded' : ''}`}
                          onLoad={() => setCoverLoadedUrl(track.coverUrl)}
                          onError={() => setCoverLoadedUrl('')}
                        />
                      ) : null}

                      {!coverIsReady && (
                        <div className="bento-cover-fallback">
                          {track.hasSong ? (
                            <Disc3
                              size={34}
                              strokeWidth={1.6}
                              className={isPaused ? '' : 'bento-disc-spin'}
                            />
                          ) : (
                            <Music2 size={32} strokeWidth={1.6} />
                          )}
                        </div>
                      )}
                    </div>

                    {/* Right 2x2 Grid */}
                    <div className="bento-grid">
                      {/* Block 2: Song Title Marquee & Artist */}
                      <div className="bento-info-block">
                        {track.hasSong ? (
                          <>
                            <div ref={titleWrapRef} className="bento-title-wrap">
                              <span
                                ref={titleMeasureRef}
                                className={`bento-title-text ${titleOverflowPx > 0 ? 'is-marquee' : ''}`}
                                style={
                                  titleOverflowPx > 0
                                    ? ({
                                        '--marquee-dist': `-${titleOverflowPx + 12}px`,
                                        '--marquee-dur': `${marqueeDurationSec.toFixed(1)}s`,
                                      } as React.CSSProperties)
                                    : undefined
                                }
                              >
                                {track.title || '未知歌曲'}
                              </span>
                            </div>
                            <div className="bento-artist-row">
                              <span className="bento-artist-text">
                                {track.author || '未知歌手'}
                              </span>
                              {isPaused && <span className="bento-pause-tag">暂停</span>}
                            </div>
                          </>
                        ) : (
                          <>
                            <div className="bento-title-text is-idle">等待音乐播放</div>
                            <div className="bento-artist-text">
                              支持网易云 / QQ / Spotify / 酷我等实时同步
                            </div>
                          </>
                        )}
                      </div>

                      {/* Block 3: Headphone / Device Battery Card */}
                      <div className="bento-battery-block" title={audioStatic.deviceName}>
                        <div className="bento-bat-top-row">
                          <span className="bento-device-icon">
                            {useSpeakerIcon ? (
                              <Volume2 size={14} strokeWidth={1.8} />
                            ) : (
                              <Headphones size={14} strokeWidth={1.8} />
                            )}
                          </span>

                          {showBattery ? (
                            <>
                              <span className="bento-bat-hero">{battery.percent}%</span>
                              <span
                                className="bento-bat-dot"
                                style={{ backgroundColor: batteryDotColor }}
                              />
                            </>
                          ) : (
                            <span className="bento-bat-fallback">{fallbackStatusLabel}</span>
                          )}
                        </div>
                        <div className="bento-bat-device-name">
                          {audioStatic.shortName || '音频设备'}
                        </div>
                      </div>

                      {/* Block 4: Elapsed Time + 17-Bar True WASAPI FFT Spectrum */}
                      <div className="bento-wave-block">
                        <span ref={elapsedTextRef} className="bento-time-text">
                          00:00
                        </span>

                        <div className="bento-wave-bars">
                          {Array.from({ length: EXPANDED_WAVE_COUNT }).map((_, i) => (
                            <div
                              key={i}
                              ref={(el) => {
                                expandedWaveBarRefs.current[i] = el;
                              }}
                              className={`bento-wave-bar ${audioStatic.isMuted ? 'is-muted' : ''}`}
                              style={{ height: `${EXPANDED_WAVE_MIN_PX}px` }}
                            />
                          ))}
                        </div>

                        <span className="bento-time-text">
                          {track.hasSong && durationMs > 0 ? formatMs(durationMs) : '--:--'}
                        </span>
                      </div>

                      {/* Block 5: Interactive Live Volume Block (Click mute / Drag slider / Wheel) */}
                      <div
                        className="bento-volume-block island-vol-interactive"
                        onWheel={handleVolumeWheel}
                        title="点击喇叭静音，拖动滑条或滚轮调节音量"
                      >
                        <button
                          type="button"
                          className={`island-vol-mute-btn ${audioStatic.isMuted ? 'is-muted' : ''}`}
                          onClick={(e) => {
                            e.stopPropagation();
                            if (!altInteractive) ipcClient.send('audio:toggleMute');
                          }}
                          aria-label={audioStatic.isMuted ? '取消静音' : '静音'}
                        >
                          {audioStatic.isMuted ? (
                            <VolumeX size={13} strokeWidth={1.9} />
                          ) : (
                            <Volume2 size={13} strokeWidth={1.9} />
                          )}
                        </button>

                        <div
                          className={`island-vol-hit-area ${draggingVolume !== null ? 'is-dragging' : ''}`}
                          onPointerDown={handleVolumePointerDown}
                          onPointerMove={handleVolumePointerMove}
                          onPointerUp={finishVolumeDrag}
                          onPointerCancel={finishVolumeDrag}
                          onLostPointerCapture={finishVolumeDrag}
                        >
                          <div className="bento-vol-track">
                            <div
                              className={`bento-vol-fill ${audioStatic.isMuted ? 'is-muted' : ''}`}
                              style={{ width: `${Math.max(0, Math.min(100, volPercent))}%` }}
                            />
                          </div>
                        </div>

                        <span className={`bento-vol-pct ${audioStatic.isMuted ? 'is-muted' : ''}`}>
                          {audioStatic.isMuted ? '静音' : `${volPercent}%`}
                        </span>
                      </div>
                    </div>
                  </div>

                  {/* Block 6: Full-Width Pill Progress Bar (Seekable for SMTC / Read-only for Kuwo) */}
                  <div
                    className={`island-progress-hit${isSeekable ? ' is-seekable' : ''}${
                      isScrubbing ? ' is-scrubbing' : ''
                    }${isHoveringProgress ? ' is-hovering' : ''}`}
                    onPointerEnter={handleProgressPointerEnter}
                    onPointerLeave={handleProgressPointerLeave}
                    onPointerDown={handleProgressPointerDown}
                    onPointerMove={handleProgressPointerMove}
                    onPointerUp={(e) => finishProgressScrub(e, true)}
                    onPointerCancel={(e) => finishProgressScrub(e, false)}
                    onLostPointerCapture={(e) => finishProgressScrub(e, false)}
                  >
                    <div
                      ref={seekTooltipRef}
                      className={`island-seek-tooltip${
                        isSeekable && (isHoveringProgress || isScrubbing) ? ' is-visible' : ''
                      }`}
                      aria-hidden="true"
                    >
                      00:00
                    </div>

                    {showReadonlySeekHint && (
                      <div
                        className={`island-seek-tooltip is-readonly${
                          isHoveringReadonlyProgress ? ' is-visible' : ''
                        }`}
                        aria-hidden="true"
                      >
                        {activeSourceId && sourceDisplayName !== '播放器'
                          ? `${sourceDisplayName}暂不支持系统进度拖拽`
                          : '当前播放器暂不支持系统进度拖拽'}
                      </div>
                    )}

                    <div className="bento-progress-block island-progress-track">
                      <div ref={progressFillRef} className="bento-progress-fill" />
                    </div>

                    <div
                      ref={progressThumbRef}
                      className="island-progress-thumb"
                      aria-hidden="true"
                    />
                  </div>
                </div>

                {/* Lower Independent Media Control Bar (36px) */}
                {showMediaControls && (
                  <div className="island-controls-bar">
                    <button
                      type="button"
                      className="island-source-btn"
                      disabled={!capabilities.canFocusPlayer}
                      onClick={handleFocusPlayer}
                      title={
                        capabilities.canFocusPlayer
                          ? `切回 ${sourceDisplayName} 窗口`
                          : sourceDisplayName
                      }
                    >
                      <span
                        className={`island-source-dot ${
                          activeSourceId === 'spotify'
                            ? 'is-spotify'
                            : activeSourceId === 'kuwo'
                            ? 'is-kuwo'
                            : 'is-idle'
                        }`}
                      />
                      <span>{sourceDisplayName}</span>
                    </button>

                    <div className="island-ctrl-center">
                      {capabilities.canControl ? (
                        <>
                          <button
                            type="button"
                            className="island-ctrl-btn"
                            disabled={!capabilities.canPrevious}
                            onClick={handlePrevious}
                            title="上一首"
                            aria-label="上一首"
                          >
                            <SkipBack size={15} />
                          </button>

                          <button
                            type="button"
                            className="island-ctrl-btn is-primary"
                            disabled={!capabilities.canPlayPause}
                            onClick={handleTogglePlayPause}
                            title={effectivePaused ? '播放' : '暂停'}
                            aria-label={effectivePaused ? '播放' : '暂停'}
                          >
                            {effectivePaused ? <Play size={14} /> : <Pause size={14} />}
                          </button>

                          <button
                            type="button"
                            className="island-ctrl-btn"
                            disabled={!capabilities.canNext}
                            onClick={handleNext}
                            title="下一首"
                            aria-label="下一首"
                          >
                            <SkipForward size={15} />
                          </button>
                        </>
                      ) : track.hasSong || activeSourceId === 'kuwo' ? (
                        <button
                          type="button"
                          className="island-readonly-btn"
                          disabled={!capabilities.canFocusPlayer}
                          onClick={handleFocusPlayer}
                        >
                          <ExternalLink size={12} />
                          <span>
                            {activeSourceId === 'kuwo'
                              ? '酷我播放中 · 点击切回窗口'
                              : `${sourceDisplayName}播放中 · 点击切回窗口`}
                          </span>
                        </button>
                      ) : (
                        <span style={{ fontSize: 11.5, color: 'var(--np-subtext)' }}>
                          等待音乐播放
                        </span>
                      )}
                    </div>

                    <div className="island-ctrl-right">
                      {lyricVisible && (
                        <button
                          type="button"
                          className={`island-settings-btn island-lock-btn ${!lyricLocked ? 'is-active' : ''}`}
                          onClick={handleToggleLyricLock}
                          title={lyricLocked ? '解锁桌面歌词位置' : '重新锁定桌面歌词'}
                          aria-label={lyricLocked ? '解锁桌面歌词位置' : '重新锁定桌面歌词'}
                        >
                          {lyricLocked ? <Lock size={13.5} /> : <Unlock size={13.5} />}
                        </button>
                      )}
                      <button
                        type="button"
                        className="island-settings-btn"
                        onClick={handleOpenSettings}
                        title="打开设置中心"
                        aria-label="打开设置中心"
                      >
                        <Settings size={14} />
                      </button>
                    </div>
                  </div>
                )}
              </div>
            </div>
          )}
        </div>

        {dockStyle === 'notch' && (
          <svg
            className="island-notch-wing is-right"
            viewBox="0 0 14 14"
            aria-hidden="true"
          >
            <path d="M 14 0 L 0 0 A 14 14 0 0 1 14 14 Z" fill="currentColor" />
          </svg>
        )}
      </div>

      {altInteractive && (
        <div className="island-alt-pill">{isFreeMode ? 'Alt 自由拖动' : 'Alt 水平拖动'}</div>
      )}
    </div>
  );
};
