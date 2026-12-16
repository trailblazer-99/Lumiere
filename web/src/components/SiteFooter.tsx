'use client';

import Link from 'next/link';
import { makeStyles, shorthands, tokens } from '@fluentui/react-components';
import { INSTALLER_URLS } from '@/lib/constants';

const useStyles = makeStyles({
  footer: {
    ...shorthands.borderTop('1px', 'solid', tokens.colorNeutralStroke2),
    backgroundColor: tokens.colorNeutralBackground1,
    ...shorthands.padding(tokens.spacingVerticalXXXL, tokens.spacingHorizontalXXL),
    marginTop: '48px',
  },
  inner: {
    maxWidth: '1240px',
    marginLeft: 'auto',
    marginRight: 'auto',
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalL,
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground3,
  },
  links: {
    display: 'flex',
    flexWrap: 'wrap',
    gap: tokens.spacingHorizontalL,
  },
  link: {
    color: tokens.colorBrandForegroundLink,
    textDecorationLine: 'none',
    ':hover': {
      textDecorationLine: 'underline',
    },
  },
});

export function SiteFooter() {
  const styles = useStyles();

  return (
    <footer className={styles.footer}>
      <div className={styles.inner}>
        <span>&copy; 2026 Lumière Media Player • GNU GPLv3 • Fluent Design 2 Interactive Portal</span>
        <div className={styles.links}>
          <a
            href={INSTALLER_URLS.githubPagesHub}
            target="_blank"
            rel="noopener noreferrer"
            className={styles.link}
          >
            GitHub Pages Portal
          </a>
          <a
            href={INSTALLER_URLS.repository}
            target="_blank"
            rel="noopener noreferrer"
            className={styles.link}
          >
            Source Code
          </a>
          <a
            href={INSTALLER_URLS.releasesPage}
            target="_blank"
            rel="noopener noreferrer"
            className={styles.link}
          >
            Releases
          </a>
          <Link href="/privacy" className={styles.link}>
            Privacy Policy
          </Link>
          <a
            href={INSTALLER_URLS.issuesPage}
            target="_blank"
            rel="noopener noreferrer"
            className={styles.link}
          >
            Report an Issue
          </a>
        </div>
      </div>
    </footer>
  );
}
