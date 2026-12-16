export interface LumiereMediaEntry {
  id: string;
  tmdbId?: number;
  mediaType: 'movie' | 'tv' | 'music' | 'local';
  title: string;
  subtitle: string;
  year: string;
  rating?: string;
  overview: string;
  posterUrl: string | null;
  backdropUrl: string | null;
  logoUrl: string | null;
  trailerKey?: string | null;
  runtimeText?: string;
  genres?: string[];
  accentGradient: string;
  durationText: string;
  sourceFile?: string;
  localObjectUrl?: string;
}

export interface LumiereCastMember {
  name: string;
  character: string;
  profileUrl: string | null;
}

export interface LumiereDetailsPayload {
  item: LumiereMediaEntry;
  cast: LumiereCastMember[];
  similar: LumiereMediaEntry[];
  trailerKey: string | null;
  tagline?: string;
}

export interface TmdbShowcaseResponse {
  connected: boolean;
  source: 'lumiere-proxy' | 'server-env' | 'offline';
  movies: LumiereMediaEntry[];
  tvShows: LumiereMediaEntry[];
  featuredHero: LumiereMediaEntry | null;
  searchResults: LumiereMediaEntry[];
}

export interface EpisodeResolveResponse {
  connected: boolean;
  matchedBy: 'tmdb-live' | 'heuristic-preview';
  kind: string;
  showTitle: string;
  episodeLabel: string;
  overview: string;
  posterUrl: string | null;
  stillUrl: string | null;
  logoUrl: string | null;
  pipeline: string[];
  accentGradient: string;
}

export const AUDIO_TRACKS = [
  {
    id: 'trk-1',
    title: 'Midnight Telemetry',
    artist: 'Signal Ensemble',
    album: 'Fluent Waves (24-bit FLAC)',
    folderChip: 'Music\\Lossless',
    duration: '04:19',
    accent: 'linear-gradient(135deg, #0f6cbd, #4f46e5)',
  },
  {
    id: 'trk-2',
    title: 'Solaris Horizon',
    artist: 'Aurora Project',
    album: 'HDR Soundscapes',
    folderChip: 'Music\\Hi-Res',
    duration: '05:02',
    accent: 'linear-gradient(135deg, #9a3412, #ea580c)',
  },
  {
    id: 'trk-3',
    title: 'Mica Glass Echoes',
    artist: 'Klara Lindqvist',
    album: 'Studio Sessions',
    folderChip: 'Downloads\\FLAC',
    duration: '03:44',
    accent: 'linear-gradient(135deg, #065f46, #0284c7)',
  },
  {
    id: 'trk-4',
    title: 'Velocity in P3',
    artist: 'Analog Drift',
    album: 'Night Drive Mix',
    folderChip: 'Music\\Synthwave',
    duration: '04:36',
    accent: 'linear-gradient(135deg, #831843, #db2777)',
  },
] as const;

export const OFFLINE_MOVIES: LumiereMediaEntry[] = [
  {
    id: 'movie-693134',
    tmdbId: 693134,
    mediaType: 'movie',
    title: 'Dune: Part Two',
    subtitle: '2024 • ★ 8.2',
    year: '2024',
    rating: '8.2',
    overview: 'Paul Atreides unites with Chani and the Fremen while seeking revenge against the conspirators who destroyed his family.',
    posterUrl: null,
    backdropUrl: null,
    logoUrl: null,
    accentGradient: 'linear-gradient(135deg, #27272a, #18181b)',
    durationText: '02:46:12',
    sourceFile: 'D:\\Movies\\Dune Part Two (2024).mkv',
  },
  {
    id: 'movie-27205',
    tmdbId: 27205,
    mediaType: 'movie',
    title: 'Inception',
    subtitle: '2010 • ★ 8.4',
    year: '2010',
    rating: '8.4',
    overview: 'A thief who steals corporate secrets through dream-sharing technology is offered the inverse task of planting an idea.',
    posterUrl: null,
    backdropUrl: null,
    logoUrl: null,
    accentGradient: 'linear-gradient(135deg, #1e293b, #0f172a)',
    durationText: '02:28:08',
    sourceFile: 'D:\\Movies\\Inception (2010).mkv',
  },
];

export const OFFLINE_TV_SHOWS: LumiereMediaEntry[] = [
  {
    id: 'tv-114478',
    tmdbId: 114478,
    mediaType: 'tv',
    title: 'Star Wars: Visions',
    subtitle: '2021 • ★ 7.3',
    year: '2021',
    rating: '7.3',
    overview: 'Animated anthology celebrating Star Wars through diverse studio perspectives.',
    posterUrl: null,
    backdropUrl: null,
    logoUrl: null,
    accentGradient: 'linear-gradient(135deg, #1e293b, #090d16)',
    durationText: '00:22:08',
    sourceFile: 'D:\\Star Wars - Visions - Lop & Ocho.mkv',
  },
  {
    id: 'tv-224372',
    tmdbId: 224372,
    mediaType: 'tv',
    title: 'A Knight of the Seven Kingdoms',
    subtitle: '2026 • ★ 8.1',
    year: '2026',
    rating: '8.1',
    overview: 'A century before Game of Thrones, Ser Duncan the Tall and Egg wander Westeros.',
    posterUrl: null,
    backdropUrl: null,
    logoUrl: null,
    accentGradient: 'linear-gradient(135deg, #27272a, #18181b)',
    durationText: '00:48:15',
    sourceFile: 'D:\\A Knight of the Seven Kingdoms - Seven.mkv',
  },
];
