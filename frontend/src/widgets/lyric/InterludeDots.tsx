import React, { useImperativeHandle, useRef } from 'react';

export interface InterludeDotsHandle {
  setProgress: (progress: number, isPaused: boolean) => void;
}

interface InterludeDotsProps {
  visible: boolean;
  align: 'left' | 'center' | 'right';
  vertical?: boolean;
}

export const InterludeDots = React.forwardRef<InterludeDotsHandle, InterludeDotsProps>(
  ({ visible, align, vertical = false }, ref) => {
    const dotRefs = useRef<(HTMLSpanElement | null)[]>([null, null, null]);
    const verticalRef = useRef(vertical);
    verticalRef.current = vertical;

    useImperativeHandle(ref, () => ({
      setProgress(progress: number, isPaused: boolean) {
        const clamped = Math.max(0, Math.min(1, progress));
        const nowSec = performance.now() / 1000;

        // Smoothly contract scale over the final 12% of the interlude to bridge into CSS fade-out
        const tailRaw = clamped > 0.88 ? (clamped - 0.88) / 0.12 : 0;
        const tailEase = tailRaw * tailRaw * (3 - 2 * tailRaw);
        const tailScale = 1 - tailEase * 0.28;
        const tailOpacity = 1 - tailEase * 0.24;
        const motionDamp = 1 - tailEase;
        const isVert = verticalRef.current;

        for (let i = 0; i < 3; i++) {
          const el = dotRefs.current[i];
          if (!el) continue;
          const segStart = i / 3;
          const segEnd = (i + 1) / 3;
          const localRaw = Math.max(0, Math.min(1, (clamped - segStart) / (segEnd - segStart)));
          // Smoothstep easing for gentle per-dot illumination
          const local = localRaw * localRaw * (3 - 2 * localRaw);

          const breathe = isPaused
            ? 0
            : Math.sin(nowSec * 2.7 - i * 0.85) * 0.09 * (0.35 + local * 0.65) * motionDamp;
          const floatDelta = isPaused
            ? 0
            : Math.sin(nowSec * 2.1 - i * 0.9) * 1.2 * (0.4 + local * 0.6) * motionDamp;

          const scale = (0.76 + local * 0.30 + breathe) * tailScale;
          const opacity = (0.26 + local * 0.72) * tailOpacity;

          el.style.transform = isVert
            ? `translate3d(${floatDelta.toFixed(2)}px, 0, 0) scale(${scale.toFixed(3)})`
            : `translate3d(0, ${floatDelta.toFixed(2)}px, 0) scale(${scale.toFixed(3)})`;
          el.style.opacity = opacity.toFixed(3);
        }
      },
    }));

    const justify =
      align === 'left' ? 'flex-start' : align === 'right' ? 'flex-end' : 'center';
    const transformOrigin = vertical
      ? align === 'left'
        ? 'center top'
        : align === 'right'
          ? 'center bottom'
          : 'center center'
      : align === 'left'
        ? 'left center'
        : align === 'right'
          ? 'right center'
          : 'center center';

    return (
      <div
        className={`interlude-dots-wrap ${vertical ? 'is-vertical' : ''} ${visible ? 'is-visible' : ''}`}
        style={{ justifyContent: justify, transformOrigin }}
        aria-hidden={!visible}
      >
        {[0, 1, 2].map((i) => (
          <span
            key={i}
            ref={(el) => {
              dotRefs.current[i] = el;
            }}
            className="interlude-dot"
          />
        ))}
      </div>
    );
  }
);

InterludeDots.displayName = 'InterludeDots';
