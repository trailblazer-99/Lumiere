'use client';

import React, { useRef, useState } from 'react';
import {
  Badge,
  Body1Strong,
  Caption1,
  Slider,
  Switch,
  ToggleButton,
  makeStyles,
  shorthands,
  tokens,
} from '@fluentui/react-components';

const OPERATORS = ['ACES', 'BT.2408', 'Reinhard', 'Clip'] as const;
type Operator = (typeof OPERATORS)[number];

const OPERATOR_NOTE: Record<Operator, string> = {
  ACES: 'Filmic highlight roll-off with preserved midtone saturation across 1000-nit mastering scenes',
  'BT.2408': 'ITU-R mastering curve preserving specular cloud and ember detail above panel limits',
  Reinhard: 'Smooth global luminance compression tailored for calibrated SDR displays',
  Clip: 'Uncompressed linear clamp demonstrating raw highlight clipping without tone mapping',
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
  viewport: {
    position: 'relative',
    height: '292px',
    borderRadius: '14px',
    overflow: 'hidden',
    ...shorthands.border('1px', 'solid', 'rgba(255, 255, 255, 0.16)'),
    userSelect: 'none',
    cursor: 'ew-resize',
    touchAction: 'none',
    boxShadow: '0 24px 60px rgba(0, 0, 0, 0.55)',
    '@media (max-width: 640px)': {
      height: '220px',
    },
  },
  sdrLayer: {
    position: 'absolute',
    inset: 0,
    background: 'linear-gradient(135deg, #272c38 0%, #4b3d49 52%, #76564f 100%)',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
  },
  hdrLayer: {
    position: 'absolute',
    inset: 0,
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
  },
  sceneOrb: {
    width: '176px',
    height: '176px',
    borderRadius: '9999px',
    filter: 'blur(0.4px)',
    '@media (max-width: 640px)': {
      width: '126px',
      height: '126px',
    },
  },
  divider: {
    position: 'absolute',
    top: 0,
    bottom: 0,
    width: '2px',
    backgroundColor: '#ffffff',
    boxShadow: '0 0 14px rgba(0, 0, 0, 0.7)',
    pointerEvents: 'none',
  },
  dividerHandle: {
    position: 'absolute',
    top: '50%',
    transform: 'translate(-50%, -50%)',
    width: '32px',
    height: '32px',
    borderRadius: '9999px',
    backgroundColor: 'rgba(15, 23, 42, 0.85)',
    ...shorthands.border('2px', 'solid', '#ffffff'),
    color: '#ffffff',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    fontSize: '11px',
    fontWeight: 700,
    pointerEvents: 'none',
    boxShadow: '0 6px 16px rgba(0, 0, 0, 0.5)',
  },
  topBadgesRow: {
    position: 'absolute',
    top: '12px',
    left: '12px',
    right: '12px',
    display: 'flex',
    justifyContent: 'space-between',
    alignItems: 'flex-start',
    flexWrap: 'wrap',
    gap: '8px',
    pointerEvents: 'none',
  },
  badgeRow: {
    position: 'absolute',
    bottom: '14px',
    left: '14px',
    display: 'flex',
    flexWrap: 'wrap',
    gap: '6px',
  },
  chip: {
    fontSize: '10px',
    fontWeight: 700,
    ...shorthands.padding('3px', '9px'),
    borderRadius: '6px',
    backgroundColor: 'rgba(9, 13, 22, 0.78)',
    backdropFilter: 'blur(10px)',
    color: '#ffffff',
    ...shorthands.border('1px', 'solid', 'rgba(255, 255, 255, 0.24)'),
  },
  pipOverlay: {
    position: 'absolute',
    right: '14px',
    bottom: '14px',
    width: '138px',
    height: '82px',
    borderRadius: '10px',
    background: 'linear-gradient(135deg, #0b1f44, #9a3412)',
    ...shorthands.border('1px', 'solid', 'rgba(255, 255, 255, 0.36)'),
    boxShadow: '0 12px 28px rgba(0, 0, 0, 0.5)',
    ...shorthands.padding('8px'),
    display: 'flex',
    flexDirection: 'column',
    justifyContent: 'space-between',
    pointerEvents: 'none',
    '@media (max-width: 640px)': {
      display: 'none',
    },
  },
  controlsRow: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalL,
  },
  togglesWrap: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: tokens.spacingHorizontalL,
  },
  operators: {
    display: 'flex',
    flexWrap: 'wrap',
    gap: tokens.spacingHorizontalXS,
  },
});

export function HdrToneMapLab() {
  const styles = useStyles();
  const viewportRef = useRef<HTMLDivElement>(null);
  const draggingRef = useRef(false);
  const [splitPercent, setSplitPercent] = useState(58);
  const [operator, setOperator] = useState<Operator>('ACES');
  const [ddcBoost, setDdcBoost] = useState(true);
  const [pipActive, setPipActive] = useState(false);

  const updateSplitFromClientX = (clientX: number) => {
    const rect = viewportRef.current?.getBoundingClientRect();
    if (!rect || rect.width <= 0) return;
    const raw = ((clientX - rect.left) / rect.width) * 100;
    const clamped = Math.round(Math.max(5, Math.min(95, raw)));
    setSplitPercent(clamped);
  };

  const hdrBackground =
    operator === 'ACES'
      ? 'linear-gradient(135deg, #0b1f44 0%, #7c2d12 48%, #be185d 100%)'
      : operator === 'BT.2408'
        ? 'linear-gradient(135deg, #0a2442 0%, #9a3412 52%, #b45309 100%)'
        : operator === 'Reinhard'
          ? 'linear-gradient(135deg, #1b2845 0%, #6d3b47 54%, #9d4e4e 100%)'
          : 'linear-gradient(135deg, #101d3b 0%, #dc2626 58%, #fef08a 100%)';

  return (
    <div className={styles.root}>
      <div className={styles.headerRow}>
        <div>
          <Body1Strong style={{ fontSize: '16px' }}>
            HDR10 &amp; Dolby Vision Tone-Mapping Comparator
          </Body1Strong>
          <Caption1 style={{ display: 'block', color: tokens.colorNeutralForeground3 }}>
            {OPERATOR_NOTE[operator]}
          </Caption1>
        </div>
        <Badge appearance="filled" color={ddcBoost ? 'important' : 'informative'}>
          Monitor Peak: {ddcBoost ? '1000 nits (DDC/CI Active)' : '400 nits (Standard)'}
        </Badge>
      </div>

      <div
        ref={viewportRef}
        className={styles.viewport}
        onPointerDown={(e) => {
          draggingRef.current = true;
          e.currentTarget.setPointerCapture(e.pointerId);
          updateSplitFromClientX(e.clientX);
        }}
        onPointerMove={(e) => {
          if (draggingRef.current) updateSplitFromClientX(e.clientX);
        }}
        onPointerUp={() => {
          draggingRef.current = false;
        }}
        onPointerCancel={() => {
          draggingRef.current = false;
        }}
      >
        <div className={styles.sdrLayer}>
          <div
            className={styles.sceneOrb}
            style={{
              background: 'radial-gradient(circle, #cbd5e1 10%, #64748b 62%, transparent 72%)',
            }}
          />
        </div>

        <div
          className={styles.hdrLayer}
          style={{
            background: hdrBackground,
            clipPath: `inset(0 ${100 - splitPercent}% 0 0)`,
            filter: ddcBoost ? 'brightness(1.08) contrast(1.08)' : 'brightness(0.95)',
          }}
        >
          <div
            className={styles.sceneOrb}
            style={{
              background:
                operator === 'Clip'
                  ? 'radial-gradient(circle, #ffffff 38%, #fde047 64%, transparent 74%)'
                  : 'radial-gradient(circle, #fff7ed 8%, #fb923c 44%, #be123c 66%, transparent 74%)',
              boxShadow: '0 0 54px rgba(251, 146, 60, 0.58)',
            }}
          />
        </div>

        <div className={styles.divider} style={{ left: `${splitPercent}%` }}>
          <div className={styles.dividerHandle}>↔</div>
        </div>

        <div className={styles.topBadgesRow}>
          <Badge appearance="filled" color="brand">
            HDR Tone-Mapped ({operator})
          </Badge>
          <Badge appearance="filled" color="subtle">
            Uncalibrated SDR
          </Badge>
        </div>

        <div className={styles.badgeRow}>
          <span className={styles.chip}>4K UHD</span>
          <span className={styles.chip}>10-BIT HEVC</span>
          <span className={styles.chip}>DOLBY VISION</span>
          <span className={styles.chip}>DOLBY ATMOS</span>
        </div>

        {pipActive && (
          <div className={styles.pipOverlay}>
            <span style={{ fontSize: '9px', fontWeight: 700, letterSpacing: '0.05em', color: '#bfdbfe' }}>
              COMPACTOVERLAY PiP
            </span>
            <span style={{ fontSize: '11px', fontWeight: 600, color: '#ffffff' }}>
              Pinned Mini Player
            </span>
          </div>
        )}
      </div>

      <div className={styles.controlsRow}>
        <div style={{ display: 'flex', alignItems: 'center', columnGap: '10px', flex: 1, minWidth: '220px' }}>
          <Caption1 style={{ whiteSpace: 'nowrap' }}>Split ({splitPercent}%)</Caption1>
          <Slider
            min={5}
            max={95}
            value={splitPercent}
            aria-label="HDR vs SDR comparison split percentage"
            onChange={(_, data) => setSplitPercent(data.value)}
            style={{ flex: 1 }}
          />
        </div>

        <div className={styles.togglesWrap}>
          <Switch
            checked={ddcBoost}
            label="DDC/CI Peak Brightness"
            onChange={(_, data) => setDdcBoost(data.checked)}
          />
          <Switch
            checked={pipActive}
            label="CompactOverlay PiP"
            onChange={(_, data) => setPipActive(data.checked)}
          />
        </div>
      </div>

      <div className={styles.operators} role="group" aria-label="Tone mapping operator">
        {OPERATORS.map((op) => (
          <ToggleButton
            key={op}
            size="small"
            checked={operator === op}
            onClick={() => setOperator(op)}
          >
            {op}
          </ToggleButton>
        ))}
      </div>
    </div>
  );
}
