import type { Metadata } from 'next';
import { notFound } from 'next/navigation';
import { ReleaseDetailClient } from '@/components/ReleaseDetailClient';
import { findReleaseByTag, getReleaseFeed } from '@/lib/releases';

export const revalidate = 300;

export async function generateMetadata({
  params,
}: {
  params: Promise<{ tag: string }>;
}): Promise<Metadata> {
  const { tag } = await params;
  const release = await findReleaseByTag(tag);
  if (!release) {
    return { title: 'Release Not Found — Lumière Media Player' };
  }
  return {
    title: `${release.name} — Lumière Media Player`,
    description: `Download ${release.name} (${release.tag}) for Windows 10 & 11 x64 / ARM64 and inspect changelog details.`,
  };
}

export default async function ReleaseDetailPage({
  params,
}: {
  params: Promise<{ tag: string }>;
}) {
  const { tag } = await params;
  const [release, feed] = await Promise.all([findReleaseByTag(tag), getReleaseFeed()]);
  if (!release) {
    notFound();
  }

  return <ReleaseDetailClient release={release} latestVersion={feed.latestVersion} />;
}
