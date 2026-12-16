import type { Metadata } from 'next';
import { cookies } from 'next/headers';
import './globals.css';
import { Providers, type ThemeChoice } from './providers';

const siteOrigin = process.env.VERCEL_PROJECT_PRODUCTION_URL
  ? `https://${process.env.VERCEL_PROJECT_PRODUCTION_URL}`
  : process.env.VERCEL_URL
    ? `https://${process.env.VERCEL_URL}`
    : 'http://localhost:3000';

export const metadata: Metadata = {
  metadataBase: new URL(siteOrigin),
  title: 'Lumière Media Player — Interactive Fluent 2 Web Experience',
  description:
    'Explore Lumière Media Player: native Windows 10/11 HDR10 & Dolby Vision playback, 10-band Audio DSP equalizer, smart TMDB episode matching, AI search, and Lumex LAN streaming.',
  icons: {
    icon: '/lumiere-icon.png',
  },
  openGraph: {
    title: 'Lumière Media Player',
    description:
      'Native WinUI 3 media player for x64 & ARM64 Windows — HDR tone mapping, 10-band DSP EQ, TMDB library curation, AI search, and user-controlled updates.',
    images: ['/lumiere-icon.png'],
  },
};

export default async function RootLayout({ children }: { children: React.ReactNode }) {
  const cookieStore = await cookies();
  const rawTheme = cookieStore.get('lumiere_theme')?.value;
  const initialChoice: ThemeChoice =
    rawTheme === 'light' || rawTheme === 'dark' || rawTheme === 'auto' ? rawTheme : 'auto';

  return (
    <html lang="en" suppressHydrationWarning>
      <body>
        <Providers initialChoice={initialChoice}>{children}</Providers>
      </body>
    </html>
  );
}
