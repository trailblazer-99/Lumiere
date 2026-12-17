import fs from 'node:fs/promises';
import path from 'node:path';
import {
  DEFAULT_CER_URL,
  FALLBACK_CHANGELOG,
  REPOSITORY,
  type ChangelogEntry,
  type ChangelogSection,
  type ReleaseAssetSummary,
  type ReleaseFeedPayload,
} from './constants';

export type {
  ChangelogEntry,
  ChangelogSection,
  ReleaseAssetSummary,
  ReleaseFeedPayload,
};
export { INSTALLER_URLS } from './constants';

export function parseChangelogMarkdown(markdown: string): ChangelogEntry[] {
  const entries: ChangelogEntry[] = [];
  const lines = markdown.split(/\r?\n/);

  let current: ChangelogEntry | null = null;
  let currentGroup: ChangelogSection | null = null;

  for (const line of lines) {
    const versionMatch = line.match(/^##\s+\[([^\]]+)\](?:\s*-\s*(\d{4}-\d{2}-\d{2}))?/);
    if (versionMatch) {
      if (current) {
        if (currentGroup) {
          current.sections.push(currentGroup);
          currentGroup = null;
        }
        entries.push(current);
      }
      current = {
        version: versionMatch[1].trim(),
        date: versionMatch[2]?.trim() ?? '',
        sections: [],
      };
      continue;
    }

    if (!current) continue;

    const sectionMatch = line.match(/^###\s+(.+)$/);
    if (sectionMatch) {
      if (currentGroup) {
        current.sections.push(currentGroup);
      }
      currentGroup = {
        heading: sectionMatch[1].trim(),
        items: [],
      };
      continue;
    }

    const bulletMatch = line.match(/^\s*-\s+(.+)$/);
    if (bulletMatch) {
      if (!currentGroup) {
        currentGroup = { heading: 'Changes', items: [] };
      }
      const clean = bulletMatch[1].replaceAll('**', '').replaceAll('`', '').trim();
      currentGroup.items.push(clean);
    }
  }

  if (current) {
    if (currentGroup) {
      current.sections.push(currentGroup);
    }
    entries.push(current);
  }

  return entries.length > 0 ? entries : FALLBACK_CHANGELOG;
}

async function readChangelogSafe(): Promise<ChangelogEntry[]> {
  const candidates = [
    path.join(process.cwd(), 'CHANGELOG.md'),
    path.resolve(process.cwd(), '..', 'CHANGELOG.md'),
  ];

  for (const filePath of candidates) {
    try {
      const content = await fs.readFile(/*turbopackIgnore: true*/ filePath, 'utf8');
      if (content.trim().length > 0) {
        return parseChangelogMarkdown(content);
      }
    } catch {
      // Try next candidate
    }
  }

  return FALLBACK_CHANGELOG;
}

interface GitHubAssetDto {
  name: string;
  size: number;
  download_count: number;
  browser_download_url: string;
}

interface GitHubReleaseDto {
  tag_name: string;
  name: string;
  published_at: string;
  prerelease: boolean;
  html_url: string;
  body: string;
  assets: GitHubAssetDto[];
}

function buildFallbackReleases(changelog: ChangelogEntry[]): ReleaseAssetSummary[] {
  const v168 = changelog.find((c) => c.version === '1.0.1.168');
  return [
    {
      tag: 'v1.0.1.168',
      version: '1.0.1.168',
      name: 'Lumière Media Player v1.0.1.168',
      date: v168?.date || '2026-12-16',
      prerelease: false,
      htmlUrl: `https://github.com/${REPOSITORY}/releases/tag/v1.0.1.168`,
      bundleUrl: `https://github.com/${REPOSITORY}/releases/download/v1.0.1.168/LumiereMediaPlayer_1.0.1.168_x64_arm64.msixbundle`,
      bundleName: 'LumiereMediaPlayer_1.0.1.168_x64_arm64.msixbundle',
      bundleSize: '',
      sha256: '',
      downloadCount: 0,
      cerUrl: DEFAULT_CER_URL,
      sections: v168?.sections ?? FALLBACK_CHANGELOG[1].sections,
    },
  ];
}

export async function getReleaseFeed(): Promise<ReleaseFeedPayload> {
  const changelog = await readChangelogSafe();

  try {
    const headers: Record<string, string> = {
      Accept: 'application/vnd.github+json',
      'User-Agent': 'LumiereMediaPlayer-Web/1.0',
    };
    if (process.env.GITHUB_TOKEN) {
      headers.Authorization = `Bearer ${process.env.GITHUB_TOKEN}`;
    }

    const res = await fetch(`https://api.github.com/repos/${REPOSITORY}/releases?per_page=12`, {
      headers,
      next: { revalidate: 300 },
    });

    if (res.ok) {
      const apiReleases = (await res.json()) as GitHubReleaseDto[];
      if (Array.isArray(apiReleases) && apiReleases.length > 0) {
        const mapped: ReleaseAssetSummary[] = apiReleases.map((rel) => {
          const tag = rel.tag_name || '';
          const version = tag.replace(/^v/, '').replace(/-(test|beta)$/, '');
          const bundle = (rel.assets || []).find((a) => a.name.endsWith('.msixbundle'));
          const cer = (rel.assets || []).find((a) => a.name.endsWith('.cer'));
          const logMatch = changelog.find((c) => c.version === version);
          const downloads = (rel.assets || []).reduce((sum, a) => sum + (a.download_count || 0), 0);

          return {
            tag,
            version,
            name: rel.name || `Lumière Media Player v${version}`,
            date: rel.published_at ? rel.published_at.slice(0, 10) : '',
            prerelease: !!rel.prerelease,
            htmlUrl: rel.html_url,
            bundleUrl: bundle?.browser_download_url || rel.html_url,
            bundleName: bundle?.name || '',
            bundleSize: bundle ? `${(bundle.size / (1024 * 1024)).toFixed(1)} MB` : '',
            sha256: '',
            downloadCount: downloads,
            cerUrl: cer?.browser_download_url || DEFAULT_CER_URL,
            sections: logMatch?.sections ?? [],
            body: rel.body || '',
          };
        });

        const latestStable = mapped.find((r) => !r.prerelease) ?? null;
        const latestPreview = mapped.find((r) => r.prerelease) ?? null;
        const totalDownloads = mapped.reduce((sum, r) => sum + r.downloadCount, 0);

        return {
          repository: REPOSITORY,
          generatedAtUtc: new Date().toISOString(),
          latestVersion: latestStable?.version || mapped[0].version,
          latestStable,
          latestPreview,
          totalDownloads,
          releases: mapped,
          changelog,
          source: 'github-live',
        };
      }
    }
  } catch {
    // Fall back cleanly if GitHub API is unreachable or rate-limited
  }

  const fallback = buildFallbackReleases(changelog);
  return {
    repository: REPOSITORY,
    generatedAtUtc: new Date().toISOString(),
    latestVersion: fallback[0].version,
    latestStable: fallback[0],
    latestPreview: null,
    totalDownloads: 0,
    releases: fallback,
    changelog,
    source: 'fallback',
  };
}

export async function findReleaseByTag(tag: string): Promise<ReleaseAssetSummary | null> {
  const feed = await getReleaseFeed();
  const decoded = decodeURIComponent(tag);
  return feed.releases.find((r) => r.tag === decoded || r.version === decoded) ?? null;
}
