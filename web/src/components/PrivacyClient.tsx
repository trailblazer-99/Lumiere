'use client';

import { useRouter } from 'next/navigation';
import {
  Badge,
  Body1,
  Body1Strong,
  Button,
  Title1,
  makeStyles,
  shorthands,
  tokens,
} from '@fluentui/react-components';
import { ArrowLeft20Regular } from '@fluentui/react-icons';
import { SiteFooter } from './SiteFooter';
import { SiteHeader } from './SiteHeader';

const useStyles = makeStyles({
  main: {
    maxWidth: '920px',
    marginLeft: 'auto',
    marginRight: 'auto',
    ...shorthands.padding('40px', tokens.spacingHorizontalXXL, '48px'),
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXL,
  },
  card: {
    backgroundColor: tokens.colorNeutralBackground1,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    borderRadius: tokens.borderRadiusXLarge,
    ...shorthands.padding(tokens.spacingVerticalXXL, tokens.spacingHorizontalXXL),
    boxShadow: tokens.shadow4,
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalM,
  },
});

export function PrivacyClient({ latestVersion }: { latestVersion: string }) {
  const styles = useStyles();
  const router = useRouter();

  return (
    <>
      <SiteHeader latestVersion={latestVersion} />

      <main className={styles.main}>
        <div>
          <Button appearance="subtle" icon={<ArrowLeft20Regular />} onClick={() => router.push('/')}>
            Back to overview
          </Button>
        </div>

        <div>
          <Badge appearance="tint" color="success" style={{ marginBottom: '8px' }}>
            Zero Telemetry • Privacy First
          </Badge>
          <Title1 as="h1" style={{ display: 'block' }}>
            Privacy Policy &amp; Security Architecture
          </Title1>
        </div>

        <section className={styles.card}>
          <Body1Strong>1. Local Files &amp; Library Metadata</Body1Strong>
          <Body1 style={{ color: tokens.colorNeutralForeground2 }}>
            Lumière Media Player only scans folders you explicitly add inside Settings. Parsed track metadata, poster caches, and playback history stay in local isolated storage on your Windows device and are never uploaded or collected.
          </Body1>
        </section>

        <section className={styles.card}>
          <Body1Strong>2. Region Lookup, Streaming APIs &amp; Optional Features</Body1Strong>
          <Body1 style={{ color: tokens.colorNeutralForeground2 }}>
            Metadata discovery (TMDB, Watchmode, MusicAPI) is routed through our isolated Azure Function proxy (LumiereProxy) so server secrets are never embedded inside binaries. Region detection uses Windows Location only when enabled (or standard IP-based lookup). Optional AI features (local Ollama or your own Gemini key), embedded YouTube trailers (privacy-enhanced embeds), and Lumex peer-to-peer streaming communicate only when you use those features; refer to the repository PRIVACY_POLICY.md for exact storage and service disclosures.
          </Body1>
        </section>

        <section className={styles.card}>
          <Body1Strong>3. No Analytics &amp; User-Controlled Updates</Body1Strong>
          <Body1 style={{ color: tokens.colorNeutralForeground2 }}>
            The application contains zero tracking SDKs or crash telemetry uploads. Update checks run only when initiated by you inside Settings (or when automatic checking is explicitly enabled). Distributed under GNU GPLv3.
          </Body1>
        </section>
      </main>

      <SiteFooter />
    </>
  );
}
