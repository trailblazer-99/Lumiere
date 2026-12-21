import { NextRequest, NextResponse } from 'next/server';
import {
  OFFLINE_MOVIES,
  OFFLINE_TV_SHOWS,
  type EpisodeResolveResponse,
  type LumiereCastMember,
  type LumiereDetailsPayload,
  type LumiereMediaEntry,
  type TmdbShowcaseResponse,
} from '@/lib/lumiereMediaData';

const TMDB_API_BASE = 'https://api.themoviedb.org/3';
const TMDB_W500 = 'https://image.tmdb.org/t/p/w500';
const TMDB_W1280 = 'https://image.tmdb.org/t/p/w1280';

const ALLOWED_ORIGIN = process.env.ALLOWED_ORIGIN?.trim() || '';
const CORS_HEADERS: Record<string, string> = {
  ...(ALLOWED_ORIGIN ? { 'Access-Control-Allow-Origin': ALLOWED_ORIGIN } : {}),
  'Access-Control-Allow-Methods': 'GET, OPTIONS',
  'Access-Control-Allow-Headers': 'Content-Type',
  'Cache-Control': 'public, s-maxage=300, stale-while-revalidate=600',
};

interface ProxyAuth {
  mode: 'lumiere-proxy' | 'server-env' | 'offline';
  proxyUrl?: string;
  proxyToken?: string;
  directKey?: string;
}

function getProxyAuth(): ProxyAuth {
  const proxyUrl = process.env.LUMIERE_PROXY_URL?.trim();
  const proxyToken = process.env.LUMIERE_PROXY_TOKEN?.trim();
  if (proxyUrl && proxyToken) {
    return { mode: 'lumiere-proxy', proxyUrl, proxyToken };
  }

  const directKey = process.env.TMDB_API_KEY?.trim();
  if (directKey) {
    return { mode: 'server-env', directKey };
  }

  return { mode: 'offline' };
}

async function fetchTmdb<T>(
  endpointPath: string,
  params: Record<string, string>,
  auth: ProxyAuth,
): Promise<T | null> {
  if (auth.mode === 'offline') return null;
  const qs = new URLSearchParams(params);

  try {
    if (auth.mode === 'lumiere-proxy' && auth.proxyUrl && auth.proxyToken) {
      const clean = endpointPath.replace(/^\/+/, '');
      const q = qs.toString();
      const target = `${auth.proxyUrl.replace(/\/+$/, '')}/tmdb/${clean}${q ? `?${q}` : ''}`;
      const res = await fetch(target, {
        headers: {
          'X-Lumiere-App-Token': auth.proxyToken,
          Accept: 'application/json',
        },
        next: { revalidate: 300 },
      });
      if (!res.ok) return null;
      return (await res.json()) as T;
    }

    if (auth.directKey) {
      const headers: HeadersInit = { Accept: 'application/json' };
      if (auth.directKey.length > 48 || auth.directKey.includes('.')) {
        headers.Authorization = `Bearer ${auth.directKey}`;
      } else {
        qs.set('api_key', auth.directKey);
      }
      const target = `${TMDB_API_BASE}/${endpointPath.replace(/^\/+/, '')}?${qs.toString()}`;
      const res = await fetch(target, { headers, next: { revalidate: 300 } });
      if (!res.ok) return null;
      return (await res.json()) as T;
    }
  } catch {
    return null;
  }
  return null;
}

interface RawTmdbEntry {
  id: number;
  media_type?: 'movie' | 'tv';
  title?: string;
  name?: string;
  release_date?: string;
  first_air_date?: string;
  vote_average?: number;
  overview?: string;
  poster_path?: string | null;
  backdrop_path?: string | null;
}

interface RawTmdbDetails extends RawTmdbEntry {
  tagline?: string;
  runtime?: number;
  episode_run_time?: number[];
  genres?: { id: number; name: string }[];
  images?: { logos?: { file_path: string }[] };
  videos?: { results?: { key: string; site: string; type: string; official?: boolean }[] };
  credits?: {
    cast?: { name: string; character?: string; profile_path?: string | null }[];
  };
  similar?: { results?: RawTmdbEntry[] };
}

function toMediaEntry(raw: RawTmdbEntry, forcedType: 'movie' | 'tv', logoPath?: string | null): LumiereMediaEntry {
  const title = raw.title || raw.name || 'Untitled';
  const year = (raw.release_date || raw.first_air_date || '').slice(0, 4) || '';
  const rating = typeof raw.vote_average === 'number' && raw.vote_average > 0
    ? raw.vote_average.toFixed(1)
    : '';
  const subParts = [year, rating ? `★ ${rating}` : ''].filter(Boolean);

  return {
    id: `${forcedType}-${raw.id}`,
    tmdbId: raw.id,
    mediaType: forcedType,
    title,
    subtitle: subParts.join(' • ') || (forcedType === 'tv' ? 'Series' : 'Feature'),
    year,
    rating: rating || undefined,
    overview: raw.overview || '',
    posterUrl: raw.poster_path ? `${TMDB_W500}${raw.poster_path}` : null,
    backdropUrl: raw.backdrop_path ? `${TMDB_W1280}${raw.backdrop_path}` : null,
    logoUrl: logoPath ? `${TMDB_W500}${logoPath}` : null,
    accentGradient: 'linear-gradient(135deg, #27272a, #18181b)',
    durationText: forcedType === 'tv' ? '00:44:20' : '02:14:00',
  };
}

async function resolveEpisode(rawQuery: string, auth: ProxyAuth): Promise<EpisodeResolveResponse> {
  const input = rawQuery.trim() || 'D:\\Star Wars - Visions - Lop & Ocho.mkv';
  const cleaned = input
    .replace(/^[a-zA-Z]:\\/, '')
    .replace(/\.[^/.]+$/, '')
    .replace(/^(movies|shows)\\/i, '');

  const parts = cleaned.split(/\s*-\s*/).map((p) => p.trim()).filter(Boolean);
  const candidateShow = parts.length >= 2 ? parts.slice(0, -1).join(' ') : cleaned;
  const candidateEpisode = parts.length >= 2 ? parts[parts.length - 1] : '';

  if (auth.mode !== 'offline') {
    const tvSearch = await fetchTmdb<{ results?: RawTmdbEntry[] }>(
      'search/tv',
      { query: candidateShow, include_adult: 'false' },
      auth,
    );
    const best = tvSearch?.results?.[0];
    if (best) {
      const [details, s1] = await Promise.all([
        fetchTmdb<RawTmdbDetails>(
          `tv/${best.id}`,
          { append_to_response: 'images', include_image_language: 'en,null' },
          auth,
        ),
        candidateEpisode
          ? fetchTmdb<{
              episodes?: { episode_number: number; name: string; overview?: string; still_path?: string | null }[];
            }>(`tv/${best.id}/season/1`, {}, auth)
          : Promise.resolve(null),
      ]);

      const logoPath = details?.images?.logos?.[0]?.file_path ?? null;
      let stillUrl: string | null = null;
      let episodeLabel = `${best.first_air_date?.slice(0, 4) || ''} • TV Series`;
      let overview = best.overview || '';

      if (candidateEpisode && s1?.episodes) {
        const lowerEp = candidateEpisode.toLowerCase().normalize('NFKD').replace(/[\u0300-\u036f]/g, '');
        const match = s1.episodes.find((ep) => {
          const epNorm = ep.name.toLowerCase().normalize('NFKD').replace(/[\u0300-\u036f]/g, '');
          return epNorm === lowerEp || epNorm.includes(lowerEp);
        });
        if (match) {
          episodeLabel = `Season 1 Episode ${match.episode_number} • ${match.name}`;
          stillUrl = match.still_path ? `${TMDB_W500}${match.still_path}` : null;
          if (match.overview) overview = match.overview;
        }
      }

      return {
        connected: true,
        matchedBy: 'tmdb-live',
        kind: candidateEpisode ? 'TV Episode (Azure TMDB)' : 'TV Series (Azure TMDB)',
        showTitle: best.name || candidateShow,
        episodeLabel,
        overview,
        posterUrl: best.poster_path ? `${TMDB_W500}${best.poster_path}` : null,
        stillUrl,
        logoUrl: logoPath ? `${TMDB_W500}${logoPath}` : null,
        pipeline: [
          `Parsed show "${candidateShow}"${candidateEpisode ? ` + episode "${candidateEpisode}"` : ''}`,
          `Matched TMDB TV ID ${best.id} via Azure LumiereProxy`,
          stillUrl ? 'Loaded real TMDB Episode Still, Series Poster & Clearlogo' : 'Loaded live TMDB Series Poster',
        ],
        accentGradient: 'linear-gradient(135deg, #27272a, #18181b)',
      };
    }
  }

  return {
    connected: false,
    matchedBy: 'heuristic-preview',
    kind: 'TV Episode',
    showTitle: candidateShow || 'Star Wars: Visions',
    episodeLabel: candidateEpisode ? `Episode: ${candidateEpisode}` : 'Local filename parse preview',
    overview: 'Live TMDB stills and posters are currently unavailable; showing local filename parse preview.',
    posterUrl: null,
    stillUrl: null,
    logoUrl: null,
    pipeline: [
      `Parsed show "${candidateShow}"`,
      'Checked TMDB movie fallback -> TV resolution',
    ],
    accentGradient: 'linear-gradient(135deg, #27272a, #18181b)',
  };
}

export async function OPTIONS() {
  return new NextResponse(null, { status: 204, headers: CORS_HEADERS });
}

export async function GET(request: NextRequest) {
  const auth = getProxyAuth();
  const { searchParams } = new URL(request.url);
  const action = searchParams.get('action') || 'showcase';

  if (action === 'episode') {
    const q = searchParams.get('query') || '';
    const ep = await resolveEpisode(q, auth);
    return NextResponse.json(ep, { headers: CORS_HEADERS });
  }

  if (action === 'details') {
    const id = Number(searchParams.get('id'));
    const type = searchParams.get('type') === 'tv' ? 'tv' : 'movie';
    if (!id || auth.mode === 'offline') {
      return NextResponse.json({ error: 'Details require active Azure/TMDB connection' }, { status: 404, headers: CORS_HEADERS });
    }

    const raw = await fetchTmdb<RawTmdbDetails>(
      `${type}/${id}`,
      { append_to_response: 'images,videos,credits,similar', include_image_language: 'en,null' },
      auth,
    );
    if (!raw) {
      return NextResponse.json({ error: 'Not found' }, { status: 404, headers: CORS_HEADERS });
    }

    const logoPath = raw.images?.logos?.[0]?.file_path ?? null;
    const item = toMediaEntry(raw, type, logoPath);
    const runtimeMin = raw.runtime ?? raw.episode_run_time?.[0];
    item.runtimeText = runtimeMin ? `${runtimeMin} min` : undefined;
    item.genres = (raw.genres || []).map((g) => g.name).slice(0, 4);

    const trailer =
      raw.videos?.results?.find((v) => v.site === 'YouTube' && v.type === 'Trailer' && v.official) ||
      raw.videos?.results?.find((v) => v.site === 'YouTube');
    item.trailerKey = trailer?.key || null;

    const cast: LumiereCastMember[] = (raw.credits?.cast || []).slice(0, 6).map((c) => ({
      name: c.name,
      character: c.character || '',
      profileUrl: c.profile_path ? `${TMDB_W500}${c.profile_path}` : null,
    }));

    const similar = (raw.similar?.results || [])
      .filter((s) => s.poster_path)
      .slice(0, 6)
      .map((s) => toMediaEntry(s, type));

    const payload: LumiereDetailsPayload = {
      item,
      cast,
      similar,
      trailerKey: trailer?.key || null,
      tagline: raw.tagline || undefined,
    };

    return NextResponse.json(payload, { headers: CORS_HEADERS });
  }

  // Default: action=showcase
  const query = (searchParams.get('q') || '').trim();
  const sort = searchParams.get('sort') === 'top_rated' ? 'top_rated' : 'trending';
  const genreId = searchParams.get('genre')?.trim() || '';

  if (auth.mode === 'offline') {
    const payload: TmdbShowcaseResponse = {
      connected: false,
      source: 'offline',
      movies: OFFLINE_MOVIES,
      tvShows: OFFLINE_TV_SHOWS,
      featuredHero: OFFLINE_MOVIES[0] ?? null,
      searchResults: [],
    };
    return NextResponse.json(payload, { headers: CORS_HEADERS });
  }

  const movieEndpoint = genreId
    ? 'discover/movie'
    : sort === 'top_rated'
      ? 'movie/top_rated'
      : 'trending/movie/week';

  const tvEndpoint = genreId
    ? 'discover/tv'
    : sort === 'top_rated'
      ? 'tv/top_rated'
      : 'trending/tv/week';

  const movieParams: Record<string, string> = { language: 'en-US' };
  const tvParams: Record<string, string> = { language: 'en-US' };
  if (genreId) {
    movieParams.with_genres = genreId;
    tvParams.with_genres = genreId;
    movieParams.sort_by = sort === 'top_rated' ? 'vote_average.desc' : 'popularity.desc';
    tvParams.sort_by = sort === 'top_rated' ? 'vote_average.desc' : 'popularity.desc';
    if (sort === 'top_rated') {
      movieParams['vote_count.gte'] = '300';
      tvParams['vote_count.gte'] = '200';
    }
  }

  const [mRes, tRes, sRes] = await Promise.all([
    fetchTmdb<{ results?: RawTmdbEntry[] }>(movieEndpoint, movieParams, auth),
    fetchTmdb<{ results?: RawTmdbEntry[] }>(tvEndpoint, tvParams, auth),
    query
      ? fetchTmdb<{ results?: RawTmdbEntry[] }>(
          'search/multi',
          { query, include_adult: 'false', language: 'en-US' },
          auth,
        )
      : Promise.resolve(null),
  ]);

  const movies = (mRes?.results || [])
    .filter((r) => r.poster_path)
    .slice(0, 16)
    .map((r) => toMediaEntry(r, 'movie'));

  const tvShows = (tRes?.results || [])
    .filter((r) => r.poster_path)
    .slice(0, 16)
    .map((r) => toMediaEntry(r, 'tv'));

  let featuredHero: LumiereMediaEntry | null = movies[0] || tvShows[0] || null;
  if (featuredHero?.tmdbId) {
    const heroDetails = await fetchTmdb<RawTmdbDetails>(
      `${featuredHero.mediaType}/${featuredHero.tmdbId}`,
      { append_to_response: 'images,videos', include_image_language: 'en,null' },
      auth,
    );
    const logoPath = heroDetails?.images?.logos?.[0]?.file_path ?? null;
    const trailer = heroDetails?.videos?.results?.find((v) => v.site === 'YouTube');
    if (logoPath || trailer) {
      featuredHero = {
        ...featuredHero,
        logoUrl: logoPath ? `${TMDB_W500}${logoPath}` : null,
        trailerKey: trailer?.key || null,
      };
    }
  }

  const searchResults = (sRes?.results || [])
    .filter((r) => (r.media_type === 'movie' || r.media_type === 'tv') && (r.poster_path || r.backdrop_path))
    .slice(0, 16)
    .map((r) => toMediaEntry(r, r.media_type === 'tv' ? 'tv' : 'movie'));

  const payload: TmdbShowcaseResponse = {
    connected: movies.length > 0 || tvShows.length > 0,
    source: auth.mode,
    movies: movies.length > 0 ? movies : OFFLINE_MOVIES,
    tvShows: tvShows.length > 0 ? tvShows : OFFLINE_TV_SHOWS,
    featuredHero,
    searchResults,
  };

  return NextResponse.json(payload, { headers: CORS_HEADERS });
}
