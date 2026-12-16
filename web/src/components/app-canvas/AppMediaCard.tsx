'use client';

import React from 'react';
import {
  Caption1,
  makeStyles,
  shorthands,
  tokens,
} from '@fluentui/react-components';
import { Filmstrip20Regular, Play16Filled } from '@fluentui/react-icons';
import type { LumiereMediaEntry } from '@/lib/lumiereMediaData';

const useStyles = makeStyles({
  cardBtn: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: '8px',
    width: '100%',
    minWidth: 0,
    backgroundColor: 'transparent',
    ...shorthands.border('0px', 'none', 'transparent'),
    ...shorthands.padding('0px'),
    textAlign: 'left',
    fontFamily: 'inherit',
    cursor: 'pointer',
    color: 'inherit',
    ':hover .lumiere-card-art': {
      transform: 'translateY(-2px) scale(1.025)',
      boxShadow: tokens.shadow16,
      ...shorthands.borderColor(tokens.colorBrandStroke1),
    },
    ':hover .lumiere-hover-overlay': {
      opacity: 1,
    },
  },
  artFrame: {
    position: 'relative',
    width: '100%',
    aspectRatio: '2 / 3',
    borderRadius: '8px',
    overflow: 'hidden',
    backgroundColor: tokens.colorNeutralBackground3,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    boxShadow: tokens.shadow4,
    transitionProperty: 'transform, box-shadow, border-color',
    transitionDuration: '180ms',
    transitionTimingFunction: 'cubic-bezier(0.16, 1, 0.3, 1)',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
  },
  posterImg: {
    position: 'absolute',
    inset: 0,
    width: '100%',
    height: '100%',
    objectFit: 'cover',
    display: 'block',
  },
  hoverOverlay: {
    position: 'absolute',
    inset: 0,
    background: 'linear-gradient(180deg, rgba(0, 0, 0, 0.05) 0%, rgba(0, 0, 0, 0.52) 100%)',
    opacity: 0,
    transitionProperty: 'opacity',
    transitionDuration: '160ms',
    display: 'flex',
    alignItems: 'flex-end',
    justifyContent: 'flex-end',
    ...shorthands.padding('10px'),
    pointerEvents: 'none',
  },
  hoverPlayBtn: {
    width: '34px',
    height: '34px',
    borderRadius: '9999px',
    backgroundColor: '#0f6cbd',
    color: '#ffffff',
    ...shorthands.border('1px', 'solid', 'rgba(255, 255, 255, 0.38)'),
    boxShadow: '0 4px 14px rgba(0, 0, 0, 0.45)',
    display: 'inline-flex',
    alignItems: 'center',
    justifyContent: 'center',
  },
  metaRow: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: '2px',
    minWidth: 0,
  },
  titleText: {
    fontSize: '13px',
    lineHeight: '18px',
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
    whiteSpace: 'nowrap',
    overflow: 'hidden',
    textOverflow: 'ellipsis',
  },
  subtitleText: {
    color: tokens.colorNeutralForeground3,
    fontSize: '12px',
    whiteSpace: 'nowrap',
    overflow: 'hidden',
    textOverflow: 'ellipsis',
  },
});

export function AppMediaCard({
  item,
  onSelect,
}: {
  item: LumiereMediaEntry;
  onSelect: (item: LumiereMediaEntry) => void;
}) {
  const styles = useStyles();

  return (
    <button
      type="button"
      className={styles.cardBtn}
      aria-label={item.title}
      onClick={() => onSelect(item)}
    >
      <div
        className={`${styles.artFrame} lumiere-card-art`}
        style={item.posterUrl ? undefined : { background: item.accentGradient }}
      >
        {item.posterUrl ? (
          // eslint-disable-next-line @next/next/no-img-element
          <img
            src={item.posterUrl}
            alt={item.title}
            className={styles.posterImg}
            loading="lazy"
          />
        ) : (
          <Filmstrip20Regular style={{ width: '36px', height: '36px', color: 'rgba(255,255,255,0.4)' }} />
        )}

        <div className={`${styles.hoverOverlay} lumiere-hover-overlay`} aria-hidden="true">
          <span className={styles.hoverPlayBtn}>
            <Play16Filled />
          </span>
        </div>
      </div>

      <div className={styles.metaRow}>
        <span className={styles.titleText}>{item.title}</span>
        <Caption1 className={styles.subtitleText}>{item.subtitle || item.year}</Caption1>
      </div>
    </button>
  );
}
