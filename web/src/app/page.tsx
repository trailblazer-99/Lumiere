import { headers } from 'next/headers';
import { HomePageClient } from '@/components/HomePageClient';
import { getReleaseFeed } from '@/lib/releases';

export const revalidate = 300;

export default async function HomePage() {
  const [feed, headerList] = await Promise.all([getReleaseFeed(), headers()]);

  const archHint = (headerList.get('sec-ch-ua-arch') || '').toLowerCase();
  const userAgent = (headerList.get('user-agent') || '').toLowerCase();
  const initialArch: 'x64' | 'arm64' =
    archHint.includes('arm') || userAgent.includes('arm64') || userAgent.includes('aarch64')
      ? 'arm64'
      : 'x64';

  return <HomePageClient feed={feed} initialArch={initialArch} />;
}
