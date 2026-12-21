'use client';

import Link from 'next/link';
import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  Badge,
  Body1,
  Body1Strong,
  Button,
  Caption1,
  FluentProvider,
  Input,
  Radio,
  RadioGroup,
  Title2,
  Title3,
  makeStyles,
  shorthands,
  tokens,
  webDarkTheme,
} from '@fluentui/react-components';
import {
  ArrowClockwise20Regular,
  ArrowDownload20Regular,
  ArrowLeft20Regular,
  Bookmark20Filled,
  Bookmark20Regular,
  CheckmarkCircle16Regular,
  Filmstrip20Regular,
  FolderOpen20Regular,
  Home20Regular,
  Library20Regular,
  MusicNote220Regular,
  Navigation20Regular,
  Play20Filled,
  PlayCircle20Regular,
  Search20Regular,
  Settings20Regular,
  Sparkle20Regular,
  Star20Regular,
  Tv20Regular,
  Video20Regular,
  WeatherMoon16Regular,
  WeatherSunny16Regular,
} from '@fluentui/react-icons';
import { useLumiereTheme, type ThemeChoice } from '@/app/providers';
import {
  AUDIO_TRACKS,
  OFFLINE_MOVIES,
  OFFLINE_TV_SHOWS,
  type EpisodeResolveResponse,
  type LumiereDetailsPayload,
  type LumiereMediaEntry,
  type TmdbShowcaseResponse,
} from '@/lib/lumiereMediaData';
import { AudioEqPlayground } from '@/components/playground/AudioEqPlayground';
import { HdrToneMapLab } from '@/components/playground/HdrToneMapLab';
import { AppMediaCard } from './AppMediaCard';
import { GlassTransportBar } from './GlassTransportBar';

type NavViewId =
  | 'home'
  | 'music'
  | 'videos'
  | 'playlists'
  | 'nowPlaying'
  | 'movies'
  | 'tv'
  | 'settings';

const WATCHLIST_STORAGE_KEY = 'lumiere_web_watchlist_v1';

const NAV_ITEMS: { id: NavViewId; label: string; group: 'top' | 'streaming' | 'footer'; icon: React.ReactElement }[] = [
  { id: 'home', label: 'Home', group: 'top', icon: <Home20Regular /> },
  { id: 'music', label: 'Music', group: 'top', icon: <MusicNote220Regular /> },
  { id: 'videos', label: 'Videos', group: 'top', icon: <Video20Regular /> },
  { id: 'playlists', label: 'Playlists', group: 'top', icon: <Library20Regular /> },
  { id: 'nowPlaying', label: 'Now playing', group: 'top', icon: <PlayCircle20Regular /> },
  { id: 'movies', label: 'Movies', group: 'streaming', icon: <Filmstrip20Regular /> },
  { id: 'tv', label: 'TV Shows', group: 'streaming', icon: <Tv20Regular /> },
  { id: 'settings', label: 'Settings', group: 'footer', icon: <Settings20Regular /> },
];

const GENRE_OPTIONS = [
  { id: '', label: 'All Genres' },
  { id: '28', label: 'Action' },
  { id: '878', label: 'Sci-Fi' },
  { id: '18', label: 'Drama' },
  { id: '16', label: 'Animation' },
  { id: '53', label: 'Thriller' },
] as const;

const EPISODE_SAMPLES = [
  'D:\\Star Wars - Visions - Lop & Ocho.mkv',
  'D:\\A Knight of the Seven Kingdoms - Seven.mkv',
  'D:\\Shows\\Andor\\One Way Out.mkv',
] as const;

const VISUALIZER_BASE = [26, 48, 74, 58, 86, 62, 42, 78, 92, 68, 52, 84, 66, 44, 58, 36] as const;

const VIDEO_FILTER_CSS: Record<'ACES' | 'BT.2408' | 'Reinhard' | 'Clip', string> = {
  ACES: 'contrast(1.08) saturate(1.12) brightness(1.02)',
  'BT.2408': 'contrast(1.04) saturate(1.05) brightness(1.06)',
  Reinhard: 'contrast(0.96) saturate(0.98) brightness(1.0)',
  Clip: 'contrast(1.28) saturate(1.18) brightness(1.12)',
};

const useStyles = makeStyles({
  appRoot: {
    width: '100%',
    minHeight: '100dvh',
    backgroundColor: tokens.colorNeutralBackground2,
    color: tokens.colorNeutralForeground1,
    display: 'flex',
    flexDirection: 'column',
  },
  titlebar: {
    position: 'sticky',
    top: 0,
    zIndex: 100,
    height: '48px',
    backdropFilter: 'blur(24px) saturate(180%)',
    WebkitBackdropFilter: 'blur(24px) saturate(180%)',
    backgroundColor: 'color-mix(in srgb, var(--colorNeutralBackground3) 86%, transparent)',
    ...shorthands.borderBottom('1px', 'solid', tokens.colorNeutralStroke2),
    ...shorthands.padding('0px', '14px'),
    display: 'grid',
    gridTemplateColumns: 'auto minmax(0, 1fr) auto',
    alignItems: 'center',
    columnGap: '12px',
  },
  titleLeft: {
    display: 'flex',
    alignItems: 'center',
    columnGap: '8px',
    minWidth: 0,
  },
  brandText: {
    fontSize: '12px',
    fontWeight: tokens.fontWeightSemibold,
    whiteSpace: 'nowrap',
    '@media (max-width: 560px)': {
      display: 'none',
    },
  },
  searchForm: {
    maxWidth: '420px',
    width: '100%',
    justifySelf: 'center',
    '@media (max-width: 680px)': {
      display: 'none',
    },
  },
  titleRight: {
    display: 'flex',
    alignItems: 'center',
    columnGap: '8px',
    flexShrink: 0,
  },
  shellGrid: {
    flex: 1,
    display: 'grid',
    gridTemplateColumns: '240px minmax(0, 1fr)',
    minHeight: 'calc(100dvh - 48px)',
    '@media (max-width: 820px)': {
      gridTemplateColumns: '1fr',
      minHeight: 'auto',
    },
  },
  shellCollapsed: {
    gridTemplateColumns: '56px minmax(0, 1fr)',
    '@media (max-width: 820px)': {
      gridTemplateColumns: '1fr',
    },
  },
  navPane: {
    backgroundColor: tokens.colorNeutralBackground3,
    ...shorthands.borderRight('1px', 'solid', tokens.colorNeutralStroke2),
    ...shorthands.padding('12px', '8px'),
    display: 'flex',
    flexDirection: 'column',
    justifyContent: 'space-between',
    rowGap: '8px',
    '@media (max-width: 820px)': {
      ...shorthands.borderRight('0px', 'none', 'transparent'),
      ...shorthands.borderBottom('1px', 'solid', tokens.colorNeutralStroke2),
      flexDirection: 'row',
      overflowX: 'auto',
      ...shorthands.padding('8px', '10px'),
      scrollbarWidth: 'none',
      '::-webkit-scrollbar': {
        display: 'none',
      },
    },
  },
  navGroup: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: '2px',
    '@media (max-width: 820px)': {
      flexDirection: 'row',
      columnGap: '4px',
      alignItems: 'center',
    },
  },
  navDivider: {
    height: '1px',
    backgroundColor: tokens.colorNeutralStroke2,
    marginTop: '6px',
    marginBottom: '6px',
    '@media (max-width: 820px)': {
      display: 'none',
    },
  },
  navSectionLabel: {
    ...shorthands.padding('4px', '12px', '2px'),
    fontSize: '11px',
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground3,
    '@media (max-width: 820px)': {
      display: 'none',
    },
  },
  navItemBtn: {
    position: 'relative',
    display: 'flex',
    alignItems: 'center',
    columnGap: '12px',
    width: '100%',
    height: '38px',
    ...shorthands.padding('0px', '12px'),
    borderRadius: '6px',
    ...shorthands.border('1px', 'solid', 'transparent'),
    backgroundColor: 'transparent',
    color: tokens.colorNeutralForeground2,
    fontFamily: 'inherit',
    fontSize: '13px',
    fontWeight: tokens.fontWeightRegular,
    cursor: 'pointer',
    whiteSpace: 'nowrap',
    textAlign: 'left',
    ':hover': {
      backgroundColor: tokens.colorNeutralBackground1Hover,
      color: tokens.colorNeutralForeground1,
    },
    '@media (max-width: 820px)': {
      width: 'auto',
      height: '34px',
      ...shorthands.padding('0px', '10px'),
    },
  },
  navItemActive: {
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
    fontWeight: tokens.fontWeightSemibold,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    boxShadow: tokens.shadow2,
    '::before': {
      content: '""',
      position: 'absolute',
      left: '2px',
      top: '10px',
      bottom: '10px',
      width: '3px',
      borderRadius: '9999px',
      backgroundColor: tokens.colorBrandForeground1,
    },
  },
  workspaceColumn: {
    minWidth: 0,
    display: 'flex',
    flexDirection: 'column',
    justifyContent: 'space-between',
    backgroundColor: tokens.colorNeutralBackground1,
    position: 'relative',
  },
  pageArea: {
    ...shorthands.padding('26px', '32px', '14px'),
    display: 'flex',
    flexDirection: 'column',
    rowGap: '26px',
    minWidth: 0,
    maxWidth: '1480px',
    width: '100%',
    '@media (max-width: 640px)': {
      ...shorthands.padding('16px', '16px', '12px'),
      rowGap: '20px',
    },
  },
  homeHeader: {
    display: 'flex',
    flexWrap: 'wrap',
    justifyContent: 'space-between',
    alignItems: 'center',
    gap: '16px',
  },
  posterGrid: {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fill, minmax(156px, 1fr))',
    gap: '18px',
    '@media (max-width: 640px)': {
      gridTemplateColumns: 'repeat(2, minmax(0, 1fr))',
      gap: '12px',
    },
  },
  heroSpotlight: {
    position: 'relative',
    borderRadius: '12px',
    overflow: 'hidden',
    minHeight: '256px',
    backgroundColor: '#090d16',
    color: '#ffffff',
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    boxShadow: tokens.shadow16,
    display: 'flex',
    alignItems: 'flex-end',
    ...shorthands.padding('26px'),
    '@media (max-width: 640px)': {
      minHeight: '210px',
      ...shorthands.padding('18px'),
    },
  },
  moviesSplit: {
    display: 'grid',
    gridTemplateColumns: '148px minmax(0, 1fr)',
    gap: '20px',
    '@media (max-width: 760px)': {
      gridTemplateColumns: '1fr',
    },
  },
  quickActionRail: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: '6px',
    height: 'fit-content',
    '@media (max-width: 760px)': {
      flexDirection: 'row',
      flexWrap: 'wrap',
      columnGap: '6px',
    },
  },
  railBtn: {
    display: 'flex',
    alignItems: 'center',
    columnGap: '8px',
    width: '100%',
    ...shorthands.padding('8px', '10px'),
    borderRadius: '6px',
    ...shorthands.border('0px', 'none', 'transparent'),
    backgroundColor: 'transparent',
    color: tokens.colorNeutralForeground2,
    fontFamily: 'inherit',
    fontSize: '13px',
    cursor: 'pointer',
    textAlign: 'left',
    ':hover': {
      backgroundColor: tokens.colorNeutralBackground1Hover,
      color: tokens.colorNeutralForeground1,
    },
    '@media (max-width: 760px)': {
      width: 'auto',
    },
  },
  detailsHero: {
    position: 'relative',
    borderRadius: '12px',
    overflow: 'hidden',
    backgroundColor: '#0f1218',
    color: '#ffffff',
    ...shorthands.border('1px', 'solid', 'rgba(255, 255, 255, 0.14)'),
    ...shorthands.padding('24px'),
  },
  detailsSplit: {
    position: 'relative',
    zIndex: 2,
    display: 'grid',
    gridTemplateColumns: '180px minmax(0, 1fr)',
    gap: '24px',
    marginTop: '16px',
    '@media (max-width: 680px)': {
      gridTemplateColumns: '1fr',
    },
  },
  detailsPoster: {
    width: '180px',
    height: '270px',
    borderRadius: '8px',
    overflow: 'hidden',
    ...shorthands.border('1px', 'solid', 'rgba(255, 255, 255, 0.2)'),
    backgroundColor: '#181a20',
  },
  nowPlayingStage: {
    position: 'relative',
    borderRadius: '12px',
    overflow: 'hidden',
    backgroundColor: '#0b0d13',
    color: '#ffffff',
    ...shorthands.border('1px', 'solid', 'rgba(255, 255, 255, 0.12)'),
    ...shorthands.padding('22px'),
    display: 'flex',
    flexDirection: 'column',
    rowGap: '16px',
  },
  realVideoFrame: {
    width: '100%',
    maxHeight: '420px',
    borderRadius: '10px',
    backgroundColor: '#000000',
    ...shorthands.border('1px', 'solid', 'rgba(255, 255, 255, 0.14)'),
    overflow: 'hidden',
  },
  visualizerRow: {
    display: 'grid',
    gridTemplateColumns: 'repeat(16, minmax(0, 1fr))',
    alignItems: 'end',
    columnGap: '6px',
    height: '86px',
    ...shorthands.padding('12px', '14px'),
    borderRadius: '10px',
    backgroundColor: 'rgba(255, 255, 255, 0.05)',
    ...shorthands.border('1px', 'solid', 'rgba(255, 255, 255, 0.1)'),
  },
  trackList: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: '6px',
  },
  trackRow: {
    display: 'grid',
    gridTemplateColumns: '36px minmax(0, 1.3fr) auto minmax(0, 0.8fr) auto',
    alignItems: 'center',
    columnGap: '12px',
    width: '100%',
    ...shorthands.padding('8px', '12px'),
    borderRadius: '8px',
    backgroundColor: tokens.colorNeutralBackground2,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    color: tokens.colorNeutralForeground1,
    fontFamily: 'inherit',
    cursor: 'pointer',
    textAlign: 'left',
    ':hover': {
      backgroundColor: tokens.colorNeutralBackground1Hover,
    },
    '@media (max-width: 640px)': {
      gridTemplateColumns: '36px minmax(0, 1fr) auto',
    },
  },
  hideMobile: {
    '@media (max-width: 640px)': {
      display: 'none',
    },
  },
  episodeBox: {
    backgroundColor: tokens.colorNeutralBackground2,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    borderRadius: '12px',
    ...shorthands.padding('18px'),
    display: 'flex',
    flexDirection: 'column',
    rowGap: '14px',
  },
  episodeResultGrid: {
    display: 'grid',
    gridTemplateColumns: '124px minmax(0, 1fr)',
    gap: '16px',
    '@media (max-width: 600px)': {
      gridTemplateColumns: '1fr',
    },
  },
  settingsCard: {
    backgroundColor: tokens.colorNeutralBackground2,
    ...shorthands.border('1px', 'solid', tokens.colorNeutralStroke2),
    borderRadius: '10px',
    ...shorthands.padding('16px', '20px'),
    display: 'flex',
    flexDirection: 'column',
    rowGap: '10px',
  },
});

export function LumiereAppCanvas({ latestVersion }: { latestVersion: string }) {
  const styles = useStyles();
  const { choice, resolved, setChoice } = useLumiereTheme();

  const fileInputRef = useRef<HTMLInputElement>(null);
  const videoRef = useRef<HTMLVideoElement>(null);
  const audioRef = useRef<HTMLAudioElement>(null);
  const createdObjectUrlsRef = useRef<string[]>([]);

  useEffect(() => {
    const urls = createdObjectUrlsRef.current;
    return () => {
      urls.forEach((u) => {
        try { URL.revokeObjectURL(u); } catch { }
      });
      urls.length = 0;
    };
  }, []);

  const [navView, setNavView] = useState<NavViewId>('home');
  const [sidebarCollapsed, setSidebarCollapsed] = useState(false);

  // Live Azure TMDB Data
  const [tmdbData, setTmdbData] = useState<TmdbShowcaseResponse>({
    connected: false,
    source: 'offline',
    movies: OFFLINE_MOVIES,
    tvShows: OFFLINE_TV_SHOWS,
    featuredHero: OFFLINE_MOVIES[0] ?? null,
    searchResults: [],
  });
  const [loadingTmdb, setLoadingTmdb] = useState(false);
  const [searchInput, setSearchInput] = useState('');
  const [selectedGenre, setSelectedGenre] = useState('');
  const [selectedSort, setSelectedSort] = useState<'trending' | 'top_rated'>('trending');

  // Rich StreamingDetails View
  const [detailsPayload, setDetailsPayload] = useState<LumiereDetailsPayload | null>(null);
  const [loadingDetails, setLoadingDetails] = useState(false);

  // Local Watchlist & Local Opened Files
  const [watchlist, setWatchlist] = useState<LumiereMediaEntry[]>([]);
  const [localFiles, setLocalFiles] = useState<LumiereMediaEntry[]>([]);

  // Videos Tab Episode Resolver
  const [episodeInput, setEpisodeInput] = useState<string>(EPISODE_SAMPLES[0]);
  const [episodeResult, setEpisodeResult] = useState<EpisodeResolveResponse>({
    connected: false,
    matchedBy: 'heuristic-preview',
    kind: 'TV Episode',
    showTitle: 'Star Wars: Visions',
    episodeLabel: 'Season 1 Episode 8 • Lop & Ocho',
    overview: 'Matches unnumbered Show + Episode filenames directly to TMDB TV metadata.',
    posterUrl: null,
    stillUrl: null,
    logoUrl: null,
    pipeline: ['Parse show & episode tokens', 'Query Azure LumiereProxy TMDB TV endpoint'],
    accentGradient: 'linear-gradient(135deg, #27272a, #18181b)',
  });

  // Playback State synced to Real <video> / <audio> / Trailer / GlassTransportBar
  const [activeMedia, setActiveMedia] = useState<LumiereMediaEntry>(OFFLINE_MOVIES[0]);
  const [playerMode, setPlayerMode] = useState<'hdr-lab' | 'local-video' | 'trailer' | 'audio'>('hdr-lab');
  const [trailerYoutubeKey, setTrailerYoutubeKey] = useState<string | null>(null);
  const [hdrOperator, setHdrOperator] = useState<'ACES' | 'BT.2408' | 'Reinhard' | 'Clip'>('ACES');
  const [activeTrackIndex, setActiveTrackIndex] = useState(0);
  const [isPlaying, setIsPlaying] = useState(false);
  const [currentSec, setCurrentSec] = useState(0);
  const [durationSec, setDurationSec] = useState(260);
  const [volume, setVolume] = useState(80);
  const [muted, setMuted] = useState(false);

  const loadShowcase = useCallback(async (q: string, sort: 'trending' | 'top_rated', genre: string) => {
    setLoadingTmdb(true);
    try {
      const qs = new URLSearchParams({ action: 'showcase', sort });
      if (q.trim()) qs.set('q', q.trim());
      if (genre) qs.set('genre', genre);
      const res = await fetch(`/api/tmdb?${qs.toString()}`);
      if (!res.ok) return;
      const data = (await res.json()) as TmdbShowcaseResponse;
      setTmdbData(data);
      if (data.connected && (data.featuredHero || data.movies[0])) {
        setActiveMedia((prev) => (prev.posterUrl || prev.localObjectUrl ? prev : (data.featuredHero || data.movies[0])));
      }
    } catch { }
    finally {
      setLoadingTmdb(false);
    }
  }, []);

  const resolveEpisode = useCallback(async (raw: string) => {
    try {
      const res = await fetch(`/api/tmdb?action=episode&query=${encodeURIComponent(raw)}`);
      if (!res.ok) return;
      const data = (await res.json()) as EpisodeResolveResponse;
      setEpisodeResult(data);
    } catch { }
  }, []);

  useEffect(() => {
    let cancelled = false;
    Promise.resolve().then(() => {
      if (cancelled) return;
      try {
        const raw = localStorage.getItem(WATCHLIST_STORAGE_KEY);
        if (raw) {
          const parsed = JSON.parse(raw) as LumiereMediaEntry[];
          if (Array.isArray(parsed)) setWatchlist(parsed);
        }
      } catch { }
      void loadShowcase('', 'trending', '');
      void resolveEpisode(EPISODE_SAMPLES[0]);
    });
    return () => {
      cancelled = true;
    };
  }, [loadShowcase, resolveEpisode]);

  // Simulated tick when playing preview (real <video>/<audio> overrides via timeupdate)
  useEffect(() => {
    if (!isPlaying || playerMode === 'local-video' || (playerMode === 'audio' && audioRef.current?.src)) return;
    const id = window.setInterval(() => {
      setCurrentSec((s) => (s + 1 >= durationSec ? 0 : s + 1));
    }, 1000);
    return () => window.clearInterval(id);
  }, [isPlaying, playerMode, durationSec]);

  const openDetails = async (item: LumiereMediaEntry) => {
    if (item.localObjectUrl) {
      setActiveMedia(item);
      setCurrentSec(0);
      setDetailsPayload(null);
      if (item.mediaType === 'music') {
        videoRef.current?.pause();
        setPlayerMode('audio');
        setNavView('nowPlaying');
        setIsPlaying(true);
        if (audioRef.current) {
          audioRef.current.src = item.localObjectUrl;
          void audioRef.current.play().catch(() => {});
        }
      } else {
        audioRef.current?.pause();
        setPlayerMode('local-video');
        setNavView('nowPlaying');
        setIsPlaying(true);
      }
      return;
    }

    setDetailsPayload({
      item,
      cast: [],
      similar: [],
      trailerKey: item.trailerKey ?? null,
    });
    setLoadingDetails(true);
    try {
      if (item.tmdbId) {
        const res = await fetch(`/api/tmdb?action=details&type=${item.mediaType}&id=${item.tmdbId}`);
        if (res.ok) {
          const payload = (await res.json()) as LumiereDetailsPayload;
          setDetailsPayload(payload);
        }
      }
    } catch { }
    finally {
      setLoadingDetails(false);
    }
  };

  const handleOpenLocalFiles = (files: FileList | null) => {
    if (!files || files.length === 0) return;
    const added: LumiereMediaEntry[] = Array.from(files).map((f, idx) => {
      const url = URL.createObjectURL(f);
      createdObjectUrlsRef.current.push(url);
      const isAudio = f.type.startsWith('audio/') || /\.(mp3|flac|wav|m4a|ogg)$/i.test(f.name);
      return {
        id: `local-${Date.now()}-${idx}`,
        mediaType: isAudio ? 'music' : 'local',
        title: f.name.replace(/\.[^/.]+$/, ''),
        subtitle: isAudio ? 'Local Audio File' : 'Local Video File',
        year: 'Local',
        overview: `Playing directly from local disk via browser Media API (${f.name}).`,
        posterUrl: null,
        backdropUrl: null,
        logoUrl: null,
        accentGradient: 'linear-gradient(135deg, #0f6cbd, #1e293b)',
        durationText: '00:00',
        sourceFile: f.name,
        localObjectUrl: url,
      };
    });

    setLocalFiles((prev) => [...added, ...prev]);
    const first = added[0];
    setActiveMedia(first);
    setCurrentSec(0);
    setIsPlaying(true);
    setDetailsPayload(null);

    if (first.mediaType === 'music') {
      videoRef.current?.pause();
      setPlayerMode('audio');
      setNavView('nowPlaying');
      if (audioRef.current && first.localObjectUrl) {
        audioRef.current.src = first.localObjectUrl;
        void audioRef.current.play().catch(() => {});
      }
    } else {
      audioRef.current?.pause();
      setPlayerMode('local-video');
      setNavView('nowPlaying');
    }
  };

  const toggleWatchlist = (entry: LumiereMediaEntry) => {
    setWatchlist((prev) => {
      const exists = prev.some((w) => w.id === entry.id);
      const next = exists ? prev.filter((w) => w.id !== entry.id) : [entry, ...prev];
      try {
        localStorage.setItem(WATCHLIST_STORAGE_KEY, JSON.stringify(next));
      } catch { }
      return next;
    });
  };

  const launchTrailer = (entry: LumiereMediaEntry, key: string) => {
    videoRef.current?.pause();
    audioRef.current?.pause();
    setActiveMedia(entry);
    setTrailerYoutubeKey(key);
    setPlayerMode('trailer');
    setDetailsPayload(null);
    setNavView('nowPlaying');
    setIsPlaying(true);
  };

  const handleTogglePlay = () => {
    const next = !isPlaying;
    setIsPlaying(next);
    if (playerMode === 'local-video' && videoRef.current) {
      if (next) void videoRef.current.play().catch(() => {});
      else videoRef.current.pause();
    } else if (playerMode === 'audio' && audioRef.current?.src) {
      if (next) void audioRef.current.play().catch(() => {});
      else audioRef.current.pause();
    }
  };

  const handleSeek = (sec: number) => {
    setCurrentSec(sec);
    if (playerMode === 'local-video' && videoRef.current) {
      videoRef.current.currentTime = sec;
    } else if (playerMode === 'audio' && audioRef.current?.src) {
      audioRef.current.currentTime = sec;
    }
  };

  const handleVolumeChange = (val: number) => {
    setVolume(val);
    setMuted(val === 0);
    if (videoRef.current) videoRef.current.volume = val / 100;
    if (audioRef.current) audioRef.current.volume = val / 100;
  };

  const handleToggleMute = () => {
    const next = !muted;
    setMuted(next);
    if (videoRef.current) videoRef.current.muted = next;
    if (audioRef.current) audioRef.current.muted = next;
  };

  const handlePip = async () => {
    try {
      if (document.pictureInPictureElement) {
        await document.exitPictureInPicture();
      } else if (videoRef.current && typeof videoRef.current.requestPictureInPicture === 'function') {
        await videoRef.current.requestPictureInPicture();
      }
    } catch { }
  };

  const cycleQueue = (delta: -1 | 1) => {
    const pool = [...localFiles, ...tmdbData.movies, ...tmdbData.tvShows];
    if (pool.length === 0) return;
    const idx = pool.findIndex((i) => i.id === activeMedia.id);
    const next = pool[(idx < 0 ? 0 : idx + delta + pool.length) % pool.length];
    setActiveMedia(next);
    setCurrentSec(0);
    setIsPlaying(true);
    if (next.localObjectUrl) {
      if (next.mediaType === 'music') {
        videoRef.current?.pause();
        setPlayerMode('audio');
        if (audioRef.current) {
          audioRef.current.src = next.localObjectUrl;
          void audioRef.current.play().catch(() => {});
        }
      } else {
        audioRef.current?.pause();
        setPlayerMode('local-video');
      }
    } else {
      videoRef.current?.pause();
      audioRef.current?.pause();
      setPlayerMode('hdr-lab');
    }
  };

  const applyFilterRefresh = (nextSort: 'trending' | 'top_rated', nextGenre: string) => {
    setSelectedSort(nextSort);
    setSelectedGenre(nextGenre);
    void loadShowcase(searchInput, nextSort, nextGenre);
  };

  const activeTrack = AUDIO_TRACKS[activeTrackIndex] ?? AUDIO_TRACKS[0];
  const isInWatchlist = detailsPayload
    ? watchlist.some((w) => w.id === detailsPayload.item.id)
    : false;

  const displayedMovies =
    searchInput.trim() && tmdbData.searchResults.length > 0
      ? tmdbData.searchResults
      : tmdbData.movies;

  const heroEntry = tmdbData.featuredHero || tmdbData.movies[0];
  const brandIconSrc = resolved === 'dark' ? '/lumiere-dark-small.png' : '/lumiere-light-small.png';

  return (
    <div
      className={styles.appRoot}
      onDragOver={(e) => e.preventDefault()}
      onDrop={(e) => {
        e.preventDefault();
        handleOpenLocalFiles(e.dataTransfer.files);
      }}
    >
      {/* Hidden native file picker matching HomePage.xaml "Open file(s)" */}
      <input
        ref={fileInputRef}
        type="file"
        multiple
        accept="video/*,audio/*,.mkv"
        style={{ display: 'none' }}
        onChange={(e) => handleOpenLocalFiles(e.target.files)}
      />
      <audio
        ref={audioRef}
        onTimeUpdate={() => {
          if (audioRef.current) setCurrentSec(audioRef.current.currentTime);
        }}
        onLoadedMetadata={() => {
          if (audioRef.current && Number.isFinite(audioRef.current.duration)) {
            setDurationSec(audioRef.current.duration);
          }
        }}
      />

      {/* MainWindow Top Bar */}
      <header className={styles.titlebar}>
        <div className={styles.titleLeft}>
          <Button
            size="small"
            appearance="subtle"
            aria-label={sidebarCollapsed ? 'Expand navigation pane' : 'Collapse navigation pane'}
            icon={<Navigation20Regular />}
            onClick={() => setSidebarCollapsed((c) => !c)}
          />
          {/* eslint-disable-next-line @next/next/no-img-element */}
          <img src={brandIconSrc} alt="Lumière emblem" width={18} height={18} />
          <span className={styles.brandText}>Lumière Media Player</span>
          <Badge appearance="outline" size="small">
            Web • v{latestVersion}
          </Badge>
        </div>

        <form
          className={styles.searchForm}
          onSubmit={(e) => {
            e.preventDefault();
            setDetailsPayload(null);
            setNavView('movies');
            void loadShowcase(searchInput, selectedSort, selectedGenre);
          }}
        >
          <Input
            size="small"
            value={searchInput}
            style={{ width: '100%' }}
            placeholder="Search music, videos, streaming..."
            contentBefore={<Search20Regular />}
            aria-label="Search Lumière library and Azure TMDB catalog"
            onChange={(_, data) => setSearchInput(data.value)}
          />
        </form>

        <div className={styles.titleRight}>
          <Button
            size="small"
            appearance="subtle"
            aria-label={`Switch to ${resolved === 'dark' ? 'light' : 'dark'} theme`}
            icon={resolved === 'dark' ? <WeatherSunny16Regular /> : <WeatherMoon16Regular />}
            onClick={() => setChoice(resolved === 'dark' ? 'light' : 'dark')}
          />
          <Button
            as="a"
            href="#install"
            size="small"
            appearance="primary"
            icon={<ArrowDownload20Regular />}
          >
            Get Windows App
          </Button>
        </div>
      </header>

      {/* MainWindow Left NavigationView + Page Content + Liquid Glass Transport Bar */}
      <div
        className={
          sidebarCollapsed
            ? `${styles.shellGrid} ${styles.shellCollapsed}`
            : styles.shellGrid
        }
      >
        <aside className={styles.navPane} role="navigation" aria-label="Lumière NavigationView">
          <div className={styles.navGroup}>
            {NAV_ITEMS.filter((i) => i.group === 'top').map((item) => {
              const active = !detailsPayload && navView === item.id;
              return (
                <button
                  key={item.id}
                  type="button"
                  aria-current={active ? 'page' : undefined}
                  className={active ? `${styles.navItemBtn} ${styles.navItemActive}` : styles.navItemBtn}
                  onClick={() => {
                    setDetailsPayload(null);
                    setNavView(item.id);
                  }}
                >
                  {item.icon}
                  {!sidebarCollapsed && <span>{item.label}</span>}
                </button>
              );
            })}

            <div className={styles.navDivider} />

            {!sidebarCollapsed && <div className={styles.navSectionLabel}>Streaming</div>}

            {NAV_ITEMS.filter((i) => i.group === 'streaming').map((item) => {
              const active = !detailsPayload && navView === item.id;
              return (
                <button
                  key={item.id}
                  type="button"
                  aria-current={active ? 'page' : undefined}
                  className={active ? `${styles.navItemBtn} ${styles.navItemActive}` : styles.navItemBtn}
                  onClick={() => {
                    setDetailsPayload(null);
                    setNavView(item.id);
                  }}
                >
                  {item.icon}
                  {!sidebarCollapsed && <span>{item.label}</span>}
                </button>
              );
            })}
          </div>

          <div className={styles.navGroup}>
            {!sidebarCollapsed && (
              <Link
                href="/privacy"
                className={styles.navItemBtn}
                style={{ textDecorationLine: 'none' }}
              >
                <Star20Regular />
                <span>Privacy &amp; License</span>
              </Link>
            )}
            {NAV_ITEMS.filter((i) => i.group === 'footer').map((item) => {
              const active = !detailsPayload && navView === item.id;
              return (
                <button
                  key={item.id}
                  type="button"
                  aria-current={active ? 'page' : undefined}
                  className={active ? `${styles.navItemBtn} ${styles.navItemActive}` : styles.navItemBtn}
                  onClick={() => {
                    setDetailsPayload(null);
                    setNavView(item.id);
                  }}
                >
                  {item.icon}
                  {!sidebarCollapsed && <span>{item.label}</span>}
                </button>
              );
            })}
          </div>
        </aside>

        <div className={styles.workspaceColumn}>
          <div className={styles.pageArea}>
            {/* STREAMING DETAILS PAGE (StreamingDetailsPage.xaml) */}
            {detailsPayload ? (
              <FluentProvider
                theme={webDarkTheme}
                style={{ backgroundColor: 'transparent', colorScheme: 'dark' }}
              >
                <div className={styles.detailsHero}>
                  {detailsPayload.item.backdropUrl && (
                    // eslint-disable-next-line @next/next/no-img-element
                    <img
                      src={detailsPayload.item.backdropUrl}
                      alt=""
                      style={{
                        position: 'absolute',
                        inset: 0,
                        width: '100%',
                        height: '100%',
                        objectFit: 'cover',
                        opacity: 0.34,
                        filter: 'blur(4px)',
                      }}
                    />
                  )}
                  <div
                    style={{
                      position: 'absolute',
                      inset: 0,
                      background:
                        'linear-gradient(180deg, rgba(15, 18, 24, 0.45) 0%, rgba(15, 18, 24, 0.94) 95%)',
                    }}
                  />

                  <div style={{ position: 'relative', zIndex: 2, display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                    <Button
                      appearance="secondary"
                      size="small"
                      icon={<ArrowLeft20Regular />}
                      onClick={() => setDetailsPayload(null)}
                    >
                      Back
                    </Button>
                    {loadingDetails && <Caption1>Loading Azure TMDB details...</Caption1>}
                  </div>

                  <div className={styles.detailsSplit}>
                    <div style={{ display: 'flex', flexDirection: 'column', rowGap: '10px' }}>
                      <div className={styles.detailsPoster}>
                        {detailsPayload.item.posterUrl && (
                          // eslint-disable-next-line @next/next/no-img-element
                          <img
                            src={detailsPayload.item.posterUrl}
                            alt={detailsPayload.item.title}
                            style={{ width: '100%', height: '100%', objectFit: 'cover' }}
                          />
                        )}
                      </div>
                      <Button
                        appearance={isInWatchlist ? 'secondary' : 'primary'}
                        icon={isInWatchlist ? <Bookmark20Filled /> : <Bookmark20Regular />}
                        onClick={() => toggleWatchlist(detailsPayload.item)}
                      >
                        {isInWatchlist ? 'Saved in Watchlist' : 'Add to Watchlist'}
                      </Button>
                    </div>

                    <div style={{ display: 'flex', flexDirection: 'column', rowGap: '12px' }}>
                      {detailsPayload.item.logoUrl ? (
                        // eslint-disable-next-line @next/next/no-img-element
                        <img
                          src={detailsPayload.item.logoUrl}
                          alt={detailsPayload.item.title}
                          style={{ maxHeight: '60px', maxWidth: '280px', objectFit: 'contain', alignSelf: 'flex-start' }}
                        />
                      ) : (
                        <Title2 style={{ color: '#ffffff', display: 'block' }}>
                          {detailsPayload.item.title}
                        </Title2>
                      )}

                      <div style={{ display: 'flex', alignItems: 'center', gap: '10px', flexWrap: 'wrap' }}>
                        <Badge appearance="filled" color="brand">
                          {detailsPayload.item.mediaType.toUpperCase()}
                        </Badge>
                        <Caption1 style={{ color: 'rgba(255,255,255,0.85)' }}>
                          {detailsPayload.item.year}
                          {detailsPayload.item.rating ? ` • ★ ${detailsPayload.item.rating} TMDB` : ''}
                          {detailsPayload.item.runtimeText ? ` • ${detailsPayload.item.runtimeText}` : ''}
                        </Caption1>
                      </div>

                      {detailsPayload.item.genres && detailsPayload.item.genres.length > 0 && (
                        <Caption1 style={{ fontStyle: 'italic', color: 'rgba(255,255,255,0.7)' }}>
                          {detailsPayload.item.genres.join(' • ')}
                        </Caption1>
                      )}

                      <Body1 style={{ color: 'rgba(255,255,255,0.9)', fontSize: '14px', maxWidth: '640px' }}>
                        {detailsPayload.item.overview}
                      </Body1>

                      <div style={{ display: 'flex', gap: '10px', flexWrap: 'wrap', marginTop: '4px' }}>
                        {detailsPayload.trailerKey && (
                          <Button
                            appearance="primary"
                            icon={<Play20Filled />}
                            onClick={() => launchTrailer(detailsPayload.item, detailsPayload.trailerKey!)}
                          >
                            Watch Official Trailer
                          </Button>
                        )}
                        <Button
                          appearance={detailsPayload.trailerKey ? 'secondary' : 'primary'}
                          onClick={() => {
                            setActiveMedia(detailsPayload.item);
                            setPlayerMode('hdr-lab');
                            setDetailsPayload(null);
                            setNavView('nowPlaying');
                            setIsPlaying(true);
                          }}
                        >
                          Open in Now Playing Theater
                        </Button>
                      </div>

                      {detailsPayload.cast.length > 0 && (
                        <div style={{ marginTop: '8px' }}>
                          <Caption1 style={{ color: 'rgba(255,255,255,0.68)', display: 'block', marginBottom: '6px' }}>
                            Cast
                          </Caption1>
                          <div style={{ display: 'flex', gap: '12px', flexWrap: 'wrap' }}>
                            {detailsPayload.cast.map((c) => (
                              <div key={c.name} style={{ fontSize: '12px' }}>
                                <strong>{c.name}</strong>
                                {c.character && (
                                  <span style={{ color: 'rgba(255,255,255,0.65)' }}> as {c.character}</span>
                                )}
                              </div>
                            ))}
                          </div>
                        </div>
                      )}
                    </div>
                  </div>
                </div>
              </FluentProvider>
            ) : (
              <>
                {/* 1. HOME PAGE (HomePage.xaml) */}
                {navView === 'home' && (
                  <>
                    <div className={styles.homeHeader}>
                      <div style={{ display: 'flex', alignItems: 'center', columnGap: '16px' }}>
                        {/* eslint-disable-next-line @next/next/no-img-element */}
                        <img src={brandIconSrc} alt="Lumière logo" width={54} height={54} />
                        <div>
                          <Title2 style={{ display: 'block' }}>Good evening</Title2>
                          <Caption1 style={{ color: tokens.colorNeutralForeground2 }}>
                            Pick up where you left off, open local files, or browse Azure TMDB catalogs.
                          </Caption1>
                        </div>
                      </div>

                      <Button
                        appearance="secondary"
                        icon={<FolderOpen20Regular />}
                        onClick={() => fileInputRef.current?.click()}
                      >
                        Open file(s)
                      </Button>
                    </div>

                    {localFiles.length > 0 && (
                      <div>
                        <Body1Strong style={{ display: 'block', marginBottom: '12px', fontSize: '15px' }}>
                          Opened from your PC
                        </Body1Strong>
                        <div className={styles.posterGrid}>
                          {localFiles.map((item) => (
                            <AppMediaCard key={item.id} item={item} onSelect={(m) => void openDetails(m)} />
                          ))}
                        </div>
                      </div>
                    )}

                    <div>
                      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '12px' }}>
                        <Body1Strong style={{ fontSize: '15px' }}>Recently played &amp; Trending Series</Body1Strong>
                        <Button appearance="subtle" size="small" onClick={() => setNavView('tv')}>
                          Browse TV Shows →
                        </Button>
                      </div>
                      <div className={styles.posterGrid}>
                        {tmdbData.tvShows.slice(0, 6).map((item) => (
                          <AppMediaCard key={item.id} item={item} onSelect={(m) => void openDetails(m)} />
                        ))}
                      </div>
                    </div>

                    <div>
                      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '12px' }}>
                        <Body1Strong style={{ fontSize: '15px' }}>Popular Movies (Live Azure TMDB)</Body1Strong>
                        <Button appearance="subtle" size="small" onClick={() => setNavView('movies')}>
                          Browse All Movies →
                        </Button>
                      </div>
                      <div className={styles.posterGrid}>
                        {tmdbData.movies.slice(0, 6).map((item) => (
                          <AppMediaCard key={item.id} item={item} onSelect={(m) => void openDetails(m)} />
                        ))}
                      </div>
                    </div>
                  </>
                )}

                {/* 2. MOVIES & TV SHOWS (StreamingMoviesPage.xaml) */}
                {(navView === 'movies' || navView === 'tv') && (
                  <>
                    <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: '12px' }}>
                      <div>
                        <Title2 style={{ display: 'block' }}>
                          {navView === 'tv' ? 'TV Shows' : 'Movies'}
                        </Title2>
                        <Caption1 style={{ color: tokens.colorNeutralForeground2 }}>
                          Discover and stream the latest catalogs via Azure LumiereProxy &amp; TMDB.
                        </Caption1>
                      </div>

                      <div style={{ display: 'flex', gap: '6px', flexWrap: 'wrap' }}>
                        {GENRE_OPTIONS.map((g) => (
                          <Button
                            key={g.id || 'all'}
                            size="small"
                            appearance={selectedGenre === g.id ? 'primary' : 'outline'}
                            onClick={() => applyFilterRefresh(selectedSort, g.id)}
                          >
                            {g.label}
                          </Button>
                        ))}
                      </div>
                    </div>

                    {heroEntry && navView === 'movies' && !searchInput.trim() && (
                      <div className={styles.heroSpotlight}>
                        {heroEntry.backdropUrl && (
                          // eslint-disable-next-line @next/next/no-img-element
                          <img
                            src={heroEntry.backdropUrl}
                            alt=""
                            style={{ position: 'absolute', inset: 0, width: '100%', height: '100%', objectFit: 'cover' }}
                          />
                        )}
                        <div
                          style={{
                            position: 'absolute',
                            inset: 0,
                            background:
                              'linear-gradient(90deg, rgba(9, 13, 22, 0.92) 0%, rgba(9, 13, 22, 0.62) 48%, rgba(9, 13, 22, 0.25) 100%)',
                          }}
                        />
                        <div style={{ position: 'relative', zIndex: 2, maxWidth: '520px', display: 'flex', flexDirection: 'column', rowGap: '10px' }}>
                          {heroEntry.logoUrl ? (
                            // eslint-disable-next-line @next/next/no-img-element
                            <img
                              src={heroEntry.logoUrl}
                              alt={heroEntry.title}
                              style={{ maxHeight: '56px', maxWidth: '280px', objectFit: 'contain', alignSelf: 'flex-start' }}
                            />
                          ) : (
                            <Title2 style={{ color: '#ffffff', display: 'block' }}>{heroEntry.title}</Title2>
                          )}
                          <Caption1 style={{ color: 'rgba(255,255,255,0.85)' }}>
                            {heroEntry.subtitle}
                          </Caption1>
                          <Body1 style={{ color: 'rgba(255,255,255,0.88)', fontSize: '13px', margin: 0 }}>
                            {heroEntry.overview.slice(0, 150)}...
                          </Body1>
                          <div style={{ display: 'flex', gap: '8px', marginTop: '4px' }}>
                            <Button appearance="primary" size="small" icon={<Play20Filled />} onClick={() => void openDetails(heroEntry)}>
                              View Details &amp; Trailer
                            </Button>
                          </div>
                        </div>
                      </div>
                    )}

                    <div className={styles.moviesSplit}>
                      <div className={styles.quickActionRail} role="toolbar" aria-label="Quick catalog filters">
                        <Caption1 style={{ paddingLeft: '10px', color: tokens.colorNeutralForeground3, fontWeight: 600 }}>
                          Quick Actions
                        </Caption1>
                        <button
                          type="button"
                          className={styles.railBtn}
                          onClick={() => {
                            setSearchInput('');
                            applyFilterRefresh('trending', '');
                          }}
                        >
                          <ArrowClockwise20Regular />
                          <span>Reset Filters</span>
                        </button>
                        <button
                          type="button"
                          className={styles.railBtn}
                          onClick={() => {
                            const list = navView === 'tv' ? tmdbData.tvShows : displayedMovies;
                            if (list.length > 0) void openDetails(list[Math.floor(Math.random() * list.length)]);
                          }}
                        >
                          <Sparkle20Regular />
                          <span>Surprise Me</span>
                        </button>
                        <button
                          type="button"
                          className={styles.railBtn}
                          onClick={() => void loadShowcase(searchInput, selectedSort, selectedGenre)}
                        >
                          <ArrowClockwise20Regular />
                          <span>{loadingTmdb ? 'Loading...' : 'Refresh'}</span>
                        </button>

                        <div className={styles.navDivider} />

                        <Caption1 style={{ paddingLeft: '10px', color: tokens.colorNeutralForeground3, fontWeight: 600 }}>
                          Quick Filters
                        </Caption1>
                        <button
                          type="button"
                          className={styles.railBtn}
                          style={selectedSort === 'top_rated' ? { color: tokens.colorBrandForeground1, fontWeight: 600 } : undefined}
                          onClick={() => applyFilterRefresh('top_rated', selectedGenre)}
                        >
                          <Star20Regular />
                          <span>Top Rated</span>
                        </button>
                      </div>

                      <div className={styles.posterGrid}>
                        {(navView === 'tv' ? tmdbData.tvShows : displayedMovies).map((item) => (
                          <AppMediaCard key={item.id} item={item} onSelect={(m) => void openDetails(m)} />
                        ))}
                      </div>
                    </div>
                  </>
                )}

                {/* 3. VIDEOS PAGE + LIVE AZURE EPISODE RESOLVER */}
                {navView === 'videos' && (
                  <>
                    <div className={styles.homeHeader}>
                      <div>
                        <Title2 style={{ display: 'block' }}>Videos</Title2>
                        <Caption1 style={{ color: tokens.colorNeutralForeground2 }}>
                          Open local `.mp4`/`.mkv`/`.webm` video files or resolve messy TV filenames via Azure TMDB.
                        </Caption1>
                      </div>
                      <Button appearance="primary" icon={<FolderOpen20Regular />} onClick={() => fileInputRef.current?.click()}>
                        Open local video
                      </Button>
                    </div>

                    <div className={styles.episodeBox}>
                      <Body1Strong>Smart TMDB Show &amp; Episode Name Matcher</Body1Strong>
                      <div style={{ display: 'flex', gap: '8px', flexWrap: 'wrap' }}>
                        <Input
                          value={episodeInput}
                          style={{ flex: 1, minWidth: '220px' }}
                          contentBefore={<Search20Regular />}
                          aria-label="Test video filename"
                          onChange={(_, data) => setEpisodeInput(data.value)}
                        />
                        <Button appearance="primary" onClick={() => void resolveEpisode(episodeInput)}>
                          Match Episode
                        </Button>
                      </div>

                      <div style={{ display: 'flex', gap: '6px', flexWrap: 'wrap' }}>
                        {EPISODE_SAMPLES.map((s) => (
                          <Button
                            key={s}
                            size="small"
                            appearance={episodeInput === s ? 'secondary' : 'outline'}
                            onClick={() => {
                              setEpisodeInput(s);
                              void resolveEpisode(s);
                            }}
                          >
                            {s.replace('D:\\', '')}
                          </Button>
                        ))}
                      </div>

                      <div className={styles.episodeResultGrid}>
                        <div
                          style={{
                            height: '176px',
                            borderRadius: '8px',
                            overflow: 'hidden',
                            background: episodeResult.accentGradient,
                            display: 'flex',
                            alignItems: 'center',
                            justifyContent: 'center',
                          }}
                        >
                          {episodeResult.posterUrl ? (
                            // eslint-disable-next-line @next/next/no-img-element
                            <img src={episodeResult.posterUrl} alt={episodeResult.showTitle} style={{ width: '100%', height: '100%', objectFit: 'cover' }} />
                          ) : (
                            <Video20Regular style={{ width: '32px', height: '32px', color: '#fff' }} />
                          )}
                        </div>

                        <div style={{ display: 'flex', flexDirection: 'column', rowGap: '8px' }}>
                          {episodeResult.logoUrl && (
                            // eslint-disable-next-line @next/next/no-img-element
                            <img src={episodeResult.logoUrl} alt="" style={{ maxHeight: '34px', maxWidth: '180px', objectFit: 'contain', alignSelf: 'flex-start' }} />
                          )}
                          <div style={{ display: 'flex', alignItems: 'center', gap: '8px', flexWrap: 'wrap' }}>
                            <Badge appearance="tint" color={episodeResult.connected ? 'success' : 'brand'}>
                              {episodeResult.kind}
                            </Badge>
                            <Caption1 style={{ color: tokens.colorNeutralForeground3 }}>
                              {episodeResult.episodeLabel}
                            </Caption1>
                          </div>
                          <Title3 style={{ display: 'block' }}>{episodeResult.showTitle}</Title3>
                          <Body1 style={{ fontSize: '13px', color: tokens.colorNeutralForeground2 }}>
                            {episodeResult.overview}
                          </Body1>
                          {episodeResult.stillUrl && (
                            // eslint-disable-next-line @next/next/no-img-element
                            <img
                              src={episodeResult.stillUrl}
                              alt="TMDB Episode Still"
                              style={{ maxWidth: '280px', borderRadius: '8px', marginTop: '4px' }}
                            />
                          )}
                          <ol style={{ margin: '2px 0 0', paddingLeft: '18px', fontSize: '12px', color: tokens.colorNeutralForeground2 }}>
                            {episodeResult.pipeline.map((step) => (
                              <li key={step}>{step}</li>
                            ))}
                          </ol>
                        </div>
                      </div>
                    </div>
                  </>
                )}

                {/* 4. PLAYLISTS / WATCHLIST PAGE */}
                {navView === 'playlists' && (
                  <>
                    <div>
                      <Title2 style={{ display: 'block' }}>Playlists &amp; Watchlist</Title2>
                      <Caption1 style={{ color: tokens.colorNeutralForeground2 }}>
                        Items added via &quot;Add to Watchlist&quot; inside Streaming Details are saved cleanly here.
                      </Caption1>
                    </div>

                    {watchlist.length === 0 ? (
                      <div className={styles.settingsCard}>
                        <Body1Strong>Your Watchlist is empty</Body1Strong>
                        <Caption1 style={{ color: tokens.colorNeutralForeground2 }}>
                          Open any Movie or TV Show and click &quot;Add to Watchlist&quot; to build your queue.
                        </Caption1>
                        <Button appearance="primary" style={{ width: 'fit-content' }} onClick={() => setNavView('movies')}>
                          Explore Movies
                        </Button>
                      </div>
                    ) : (
                      <div className={styles.posterGrid}>
                        {watchlist.map((item) => (
                          <AppMediaCard key={item.id} item={item} onSelect={(m) => void openDetails(m)} />
                        ))}
                      </div>
                    )}
                  </>
                )}

                {/* 5. MUSIC LIBRARY + 10-BAND AUDIO EQ */}
                {navView === 'music' && (
                  <>
                    <div className={styles.homeHeader}>
                      <div>
                        <Title2 style={{ display: 'block' }}>Music</Title2>
                        <Caption1 style={{ color: tokens.colorNeutralForeground2 }}>
                          Open local `.mp3`/`.flac`/`.wav` tracks or test live 10-band EQ shaping.
                        </Caption1>
                      </div>
                      <Button appearance="secondary" icon={<FolderOpen20Regular />} onClick={() => fileInputRef.current?.click()}>
                        Open audio files
                      </Button>
                    </div>

                    <div className={styles.trackList}>
                      {AUDIO_TRACKS.map((trk, idx) => (
                        <button
                          key={trk.id}
                          type="button"
                          className={styles.trackRow}
                          style={
                            playerMode === 'audio' && activeTrackIndex === idx
                              ? { borderColor: tokens.colorBrandStroke1, backgroundColor: tokens.colorBrandBackground2 }
                              : undefined
                          }
                          onClick={() => {
                            setActiveTrackIndex(idx);
                            setPlayerMode('audio');
                            setIsPlaying(true);
                            setCurrentSec(12);
                            setDurationSec(259);
                          }}
                        >
                          <div
                            style={{
                              width: '34px',
                              height: '34px',
                              borderRadius: '6px',
                              background: trk.accent,
                              color: '#ffffff',
                              display: 'flex',
                              alignItems: 'center',
                              justifyContent: 'center',
                            }}
                          >
                            <MusicNote220Regular />
                          </div>
                          <Body1Strong style={{ fontSize: '13px' }}>{trk.title}</Body1Strong>
                          <Badge appearance="outline" size="small" className={styles.hideMobile}>
                            {trk.folderChip}
                          </Badge>
                          <Caption1 className={styles.hideMobile} style={{ color: tokens.colorNeutralForeground2 }}>
                            {trk.artist}
                          </Caption1>
                          <Caption1 style={{ fontVariantNumeric: 'tabular-nums', color: tokens.colorNeutralForeground3 }}>
                            {trk.duration}
                          </Caption1>
                        </button>
                      ))}
                    </div>

                    <div
                      style={{
                        borderRadius: '12px',
                        backgroundColor: tokens.colorNeutralBackground2,
                        border: `1px solid ${tokens.colorNeutralStroke2}`,
                        padding: '18px',
                      }}
                    >
                      <AudioEqPlayground
                        onAudioStateChange={(playing) => {
                          setPlayerMode('audio');
                          setIsPlaying(playing);
                        }}
                      />
                    </div>
                  </>
                )}

                {/* 6. NOW PLAYING AMBIENT THEATER + REAL VIDEO + HDR FILTERS + AUDIO STAGE */}
                {navView === 'nowPlaying' && (
                  <FluentProvider
                    theme={webDarkTheme}
                    style={{ backgroundColor: 'transparent', colorScheme: 'dark' }}
                  >
                    <div className={styles.nowPlayingStage}>
                      {(activeMedia.backdropUrl || activeMedia.posterUrl) && (
                        // eslint-disable-next-line @next/next/no-img-element
                        <img
                          src={activeMedia.backdropUrl || activeMedia.posterUrl || ''}
                          alt=""
                          style={{
                            position: 'absolute',
                            inset: 0,
                            width: '100%',
                            height: '100%',
                            objectFit: 'cover',
                            opacity: 0.16,
                            filter: 'blur(26px)',
                            transform: 'scale(1.2)',
                            pointerEvents: 'none',
                          }}
                        />
                      )}

                      <div style={{ position: 'relative', zIndex: 2, display: 'flex', justifyContent: 'space-between', flexWrap: 'wrap', gap: '10px', alignItems: 'center' }}>
                        <div>
                          <Caption1 style={{ color: '#60a5fa', fontWeight: 700, letterSpacing: '0.06em' }}>
                            NOW PLAYING
                          </Caption1>
                          <Title3 style={{ color: '#ffffff', display: 'block' }}>
                            {playerMode === 'audio' ? activeTrack.title : activeMedia.title}
                          </Title3>
                          <Caption1 style={{ color: 'rgba(255,255,255,0.75)' }}>
                            {playerMode === 'audio'
                              ? `${activeTrack.artist} • ${activeTrack.album}`
                              : activeMedia.subtitle}
                          </Caption1>
                        </div>

                        <div style={{ display: 'flex', gap: '6px', flexWrap: 'wrap' }}>
                          {activeMedia.localObjectUrl && (
                            <Button size="small" appearance={playerMode === 'local-video' ? 'primary' : 'secondary'} onClick={() => setPlayerMode('local-video')}>
                              Local Video
                            </Button>
                          )}
                          {trailerYoutubeKey && (
                            <Button size="small" appearance={playerMode === 'trailer' ? 'primary' : 'secondary'} onClick={() => setPlayerMode('trailer')}>
                              Trailer
                            </Button>
                          )}
                          <Button size="small" appearance={playerMode === 'hdr-lab' ? 'primary' : 'secondary'} onClick={() => setPlayerMode('hdr-lab')}>
                            HDR Tone Lab
                          </Button>
                          <Button size="small" appearance={playerMode === 'audio' ? 'primary' : 'secondary'} onClick={() => setPlayerMode('audio')}>
                            Audio Visualizer
                          </Button>
                        </div>
                      </div>

                      <div style={{ position: 'relative', zIndex: 2 }}>
                        {playerMode === 'local-video' && activeMedia.localObjectUrl && (
                          <div style={{ display: 'flex', flexDirection: 'column', rowGap: '10px' }}>
                            <div className={styles.realVideoFrame}>
                              <video
                                ref={videoRef}
                                src={activeMedia.localObjectUrl}
                                autoPlay
                                style={{ width: '100%', maxHeight: '400px', display: 'block', filter: VIDEO_FILTER_CSS[hdrOperator] }}
                                onTimeUpdate={() => {
                                  if (videoRef.current) setCurrentSec(videoRef.current.currentTime);
                                }}
                                onLoadedMetadata={() => {
                                  if (videoRef.current && Number.isFinite(videoRef.current.duration)) {
                                    setDurationSec(videoRef.current.duration);
                                  }
                                }}
                              />
                            </div>
                            <div style={{ display: 'flex', gap: '6px', flexWrap: 'wrap', alignItems: 'center' }}>
                              <Caption1>Tone Mapping Curve:</Caption1>
                              {(['ACES', 'BT.2408', 'Reinhard', 'Clip'] as const).map((op) => (
                                <Button
                                  key={op}
                                  size="small"
                                  appearance={hdrOperator === op ? 'primary' : 'outline'}
                                  onClick={() => setHdrOperator(op)}
                                >
                                  {op}
                                </Button>
                              ))}
                            </div>
                          </div>
                        )}

                        {playerMode === 'trailer' && trailerYoutubeKey && (
                          <div className={styles.realVideoFrame} style={{ aspectRatio: '16 / 9' }}>
                            <iframe
                              title={`${activeMedia.title} Official Trailer`}
                              src={`https://www.youtube-nocookie.com/embed/${trailerYoutubeKey}?autoplay=1&rel=0`}
                              style={{ width: '100%', height: '100%', border: 0 }}
                              allow="accelerometer; autoplay; clipboard-write; encrypted-media; gyroscope; picture-in-picture"
                              allowFullScreen
                            />
                          </div>
                        )}

                        {playerMode === 'hdr-lab' && <HdrToneMapLab />}

                        {playerMode === 'audio' && (
                          <div style={{ display: 'flex', flexDirection: 'column', rowGap: '18px', alignItems: 'center', paddingTop: '10px' }}>
                            <div
                              style={{
                                width: '190px',
                                height: '190px',
                                borderRadius: '12px',
                                background: activeTrack.accent,
                                display: 'flex',
                                alignItems: 'center',
                                justifyContent: 'center',
                                boxShadow: '0 20px 50px rgba(0, 0, 0, 0.5)',
                              }}
                            >
                              <MusicNote220Regular style={{ width: '56px', height: '56px', color: '#ffffff' }} />
                            </div>
                            <div className={styles.visualizerRow} style={{ width: '100%' }} aria-hidden="true">
                              {VISUALIZER_BASE.map((baseH, idx) => {
                                const animatedH = isPlaying
                                  ? Math.min(96, Math.max(22, ((baseH + Math.floor(currentSec) * ((idx % 3) + 1)) % 76) + 20))
                                  : Math.max(18, baseH - 25);
                                return (
                                  <div
                                    key={idx}
                                    style={{
                                      height: `${animatedH}%`,
                                      borderRadius: '4px',
                                      background: 'linear-gradient(180deg, #60a5fa, #0f6cbd)',
                                      transition: 'height 260ms ease',
                                    }}
                                  />
                                );
                              })}
                            </div>
                          </div>
                        )}
                      </div>
                    </div>
                  </FluentProvider>
                )}

                {/* 7. SETTINGS PAGE */}
                {navView === 'settings' && (
                  <>
                    <div>
                      <Title2 style={{ display: 'block' }}>Settings</Title2>
                      <Caption1 style={{ color: tokens.colorNeutralForeground2 }}>
                        Appearance, playback curves, and Azure LumiereProxy metadata telemetry status.
                      </Caption1>
                    </div>

                    <div className={styles.settingsCard}>
                      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: '8px' }}>
                        <Body1Strong>Azure LumiereProxy Metadata Feed</Body1Strong>
                        <Badge appearance="tint" color={tmdbData.connected ? 'success' : 'warning'}>
                          {tmdbData.connected ? `Connected (${tmdbData.source})` : 'Offline Fallback'}
                        </Badge>
                      </div>
                      <Caption1 style={{ color: tokens.colorNeutralForeground2 }}>
                        Live posters, backdrops, official PNG logos, cast credits, official trailers, and TMDB episode stills are routed server-side through Azure LumiereProxy without exposing API credentials to the browser.
                      </Caption1>
                      {tmdbData.connected && (
                        <div style={{ display: 'flex', alignItems: 'center', gap: '6px', color: tokens.colorStatusSuccessForeground1 }}>
                          <CheckmarkCircle16Regular />
                          <Caption1>Azure proxy active • Refreshing TMDB catalogs in real time</Caption1>
                        </div>
                      )}
                    </div>

                    <div className={styles.settingsCard}>
                      <Body1Strong>App Theme</Body1Strong>
                      <RadioGroup
                        layout="horizontal"
                        value={choice}
                        onChange={(_, data) => setChoice(data.value as ThemeChoice)}
                      >
                        <Radio value="auto" label="Use Windows setting" />
                        <Radio value="light" label="Light" />
                        <Radio value="dark" label="Dark" />
                      </RadioGroup>
                    </div>
                  </>
                )}
              </>
            )}
          </div>

          {/* Floating Liquid Glass Transport Bar */}
          <GlassTransportBar
            title={playerMode === 'audio' ? activeTrack.title : activeMedia.title}
            subtitle={playerMode === 'audio' ? activeTrack.artist : activeMedia.subtitle}
            posterUrl={playerMode === 'audio' ? null : (activeMedia.posterUrl || activeMedia.backdropUrl)}
            accentGradient={playerMode === 'audio' ? activeTrack.accent : activeMedia.accentGradient}
            isPlaying={isPlaying}
            currentSec={currentSec}
            durationSec={durationSec}
            volume={volume}
            muted={muted}
            hasVideoElement={playerMode === 'local-video'}
            onTogglePlay={handleTogglePlay}
            onPrev={() => cycleQueue(-1)}
            onNext={() => cycleQueue(1)}
            onSeekSec={handleSeek}
            onVolumeChange={handleVolumeChange}
            onToggleMute={handleToggleMute}
            onOpenNowPlaying={() => {
              setDetailsPayload(null);
              setNavView('nowPlaying');
            }}
            onTogglePip={() => void handlePip()}
          />
        </div>
      </div>
    </div>
  );
}
