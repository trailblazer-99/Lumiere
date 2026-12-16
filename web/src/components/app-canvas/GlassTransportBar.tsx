'use client';

import React from 'react';
import {
  Button,
  Caption1,
  Slider,
  makeStyles,
  shorthands,
  tokens,
} from '@fluentui/react-components';
import {
  FullScreenMaximize20Regular,
  MusicNote220Regular,
  Next20Filled,
  Pause20Filled,
  PictureInPicture20Regular,
  Play20Filled,
  Previous20Filled,
  Speaker220Regular,
  SpeakerMute20Regular,
} from '@fluentui/react-icons';

function formatClock(secTotal: number): string {
  if (!Number.isFinite(secTotal) || secTotal <= 0) return '00:00';
  const rounded = Math.floor(secTotal);
  const mins = Math.floor(rounded / 60);
  const secs = rounded % 60;
  return `${String(mins).padStart(2, '0')}:${String(secs).padStart(2, '0')}`;
}

const useStyles = makeStyles({
  dockWrap: {
    display: 'flex',
    justifyContent: 'center',
    ...shorthands.padding('10px', '18px', '16px'),
    pointerEvents: 'none',
  },
  pill: {
    pointerEvents: 'auto',
    width: '100%',
    maxWidth: '920px',
    minHeight: '66px',
    borderRadius: '28px',
    backdropFilter: 'blur(26px) saturate(180%)',
    WebkitBackdropFilter: 'blur(26px) saturate(180%)',
    backgroundColor: 'color-mix(in srgb, var(--colorNeutralBackground1) 74%, transparent)',
    backgroundImage:
      'linear-gradient(180deg, rgba(255, 255, 255, 0.2) 0%, rgba(255, 255, 255, 0.04) 48%, rgba(255, 255, 255, 0.1) 100%)',
    ...shorthands.border('1px', 'solid', 'color-mix(in srgb, var(--colorNeutralForeground1) 18%, transparent)'),
    boxShadow: '0 14px 36px rgba(0, 0, 0, 0.28), inset 0 1px 0 rgba(255, 255, 255, 0.24)',
    ...shorthands.padding('8px', '18px'),
    display: 'grid',
    gridTemplateColumns: 'minmax(0, 1.05fr) auto minmax(0, 1.25fr) auto',
    alignItems: 'center',
    columnGap: '14px',
    '@media (max-width: 820px)': {
      gridTemplateColumns: 'minmax(0, 1fr) auto',
      rowGap: '6px',
      borderRadius: '20px',
    },
  },
  nowInfo: {
    display: 'flex',
    alignItems: 'center',
    columnGap: '10px',
    minWidth: 0,
    cursor: 'pointer',
  },
  thumb: {
    width: '40px',
    height: '40px',
    borderRadius: '8px',
    overflow: 'hidden',
    flexShrink: 0,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    color: '#ffffff',
  },
  thumbImg: {
    width: '100%',
    height: '100%',
    objectFit: 'cover',
    display: 'block',
  },
  metaText: {
    minWidth: 0,
    display: 'flex',
    flexDirection: 'column',
  },
  trackTitle: {
    fontSize: '13px',
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
    whiteSpace: 'nowrap',
    overflow: 'hidden',
    textOverflow: 'ellipsis',
  },
  controls: {
    display: 'flex',
    alignItems: 'center',
    columnGap: '6px',
  },
  playCircle: {
    width: '42px',
    height: '42px',
    minWidth: '42px',
    borderRadius: '9999px',
    backgroundColor: tokens.colorBrandBackground,
    color: '#ffffff',
    ...shorthands.border('1px', 'solid', 'rgba(255, 255, 255, 0.28)'),
    ':hover': {
      backgroundColor: tokens.colorBrandBackgroundHover,
      color: '#ffffff',
    },
  },
  scrubGroup: {
    display: 'flex',
    alignItems: 'center',
    columnGap: '10px',
    minWidth: 0,
    '@media (max-width: 820px)': {
      gridColumnStart: 1,
      gridColumnEnd: -1,
    },
  },
  rightTools: {
    display: 'flex',
    alignItems: 'center',
    columnGap: '4px',
    '@media (max-width: 820px)': {
      display: 'none',
    },
  },
});

export function GlassTransportBar({
  title,
  subtitle,
  posterUrl,
  accentGradient,
  isPlaying,
  currentSec,
  durationSec,
  volume,
  muted,
  hasVideoElement,
  onTogglePlay,
  onPrev,
  onNext,
  onSeekSec,
  onVolumeChange,
  onToggleMute,
  onOpenNowPlaying,
  onTogglePip,
}: {
  title: string;
  subtitle: string;
  posterUrl: string | null;
  accentGradient: string;
  isPlaying: boolean;
  currentSec: number;
  durationSec: number;
  volume: number;
  muted: boolean;
  hasVideoElement: boolean;
  onTogglePlay: () => void;
  onPrev: () => void;
  onNext: () => void;
  onSeekSec: (sec: number) => void;
  onVolumeChange: (val: number) => void;
  onToggleMute: () => void;
  onOpenNowPlaying: () => void;
  onTogglePip: () => void;
}) {
  const styles = useStyles();
  const safeMax = Math.max(1, durationSec);

  return (
    <div className={styles.dockWrap}>
      <div className={styles.pill} role="region" aria-label="Lumière Glass Transport Bar">
        <div
          className={styles.nowInfo}
          role="button"
          tabIndex={0}
          onClick={onOpenNowPlaying}
          onKeyDown={(e) => {
            if (e.key === 'Enter' || e.key === ' ') {
              e.preventDefault();
              onOpenNowPlaying();
            }
          }}
        >
          <div className={styles.thumb} style={{ background: accentGradient }}>
            {posterUrl ? (
              // eslint-disable-next-line @next/next/no-img-element
              <img src={posterUrl} alt="" className={styles.thumbImg} />
            ) : (
              <MusicNote220Regular />
            )}
          </div>
          <div className={styles.metaText}>
            <span className={styles.trackTitle}>{title}</span>
            <Caption1
              style={{
                color: tokens.colorNeutralForeground3,
                whiteSpace: 'nowrap',
                overflow: 'hidden',
                textOverflow: 'ellipsis',
              }}
            >
              {subtitle}
            </Caption1>
          </div>
        </div>

        <div className={styles.controls}>
          <Button
            size="small"
            appearance="subtle"
            shape="circular"
            aria-label="Previous"
            icon={<Previous20Filled />}
            onClick={onPrev}
          />
          <Button
            appearance="primary"
            className={styles.playCircle}
            aria-label={isPlaying ? 'Pause' : 'Play'}
            icon={isPlaying ? <Pause20Filled /> : <Play20Filled />}
            onClick={onTogglePlay}
          />
          <Button
            size="small"
            appearance="subtle"
            shape="circular"
            aria-label="Next"
            icon={<Next20Filled />}
            onClick={onNext}
          />
        </div>

        <div className={styles.scrubGroup}>
          <Caption1 style={{ fontVariantNumeric: 'tabular-nums', whiteSpace: 'nowrap' }}>
            {formatClock(currentSec)}
          </Caption1>
          <Slider
            min={0}
            max={safeMax}
            value={Math.min(safeMax, Math.floor(currentSec))}
            aria-label="Playback seek slider"
            onChange={(_, data) => onSeekSec(data.value)}
            style={{ flex: 1, minWidth: '80px' }}
          />
          <Caption1 style={{ fontVariantNumeric: 'tabular-nums', whiteSpace: 'nowrap', color: tokens.colorNeutralForeground3 }}>
            {formatClock(durationSec)}
          </Caption1>
        </div>

        <div className={styles.rightTools}>
          <Button
            size="small"
            appearance="subtle"
            shape="circular"
            aria-label={muted ? 'Unmute' : 'Mute'}
            icon={muted ? <SpeakerMute20Regular /> : <Speaker220Regular />}
            onClick={onToggleMute}
          />
          <Slider
            min={0}
            max={100}
            value={muted ? 0 : volume}
            aria-label="Volume"
            onChange={(_, data) => onVolumeChange(data.value)}
            style={{ width: '72px' }}
          />
          {hasVideoElement && (
            <Button
              size="small"
              appearance="subtle"
              shape="circular"
              aria-label="Picture in Picture"
              icon={<PictureInPicture20Regular />}
              onClick={onTogglePip}
            />
          )}
          <Button
            size="small"
            appearance="subtle"
            shape="circular"
            aria-label="Expand Now Playing"
            icon={<FullScreenMaximize20Regular />}
            onClick={onOpenNowPlaying}
          />
        </div>
      </div>
    </div>
  );
}
