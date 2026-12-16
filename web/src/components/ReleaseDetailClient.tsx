'use client';

import React, { useEffect } from 'react';
import { useRouter } from 'next/navigation';
import {
  Badge,
  Body1Strong,
  Button,
  Caption1,
  Subtitle2,
  Title1,
  makeStyles,
  shorthands,
  tokens,
} from '@fluentui/react-components';
import { ArrowDownload20Regular, ArrowLeft20Regular, ShieldCheckmark20Regular } from '@fluentui/react-icons';
import { INSTALLER_URLS, type ReleaseAssetSummary } from '@/lib/constants';
import { SiteFooter } from './SiteFooter';
import { SiteHeader } from './SiteHeader';

const useStyles = makeStyles({
  main: {
    maxWidth: '920px',
    marginLeft: 'auto',
    marginRight: 'auto',
    ...shorthands.padding('32px', tokens.spacingHorizontalXXL, '48px'),
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXL,
    '@media (max-width: 640px)': {
      ...shorthands.padding('24px', tokens.spacingHorizontalL, '36px'),
    },
  },
  card: {
    backgroundColor: tokens.colorNeutralBackground1,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    borderRadius: tokens.borderRadiusXLarge,
    ...shorthands.padding(tokens.spacingVerticalXXL, tokens.spacingHorizontalXXL),
    boxShadow: tokens.shadow8,
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalL,
  },
  markdownWrap: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
    color: tokens.colorNeutralForeground2,
    lineHeight: '1.6',
  },
  quoteBlock: {
    ...shorthands.borderLeft('3px', 'solid', tokens.colorBrandStroke1),
    backgroundColor: tokens.colorNeutralBackground2,
    ...shorthands.padding(tokens.spacingVerticalS, tokens.spacingHorizontalM),
    borderRadius: tokens.borderRadiusMedium,
  },
  inlineCode: {
    fontFamily: 'Consolas, monospace',
    fontSize: '0.9em',
    backgroundColor: tokens.colorNeutralBackground3,
    ...shorthands.padding('1px', '6px'),
    borderRadius: tokens.borderRadiusSmall,
  },
});

function renderInlineMarkdown(text: string, inlineCodeClass: string): React.ReactNode[] {
  const tokensList = text.split(/(\*\*[^*]+\*\*|`[^`]+`|\[[^\]]+\]\(https?:\/\/[^)]+\))/g);
  return tokensList.map((part, idx) => {
    if (part.startsWith('**') && part.endsWith('**')) {
      return <strong key={idx}>{part.slice(2, -2)}</strong>;
    }
    if (part.startsWith('`') && part.endsWith('`')) {
      return (
        <code key={idx} className={inlineCodeClass}>
          {part.slice(1, -1)}
        </code>
      );
    }
    const linkMatch = part.match(/^\[([^\]]+)\]\((https?:\/\/[^)]+)\)$/);
    if (linkMatch) {
      return (
        <a
          key={idx}
          href={linkMatch[2]}
          target="_blank"
          rel="noopener noreferrer"
          style={{ color: tokens.colorBrandForegroundLink }}
        >
          {linkMatch[1]}
        </a>
      );
    }
    return <React.Fragment key={idx}>{part}</React.Fragment>;
  });
}

function FormattedReleaseNotes({ markdown }: { markdown: string }) {
  const styles = useStyles();
  const lines = markdown.split(/\r?\n/);

  return (
    <div className={styles.markdownWrap}>
      {lines.map((raw, idx) => {
        const line = raw.trim();
        if (!line) return null;

        if (line.startsWith('### ')) {
          return (
            <Subtitle2 key={idx} as="h3" style={{ color: tokens.colorNeutralForeground1, marginTop: '8px' }}>
              {renderInlineMarkdown(line.slice(4), styles.inlineCode)}
            </Subtitle2>
          );
        }

        if (line.startsWith('> ')) {
          return (
            <div key={idx} className={styles.quoteBlock}>
              {renderInlineMarkdown(line.slice(2), styles.inlineCode)}
            </div>
          );
        }

        if (/^[-*]\s+/.test(line) || /^\d+\.\s+/.test(line)) {
          return (
            <div key={idx} style={{ paddingLeft: '14px' }}>
              {renderInlineMarkdown(line, styles.inlineCode)}
            </div>
          );
        }

        return <div key={idx}>{renderInlineMarkdown(line, styles.inlineCode)}</div>;
      })}
    </div>
  );
}

export function ReleaseDetailClient({
  release,
  latestVersion,
}: {
  release: ReleaseAssetSummary;
  latestVersion: string;
}) {
  const styles = useStyles();
  const router = useRouter();

  useEffect(() => {
    window.scrollTo({ top: 0, behavior: 'auto' });
  }, [release.tag]);

  return (
    <>
      <SiteHeader latestVersion={latestVersion} />

      <main className={styles.main}>
        <div>
          <Button
            appearance="subtle"
            icon={<ArrowLeft20Regular />}
            onClick={() => router.push('/#releases')}
          >
            Back to all releases
          </Button>
        </div>

        <article className={styles.card}>
          <div style={{ display: 'flex', flexWrap: 'wrap', gap: '8px', alignItems: 'center' }}>
            <Badge appearance="tint" color={release.prerelease ? 'warning' : 'success'}>
              {release.prerelease ? 'Pre-release (Test)' : 'Stable Release'}
            </Badge>
            <Badge appearance="outline">{release.tag}</Badge>
            {release.date && <Caption1>{release.date}</Caption1>}
            {release.bundleSize && <Caption1>{release.bundleSize}</Caption1>}
          </div>

          <Title1 as="h1">{release.name}</Title1>

          <div style={{ display: 'flex', flexWrap: 'wrap', gap: '12px' }}>
            <Button
              as="a"
              href={release.bundleUrl}
              appearance="primary"
              size="large"
              icon={<ArrowDownload20Regular />}
            >
              Download .msixbundle
            </Button>
            <Button
              as="a"
              href={release.cerUrl || INSTALLER_URLS.certificate}
              appearance="secondary"
              size="large"
              icon={<ShieldCheckmark20Regular />}
            >
              Download Certificate (.cer)
            </Button>
            <Button
              as="a"
              href={release.htmlUrl}
              target="_blank"
              rel="noopener noreferrer"
              appearance="outline"
              size="large"
            >
              View on GitHub
            </Button>
          </div>

          {release.sections.length > 0 && (
            <div>
              <Body1Strong style={{ display: 'block', marginBottom: '8px' }}>Changelog Highlights</Body1Strong>
              {release.sections.map((sec) => (
                <div key={sec.heading} style={{ marginBottom: '12px' }}>
                  <Caption1 style={{ fontWeight: 700, color: tokens.colorBrandForeground1 }}>
                    {sec.heading}
                  </Caption1>
                  <ul style={{ marginTop: '6px', paddingLeft: '20px', color: tokens.colorNeutralForeground2 }}>
                    {sec.items.map((item) => (
                      <li key={item} style={{ marginBottom: '4px' }}>
                        {item}
                      </li>
                    ))}
                  </ul>
                </div>
              ))}
            </div>
          )}

          {release.body && (
            <div>
              <Body1Strong style={{ display: 'block', marginBottom: '8px' }}>Release Notes</Body1Strong>
              <FormattedReleaseNotes markdown={release.body} />
            </div>
          )}
        </article>
      </main>

      <SiteFooter />
    </>
  );
}
