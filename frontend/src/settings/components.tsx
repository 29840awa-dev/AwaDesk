import React from 'react';

export const SectionCard: React.FC<{
  title: string;
  subtitle?: string;
  icon?: React.ReactNode;
  right?: React.ReactNode;
  children: React.ReactNode;
}> = ({ title, subtitle, icon, right, children }) => (
  <section className="st-card">
    <div className="st-card-header">
      <div>
        <div className="st-card-title-wrap">
          {icon}
          <h2 className="st-card-title">{title}</h2>
        </div>
        {subtitle && <p className="st-card-sub">{subtitle}</p>}
      </div>
      {right}
    </div>
    <div className="st-divider" />
    {children}
  </section>
);

export const SettingRow: React.FC<{
  title: string;
  description?: string;
  children: React.ReactNode;
}> = ({ title, description, children }) => (
  <div className="st-row">
    <div className="st-row-label">
      <div className="st-row-title">{title}</div>
      {description && <div className="st-row-desc">{description}</div>}
    </div>
    <div className="st-row-control">{children}</div>
  </div>
);

export const ToggleSwitch: React.FC<{
  checked: boolean;
  onChange: (next: boolean) => void;
  ariaLabel?: string;
}> = ({ checked, onChange, ariaLabel }) => (
  <button
    type="button"
    role="switch"
    aria-checked={checked}
    aria-label={ariaLabel}
    className={`st-switch ${checked ? 'is-on' : ''}`}
    onClick={() => onChange(!checked)}
  >
    <span className="st-switch-thumb" />
  </button>
);

export interface SegmentedOption<T extends string> {
  value: T;
  label: string;
}

export function SegmentedControl<T extends string>({
  value,
  options,
  onChange,
}: {
  value: T;
  options: SegmentedOption<T>[];
  onChange: (next: T) => void;
}) {
  return (
    <div className="st-seg">
      {options.map((opt) => (
        <button
          key={opt.value}
          type="button"
          className={`st-seg-btn ${opt.value === value ? 'is-active' : ''}`}
          onClick={() => onChange(opt.value)}
        >
          {opt.label}
        </button>
      ))}
    </div>
  );
}

export const SliderRow: React.FC<{
  title: string;
  description?: string;
  value: number;
  min: number;
  max: number;
  step: number;
  formatValue: (v: number) => string;
  onChange: (next: number) => void;
}> = ({ title, description, value, min, max, step, formatValue, onChange }) => (
  <SettingRow title={title} description={description}>
    <div className="st-slider-wrap">
      <input
        type="range"
        className="st-slider"
        min={min}
        max={max}
        step={step}
        value={value}
        onChange={(e) => onChange(Number(e.target.value))}
      />
      <span className="st-slider-val">{formatValue(value)}</span>
    </div>
  </SettingRow>
);

export function rgbaToHexAndAlpha(colorStr: string, fallbackHex = '#ffffff'): { hex: string; alpha: number } {
  const m = colorStr.match(/rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)(?:\s*,\s*([\d.]+))?\s*\)/i);
  if (m) {
    const r = Math.max(0, Math.min(255, Number(m[1])));
    const g = Math.max(0, Math.min(255, Number(m[2])));
    const b = Math.max(0, Math.min(255, Number(m[3])));
    const a = m[4] !== undefined ? Math.max(0, Math.min(1, Number(m[4]))) : 1;
    const hex = '#' + [r, g, b].map((n) => n.toString(16).padStart(2, '0')).join('');
    return { hex, alpha: a };
  }
  if (/^#[0-9a-f]{6}$/i.test(colorStr.trim())) {
    return { hex: colorStr.trim(), alpha: 1 };
  }
  return { hex: fallbackHex, alpha: 1 };
}

export function hexAndAlphaToRgba(hex: string, alpha: number): string {
  const clean = hex.replace('#', '');
  const r = parseInt(clean.slice(0, 2), 16) || 0;
  const g = parseInt(clean.slice(2, 4), 16) || 0;
  const b = parseInt(clean.slice(4, 6), 16) || 0;
  const a = Math.round(Math.max(0, Math.min(1, alpha)) * 100) / 100;
  return `rgba(${r}, ${g}, ${b}, ${a})`;
}
