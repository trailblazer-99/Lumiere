'use client';

import { useRouter } from 'next/navigation';
import React, { useMemo, useState } from 'react';
import {
  Badge,
  Body1Strong,
  Button,
  Caption1,
  Input,
  ToggleButton,
  makeStyles,
  shorthands,
  tokens,
} from '@fluentui/react-components';
import {
  ArrowDownload20Regular,
  Open16Regular,
  Search20Regular,
} from '@fluentui/react-icons';
import type { ReleaseAssetSummary } from '@/lib/constants';

type ChannelFilter = 'all' | 'stable' | 'preview';

const useStyles = makeStyles({
  controls: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalM,
    marginBottom: tokens.spacingVerticalL,
  },
  grid: {
    display: 'grid',
    gridTemplateColumns: 'repeat(2, minmax(0, 1fr))',
    gap: tokens.spacingHorizontalL,
    '@media (max-width: 820px)': {
      gridTemplateColumns: '1fr',
    },
  },
  card: {
    backgroundColor: tokens.colorNeutralBackground1,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    borderRadius: tokens.borderRadiusXLarge,
    ...shorthands.padding(tokens.spacingVerticalXL, tokens.spacingHorizontalXL),
    boxShadow: tokens.shadow4,
    display: 'flex',
    flexDirection: 'column',
    justifyContent: 'space-between',
    rowGap: tokens.spacingVerticalM,
  },
  topRow: {
    display: 'flex',
    flexWrap: 'wrap',
    justifyContent: 'space-between',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
  },
  bullets: {
    margin: 0,
    paddingLeft: '18px',
    color: tokens.colorNeutralForeground2,
    fontSize: tokens.fontSizeBase200,
  },
});

export function ReleasesFeed({ releases }: { releases: ReleaseAssetSummary[] }) {
  const styles = useStyles();
  const router = useRouter();
  const [channel, setChannel] = useState<ChannelFilter>('all');
  const [search, setSearch] = useState('');

  const filtered = useMemo(() => {
    const q = search.trim().toLowerCase();
    return releases.filter((r) => {
      if (channel === 'stable' && r.prerelease) return false;
      if (channel === 'preview' && !r.prerelease) return false;
      if (!q) return true;
      return (
        r.name.toLowerCase().includes(q) ||
        r.tag.toLowerCase().includes(q) ||
        r.sections.some((s) => s.items.some((i) => i.toLowerCase().includes(q)))
      );
    });
  }, [releases, channel, search]);

  return (
    <div>
      <div className={styles.controls}>
        <div style={{ display: 'flex', flexWrap: 'wrap', gap: '8px' }} role="group" aria-label="Channel filter">
          <ToggleButton size="small" checked={channel === 'all'} onClick={() => setChannel('all')}>
            All Releases ({releases.length})
          </ToggleButton>
          <ToggleButton size="small" checked={channel === 'stable'} onClick={() => setChannel('stable')}>
            Stable (main)
          </ToggleButton>
          <ToggleButton size="small" checked={channel === 'preview'} onClick={() => setChannel('preview')}>
            Pre-release (Test)
          </ToggleButton>
        </div>

        <Input
          placeholder="Search versions or changes..."
          contentBefore={<Search20Regular />}
          value={search}
          onChange={(_, data) => setSearch(data.value)}
          aria-label="Filter releases and changelog"
        />
      </div>

      <div className={styles.grid}>
        {filtered.slice(0, 6).map((rel) => (
          <article key={rel.tag} className={styles.card}>
            <div>
              <div className={styles.topRow}>
                <Body1Strong>{rel.name}</Body1Strong>
                <Badge appearance="tint" color={rel.prerelease ? 'warning' : 'success'}>
                  {rel.prerelease ? 'Pre-release (Test)' : 'Stable'}
                </Badge>
              </div>
              <Caption1 style={{ display: 'block', color: tokens.colorNeutralForeground3, marginTop: '4px', marginBottom: '10px' }}>
                {[rel.date, rel.bundleSize, rel.downloadCount > 0 ? `${rel.downloadCount} downloads` : '']
                  .filter(Boolean)
                  .join(' • ')}
              </Caption1>

              {rel.sections.length > 0 && (
                <ul className={styles.bullets}>
                  {rel.sections
                    .flatMap((s) => s.items)
                    .slice(0, 3)
                    .map((item) => (
                      <li key={item} style={{ marginBottom: '4px' }}>
                        {item}
                      </li>
                    ))}
                </ul>
              )}
            </div>

            <div style={{ display: 'flex', flexWrap: 'wrap', gap: '8px' }}>
              <Button
                as="a"
                href={rel.bundleUrl}
                appearance="primary"
                size="small"
                icon={<ArrowDownload20Regular />}
              >
                Download
              </Button>
              <Button
                appearance="outline"
                size="small"
                icon={<Open16Regular />}
                onClick={() => router.push(`/releases/${encodeURIComponent(rel.tag)}`)}
              >
                Details &amp; Notes
              </Button>
            </div>
          </article>
        ))}
      </div>
    </div>
  );
}
