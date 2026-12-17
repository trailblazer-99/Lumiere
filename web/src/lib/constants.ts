export interface ChangelogSection {
  heading: string;
  items: string[];
}

export interface ChangelogEntry {
  version: string;
  date: string;
  sections: ChangelogSection[];
}

export interface ReleaseAssetSummary {
  tag: string;
  version: string;
  name: string;
  date: string;
  prerelease: boolean;
  htmlUrl: string;
  bundleUrl: string;
  bundleName: string;
  bundleSize: string;
  sha256: string;
  downloadCount: number;
  cerUrl: string;
  sections: ChangelogSection[];
  body?: string;
}

export interface ReleaseFeedPayload {
  repository: string;
  generatedAtUtc: string;
  latestVersion: string;
  latestStable: ReleaseAssetSummary | null;
  latestPreview: ReleaseAssetSummary | null;
  totalDownloads: number;
  releases: ReleaseAssetSummary[];
  changelog: ChangelogEntry[];
  source: 'github-live' | 'fallback';
}

export const REPOSITORY = 'trailblazer-99/Lumiere';
export const DEFAULT_CER_URL = 'https://trailblazer-99.github.io/Lumiere/LumiereMediaPlayer.cer';
const APPINSTALLER_URL = 'https://trailblazer-99.github.io/Lumiere/LumiereMediaPlayer.appinstaller';
const QUICK_INSTALL_SCRIPT_URL = 'https://trailblazer-99.github.io/Lumiere/install.ps1';

export const INSTALLER_URLS = {
  repository: `https://github.com/${REPOSITORY}`,
  releasesPage: `https://github.com/${REPOSITORY}/releases`,
  issuesPage: `https://github.com/${REPOSITORY}/issues`,
  privacyUrl: `https://github.com/${REPOSITORY}/blob/main/docs/PRIVACY_POLICY.md`,
  githubPagesHub: 'https://trailblazer-99.github.io/Lumiere/',
  appInstaller: APPINSTALLER_URL,
  certificate: DEFAULT_CER_URL,
  installScript: QUICK_INSTALL_SCRIPT_URL,
  quickInstallCommand: `powershell -ExecutionPolicy Bypass -Command "irm ${QUICK_INSTALL_SCRIPT_URL} | iex"`,
} as const;

export const FALLBACK_CHANGELOG: ChangelogEntry[] = [
  {
    version: 'Unreleased',
    date: '',
    sections: [
      {
        heading: 'Fixed',
        items: [
          'Lumex collection lifecycle & clean WebRTC shutdown stability.',
          'Updated WindowsAppSDK (2.7.2), BuildTools, Concentus, Azure Functions SDK, MSTest 4.5.3, and web patches.',
        ],
      },
    ],
  },
  {
    version: '1.0.1.168',
    date: '2026-12-16',
    sections: [
      {
        heading: 'Added',
        items: [
          'Smart TMDB TV & Episode-Name Matching for unnumbered Show - Episode Name files and show folders.',
          'Dual Fluent Design 2 Web Portals (GitHub Pages distribution hub and Vercel interactive Next.js experience).',
          'Lumex P2P quality unification and MediaCard / hover preview source badges.',
        ],
      },
      {
        heading: 'Improved & Fixed',
        items: [
          'Lumex Cross-Device LAN Streaming: Media Foundation DXGI fix, CMAF moof rebase, variable seeking, and TrueHD fallback.',
          'Startup optimization & Settings polish: Fixed ComboBox layout shift, FocusVisualPrimaryThickness crash, and update install button state.',
        ],
      },
    ],
  },
  {
    version: '1.0.1.156',
    date: '2026-11-13',
    sections: [
      {
        heading: 'Added',
        items: [
          'Signed multi-architecture x64 & ARM64 .msixbundle distribution with install.ps1 and App Installer support.',
          'Netflix & Prime Video streaming tabs alongside YouTube, Twitch, TMDB/Watchmode catalogs, and offline watchlists.',
          'Lumex local media discovery and peer-to-peer playback foundation.',
        ],
      },
    ],
  },
];
