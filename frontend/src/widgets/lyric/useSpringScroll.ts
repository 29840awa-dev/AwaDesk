import { useEffect, useRef } from 'react';

export interface StaggeredSpringOptions {
  enabled: boolean;
  stiffness?: number;
  damping?: number;
  mass?: number;
  staggerMs?: number;
  maxStaggerMs?: number;
  visibleRadius?: number;
}

interface LineSpringState {
  currentY: number;
  velocity: number;
  activeTargetY: number;
  pendingTargetY: number;
  startAtMs: number;
}

/**
 * Apple Music / AMLL top-down staggered per-line spring cascade driver.
 *
 * Key timing fix: in React, `activeIndex` updates on Render 1 while `targetY`
 * is measured in `useLayoutEffect` and committed on Render 2. We therefore latch
 * `pendingCascade` when `activeIndex` changes, and only consume it to assign
 * staggered `startAtMs` delays once `targetY` actually moves (> 0.5px).
 */
export function useSpringScroll(
  lineRefs: React.MutableRefObject<(HTMLDivElement | null)[]>,
  interludeWrapRefs: React.MutableRefObject<Record<number, HTMLDivElement | null>>,
  targetY: number,
  activeIndex: number,
  interludeAfterIndex: number | null,
  lineCount: number,
  docVersion: number,
  options: StaggeredSpringOptions
): void {
  const statesRef = useRef<LineSpringState[]>([]);
  const metaRef = useRef({
    initialized: false,
    lastDocVersion: -1,
    lastActiveIndex: -1,
    lastInterludeAfterIndex: null as number | null,
    lastTargetY: 0,
    pendingCascade: false,
    cascadeDirection: 1 as 1 | -1,
    focusIndex: 0,
    interludeAfterIndex: null as number | null,
    rafId: 0,
    lastFrameMs: 0,
    stiffness: options.stiffness ?? 82,
    damping: options.damping ?? 13.8,
    mass: options.mass ?? 1.0,
    visibleRadius: options.visibleRadius ?? 10,
  });

  metaRef.current.stiffness = options.stiffness ?? 82;
  metaRef.current.damping = options.damping ?? 13.8;
  metaRef.current.mass = options.mass ?? 1.0;
  metaRef.current.visibleRadius = options.visibleRadius ?? 10;

  useEffect(() => {
    const meta = metaRef.current;

    const applyInterludeTransforms = () => {
      const wraps = interludeWrapRefs.current;
      const states = statesRef.current;
      if (!wraps || states.length === 0) return;

      for (const key in wraps) {
        const wrap = wraps[key];
        if (!wrap) continue;
        const slotIdx = Number(key);
        const followIdx =
          slotIdx < 0 ? 0 : Math.min(states.length - 1, slotIdx);
        const followState = states[followIdx];
        if (followState) {
          wrap.style.transform = `translate3d(0, ${followState.currentY.toFixed(2)}px, 0)`;
        }
      }
    };

    if (lineCount <= 0) {
      if (meta.rafId) {
        cancelAnimationFrame(meta.rafId);
        meta.rafId = 0;
      }
      statesRef.current = [];
      meta.initialized = false;
      meta.lastActiveIndex = -1;
      meta.lastInterludeAfterIndex = null;
      meta.lastTargetY = 0;
      meta.pendingCascade = false;
      meta.interludeAfterIndex = null;
      return;
    }

    const focusIndex = Math.max(0, Math.min(lineCount - 1, activeIndex >= 0 ? activeIndex : 0));
    meta.focusIndex = focusIndex;
    meta.interludeAfterIndex = interludeAfterIndex;

    const isNewDoc = docVersion !== meta.lastDocVersion;
    const needsSnapInit = !meta.initialized || isNewDoc || statesRef.current.length !== lineCount;

    if (needsSnapInit) {
      if (meta.rafId) {
        cancelAnimationFrame(meta.rafId);
        meta.rafId = 0;
      }
      const fresh: LineSpringState[] = new Array(lineCount);
      for (let i = 0; i < lineCount; i++) {
        fresh[i] = {
          currentY: targetY,
          velocity: 0,
          activeTargetY: targetY,
          pendingTargetY: targetY,
          startAtMs: 0,
        };
        const el = lineRefs.current[i];
        if (el) {
          el.style.transform = `translate3d(0, ${targetY.toFixed(2)}px, 0)`;
        }
      }
      statesRef.current = fresh;
      meta.initialized = true;
      meta.lastDocVersion = docVersion;
      meta.lastActiveIndex = activeIndex;
      meta.lastInterludeAfterIndex = interludeAfterIndex;
      meta.lastTargetY = targetY;
      meta.pendingCascade = false;
      applyInterludeTransforms();
      return;
    }

    const states = statesRef.current;

    if (!options.enabled) {
      if (meta.rafId) {
        cancelAnimationFrame(meta.rafId);
        meta.rafId = 0;
      }
      for (let i = 0; i < lineCount; i++) {
        const st = states[i];
        st.currentY = targetY;
        st.velocity = 0;
        st.activeTargetY = targetY;
        st.pendingTargetY = targetY;
        st.startAtMs = 0;
        const el = lineRefs.current[i];
        if (el) {
          el.style.transform = `translate3d(0, ${targetY.toFixed(2)}px, 0)`;
        }
      }
      meta.lastActiveIndex = activeIndex;
      meta.lastInterludeAfterIndex = interludeAfterIndex;
      meta.lastTargetY = targetY;
      meta.pendingCascade = false;
      applyInterludeTransforms();
      return;
    }

    // Latch cascade request when activeIndex or interludeAfterIndex changes (Render 1)
    let activeChanged = false;
    if (activeIndex !== meta.lastActiveIndex) {
      meta.cascadeDirection = activeIndex >= meta.lastActiveIndex ? 1 : -1;
      meta.pendingCascade = true;
      meta.lastActiveIndex = activeIndex;
      activeChanged = true;
    }

    if (interludeAfterIndex !== meta.lastInterludeAfterIndex) {
      if (!activeChanged) {
        meta.cascadeDirection = 1;
      }
      meta.pendingCascade = true;
      meta.lastInterludeAfterIndex = interludeAfterIndex;
    }

    // Wait until targetY actually updates (Render 2 after useLayoutEffect measures offsetTop)
    if (Math.abs(targetY - meta.lastTargetY) <= 0.5) {
      applyInterludeTransforms();
      return;
    }

    const useCascade = meta.pendingCascade;
    meta.pendingCascade = false;
    meta.lastTargetY = targetY;

    const now = performance.now();
    const staggerMs = options.staggerMs ?? 55;
    const maxStaggerMs = options.maxStaggerMs ?? 380;
    const visibleRadius = meta.visibleRadius;
    const topAnchor = Math.max(0, focusIndex - 3);
    const bottomAnchor = Math.min(lineCount - 1, focusIndex + 3);

    for (let i = 0; i < lineCount; i++) {
      const st = states[i];
      if (Math.abs(i - focusIndex) > visibleRadius) {
        st.currentY = targetY;
        st.velocity = 0;
        st.activeTargetY = targetY;
        st.pendingTargetY = targetY;
        st.startAtMs = 0;
        const el = lineRefs.current[i];
        if (el) {
          el.style.transform = `translate3d(0, ${targetY.toFixed(2)}px, 0)`;
        }
        continue;
      }

      // Top-down silk cascade when advancing forward (old upper lines lift away first,
      // then active line glides into center, then lower lines follow in wave order);
      // reverse bottom-up cascade when jumping backward.
      let delay = 0;
      if (useCascade) {
        const rank =
          meta.cascadeDirection >= 0
            ? Math.max(0, i - topAnchor)
            : Math.max(0, bottomAnchor - i);
        delay = Math.min(maxStaggerMs, rank * staggerMs);
      }

      if (delay <= 0) {
        st.activeTargetY = targetY;
        st.pendingTargetY = targetY;
        st.startAtMs = 0;
      } else {
        st.pendingTargetY = targetY;
        st.startAtMs = now + delay;
      }
    }

    applyInterludeTransforms();

    if (meta.rafId) return; // Shared rAF loop already active

    meta.lastFrameMs = now;

    const step = (frameNow: number) => {
      const dt = Math.min(0.032, Math.max(0.001, (frameNow - meta.lastFrameMs) / 1000));
      meta.lastFrameMs = frameNow;

      const list = statesRef.current;
      const count = list.length;
      if (count === 0) {
        meta.rafId = 0;
        return;
      }

      const startIdx = Math.max(0, meta.focusIndex - meta.visibleRadius);
      const endIdx = Math.min(count - 1, meta.focusIndex + meta.visibleRadius);
      const kSpring = meta.stiffness;
      const cDamp = meta.damping;
      const mMass = meta.mass;

      let anyMoving = false;

      for (let i = startIdx; i <= endIdx; i++) {
        const st = list[i];

        if (st.startAtMs > 0) {
          if (frameNow >= st.startAtMs) {
            st.activeTargetY = st.pendingTargetY;
            st.startAtMs = 0;
          } else {
            anyMoving = true;
          }
        }

        const displacement = st.currentY - st.activeTargetY;
        const settled = Math.abs(displacement) < 0.14 && Math.abs(st.velocity) < 0.30;

        if (!settled) {
          const accel = (-kSpring * displacement - cDamp * st.velocity) / mMass;
          st.velocity += accel * dt;
          st.currentY += st.velocity * dt;
          anyMoving = true;
        } else if (st.currentY !== st.activeTargetY || st.velocity !== 0) {
          st.currentY = st.activeTargetY;
          st.velocity = 0;
        }

        const el = lineRefs.current[i];
        if (el) {
          el.style.transform = `translate3d(0, ${st.currentY.toFixed(2)}px, 0)`;
        }
      }

      applyInterludeTransforms();

      if (anyMoving) {
        meta.rafId = requestAnimationFrame(step);
      } else {
        meta.rafId = 0;
      }
    };

    meta.rafId = requestAnimationFrame(step);
  }, [
    targetY,
    activeIndex,
    interludeAfterIndex,
    lineCount,
    docVersion,
    options.enabled,
    options.stiffness,
    options.damping,
    options.mass,
    options.staggerMs,
    options.maxStaggerMs,
    options.visibleRadius,
    lineRefs,
    interludeWrapRefs,
  ]);

  useEffect(() => {
    const meta = metaRef.current;
    return () => {
      if (meta.rafId) {
        cancelAnimationFrame(meta.rafId);
        meta.rafId = 0;
      }
    };
  }, []);
}
