'use client';

import Link from 'next/link';
import {
  Badge,
  Button,
  makeStyles,
  shorthands,
  tokens,
} from '@fluentui/react-components';
import {
  ArrowDownload20Regular,
  Desktop16Regular,
  WeatherMoon16Regular,
  WeatherSunny16Regular,
} from '@fluentui/react-icons';
import { useLumiereTheme, type ThemeChoice } from '@/app/providers';
import { INSTALLER_URLS } from '@/lib/constants';

const useStyles = makeStyles({
  headerRelative: {
    position: 'relative',
    zIndex: 100,
    backdropFilter: 'blur(20px) saturate(180%)',
    WebkitBackdropFilter: 'blur(20px) saturate(180%)',
    backgroundColor: 'color-mix(in srgb, var(--colorNeutralBackground1) 84%, transparent)',
    ...shorthands.borderBottom('1px', 'solid', tokens.colorNeutralStroke2),
  },
  header: {
    position: 'sticky',
    top: 0,
    zIndex: 100,
    backdropFilter: 'blur(20px) saturate(180%)',
    WebkitBackdropFilter: 'blur(20px) saturate(180%)',
    backgroundColor: 'color-mix(in srgb, var(--colorNeutralBackground1) 84%, transparent)',
    ...shorthands.borderBottom('1px', 'solid', tokens.colorNeutralStroke2),
  },
  inner: {
    maxWidth: '1240px',
    marginLeft: 'auto',
    marginRight: 'auto',
    ...shorthands.padding(tokens.spacingVerticalS, tokens.spacingHorizontalXXL),
    minHeight: '60px',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    columnGap: tokens.spacingHorizontalM,
    '@media (max-width: 640px)': {
      ...shorthands.padding(tokens.spacingVerticalS, tokens.spacingHorizontalL),
      columnGap: tokens.spacingHorizontalS,
    },
  },
  brand: {
    display: 'inline-flex',
    alignItems: 'center',
    columnGap: tokens.spacingHorizontalS,
    color: tokens.colorNeutralForeground1,
    textDecorationLine: 'none',
    fontWeight: tokens.fontWeightSemibold,
    fontSize: tokens.fontSizeBase400,
    whiteSpace: 'nowrap',
    flexShrink: 0,
    '@media (max-width: 640px)': {
      fontSize: tokens.fontSizeBase300,
    },
  },
  brandTitle: {
    '@media (max-width: 440px)': {
      display: 'none',
    },
  },
  brandCompact: {
    display: 'none',
    '@media (max-width: 440px)': {
      display: 'inline',
    },
  },
  brandIcon: {
    width: '28px',
    height: '28px',
    borderRadius: tokens.borderRadiusLarge,
    flexShrink: 0,
  },
  nav: {
    display: 'flex',
    alignItems: 'center',
    columnGap: '2px',
    '@media (max-width: 1120px)': {
      display: 'none',
    },
  },
  navLink: {
    color: tokens.colorNeutralForeground2,
    textDecorationLine: 'none',
    fontWeight: tokens.fontWeightMedium,
    fontSize: tokens.fontSizeBase300,
    whiteSpace: 'nowrap',
    ...shorthands.padding('6px', '10px'),
    borderRadius: tokens.borderRadiusMedium,
    ':hover': {
      backgroundColor: tokens.colorNeutralBackground1Hover,
      color: tokens.colorNeutralForeground1,
    },
  },
  actions: {
    display: 'flex',
    alignItems: 'center',
    columnGap: tokens.spacingHorizontalS,
    flexShrink: 0,
  },
  themeGroup: {
    display: 'inline-flex',
    alignItems: 'center',
    columnGap: '2px',
    ...shorthands.padding('3px'),
    backgroundColor: tokens.colorNeutralBackground3,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    borderRadius: tokens.borderRadiusXLarge,
  },
  themeBtn: {
    minWidth: 'auto',
    height: '26px',
    whiteSpace: 'nowrap',
    ...shorthands.padding('0px', '8px'),
    fontSize: tokens.fontSizeBase200,
    '@media (max-width: 640px)': {
      ...shorthands.padding('0px', '6px'),
    },
  },
  themeLabel: {
    '@media (max-width: 480px)': {
      display: 'none',
    },
  },
  hubLink: {
    whiteSpace: 'nowrap',
    '@media (max-width: 780px)': {
      display: 'none',
    },
  },
  downloadBtn: {
    whiteSpace: 'nowrap',
    '@media (max-width: 640px)': {
      display: 'none',
    },
  },
});

export function SiteHeader({
  latestVersion,
  sticky = true,
}: {
  latestVersion: string;
  sticky?: boolean;
}) {
  const styles = useStyles();
  const { choice, setChoice } = useLumiereTheme();

  const themeOptions: { id: ThemeChoice; label: string; icon: React.ReactElement }[] = [
    { id: 'auto', label: 'Auto', icon: <Desktop16Regular /> },
    { id: 'light', label: 'Light', icon: <WeatherSunny16Regular /> },
    { id: 'dark', label: 'Dark', icon: <WeatherMoon16Regular /> },
  ];

  return (
    <header className={sticky ? styles.header : styles.headerRelative}>
      <div className={styles.inner}>
        <Link href="/" className={styles.brand}>
          {/* eslint-disable-next-line @next/next/no-img-element */}
          <img src="/lumiere-icon.png" alt="Lumière icon" className={styles.brandIcon} />
          <span className={styles.brandTitle}>Lumière Media Player</span>
          <span className={styles.brandCompact}>Lumière</span>
          <Badge appearance="tint" color="brand" size="small">
            v{latestVersion}
          </Badge>
        </Link>

        <nav className={styles.nav} aria-label="Main navigation">
          <Link href="/#app" className={styles.navLink}>
            Interactive App
          </Link>
          <Link href="/#install" className={styles.navLink}>
            Download &amp; Install
          </Link>
          <Link href="/#releases" className={styles.navLink}>
            Releases
          </Link>
          <Link href="/privacy" className={styles.navLink}>
            Privacy
          </Link>
        </nav>

        <div className={styles.actions}>
          <div className={styles.themeGroup} role="group" aria-label="Theme mode">
            {themeOptions.map((opt) => (
              <Button
                key={opt.id}
                size="small"
                appearance={choice === opt.id ? 'secondary' : 'subtle'}
                className={styles.themeBtn}
                icon={opt.icon}
                aria-label={`Theme ${opt.label}`}
                aria-pressed={choice === opt.id}
                onClick={() => setChoice(opt.id)}
              >
                <span className={styles.themeLabel}>{opt.label}</span>
              </Button>
            ))}
          </div>

          <Button
            as="a"
            href={INSTALLER_URLS.githubPagesHub}
            target="_blank"
            rel="noopener noreferrer"
            appearance="outline"
            size="medium"
            className={styles.hubLink}
          >
            GitHub Pages
          </Button>

          <Button
            as="a"
            href="/#install"
            appearance="primary"
            size="medium"
            className={styles.downloadBtn}
            icon={<ArrowDownload20Regular />}
          >
            Download
          </Button>
        </div>
      </div>
    </header>
  );
}
