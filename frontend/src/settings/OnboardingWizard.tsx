import React, { useMemo, useState } from 'react';
import {
  ArrowLeft,
  ArrowRight,
  Check,
  Keyboard,
  Languages,
  LayoutGrid,
  Play,
  SkipBack,
  SkipForward,
  Sparkles,
} from 'lucide-react';
import type { AppConfig, LyricStyleConfig, TopCardMode } from '../bridge/types';
import {
  buildLyricPresetPatch,
  isLyricPresetActive,
  LYRIC_STYLE_PRESETS,
  resolvePresetFont,
} from './lyricPresets';

interface OnboardingWizardProps {
  config: AppConfig;
  installedFonts: string[];
  onUpdateConfig: (mutator: (draft: AppConfig) => void, debounce?: boolean) => void;
  onFinish: () => void;
}

type WizardStep = 0 | 1 | 2;
type CardMaterialStyle = 'matte' | 'obsidian' | 'apple';
type SublineHabitId = 'clear' | 'ambient' | 'roma' | 'both';

const STEP_META: ReadonlyArray<{ title: string; shortLabel: string }> = [
  { title: '选择顶部卡片形态', shortLabel: '顶部形态' },
  { title: '选择歌词风格预设', shortLabel: '歌词预设' },
  { title: '外语阅读与快捷操作', shortLabel: '翻译与捷径' },
];

const CARD_STYLES: ReadonlyArray<{ id: CardMaterialStyle; label: string }> = [
  { id: 'matte', label: '经典哑光' },
  { id: 'obsidian', label: '黑金微光' },
  { id: 'apple', label: '原生苹果' },
];

const ALIGN_LABEL: Record<LyricStyleConfig['textAlign'], string> = {
  left: '左对齐',
  center: '居中',
  right: '右对齐',
};

const VERTICAL_ALIGN_LABEL: Record<LyricStyleConfig['textAlign'], string> = {
  left: '顶齐',
  center: '居中',
  right: '底齐',
};

const SIZE_LABEL: Record<LyricStyleConfig['fontSize'], string> = {
  extraSmall: '特小',
  small: '小',
  medium: '中',
  large: '大',
};

interface SublineHabitOption {
  id: SublineHabitId;
  title: string;
  badge: string;
  desc: string;
  sampleMain: string;
  sampleRoma?: string;
  sampleTrans?: string;
  sampleSubScale: 'large' | 'small';
  sampleSubOpacity: number;
  apply: (lyric: LyricStyleConfig) => void;
  isActive: (lyric: LyricStyleConfig) => boolean;
}

const SUBLINE_HABITS: readonly SublineHabitOption[] = [
  {
    id: 'clear',
    title: '清晰实用（推荐）',
    badge: '番剧高可读',
    desc: '中文翻译模式 · 74% 字号 + 90% 透明度，主副行清晰好读',
    sampleMain: 'くれた知らない名前のお花',
    sampleTrans: '送了我不知名的花朵',
    sampleSubScale: 'large',
    sampleSubOpacity: 0.94,
    apply: (lyric) => {
      lyric.subLineMode = 'translation';
      lyric.showTranslation = true;
      lyric.subLineFontSize = 0.74;
      lyric.subLineOpacity = 0.9;
    },
    isActive: (lyric) => {
      const mode = lyric.subLineMode ?? (lyric.showTranslation ? 'translation' : 'off');
      return mode === 'translation' && lyric.subLineFontSize >= 0.68 && lyric.subLineOpacity >= 0.79;
    },
  },
  {
    id: 'ambient',
    title: '克制氛围',
    badge: '主次留白',
    desc: '中文翻译模式 · 62% 字号 + 68% 透明度，突出原词留白感',
    sampleMain: 'くれた知らない名前のお花',
    sampleTrans: '送了我不知名的花朵',
    sampleSubScale: 'small',
    sampleSubOpacity: 0.68,
    apply: (lyric) => {
      lyric.subLineMode = 'translation';
      lyric.showTranslation = true;
      lyric.subLineFontSize = 0.62;
      lyric.subLineOpacity = 0.68;
    },
    isActive: (lyric) => {
      const mode = lyric.subLineMode ?? (lyric.showTranslation ? 'translation' : 'off');
      return mode === 'translation' && (lyric.subLineFontSize < 0.68 || lyric.subLineOpacity < 0.79);
    },
  },
  {
    id: 'roma',
    title: '音译跟唱',
    badge: '罗马音常驻',
    desc: '仅显示音译罗马音 · 全行可见，听日韩外语歌轻松跟着唱',
    sampleMain: 'くれた知らない名前のお花',
    sampleRoma: 'ku re ta shi ra na i na ma e no o ha na',
    sampleSubScale: 'small',
    sampleSubOpacity: 0.86,
    apply: (lyric) => {
      lyric.subLineMode = 'romanization';
      lyric.showTranslation = true;
      lyric.romaOnlyActiveLine = false;
    },
    isActive: (lyric) => {
      const mode = lyric.subLineMode ?? (lyric.showTranslation ? 'translation' : 'off');
      return mode === 'romanization' && !lyric.romaOnlyActiveLine;
    },
  },
  {
    id: 'both',
    title: '译+音全开',
    badge: '清爽双副行',
    desc: '翻译常驻 + 仅当前行淡入音译，兼顾理解与跟唱且不杂乱',
    sampleMain: 'くれた知らない名前のお花',
    sampleRoma: 'ku re ta shi ra na i na ma e',
    sampleTrans: '送了我不知名的花朵',
    sampleSubScale: 'small',
    sampleSubOpacity: 0.88,
    apply: (lyric) => {
      lyric.subLineMode = 'both';
      lyric.showTranslation = true;
      lyric.romaOnlyActiveLine = true;
    },
    isActive: (lyric) => {
      const mode = lyric.subLineMode ?? (lyric.showTranslation ? 'translation' : 'off');
      return mode === 'both' && Boolean(lyric.romaOnlyActiveLine);
    },
  },
];

export const OnboardingWizard: React.FC<OnboardingWizardProps> = ({
  config,
  installedFonts,
  onUpdateConfig,
  onFinish,
}) => {
  const [step, setStep] = useState<WizardStep>(0);

  const topCardMode: TopCardMode =
    config.general.topCardMode === 'island' ? 'island' : 'bento';
  const cardStyle: CardMaterialStyle =
    config.general.cardStyle === 'apple'
      ? 'apple'
      : config.general.cardStyle === 'matte'
      ? 'matte'
      : 'obsidian';

  const presetItems = useMemo(
    () =>
      LYRIC_STYLE_PRESETS.map((preset) => {
        const resolvedFont = resolvePresetFont(preset.preferredFonts, installedFonts);
        return {
          preset,
          resolvedFont,
          active: isLyricPresetActive(config.lyric, preset, resolvedFont),
        };
      }),
    [
      installedFonts,
      config.lyric.layoutMode,
      config.lyric.fontSize,
      config.lyric.textAlign,
      config.lyric.boldEnabled,
      config.lyric.blurEffectEnabled,
      config.lyric.primaryFont,
    ]
  );

  const selectTopCardMode = (mode: TopCardMode) => {
    onUpdateConfig((d) => {
      d.general.topCardMode = mode;
    });
  };

  const selectBentoStyle = (style: CardMaterialStyle) => {
    onUpdateConfig((d) => {
      d.general.topCardMode = 'bento';
      d.general.cardStyle = style;
    });
  };

  const handlePrev = () => {
    setStep((prev) => (prev > 0 ? ((prev - 1) as WizardStep) : prev));
  };

  const handleNext = () => {
    if (step < 2) {
      setStep((prev) => (prev + 1) as WizardStep);
    } else {
      onFinish();
    }
  };

  return (
    <div className="ob-shell">
      {/* Top Header with Brand, 3-Step Indicator & Skip */}
      <header className="ob-header">
        <div className="ob-brand">
          <div className="st-brand-mark" aria-hidden="true">
            <span className="st-brand-bar" style={{ height: 8 }} />
            <span className="st-brand-bar" style={{ height: 15 }} />
            <span className="st-brand-bar" style={{ height: 10 }} />
          </div>
          <div>
            <div className="st-brand-title">AwaDesk</div>
            <div className="st-brand-sub">30 秒快速上手向导</div>
          </div>
        </div>

        <nav className="ob-stepper" aria-label="向导进度">
          {STEP_META.map((item, idx) => {
            const isCurrent = idx === step;
            const isDone = idx < step;
            return (
              <React.Fragment key={item.shortLabel}>
                <button
                  type="button"
                  className={`ob-step-pill ${isCurrent ? 'is-current' : ''} ${
                    isDone ? 'is-done' : ''
                  }`}
                  onClick={() => setStep(idx as WizardStep)}
                >
                  <span className="ob-step-num">
                    {isDone ? <Check size={11} /> : idx + 1}
                  </span>
                  <span>{item.shortLabel}</span>
                </button>
                {idx < STEP_META.length - 1 && (
                  <span
                    className={`ob-step-connector ${idx < step ? 'is-done' : ''}`}
                    aria-hidden="true"
                  />
                )}
              </React.Fragment>
            );
          })}
        </nav>

        <button type="button" className="st-btn st-btn-sm ob-skip-btn" onClick={onFinish}>
          跳过向导
        </button>
      </header>

      {/* Main Centered Step Body */}
      <div className="ob-scroll">
        <div className="ob-container">
          {step === 0 && (
            <section className="ob-step-panel" aria-label="第一步：选择顶部卡片形态">
              <div className="ob-heading">
                <span className="st-badge st-badge-gold">
                  <LayoutGrid size={11} />
                  STEP 1 / 3 · 实时同步桌面
                </span>
                <h1 className="ob-title">挑一种喜欢的顶部卡片形态</h1>
                <p className="ob-subtitle">
                  点击下方卡片即可立即在桌面看到实际效果，之后也可随时在设置中心或托盘菜单切换
                </p>
              </div>

              <div className="ob-mode-grid">
                {/* Bento Card Option */}
                <div
                  role="button"
                  tabIndex={0}
                  aria-pressed={topCardMode === 'bento'}
                  className={`ob-mode-card ${topCardMode === 'bento' ? 'is-active' : ''}`}
                  onClick={() => selectTopCardMode('bento')}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter' || e.key === ' ') {
                      e.preventDefault();
                      selectTopCardMode('bento');
                    }
                  }}
                >
                  <div className="ob-mode-card-head">
                    <div className="ob-mode-title">常驻 Bento 卡片</div>
                    {topCardMode === 'bento' ? (
                      <span className="st-badge st-badge-gold">
                        <Check size={11} />
                        当前已选
                      </span>
                    ) : (
                      <span className="st-badge">经典常驻</span>
                    )}
                  </div>

                  {/* Mini Bento Illustration */}
                  <div className={`ob-mockup-stage ob-mockup-bento is-${cardStyle}`} aria-hidden="true">
                    <div className="ob-bento-mock">
                      <div className="ob-bento-art" />
                      <div className="ob-bento-info">
                        <span className="ob-bar-title" />
                        <span className="ob-bar-sub" />
                        <span className="ob-bar-prog" />
                      </div>
                      <div className="ob-bento-audio">
                        <span className="ob-bento-bat">92%</span>
                        <div className="ob-eq-bars">
                          <span style={{ height: 6 }} />
                          <span style={{ height: 13 }} />
                          <span style={{ height: 9 }} />
                          <span style={{ height: 15 }} />
                          <span style={{ height: 7 }} />
                        </div>
                      </div>
                    </div>
                  </div>

                  <p className="ob-mode-desc">
                    固定优雅停靠在桌面一角，封面取色、曲目信息、蓝牙电量与 17 段 WASAPI 声浪一览无余。
                  </p>

                  {/* 3 Material Style Quick Pills */}
                  <div
                    className="ob-material-row"
                    onClick={(e) => e.stopPropagation()}
                  >
                    <span className="ob-material-label">卡片质感</span>
                    <div className="ob-material-pills">
                      {CARD_STYLES.map((item) => {
                        const active = cardStyle === item.id;
                        return (
                          <button
                            key={item.id}
                            type="button"
                            className={`ob-material-pill ${active ? 'is-active' : ''}`}
                            onClick={() => selectBentoStyle(item.id)}
                          >
                            {item.label}
                          </button>
                        );
                      })}
                    </div>
                  </div>
                </div>

                {/* Dynamic Island Option */}
                <div
                  role="button"
                  tabIndex={0}
                  aria-pressed={topCardMode === 'island'}
                  className={`ob-mode-card ${topCardMode === 'island' ? 'is-active' : ''}`}
                  onClick={() => selectTopCardMode('island')}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter' || e.key === ' ') {
                      e.preventDefault();
                      selectTopCardMode('island');
                    }
                  }}
                >
                  <div className="ob-mode-card-head">
                    <div className="ob-mode-title">顶部灵动岛</div>
                    {topCardMode === 'island' ? (
                      <span className="st-badge st-badge-gold">
                        <Check size={11} />
                        当前已选
                      </span>
                    ) : (
                      <span className="st-badge">苹果风胶囊</span>
                    )}
                  </div>

                  {/* Mini Island Illustration */}
                  <div className={`ob-mockup-stage ob-mockup-island is-${cardStyle}`} aria-hidden="true">
                    <div className="ob-island-pill-mock">
                      <span className="ob-island-dot" />
                      <span className="ob-island-text" />
                      <span className="ob-eq-bars is-mini">
                        <span style={{ height: 5 }} />
                        <span style={{ height: 9 }} />
                        <span style={{ height: 6 }} />
                      </span>
                    </div>
                    <div className="ob-island-expanded-mock">
                      <div className="ob-island-exp-top">
                        <span className="ob-island-exp-art" />
                        <span className="ob-island-exp-lines">
                          <span className="ob-bar-title" />
                          <span className="ob-bar-sub" />
                        </span>
                      </div>
                      <div className="ob-island-exp-prog" />
                      <div className="ob-island-exp-controls">
                        <SkipBack size={10} />
                        <span className="ob-island-play-btn">
                          <Play size={9} fill="currentColor" />
                        </span>
                        <SkipForward size={10} />
                      </div>
                    </div>
                  </div>

                  <p className="ob-mode-desc">
                    苹果风轻巧胶囊常驻屏顶不挡视野，切歌与调音自动弹出轻通知，悬停弹簧展开切歌与拖拽进度条。
                  </p>

                  <div className="ob-island-tags">
                    <span className="st-badge">悬停展开切歌</span>
                    <span className="st-badge">拖拽进度条</span>
                    <span className="st-badge">自动轻通知</span>
                  </div>
                </div>
              </div>
            </section>
          )}

          {step === 1 && (
            <section className="ob-step-panel" aria-label="第二步：选择歌词风格预设">
              <div className="ob-heading">
                <span className="st-badge st-badge-gold">
                  <Sparkles size={11} />
                  STEP 2 / 3 · 实时同步桌面歌词
                </span>
                <h1 className="ob-title">选一套称心的歌词视觉风格</h1>
                <p className="ob-subtitle">
                  6 套开箱即用的横/竖排排版预设（4 横 2 竖），自动匹配你本机已安装的最佳字体，点选立即生效
                </p>
              </div>

              <div className="ob-preset-grid">
                {presetItems.map(({ preset, resolvedFont, active }) => {
                  const presetVertical = preset.patch.layoutMode === 'vertical';
                  const alignClass =
                    preset.patch.textAlign === 'left'
                      ? 'is-left'
                      : preset.patch.textAlign === 'right'
                      ? 'is-right'
                      : 'is-center';
                  const weightClass = preset.patch.boldEnabled ? 'is-bold' : 'is-light';
                  const blurClass = preset.patch.blurEffectEnabled ? 'has-blur' : 'no-blur';
                  const sizeClass = `is-${preset.patch.fontSize}`;
                  const tagFontFamily = `"${resolvedFont}", "${preset.fallbackFont}", "Microsoft YaHei UI", sans-serif`;
                  const alignText = presetVertical
                    ? VERTICAL_ALIGN_LABEL[preset.patch.textAlign]
                    : ALIGN_LABEL[preset.patch.textAlign];

                  return (
                    <button
                      key={preset.id}
                      type="button"
                      aria-pressed={active}
                      className={`st-tile st-preset-tile ob-preset-card ${active ? 'is-active' : ''}`}
                      onClick={() =>
                        onUpdateConfig((d) => {
                          Object.assign(d.lyric, buildLyricPresetPatch(preset, installedFonts));
                        })
                      }
                    >
                      <div className="st-tile-title">
                        <span className="st-preset-name-text">{preset.name}</span>
                        {active ? (
                          <span className="st-badge st-badge-gold">
                            <Check size={11} />
                            已应用
                          </span>
                        ) : (
                          <span className="st-badge">{preset.badge}</span>
                        )}
                      </div>

                      <div
                        className={`st-preset-visual ${
                          presetVertical ? 'is-vertical' : ''
                        } ${alignClass} ${weightClass} ${blurClass} ${sizeClass}`}
                        aria-hidden="true"
                      >
                        <span className="st-preset-line is-prev" />
                        <span className="st-preset-line is-curr" />
                        <span className="st-preset-line is-next" />
                      </div>

                      <div className="st-tile-desc">{preset.tagline}</div>

                      <div className="st-preset-meta">
                        <span
                          className="st-preset-font-tag"
                          style={{ fontFamily: tagFontFamily }}
                          title={`本机命中字体：${resolvedFont}`}
                        >
                          {resolvedFont}
                        </span>
                        <span className="st-preset-specs">
                          {presetVertical ? '竖排' : '横排'} · {alignText} ·{' '}
                          {SIZE_LABEL[preset.patch.fontSize]} ·{' '}
                          {preset.patch.blurEffectEnabled ? '景深' : '清晰'}
                        </span>
                      </div>
                    </button>
                  );
                })}
              </div>
            </section>
          )}

          {step === 2 && (
            <section className="ob-step-panel" aria-label="第三步：外语翻译阅读习惯与快捷操作速览">
              <div className="ob-heading">
                <span className="st-badge st-badge-gold">
                  <Languages size={11} />
                  STEP 3 / 3 · 最后一步
                </span>
                <h1 className="ob-title">外语翻译阅读习惯与核心捷径</h1>
                <p className="ob-subtitle">
                  听日韩、欧美歌曲时按你的习惯呈现双语与音译，点击选项即刻同步到桌面歌词
                </p>
              </div>

              <div className="ob-subline-grid">
                {SUBLINE_HABITS.map((item) => {
                  const active = item.isActive(config.lyric);
                  return (
                    <button
                      key={item.id}
                      type="button"
                      aria-pressed={active}
                      className={`st-tile ob-subline-card ${active ? 'is-active' : ''}`}
                      onClick={() =>
                        onUpdateConfig((d) => {
                          item.apply(d.lyric);
                        })
                      }
                    >
                      <div className="st-tile-title">
                        <span>{item.title}</span>
                        {active ? (
                          <span className="st-badge st-badge-gold">
                            <Check size={11} />
                            已选
                          </span>
                        ) : (
                          <span className="st-badge">{item.badge}</span>
                        )}
                      </div>

                      <div className="ob-subline-sample" aria-hidden="true">
                        <div className="ob-sample-main">{item.sampleMain}</div>
                        {item.sampleRoma && (
                          <div
                            className="ob-sample-roma"
                            style={{ opacity: item.sampleSubOpacity }}
                          >
                            {item.sampleRoma}
                          </div>
                        )}
                        {item.sampleTrans && (
                          <div
                            className={`ob-sample-trans is-${item.sampleSubScale}`}
                            style={{ opacity: item.sampleSubOpacity }}
                          >
                            {item.sampleTrans}
                          </div>
                        )}
                      </div>

                      <div className="st-tile-desc">{item.desc}</div>
                    </button>
                  );
                })}
              </div>

              {/* Core Shortcuts Cheat-Sheet */}
              <div className="st-card ob-shortcuts-card">
                <div className="ob-shortcuts-head">
                  <Keyboard size={15} color="#e0a458" />
                  <span>核心快捷操作速览</span>
                </div>
                <div className="ob-shortcuts-grid">
                  <div className="ob-shortcut-item">
                    <span className="st-kbd">双击托盘图标</span>
                    <span className="ob-shortcut-desc">随时打开设置中心</span>
                  </div>
                  <div className="ob-shortcut-item">
                    <span className="st-kbd">Ctrl + Alt + H</span>
                    <span className="ob-shortcut-desc">一键隐藏/显示顶部卡片</span>
                  </div>
                  <div className="ob-shortcut-item">
                    <span className="st-kbd">Ctrl + Alt + [ / ]</span>
                    <span className="ob-shortcut-desc">微调当前歌曲歌词延迟</span>
                  </div>
                </div>
              </div>
            </section>
          )}
        </div>
      </div>

      {/* Bottom Footer Actions */}
      <footer className="ob-footer">
        <div className="ob-footer-inner">
          <div className="ob-footer-left">
            {step > 0 ? (
              <button type="button" className="st-btn" onClick={handlePrev}>
                <ArrowLeft size={14} />
                上一步
              </button>
            ) : (
              <span className="st-live-dot ob-footer-hint">所有选择均实时保存并同步桌面</span>
            )}
          </div>

          <div className="ob-footer-right">
            <span className="ob-step-counter">第 {step + 1} / 3 步</span>
            <button type="button" className="st-btn st-btn-primary ob-next-btn" onClick={handleNext}>
              {step < 2 ? (
                <>
                  下一步
                  <ArrowRight size={14} />
                </>
              ) : (
                <>
                  <Check size={14} />
                  完成并开始使用
                </>
              )}
            </button>
          </div>
        </div>
      </footer>
    </div>
  );
};
