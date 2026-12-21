'use client';

import React from 'react';
import {
  Badge,
  Body1,
  Body1Strong,
  Caption1,
  Title2,
  makeStyles,
  shorthands,
  tokens,
} from '@fluentui/react-components';
import type { ReleaseFeedPayload } from '@/lib/constants';
import { LumiereAppCanvas } from './app-canvas/LumiereAppCanvas';
import { InstallWizard } from './InstallWizard';
import { ReleasesFeed } from './ReleasesFeed';
import { SiteFooter } from './SiteFooter';

const useStyles = makeStyles({
  lowerBand: {
    width: '100%',
    paddingTop: '48px',
    paddingBottom: '64px',
    backgroundColor: tokens.colorNeutralBackground2,
    ...shorthands.borderTop('1px', 'solid', tokens.colorNeutralStroke2),
  },
  container: {
    maxWidth: '1240px',
    width: '100%',
    minWidth: 0,
    marginLeft: 'auto',
    marginRight: 'auto',
    ...shorthands.padding('0px', tokens.spacingHorizontalXXL),
    display: 'flex',
    flexDirection: 'column',
    rowGap: '48px',
    '@media (max-width: 640px)': {
      ...shorthands.padding('0px', tokens.spacingHorizontalL),
    },
  },
  sectionHeader: {
    marginBottom: '18px',
  },
  eyebrow: {
    display: 'block',
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightBold,
    color: tokens.colorBrandForeground1,
    textTransform: 'uppercase',
    letterSpacing: '0.07em',
    marginBottom: '6px',
  },
  changelogGrid: {
    display: 'grid',
    gridTemplateColumns: 'repeat(2, minmax(0, 1fr))',
    gap: tokens.spacingHorizontalL,
    marginTop: tokens.spacingVerticalXL,
    '@media (max-width: 820px)': {
      gridTemplateColumns: '1fr',
    },
  },
  changelogCard: {
    backgroundColor: tokens.colorNeutralBackground1,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    borderRadius: '12px',
    ...shorthands.padding(tokens.spacingVerticalXL, tokens.spacingHorizontalXL),
  },
});

export function HomePageClient({
  feed,
  initialArch,
}: {
  feed: ReleaseFeedPayload;
  initialArch: 'x64' | 'arm64';
}) {
  const styles = useStyles();

  return (
    <>
      <main>
        <h1
          style={{
            position: 'absolute',
            width: '1px',
            height: '1px',
            padding: 0,
            margin: '-1px',
            overflow: 'hidden',
            clip: 'rect(0, 0, 0, 0)',
            whiteSpace: 'nowrap',
            border: 0,
          }}
        >
          Lumière Media Player Web App
        </h1>
        {/* Full-Viewport Authentic Web Copy of Lumière Media Player */}
        <section id="app">
          <LumiereAppCanvas latestVersion={feed.latestVersion} />
        </section>

        {/* Clean Windows Desktop Install & Releases Section Below */}
        <div className={styles.lowerBand}>
          <div className={styles.container}>
            <section id="install">
              <div className={styles.sectionHeader}>
                <span className={styles.eyebrow}>Native Windows Desktop App</span>
                <Title2 as="h2" style={{ display: 'block' }}>
                  Download &amp; install Lumière v{feed.latestVersion} ({initialArch.toUpperCase()})
                </Title2>
              </div>

              <InstallWizard initialArch={initialArch} latestRelease={feed.latestStable} />
            </section>

            <section id="releases">
              <div className={styles.sectionHeader}>
                <span className={styles.eyebrow}>Releases &amp; Changelog</span>
                <Title2 as="h2" style={{ display: 'block' }}>
                  Build history &amp; updates
                </Title2>
              </div>

              <ReleasesFeed releases={feed.releases} />

              {feed.changelog.length > 0 && (
                <div className={styles.changelogGrid}>
                  {feed.changelog.slice(0, 2).map((entry) => (
                    <div key={entry.version} className={styles.changelogCard}>
                      <div
                        style={{
                          display: 'flex',
                          justifyContent: 'space-between',
                          alignItems: 'center',
                          marginBottom: '10px',
                          gap: '8px',
                        }}
                      >
                        <Body1Strong>
                          {entry.version === 'Unreleased'
                            ? 'Upcoming on Main'
                            : `Changelog v${entry.version}`}
                        </Body1Strong>
                        <Badge appearance="outline">{entry.date || 'Active Branch'}</Badge>
                      </div>
                      {entry.sections.map((sec) => (
                        <div key={sec.heading} style={{ marginBottom: '10px' }}>
                          <Caption1 style={{ fontWeight: 700, color: tokens.colorBrandForeground1 }}>
                            {sec.heading}
                          </Caption1>
                          <ul
                            style={{
                              margin: '4px 0 0',
                              paddingLeft: '18px',
                              fontSize: '13px',
                              color: tokens.colorNeutralForeground2,
                            }}
                          >
                            {sec.items.map((item) => (
                              <li key={item} style={{ marginBottom: '4px' }}>
                                {item}
                              </li>
                            ))}
                          </ul>
                        </div>
                      ))}
                      <Body1 style={{ fontSize: '12px', color: tokens.colorNeutralForeground3, marginTop: '6px' }}>
                        Verified builds auto-publish to GitHub Releases and .appinstaller feeds.
                      </Body1>
                    </div>
                  ))}
                </div>
              )}
            </section>
          </div>
        </div>
      </main>

      <SiteFooter />
    </>
  );
}
