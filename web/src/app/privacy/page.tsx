import type { Metadata } from 'next';
import { PrivacyClient } from '@/components/PrivacyClient';
import { getReleaseFeed } from '@/lib/releases';

export const revalidate = 300;

export const metadata: Metadata = {
  title: 'Privacy Policy — Lumière Media Player',
  description: 'Privacy-first architecture, zero telemetry commitment, and user-controlled updates in Lumière Media Player.',
};

export default async function PrivacyPage() {
  const feed = await getReleaseFeed();
  return <PrivacyClient latestVersion={feed.latestVersion} />;
}
