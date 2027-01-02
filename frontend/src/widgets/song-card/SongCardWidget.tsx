import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Disc3, Music2 } from 'lucide-react';
import { ipcClient } from '../../bridge/ipc';
import type {
  AppConfig,
  AudioSensorPayload,
  BluetoothBatteryPayload,
  PlaybackClockPayload,
  TrackInfo,
} from '../../bridge/types';
import {
  DEFAULT_BENTO_PALETTE,
  extractBentoPalette,
  type BentoPalette,
} from './colorExtract';

const WAVE_BAR_COUNT = 17;
const WAVE_MIN_PX = 4;
const WAVE_MAX_PX = 25;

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

/** Low-saturation status dot for Bluetooth battery */
function getBatteryDotColor(percent: number): string {
  if (percent > 40) return '#7bc89c';
  if (percent > 20) return '#dfb468';
  return '#de8484';
}

export const SongCardWidget: React.FC = () => {
  const [config, setConfig] = useState<AppConfig | null>(null);
  const [altInteractive, setAltInteractive] = useState(false);

  const [track, setTrack] = useState<TrackInfo>({
    hasSong: false,
    title: '',
    author: '',
    album: '',
    coverUrl: '',
    durationMs: 0,
    source: 'kuwo',
  });
  const [isPaused, setIsPaused] = useState(true);
  const [durationMs, setDurationMs] = useState(0);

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

  // Playback clock & direct DOM refs
  const hasSongRef = useRef(false);
  const clockRef = useRef({
    positionMs: 0,
    durationMs: 0,
    isPaused: true,
    anchorPerfMs: performance.now(),
  });
  const progressFillRef = useRef<HTMLDivElement | null>(null);
  const elapsedTextRef = useRef<HTMLSpanElement | null>(null);
  const lastElapsedSecRef = useRef(-1);

  // 17-band true FFT spectrum direct DOM refs & lightweight anti-tear smoothing state
  const waveBarRefs = useRef<(HTMLDivElement | null)[]>([]);
  const waveLevelsRef = useRef<number[]>(new Array(WAVE_BAR_COUNT).fill(0));

  // Title overflow measurement for gentle marquee
  const titleWrapRef = useRef<HTMLDivElement | null>(null);
  const titleMeasureRef = useRef<HTMLSpanElement | null>(null);
  const [titleOverflowPx, setTitleOverflowPx] = useState(0);

  const syncProgressDom = useCallback(() => {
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

    if (progressFillRef.current) {
      if (ratio <= 0.0005) {
        progressFillRef.current.style.width = '0%';
        progressFillRef.current.style.minWidth = '0px';
      } else {
        progressFillRef.current.style.width = `${(ratio * 100).toFixed(3)}%`;
        progressFillRef.current.style.minWidth = '7px';
      }
    }

    const curSec = hasSong ? Math.floor(posMs / 1000) : -1;
    if (curSec !== lastElapsedSecRef.current) {
      lastElapsedSecRef.current = curSec;
      if (elapsedTextRef.current) {
        elapsedTextRef.current.textContent = hasSong ? formatMs(posMs) : '00:00';
      }
    }
  }, []);

  useEffect(() => {
    const unsubConfig = ipcClient.subscribe('config:full', (cfg) => setConfig(cfg));
    const unsubAlt = ipcClient.subscribe('window:altMode', (payload) => {
      setAltInteractive(Boolean(payload?.active));
    });
    const unsubTrack = ipcClient.subscribe('music:track', (t) => {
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
      syncProgressDom();
    });
    const unsubPlayback = ipcClient.subscribe('music:playback', (pb: PlaybackClockPayload) => {
      clockRef.current = {
        positionMs: pb.positionMs,
        durationMs: pb.durationMs > 0 ? pb.durationMs : clockRef.current.durationMs,
        isPaused: pb.isPaused,
        anchorPerfMs: performance.now(),
      };
      setIsPaused(pb.isPaused);
      if (pb.durationMs > 0) {
        setDurationMs(pb.durationMs);
      }
      syncProgressDom();
    });
    const unsubBattery = ipcClient.subscribe('sensor:battery', (b) => {
      setBattery(b);
    });
    const unsubAudio = ipcClient.subscribe('sensor:audio', (a: AudioSensorPayload) => {
      const src = Array.isArray(a.bars) && a.bars.length > 0 ? a.bars : [];
      const isDirect17 = src.length === WAVE_BAR_COUNT;
      const lastSrcIdx = Math.max(0, src.length - 1);

      // 1-to-1 faithful rendering of backend's 17 logarithmic FFT frequency bands (no envelope/mirror/sine)
      for (let i = 0; i < WAVE_BAR_COUNT; i++) {
        const el = waveBarRefs.current[i];
        if (!el) continue;

        let target = 0;
        if (!a.isMuted && src.length > 0) {
          if (isDirect17) {
            target = Math.max(0, Math.min(1, src[i] ?? 0));
          } else {
            const u = (i / (WAVE_BAR_COUNT - 1)) * lastSrcIdx;
            const lo = Math.floor(u);
            const hi = Math.min(lastSrcIdx, lo + 1);
            const frac = u - lo;
            target = Math.max(0, Math.min(1, (src[lo] ?? 0) * (1 - frac) + (src[hi] ?? 0) * frac));
          }
        }

        const prev = waveLevelsRef.current[i];
        const next = target > prev ? prev + (target - prev) * 0.72 : prev + (target - prev) * 0.34;
        const clamped = next < 0.006 ? 0 : next;
        waveLevelsRef.current[i] = clamped;

        const h = WAVE_MIN_PX + clamped * (WAVE_MAX_PX - WAVE_MIN_PX);
        el.style.height = `${h.toFixed(1)}px`;
        el.style.opacity = a.isMuted ? '0.26' : (0.34 + 0.66 * clamped).toFixed(2);
      }

      setAudioStatic((prev) => {
        const nextVol = Math.round(Math.max(0, Math.min(1, a.volume)) * 100) / 100;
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
      unsubTrack();
      unsubPlayback();
      unsubBattery();
      unsubAudio();
    };
  }, [syncProgressDom]);

  // Extract retro-matte duotone palette from locally cached album artwork.
  // Keep previous soft palette during the brief ~0.3s track-switch window while new cover downloads
  // (only reset to warm charcoal default when !track.hasSong) so the card never flashes gray.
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

  // Measure title overflow for gentle marquee
  useEffect(() => {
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
  }, [track.title, track.hasSong]);

  // 60 FPS smooth progress bar when playing; stops rAF completely when idle or paused
  useEffect(() => {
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
  }, [track.hasSong, isPaused, syncProgressDom]);

  const songCfg = config?.widgets?.song;
  const isUnlocked = songCfg ? !songCfg.locked : false;
  const isDraggable = isUnlocked || altInteractive;
  const cardStyle = config?.general?.cardStyle;
  const cardStyleClass =
    cardStyle === 'apple'
      ? ' bento-style-apple'
      : cardStyle === 'matte'
      ? ' bento-style-matte'
      : '';

  const rootStyle = useMemo<React.CSSProperties>(() => {
    return {
      '--np-surface': palette.surface,
      '--np-accent': palette.accent,
      '--np-text': palette.text,
      '--np-subtext': palette.subtext,
      '--np-track': palette.track,
      '--np-glow': palette.glow,
    } as React.CSSProperties;
  }, [palette]);

  const handleMouseDown = (e: React.MouseEvent) => {
    if (e.button !== 0) return;
    e.preventDefault();
    ipcClient.send('window:startDrag', { widgetId: 'song' });
  };

  const volPercent = Math.round(audioStatic.volume * 100);
  const showBattery = battery.available && battery.percent >= 0 && battery.percent <= 100;
  const batteryDotColor = showBattery ? getBatteryDotColor(battery.percent) : '#7bc89c';
  const useSpeakerIcon = !showBattery && isSpeakerDevice(audioStatic.deviceName);
  const fallbackStatusLabel = useSpeakerIcon ? '扬声器' : '已连接';
  const hasCover = track.hasSong && Boolean(track.coverUrl);
  const coverIsReady = hasCover && coverLoadedUrl === track.coverUrl;

  const marqueeDurationSec =
    titleOverflowPx > 0 ? Math.max(7, Math.min(18, titleOverflowPx / 20 + 4.5)) : 0;

  return (
    <div
      className={`bento-root${cardStyleClass}${isDraggable ? ' is-draggable' : ''}`}
      style={rootStyle}
      onMouseDown={handleMouseDown}
      onContextMenu={(e) => e.preventDefault()}
    >
      {/* Top Main Row (110px tall, 8px transparent gap between cover & 2x2 grid) */}
      <div className="bento-top-row">
        {/* Block 1: Top-Left 110x110 Square Album Cover */}
        <div className={`bento-cover-block ${track.hasSong && isPaused ? 'is-paused' : ''}`}>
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
                <Disc3 size={34} strokeWidth={1.6} className={isPaused ? '' : 'bento-disc-spin'} />
              ) : (
                <Music2 size={32} strokeWidth={1.6} />
              )}
            </div>
          )}

          {isDraggable && (
            <div className="bento-drag-tag">{isUnlocked ? '拖动位置' : 'Alt 拖动'}</div>
          )}
        </div>

        {/* Right 2x2 Staggered Bento Grid (1fr 122px × 62px 40px, gap 8px) */}
        <div className="bento-grid">
          {/* Block 2: Mid-Top Pure Song Title & Artist (~305x62) */}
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
                  <span className="bento-artist-text">{track.author || '未知歌手'}</span>
                  {isPaused && <span className="bento-pause-tag">暂停</span>}
                </div>
              </>
            ) : (
              <>
                <div className="bento-title-text is-idle">等待音乐播放</div>
                <div className="bento-artist-text">播放后自动同步专辑配色与歌词</div>
              </>
            )}
          </div>

          {/* Block 3: Top-Right Independent Headphone Battery Card (122x62) */}
          <div className="bento-battery-block" title={audioStatic.deviceName}>
            <div className="bento-bat-top-row">
              <span className="bento-device-icon">
                {useSpeakerIcon ? (
                  <svg viewBox="0 0 20 18" width="14" height="13" fill="none">
                    <path
                      d="M3 6.5H6.2L10.5 3V15L6.2 11.5H3C2.45 11.5 2 11.05 2 10.5V7.5C2 6.95 2.45 6.5 3 6.5Z"
                      stroke="currentColor"
                      strokeWidth="1.6"
                      strokeLinejoin="round"
                    />
                    <path
                      d="M13.6 6.2C14.8 7.4 14.8 10.6 13.6 11.8"
                      stroke="currentColor"
                      strokeWidth="1.6"
                      strokeLinecap="round"
                    />
                    <path
                      d="M16.1 4.2C18.1 6.4 18.1 11.6 16.1 13.8"
                      stroke="currentColor"
                      strokeWidth="1.5"
                      strokeLinecap="round"
                      opacity="0.72"
                    />
                  </svg>
                ) : (
                  <svg viewBox="0 0 18 16" width="14" height="13" fill="none">
                    <path
                      d="M3 10.4A6 6 0 0 1 15 10.4"
                      stroke="currentColor"
                      strokeWidth="1.65"
                      strokeLinecap="round"
                    />
                    <rect x="1.8" y="8.6" width="3" height="5.8" rx="1.4" fill="currentColor" />
                    <rect x="13.2" y="8.6" width="3" height="5.8" rx="1.4" fill="currentColor" />
                  </svg>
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

            <div className="bento-bat-device-name">{audioStatic.shortName || '音频设备'}</div>
          </div>

          {/* Block 4: Mid-Bottom Time + 17-Bar Centered Symmetric Soundwave (~305x40) */}
          <div className="bento-wave-block">
            <span ref={elapsedTextRef} className="bento-time-text">
              00:00
            </span>

            <div className="bento-wave-bars">
              {Array.from({ length: WAVE_BAR_COUNT }).map((_, i) => (
                <div
                  key={i}
                  ref={(el) => {
                    waveBarRefs.current[i] = el;
                  }}
                  className={`bento-wave-bar ${audioStatic.isMuted ? 'is-muted' : ''}`}
                  style={{ height: `${WAVE_MIN_PX}px` }}
                />
              ))}
            </div>

            <span className="bento-time-text">
              {track.hasSong && durationMs > 0 ? formatMs(durationMs) : '--:--'}
            </span>
          </div>

          {/* Block 5: Bottom-Right Independent Live Volume Capsule (122x40) */}
          <div className="bento-volume-block">
            <span className={`bento-vol-icon ${audioStatic.isMuted ? 'is-muted' : ''}`}>
              <svg viewBox="0 0 20 18" width="13" height="12" fill="none">
                <path
                  d="M3 6.5H6.2L10.4 3.2V14.8L6.2 11.5H3C2.45 11.5 2 11.05 2 10.5V7.5C2 6.95 2.45 6.5 3 6.5Z"
                  stroke="currentColor"
                  strokeWidth="1.6"
                  strokeLinejoin="round"
                />
                {!audioStatic.isMuted ? (
                  <>
                    <path
                      d="M13.3 6.3C14.5 7.5 14.5 10.5 13.3 11.7"
                      stroke="currentColor"
                      strokeWidth="1.6"
                      strokeLinecap="round"
                    />
                    <path
                      d="M15.7 4.4C17.6 6.5 17.6 11.5 15.7 13.6"
                      stroke="currentColor"
                      strokeWidth="1.5"
                      strokeLinecap="round"
                      opacity="0.7"
                    />
                  </>
                ) : (
                  <path
                    d="M2.2 2.2L17.4 15.4"
                    stroke="currentColor"
                    strokeWidth="1.8"
                    strokeLinecap="round"
                  />
                )}
              </svg>
            </span>

            <div className="bento-vol-track">
              <div
                className={`bento-vol-fill ${audioStatic.isMuted ? 'is-muted' : ''}`}
                style={{ width: `${Math.max(0, Math.min(100, volPercent))}%` }}
              />
            </div>

            <span className={`bento-vol-pct ${audioStatic.isMuted ? 'is-muted' : ''}`}>
              {audioStatic.isMuted ? '静音' : `${volPercent}%`}
            </span>
          </div>
        </div>
      </div>

      {/* Block 6: Full-Width Independent Pill Progress Bar (7px height, 8px transparent gap above) */}
      <div className="bento-progress-block">
        <div ref={progressFillRef} className="bento-progress-fill" />
      </div>
    </div>
  );
};
