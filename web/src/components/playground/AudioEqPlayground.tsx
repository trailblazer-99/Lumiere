'use client';

import React, { useEffect, useMemo, useRef, useState } from 'react';
import {
  Badge,
  Body1Strong,
  Button,
  Caption1,
  Slider,
  Switch,
  ToggleButton,
  makeStyles,
  shorthands,
  tokens,
} from '@fluentui/react-components';
import {
  ArrowReset20Regular,
  Pause20Filled,
  Play20Filled,
} from '@fluentui/react-icons';

const EQ_BANDS = [
  { freq: 31, label: '31' },
  { freq: 62, label: '62' },
  { freq: 125, label: '125' },
  { freq: 250, label: '250' },
  { freq: 500, label: '500' },
  { freq: 1000, label: '1k' },
  { freq: 2000, label: '2k' },
  { freq: 4000, label: '4k' },
  { freq: 8000, label: '8k' },
  { freq: 16000, label: '16k' },
] as const;

const PRESETS: Record<string, number[]> = {
  Flat: [0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
  'Bass Boost': [6, 5, 4, 2, 0, -1, 0, 1, 2, 2],
  Rock: [4, 3, 1, -2, -1, 2, 4, 5, 5, 4],
  Pop: [-1, 1, 3, 4, 3, 1, -1, -1, 1, 2],
  Classical: [0, 0, 0, 0, 0, 0, -2, -2, -3, -4],
  'Vocal Boost': [-3, -2, 0, 2, 5, 6, 4, 2, 0, -1],
};

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
  },
  headerRow: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalM,
  },
  presets: {
    display: 'flex',
    flexWrap: 'wrap',
    gap: tokens.spacingHorizontalS,
  },
  studioLayout: {
    display: 'grid',
    gridTemplateColumns: 'minmax(0, 1.45fr) minmax(0, 0.85fr)',
    gap: tokens.spacingHorizontalL,
    '@media (max-width: 900px)': {
      gridTemplateColumns: '1fr',
    },
  },
  leftDeck: {
    minWidth: 0,
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalM,
  },
  rightDeck: {
    minWidth: 0,
    backgroundColor: tokens.colorNeutralBackground2,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    borderRadius: tokens.borderRadiusXLarge,
    ...shorthands.padding(tokens.spacingVerticalL, tokens.spacingHorizontalL),
    display: 'flex',
    flexDirection: 'column',
    justifyContent: 'space-between',
    rowGap: tokens.spacingVerticalL,
  },
  controlBlock: {
    backgroundColor: tokens.colorNeutralBackground1,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    borderRadius: tokens.borderRadiusLarge,
    ...shorthands.padding('12px', '14px'),
    display: 'flex',
    flexDirection: 'column',
    rowGap: '6px',
  },
  curveBox: {
    backgroundColor: tokens.colorNeutralBackground2,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    borderRadius: tokens.borderRadiusXLarge,
    ...shorthands.padding(tokens.spacingVerticalS, tokens.spacingHorizontalM),
  },
  slidersWrap: {
    width: '100%',
    maxWidth: '100%',
    minWidth: 0,
    overflowX: 'auto',
    backgroundColor: tokens.colorNeutralBackground2,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    borderRadius: tokens.borderRadiusXLarge,
  },
  slidersGrid: {
    display: 'grid',
    gridTemplateColumns: 'repeat(10, minmax(40px, 1fr))',
    columnGap: '4px',
    ...shorthands.padding(tokens.spacingVerticalM, tokens.spacingHorizontalS),
    minWidth: '440px',
  },
  bandCol: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    rowGap: '4px',
  },
  sliderHost: {
    height: '132px',
    display: 'flex',
    alignItems: 'center',
  },
  dbVal: {
    fontVariantNumeric: 'tabular-nums',
    color: tokens.colorBrandForeground1,
    fontWeight: tokens.fontWeightSemibold,
    fontSize: '11px',
    whiteSpace: 'nowrap',
  },
  audioControls: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalM,
  },
});

export function AudioEqPlayground({ onAudioStateChange }: { onAudioStateChange?: (playing: boolean) => void }) {
  const styles = useStyles();
  const [gains, setGains] = useState<number[]>(PRESETS['Bass Boost']);
  const [activePreset, setActivePreset] = useState<string>('Bass Boost');
  const [isPlayingTone, setIsPlayingTone] = useState(false);
  const [crossfadeSec, setCrossfadeSec] = useState(3);
  const [gapless, setGapless] = useState(true);
  const [balance, setBalance] = useState(0);
  const [monoAudio, setMonoAudio] = useState(false);

  const audioCtxRef = useRef<AudioContext | null>(null);
  const filtersRef = useRef<BiquadFilterNode[]>([]);
  const pannerRef = useRef<StereoPannerNode | null>(null);
  const masterGainRef = useRef<GainNode | null>(null);
  const isStartingRef = useRef(false);
  const timerRef = useRef<number | null>(null);
  const onAudioStateChangeRef = useRef(onAudioStateChange);
  useEffect(() => {
    onAudioStateChangeRef.current = onAudioStateChange;
  }, [onAudioStateChange]);

  useEffect(() => {
    filtersRef.current.forEach((filter, idx) => {
      if (filter && audioCtxRef.current) {
        filter.gain.setTargetAtTime(gains[idx] ?? 0, audioCtxRef.current.currentTime, 0.04);
      }
    });
  }, [gains]);

  useEffect(() => {
    if (pannerRef.current && audioCtxRef.current) {
      pannerRef.current.pan.setTargetAtTime(monoAudio ? 0 : balance / 100, audioCtxRef.current.currentTime, 0.04);
    }
    if (audioCtxRef.current && masterGainRef.current) {
      masterGainRef.current.channelCountMode = monoAudio ? 'explicit' : 'max';
      masterGainRef.current.channelCount = monoAudio ? 1 : Math.min(2, audioCtxRef.current.destination.maxChannelCount || 2);
    }
  }, [balance, monoAudio]);

  const stopAudio = () => {
    isStartingRef.current = false;
    if (timerRef.current !== null) {
      window.clearInterval(timerRef.current);
      timerRef.current = null;
    }
    if (audioCtxRef.current) {
      audioCtxRef.current.close().catch(() => {});
      audioCtxRef.current = null;
    }
    filtersRef.current = [];
    pannerRef.current = null;
    masterGainRef.current = null;
    setIsPlayingTone(false);
    onAudioStateChange?.(false);
  };

  useEffect(() => {
    return () => {
      isStartingRef.current = false;
      if (timerRef.current !== null) window.clearInterval(timerRef.current);
      if (audioCtxRef.current) audioCtxRef.current.close().catch(() => {});
      onAudioStateChangeRef.current?.(false);
    };
  }, []);

  const toggleSynthPreview = async () => {
    if (isPlayingTone) {
      stopAudio();
      return;
    }
    if (isStartingRef.current || audioCtxRef.current) {
      return;
    }
    isStartingRef.current = true;

    try {
      const ctx = new window.AudioContext();
      await ctx.resume();
      if (!isStartingRef.current) {
        ctx.close().catch(() => {});
        return;
      }
      audioCtxRef.current = ctx;

      const masterGain = ctx.createGain();
      masterGain.gain.value = 0.08;
      masterGain.channelCountMode = monoAudio ? 'explicit' : 'max';
      masterGain.channelCount = monoAudio ? 1 : Math.min(2, ctx.destination.maxChannelCount || 2);
      const panner = ctx.createStereoPanner();
      panner.pan.value = monoAudio ? 0 : balance / 100;
      masterGain.connect(panner);
      panner.connect(ctx.destination);
      masterGainRef.current = masterGain;
      pannerRef.current = panner;

      const nodes: BiquadFilterNode[] = EQ_BANDS.map((band, i) => {
        const filter = ctx.createBiquadFilter();
        filter.type = i === 0 ? 'lowshelf' : i === EQ_BANDS.length - 1 ? 'highshelf' : 'peaking';
        filter.frequency.value = band.freq;
        filter.Q.value = 1.2;
        filter.gain.value = gains[i] ?? 0;
        return filter;
      });

      for (let i = 0; i < nodes.length - 1; i++) {
        nodes[i].connect(nodes[i + 1]);
      }
      nodes[nodes.length - 1].connect(masterGain);
      filtersRef.current = nodes;

      const chords = [
        [110, 164.81, 220, 329.63, 440],
        [98, 146.83, 196, 293.66, 392],
        [130.81, 196, 261.63, 392, 523.25],
        [123.47, 185, 246.94, 369.99, 493.88],
      ];
      let step = 0;

      const triggerChord = () => {
        if (!audioCtxRef.current || nodes.length === 0) return;
        const now = ctx.currentTime;
        const freqs = chords[step % chords.length];
        step++;

        for (const f of freqs) {
          const osc = ctx.createOscillator();
          const env = ctx.createGain();
          osc.type = f < 150 ? 'triangle' : 'sine';
          osc.frequency.setValueAtTime(f, now);

          env.gain.setValueAtTime(0.0001, now);
          env.gain.exponentialRampToValueAtTime(0.28, now + 0.08);
          env.gain.exponentialRampToValueAtTime(0.0001, now + 1.35);

          osc.connect(env);
          env.connect(nodes[0]);
          osc.start(now);
          osc.stop(now + 1.4);
        }
      };

      triggerChord();
      timerRef.current = window.setInterval(triggerChord, 1400);
      setIsPlayingTone(true);
      onAudioStateChange?.(true);
    } catch {
      stopAudio();
    }
  };

  const applyPreset = (name: string) => {
    const values = PRESETS[name];
    if (!values) return;
    setActivePreset(name);
    setGains([...values]);
  };

  const updateBand = (index: number, value: number) => {
    setActivePreset('Custom');
    setGains((prev) => prev.map((g, i) => (i === index ? value : g)));
  };

  const svgCurvePath = useMemo(() => {
    const width = 560;
    const height = 78;
    const pts = gains.map((g, i) => {
      const x = (i / (gains.length - 1)) * (width - 24) + 12;
      const y = height / 2 - (g / 12) * (height / 2 - 10);
      return { x, y };
    });
    if (pts.length === 0) return '';
    let d = `M ${pts[0].x} ${pts[0].y}`;
    for (let i = 0; i < pts.length - 1; i++) {
      const midX = (pts[i].x + pts[i + 1].x) / 2;
      d += ` C ${midX} ${pts[i].y}, ${midX} ${pts[i + 1].y}, ${pts[i + 1].x} ${pts[i + 1].y}`;
    }
    return d;
  }, [gains]);

  const balanceLabel =
    balance === 0 ? 'Center (0%)' : balance < 0 ? `L ${Math.abs(balance)}%` : `R ${balance}%`;

  return (
    <div className={styles.root}>
      <div className={styles.headerRow}>
        <div>
          <Body1Strong style={{ fontSize: '16px' }}>10-Band Audio DSP Console</Body1Strong>
          <Caption1 style={{ display: 'block', color: tokens.colorNeutralForeground3 }}>
            Sculpt 31 Hz – 16 kHz sliders or hear real-time Web Audio harmonic EQ shaping
          </Caption1>
        </div>
        <div style={{ display: 'flex', gap: '8px', alignItems: 'center', flexWrap: 'wrap' }}>
          <Badge appearance="tint" color="brand">
            Preset: {activePreset}
          </Badge>
          {monoAudio && (
            <Badge appearance="tint" color="success">
              Mono Downmix Active
            </Badge>
          )}
        </div>
      </div>

      <div className={styles.presets} role="group" aria-label="EQ Presets">
        {Object.keys(PRESETS).map((name) => (
          <ToggleButton
            key={name}
            size="small"
            checked={activePreset === name}
            onClick={() => applyPreset(name)}
          >
            {name}
          </ToggleButton>
        ))}
      </div>

      <div className={styles.studioLayout}>
        <div className={styles.leftDeck}>
          <div className={styles.curveBox} aria-hidden="true">
            <svg viewBox="0 0 560 78" width="100%" height="78" preserveAspectRatio="none">
              <line x1="0" y1="39" x2="560" y2="39" stroke="currentColor" strokeOpacity="0.16" strokeDasharray="4 4" />
              <path
                d={svgCurvePath}
                fill="none"
                stroke="var(--colorBrandStroke1)"
                strokeWidth="3"
                strokeLinecap="round"
              />
            </svg>
          </div>

          <div className={styles.slidersWrap}>
            <div className={styles.slidersGrid}>
              {EQ_BANDS.map((band, idx) => (
                <div key={band.freq} className={styles.bandCol}>
                  <Caption1 className={styles.dbVal}>
                    {gains[idx] > 0 ? `+${gains[idx]}` : gains[idx]}dB
                  </Caption1>
                  <div className={styles.sliderHost}>
                    <Slider
                      vertical
                      min={-12}
                      max={12}
                      step={1}
                      value={gains[idx]}
                      aria-label={`${band.label} Hz equalizer band`}
                      onChange={(_, data) => updateBand(idx, data.value)}
                    />
                  </div>
                  <Caption1 style={{ color: tokens.colorNeutralForeground3, fontSize: '11px' }}>
                    {band.label}
                  </Caption1>
                </div>
              ))}
            </div>
          </div>
        </div>

        <div className={styles.rightDeck}>
          <div style={{ display: 'flex', flexDirection: 'column', rowGap: '12px' }}>
            <div className={styles.controlBlock}>
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                <Body1Strong style={{ fontSize: '13px' }}>Smooth Crossfade</Body1Strong>
                <Badge appearance="tint" color="brand">{crossfadeSec}s</Badge>
              </div>
              <Slider
                min={0}
                max={10}
                step={1}
                value={crossfadeSec}
                aria-label="Audio crossfade duration seconds"
                onChange={(_, data) => setCrossfadeSec(data.value)}
              />
              <Switch
                checked={gapless}
                label="Sample-accurate gapless queue"
                onChange={(_, data) => setGapless(data.checked)}
              />
            </div>

            <div className={styles.controlBlock}>
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                <Body1Strong style={{ fontSize: '13px' }}>Stereo L/R Balance</Body1Strong>
                <Caption1 style={{ fontVariantNumeric: 'tabular-nums' }}>{balanceLabel}</Caption1>
              </div>
              <Slider
                min={-100}
                max={100}
                step={10}
                value={balance}
                disabled={monoAudio}
                aria-label="Stereo left right balance"
                onChange={(_, data) => setBalance(data.value)}
              />
              <Switch
                checked={monoAudio}
                label="Mono accessibility downmix"
                onChange={(_, data) => setMonoAudio(data.checked)}
              />
            </div>
          </div>

          <div className={styles.audioControls}>
            <Button
              appearance={isPlayingTone ? 'secondary' : 'primary'}
              icon={isPlayingTone ? <Pause20Filled /> : <Play20Filled />}
              onClick={toggleSynthPreview}
            >
              {isPlayingTone ? 'Stop Audio Preview' : 'Hear Live EQ Shaping'}
            </Button>

            <Button
              appearance="subtle"
              icon={<ArrowReset20Regular />}
              onClick={() => {
                applyPreset('Flat');
                setBalance(0);
                setMonoAudio(false);
                setCrossfadeSec(3);
                setGapless(true);
              }}
            >
              Reset Studio
            </Button>
          </div>
        </div>
      </div>
    </div>
  );
}
