using System.Runtime.InteropServices.WindowsRuntime;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.Streaming.Adaptive;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;



namespace LumiereMediaPlayer.Services;



public sealed class PlaybackSession : IPlaybackSession

{




    private static void Log(string message)
    {
        var appData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData);
        var logFolder = System.IO.Path.Combine(appData, "LumiereMediaPlayer");
        string redacted = System.Text.RegularExpressions.Regex.Replace(
            message,
            @"(?i)([?&](?:token|api_key|apiKey|key)=)[^&\s""']+",
            "$1***");
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {redacted}\n";
        RollingFileLogger.Enqueue(logFolder, "playback_log.txt", "playback_log.bak.txt", line);
    }



    private void RaiseStateChanged()

    {

        if (App.MainDispatcher?.HasThreadAccess == true)

        {

            StateChanged?.Invoke(this, EventArgs.Empty);

        }

        else

        {

            App.MainDispatcher?.TryEnqueue(() => StateChanged?.Invoke(this, EventArgs.Empty));

        }

    }



    private readonly object _queueLock = new();
    private readonly List<MediaItem> _queue;

    private int _currentIndex;

    private MediaPlayer _mediaPlayer;

    private readonly Windows.System.Display.DisplayRequest _displayRequest;

    private bool _displayRequestActive;

    private int _playbackRequestVersion;

    private bool _disposed;

    private bool _isChangingSource;



    private bool _isCrossfading;

    private MediaPlayer? _transitionPlayer;

    private IMediaPlaybackSource? _preloadedNextSource;

    private IMediaPlaybackSource? _currentPlaybackSource;
    private void CleanupPlaybackSource(ref IMediaPlaybackSource? sourceRef)
    {
        if (sourceRef == null) return;
        var old = sourceRef;
        sourceRef = null;

        try
        {
            if (old is MediaPlaybackItem item)
            {
                if (item.Source != null)
                {
                    DisposeMediaSource(item.Source);
                }
            }
            else if (old is MediaSource ms)
            {
                DisposeMediaSource(ms);
            }
            else if (old is IDisposable disp)
            {
                disp.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log($"CleanupPlaybackSource error: {ex.Message}");
        }
    }

    private static void DisposeMediaSource(MediaSource ms)
    {
        try
        {
            if (ms.CustomProperties.TryGetValue("ActiveStreams", out var strObj) && strObj is List<IDisposable> streams)
            {
                foreach (var stream in streams)
                {
                    try { stream.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
                streams.Clear();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        try
        {
            ms.Reset();
            ms.Dispose();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }


    private string? _preloadedTrackId;

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _crossfadeCheckTimer;

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _sleepCheckTimer;

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _idleRecycleTimer;

    private IDisposable? _memoryTrimToken;
    private IDisposable? _memoryStatsToken;

    private bool _lastStoppedTrackWasVideo;

    private static readonly TimeSpan IdleMediaPlayerRecycleGrace = TimeSpan.FromSeconds(10);

    public event EventHandler<MediaPlayer>? MediaPlayerRecycled;

    private DateTime? _sleepExpireTime;

    private double _volume = 100;

    private double _savedVolumeBeforeMute = 100;

    private int _selectedSubtitleTrackIndex = -1;

    private bool _hasManualSubtitleOverride;

    private MediaPlaybackItem? _userSelectedAudioTrackItem;

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<MediaPlaybackItem, AudioFallbackState> _audioFallbackStates = new();

    private sealed class AudioFallbackState
    {
        public bool Verified;
    }

    internal readonly record struct AudioTrackDescriptor(int Index, string Subtype, Windows.Media.Core.MediaDecoderStatus DecoderStatus);

    /// <summary>
    /// Selects a natively decodable audio track when the current track is unsupported or prone to silent playback
    /// (TrueHD/MLP or DTS without a paid decoder extension) and another decodable track (e.g. Dolby Digital Plus E-AC-3,
    /// Dolby Digital AC-3, AAC, FLAC, PCM) exists. Returns -1 when no switch is needed.
    /// </summary>
    internal static int SelectPreferredDecodableAudioTrack(
        IReadOnlyList<AudioTrackDescriptor> tracks,
        int currentIndex,
        bool isLumexDirect)
    {
        if (tracks == null || tracks.Count <= 1 || currentIndex < 0 || currentIndex >= tracks.Count)
        {
            return -1;
        }

        var candidates = new Lumiere.Core.Playback.AudioTrackCandidate[tracks.Count];
        for (int i = 0; i < tracks.Count; i++)
        {
            var t = tracks[i];
            var support = t.DecoderStatus switch
            {
                Windows.Media.Core.MediaDecoderStatus.FullySupported => Lumiere.Core.Playback.AudioDecoderSupport.FullySupported,
                Windows.Media.Core.MediaDecoderStatus.Degraded => Lumiere.Core.Playback.AudioDecoderSupport.Degraded,
                Windows.Media.Core.MediaDecoderStatus.UnsupportedSubtype => Lumiere.Core.Playback.AudioDecoderSupport.UnsupportedSubtype,
                Windows.Media.Core.MediaDecoderStatus.UnsupportedEncoderProperties => Lumiere.Core.Playback.AudioDecoderSupport.UnsupportedEncoderProperties,
                _ => Lumiere.Core.Playback.AudioDecoderSupport.Unknown
            };
            candidates[i] = new Lumiere.Core.Playback.AudioTrackCandidate(t.Index, t.Subtype, support);
        }

        return Lumiere.Core.Playback.AudioTrackSelectionPolicy.SelectPreferredDecodableAudioTrack(candidates, currentIndex, isLumexDirect);
    }

    internal void MarkUserSelectedAudioTrack(MediaPlaybackItem? item)
    {
        _userSelectedAudioTrackItem = item;
    }

    private void TryAutoSelectDecodableAudioTrack(MediaPlaybackItem item, bool isMediaOpened, string trigger)
    {
        if (item == null || ReferenceEquals(item, _userSelectedAudioTrackItem))
        {
            return;
        }

        var state = _audioFallbackStates.GetOrCreateValue(item);
        if (state.Verified || item.AudioTracks.Count <= 1)
        {
            return;
        }

        try
        {
            int currentIdx = item.AudioTracks.SelectedIndex >= 0 ? item.AudioTracks.SelectedIndex : 0;
            if (currentIdx >= item.AudioTracks.Count)
            {
                return;
            }

            var descriptors = new List<AudioTrackDescriptor>(item.AudioTracks.Count);
            for (int i = 0; i < item.AudioTracks.Count; i++)
            {
                var track = item.AudioTracks[i];
                string sub = track.GetEncodingProperties()?.Subtype ?? string.Empty;
                var status = track.SupportInfo?.DecoderStatus ?? Windows.Media.Core.MediaDecoderStatus.FullySupported;
                descriptors.Add(new AudioTrackDescriptor(i, sub, status));
            }

            bool isLumexDirect = CurrentTrack is { IsLumexStream: true } && !IsActiveVariableLumexTrack;
            int chosenIndex = SelectPreferredDecodableAudioTrack(descriptors, currentIdx, isLumexDirect);
            if (chosenIndex >= 0 && chosenIndex < item.AudioTracks.Count)
            {
                state.Verified = true;
                var oldTrack = descriptors[currentIdx];
                var newTrack = descriptors[chosenIndex];
                var dispatcher = App.MainDispatcher;
                void Apply()
                {
                    try
                    {
                        if (!ReferenceEquals(item, _userSelectedAudioTrackItem) && chosenIndex < item.AudioTracks.Count)
                        {
                            item.AudioTracks.SelectedIndex = chosenIndex;
                            Log($"AudioFallback({trigger}): auto-selected track {chosenIndex} ({newTrack.Subtype}, {newTrack.DecoderStatus}) over track {currentIdx} ({oldTrack.Subtype}, {oldTrack.DecoderStatus}, lumexDirect={isLumexDirect})");
                        }
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }

                if (dispatcher != null && !dispatcher.HasThreadAccess)
                {
                    dispatcher.TryEnqueue(Apply);
                }
                else
                {
                    Apply();
                }
            }
            else if (isMediaOpened)
            {
                // Only latch as verified once MediaOpened has settled track SupportInfo; early AudioTracksChanged firings can be incomplete.
                state.Verified = true;
                var kept = descriptors[currentIdx];
                Log($"AudioFallback({trigger}): kept track {currentIdx} ({kept.Subtype}, {kept.DecoderStatus}, count={descriptors.Count}, lumexDirect={isLumexDirect})");
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private string? _pendingResumeTrackId;

    private double _pendingResumePositionSeconds;

    private string? _pendingPeerResumeOverrideTrackId;

    private double? _pendingPeerResumeOverrideSeconds;

    private string? _pendingPeerStreamOffsetTrackId;

    private double _pendingPeerStreamOffsetSeconds;

    private double _streamStartOffsetSeconds;

    private bool _hasExplicitPlaybackStarted;

    private bool _startupRestoreAttempted;

    public bool HasManualSubtitleOverride => _hasManualSubtitleOverride;

    private bool _isShuffleEnabled;

    private PlaybackRepeatMode _repeatMode = PlaybackRepeatMode.Off;

    private List<MediaItem>? _unshuffledQueue;

    private MediaPlayer? _externalAudioPlayer;

    private string? _externalAudioTrackPath;

    private readonly Services.Audio.AudioGraphDspEngine _dspEngine = new();

    private bool _dspHandlesAudio;

    private long _dspSyncVersion;

    private EqualizerPreset? _runtimeAiMatchedPreset;

    private bool _isMutedBeforeCrossfade;

    private double GetEffectiveMediaPlayerVolume() => (_dspHandlesAudio || IsMuted) ? 0.0 : (_volume / 100.0);





    public PlaybackSession(IEnumerable<MediaItem>? initialQueue = null)

    {
        StartupProfiler.Mark("PbSess.Start");
        lock (_queueLock)
        {
            _queue = initialQueue?.ToList() ?? new List<MediaItem>();
        }

        _currentIndex = -1;

        _displayRequest = new Windows.System.Display.DisplayRequest();

        _displayRequestActive = false;



        _mediaPlayer = CreateConfiguredMediaPlayer(preferredDevice: null, MediaPlayerAudioCategory.Media);
        StartupProfiler.Mark("PbSess.MediaPlayer");

        // Initialize volume
        try
        {
            _volume = Math.Clamp(AppServices.Settings.Current.DefaultVolume, 0.0, 100.0);
            _savedVolumeBeforeMute = _volume > 0 ? _volume : 100;
            _mediaPlayer.Volume = _volume / 100.0;
        }
        catch
        {
            _volume = 100;
            _savedVolumeBeforeMute = 100;
            _mediaPlayer.Volume = 1.0;
        }

        // Audio effects depend on an active media source / user preset and are applied when playback loads.
        StartupProfiler.Mark("PbSess.AudioFx");

        _idleRecycleTimer = App.MainDispatcher?.CreateTimer();
        if (_idleRecycleTimer != null)
        {
            _idleRecycleTimer.Interval = IdleMediaPlayerRecycleGrace;
            _idleRecycleTimer.IsRepeating = false;
            _idleRecycleTimer.Tick += (_, _) => RecycleIdleMediaPlayer("IdleGraceElapsed");
        }

        _memoryTrimToken = Helpers.MemoryTrimHelper.RegisterTrimAction("PlaybackSession", tier =>
        {
            if (tier >= Helpers.MemoryTrimTier.Deep &&
                ShouldRecycleIdleMediaPlayer(CurrentTrack != null, _currentPlaybackSource != null, _isChangingSource, _disposed))
            {
                CancelIdleRecycleTimer();
                RecycleIdleMediaPlayer("DeepTrim");
            }
        });



        _crossfadeCheckTimer = App.MainDispatcher?.CreateTimer();
        if (_crossfadeCheckTimer != null)
        {
            _crossfadeCheckTimer.Interval = TimeSpan.FromMilliseconds(250);
            _crossfadeCheckTimer.Tick += OnCrossfadeCheckTimerTick;
        }

        if (App.Services != null)
        {
            _memoryStatsToken = AppServices.MemoryDiagnostics.RegisterProvider("PlaybackSession", GetMemoryStats);
        }



        try
        {
            AppServices.Settings.Current.SleepTimerMinutes = 0;
            AppServices.Settings.Current.SleepAtEndOfTrack = false;
        }
        catch (Exception ex)
        {
            Log($"Resetting sleep timer in constructor failed: {ex.Message}");
        }

    }



    /// <summary>Global singleton accessor for PlaybackSession.</summary>

    public static PlaybackSession Instance => AppServices.Playback;



    public MediaPlayer MediaPlayer => _mediaPlayer;



    public IReadOnlyList<MediaItem> Queue
    {
        get
        {
            lock (_queueLock)
            {
                return _queue.ToList();
            }
        }
    }



    public MediaItem? CurrentTrack { get; private set; }



    public int CurrentIndex => _currentIndex;

    private bool? _requestedPlaybackPlaying;
    private long _requestedPlaybackTicks;

    public bool IsPlaying
    {
        get
        {
            try
            {
                var session = _mediaPlayer?.PlaybackSession;
                if (session == null) return false;
                var state = session.PlaybackState;
                if (_requestedPlaybackPlaying.HasValue)
                {
                    if (state is MediaPlaybackState.Opening or MediaPlaybackState.Buffering)
                    {
                        return _requestedPlaybackPlaying.Value;
                    }
                    if (Environment.TickCount64 - _requestedPlaybackTicks <= 1500)
                    {
                        return _requestedPlaybackPlaying.Value;
                    }
                }
                return IsActivePlaybackState(state);
            }
            catch
            {
                return false;
            }
        }
    }

    private bool IsActiveVariableLumexTrack =>
        CurrentTrack is { } t &&
        string.Equals(t.Album, "Lumex P2P", StringComparison.Ordinal) &&
        t.SourcePath?.Contains("/variable/", StringComparison.OrdinalIgnoreCase) == true;

    public double PositionSeconds
    {
        get
        {
            if (CurrentTrack == null) return 0.0;
            try
            {
                double raw = _mediaPlayer?.PlaybackSession?.Position.TotalSeconds ?? 0.0;
                return IsActiveVariableLumexTrack ? _streamStartOffsetSeconds + raw : raw;
            }
            catch
            {
                return 0.0;
            }
        }
    }



    public double Volume

    {

        get => _volume;

        set

        {

            _volume = Math.Clamp(value, 0, 100);

            _mediaPlayer.Volume = GetEffectiveMediaPlayerVolume();
            _dspEngine.SetVolumeAndMute(_volume, IsMuted);

            if (_volume > 0)

            {

                _savedVolumeBeforeMute = _volume;

                if (_mediaPlayer.IsMuted)

                {

                    _mediaPlayer.IsMuted = false;

                    RaiseStateChanged();

                }

            }

            else

            {

                if (!_mediaPlayer.IsMuted)

                {

                    _mediaPlayer.IsMuted = true;

                    RaiseStateChanged();

                }

            }

        }

    }



    public bool IsMuted

    {

        get => _mediaPlayer.IsMuted;

        set

        {

            if (_mediaPlayer.IsMuted != value)

            {

                _mediaPlayer.IsMuted = value;
                _dspEngine.SetVolumeAndMute(_volume, value);

                if (_externalAudioPlayer != null)

                {

                    try { _externalAudioPlayer.IsMuted = value; } catch (Exception ex) { Log($"Muting external player error: {ex.Message}"); }

                }

                if (value)

                {

                    if (_volume > 0)

                    {

                        _savedVolumeBeforeMute = _volume;

                    }

                }

                else

                {

                    if (_volume == 0)

                    {

                        Volume = _savedVolumeBeforeMute > 0 ? _savedVolumeBeforeMute : 100;

                    }

                }

                RaiseStateChanged();

            }

        }

    }



    public void ToggleMute()

    {

        if (IsMuted || _volume == 0)

        {

            IsMuted = false;

            if (_volume == 0)

            {

                Volume = _savedVolumeBeforeMute > 0 ? _savedVolumeBeforeMute : 100;

            }

        }

        else

        {

            if (_volume > 0)

            {

                _savedVolumeBeforeMute = _volume;

            }

            IsMuted = true;

        }

        try
        {
            AccessibilityHelper.NotifySoundCue(
                IsMuted ? "Audio muted" : "Audio unmuted",
                IsMuted ? SoundCueKind.Muted : SoundCueKind.Info);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

    }



    public bool IsShuffleEnabled

    {

        get => _isShuffleEnabled;

        set

        {

            if (_isShuffleEnabled != value)

            {

                _isShuffleEnabled = value;

                ApplyShuffleState();

                RaiseStateChanged();

            }

        }

    }



    public PlaybackRepeatMode RepeatMode

    {

        get => _repeatMode;

        set

        {

            if (_repeatMode != value)

            {

                _repeatMode = value;

                RaiseStateChanged();

            }

        }

    }



    public string? ExternalAudioTrackPath => _externalAudioTrackPath;



    public void ToggleShuffle()

    {

        IsShuffleEnabled = !IsShuffleEnabled;

    }



    public void CycleRepeatMode()

    {

        RepeatMode = RepeatMode switch

        {

            PlaybackRepeatMode.Off => PlaybackRepeatMode.All,

            PlaybackRepeatMode.All => PlaybackRepeatMode.One,

            PlaybackRepeatMode.One => PlaybackRepeatMode.Off,

            _ => PlaybackRepeatMode.Off

        };

    }



    private void ApplyShuffleState()
    {
        lock (_queueLock)
        {
            if (_queue.Count <= 1) return;

            var currentItem = CurrentTrack;
            if (_isShuffleEnabled)
            {
                if (_unshuffledQueue == null)
                {
                    _unshuffledQueue = new List<MediaItem>(_queue);
                }

                var itemsToShuffle = _queue.Where(item => item != currentItem).ToList();
                var rng = new Random();
                int n = itemsToShuffle.Count;
                while (n > 1)
                {
                    n--;
                    int k = rng.Next(n + 1);
                    (itemsToShuffle[k], itemsToShuffle[n]) = (itemsToShuffle[n], itemsToShuffle[k]);
                }

                _queue.Clear();
                if (currentItem != null)
                {
                    _queue.Add(currentItem);
                    _queue.AddRange(itemsToShuffle);
                    _currentIndex = 0;
                }
                else
                {
                    _queue.AddRange(itemsToShuffle);
                    _currentIndex = _queue.Count > 0 ? 0 : -1;
                }
            }
            else
            {
                if (_unshuffledQueue != null)
                {
                    _queue.Clear();
                    _queue.AddRange(_unshuffledQueue);
                    _unshuffledQueue = null;

                    if (currentItem != null)
                    {
                        int foundIndex = _queue.IndexOf(currentItem);
                        _currentIndex = foundIndex >= 0 ? foundIndex : 0;
                    }
                }
            }
        }
    }



    public void SetAudioDevice(Windows.Devices.Enumeration.DeviceInformation? device)
    {
        try
        {
            _mediaPlayer.AudioDevice = device;
        }
        catch (Exception ex)
        {
            Log($"SetAudioDevice on MediaPlayer failed: {ex.Message}");
        }

        if (_dspHandlesAudio)
        {
            TimeSpan pos = TimeSpan.Zero;
            double rate = 1.0;
            bool playing = IsPlaying;
            try
            {
                if (_mediaPlayer?.PlaybackSession != null)
                {
                    pos = _mediaPlayer.PlaybackSession.Position;
                    rate = _mediaPlayer.PlaybackSession.PlaybackRate;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            _ = _dspEngine.SwitchDeviceAsync(device, pos, rate, playing);
        }
    }

    private long _externalAudioRequestVersion;

    public async Task SetExternalAudioTrackAsync(string? filePath)
    {
        long requestVersion = Interlocked.Increment(ref _externalAudioRequestVersion);
        _externalAudioTrackPath = filePath;

        if (string.IsNullOrEmpty(filePath))
        {
            DisposeExternalAudioPlayer();

            if (_mediaPlayer.Source is MediaPlaybackItem item && item.AudioTracks.Count > 0)
            {
                item.AudioTracks.SelectedIndex = 0;
            }

            _mediaPlayer.IsMuted = IsMuted;
            // Audio effects depend on an active media source / user preset and are applied when playback loads.
            StartupProfiler.Mark("PbSess.AudioFx");
            return;
        }

        MediaPlayer? player = null;
        try
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(filePath);
            if (requestVersion != Interlocked.Read(ref _externalAudioRequestVersion))
            {
                return;
            }

            player = new MediaPlayer
            {
                AudioCategory = MediaPlayerAudioCategory.Media,
                AutoPlay = false,
                Volume = _mediaPlayer.Volume,
                IsMuted = _mediaPlayer.IsMuted
            };

            player.MediaFailed += OnExternalAudioMediaFailed;
            player.Source = MediaSource.CreateFromStorageFile(file);

            try
            {
                if (_mediaPlayer?.PlaybackSession != null && player.PlaybackSession != null)
                {
                    player.PlaybackSession.Position = _mediaPlayer.PlaybackSession.Position;
                    player.PlaybackSession.PlaybackRate = _mediaPlayer.PlaybackSession.PlaybackRate;
                }
            }
            catch (Exception ex)
            {
                Log($"Syncing external audio player position failed: {ex.Message}");
            }

            if (requestVersion != Interlocked.Read(ref _externalAudioRequestVersion))
            {
                player.MediaFailed -= OnExternalAudioMediaFailed;
                player.Source = null;
                player.Dispose();
                player = null;
                return;
            }

            if (_mediaPlayer?.Source is MediaPlaybackItem item)
            {
                item.AudioTracks.SelectedIndex = -1;
            }

            DisposeExternalAudioPlayer();

            _externalAudioPlayer = player;
            Interlocked.Increment(ref _dspSyncVersion);
            _dspHandlesAudio = false;
            _dspEngine.ReleaseSource(releaseGraph: true);
            if (_mediaPlayer != null)
            {
                _mediaPlayer.Volume = GetEffectiveMediaPlayerVolume();
            }

            if (IsPlaying)
            {
                try { _externalAudioPlayer.Play(); } catch (Exception ex) { Log($"_externalAudioPlayer.Play() error: {ex.Message}"); }
            }
        }
        catch (Exception ex)
        {
            if (player != null && _externalAudioPlayer != player)
            {
                try
                {
                    player.MediaFailed -= OnExternalAudioMediaFailed;
                    player.Pause();
                    player.Source = null;
                    player.Dispose();
                }
                catch (Exception innerEx) { ExceptionTelemetry.LogSwallowed(innerEx); }
            }
            Log($"SetExternalAudioTrackAsync error: {ex.Message}");
        }
    }

    private void DisposeExternalAudioPlayer()
    {
        if (_externalAudioPlayer == null) return;
        var player = _externalAudioPlayer;
        _externalAudioPlayer = null;

        try
        {
            player.MediaFailed -= OnExternalAudioMediaFailed;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        try
        {
            player.Pause();
        }
        catch (Exception ex)
        {
            Log($"Pausing external player error: {ex.Message}");
        }

        try
        {
            player.Source = null;
        }
        catch (Exception ex)
        {
            Log($"Unbinding external player source error: {ex.Message}");
        }

        try
        {
            player.Dispose();
        }
        catch (Exception ex)
        {
            Log($"Disposing external player error: {ex.Message}");
        }
    }

    private void OnExternalAudioMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        Log($"External audio playback failed: {args.Error} - {args.ErrorMessage} (HResult: 0x{args.ExtendedErrorCode?.HResult:X8})");
    }

    private void OnMediaPlayerPlaybackRateChanged(MediaPlaybackSession sender, object args)
    {
        try
        {
            if (sender != null && _dspHandlesAudio)
            {
                _dspEngine.SetPlaybackRate(sender.PlaybackRate);
            }
            if (_externalAudioPlayer?.PlaybackSession != null && sender != null)
            {
                _externalAudioPlayer.PlaybackSession.PlaybackRate = sender.PlaybackRate;
            }
        }
        catch (Exception ex)
        {
            Log($"Syncing external audio playback rate error: {ex.Message}");
        }
    }

    private void OnMediaPlayerSeekCompleted(MediaPlaybackSession sender, object args)
    {
        try
        {
            if (sender != null)
            {
                Diagnostics.LumiereDiagnosticsLogger.Log($"[Playback.Seek] pos={sender.Position:hh\\:mm\\:ss\\.ff} state={sender.PlaybackState}");
            }
            if (sender != null && _dspHandlesAudio)
            {
                _dspEngine.Seek(sender.Position);
            }
            if (_externalAudioPlayer?.PlaybackSession != null && sender != null)
            {
                if (_externalAudioPlayer.PlaybackSession.CanSeek)
                {
                    _externalAudioPlayer.PlaybackSession.Position = sender.Position;
                }
            }
            SaveCurrentResumePosition();
        }
        catch (Exception ex)
        {
            Log($"Syncing external audio position on SeekCompleted error: {ex.Message}");
        }
    }

    private long _lastExternalAudioDriftSyncTicks;

    private void CheckExternalAudioDrift()
    {
        try
        {
            var mainSession = _mediaPlayer?.PlaybackSession;
            if (mainSession != null && _dspHandlesAudio && !_isCrossfading)
            {
                _dspEngine.SyncDriftIfNeeded(mainSession.Position, mainSession.PlaybackState == MediaPlaybackState.Playing);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        if (_externalAudioPlayer == null) return;
        long nowTicks = Environment.TickCount64;
        if (nowTicks - _lastExternalAudioDriftSyncTicks < 1000)
        {
            return;
        }
        try
        {
            var mainSession = _mediaPlayer?.PlaybackSession;
            var extSession = _externalAudioPlayer?.PlaybackSession;
            if (mainSession != null && extSession != null && extSession.CanSeek)
            {
                if (mainSession.PlaybackState == MediaPlaybackState.Playing &&
                    extSession.PlaybackState == MediaPlaybackState.Playing)
                {
                    double driftMs = Math.Abs((extSession.Position - mainSession.Position).TotalMilliseconds);
                    if (driftMs > 100)
                    {
                        _lastExternalAudioDriftSyncTicks = nowTicks;
                        extSession.Position = mainSession.Position;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log($"External audio drift check error: {ex.Message}");
        }
    }



    public event EventHandler? StateChanged;
    public event EventHandler<double>? VariableSeekRequested;



    private static bool IsActivePlaybackState(MediaPlaybackState state) =>

        state is MediaPlaybackState.Opening or MediaPlaybackState.Buffering or MediaPlaybackState.Playing;



    private void UpdateDisplayRequestState()

    {

        try

        {

            bool shouldBeActive = IsPlaying && CurrentTrack is { IsVideo: true };



            if (shouldBeActive && !_displayRequestActive)

            {

                _displayRequest.RequestActive();

                _displayRequestActive = true;

            }

            else if (!shouldBeActive && _displayRequestActive)

            {

                _displayRequest.RequestRelease();

                _displayRequestActive = false;

            }

        }

        catch (Exception ex)

        {

            System.Diagnostics.Debug.WriteLine($"Failed to update display request: {ex.Message}");

        }

    }



    internal static bool ShouldRecycleIdleMediaPlayer(
        bool hasCurrentTrack,
        bool hasActiveSource,
        bool isChangingSource,
        bool isDisposed) =>
        !hasCurrentTrack && !hasActiveSource && !isChangingSource && !isDisposed;

    internal static bool ShouldRunCrossfadeTimer(
        bool hasCurrentTrack,
        bool isPlaying,
        bool isVideo,
        bool autoAdvanceOrCrossfade) =>
        hasCurrentTrack && isPlaying && !isVideo && autoAdvanceOrCrossfade;

    private void SyncCrossfadeTimer(bool isPlaying)
    {
        if (_crossfadeCheckTimer == null)
        {
            return;
        }

        var settings = App.Services != null ? AppServices.Settings?.Current : null;
        bool needTimer = ShouldRunCrossfadeTimer(
            CurrentTrack != null,
            isPlaying,
            CurrentTrack?.IsVideo == true,
            settings != null && (settings.AutoAdvanceToNextTrack || settings.CrossfadeEnabled));

        try
        {
            if (needTimer && !_crossfadeCheckTimer.IsRunning)
            {
                _crossfadeCheckTimer.Start();
            }
            else if (!needTimer && _crossfadeCheckTimer.IsRunning)
            {
                _crossfadeCheckTimer.Stop();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    public Diagnostics.MemorySubsystemStats GetMemoryStats()
    {
        int thumbCount;
        lock (VideoThumbnailCacheLock)
        {
            thumbCount = _videoThumbnailCache.Count;
        }

        int queueCount;
        lock (_queueLock)
        {
            queueCount = _queue.Count;
        }

        long estimatedBytes = thumbCount * 58_000L;
        string state = CurrentTrack == null
            ? "idle"
            : (CurrentTrack.IsVideo ? "video" : "audio");
        return new Diagnostics.MemorySubsystemStats(
            "PlaybackSession",
            estimatedBytes,
            thumbCount + queueCount,
            $"state={state}, thumbs={thumbCount}, queue={queueCount}, dsp={_dspHandlesAudio}");
    }

    private MediaPlayer CreateConfiguredMediaPlayer(
        Windows.Devices.Enumeration.DeviceInformation? preferredDevice,
        MediaPlayerAudioCategory category)
    {
        var player = new MediaPlayer
        {
            AudioCategory = category,
            AutoPlay = false
        };
        if (preferredDevice != null)
        {
            try { player.AudioDevice = preferredDevice; }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        AttachMediaPlayerEvents(player);
        return player;
    }

    private void AttachMediaPlayerEvents(MediaPlayer player)
    {
        player.MediaEnded += OnMediaPlayerMediaEnded;
        player.PlaybackSession.PlaybackStateChanged += OnMediaPlayerStateChanged;
        player.PlaybackSession.PlaybackRateChanged += OnMediaPlayerPlaybackRateChanged;
        player.PlaybackSession.SeekCompleted += OnMediaPlayerSeekCompleted;
        player.MediaOpened += OnMediaPlayerMediaOpened;
        player.MediaFailed += OnMediaPlayerMediaFailed;
    }

    private void DetachMediaPlayerEvents(MediaPlayer player)
    {
        player.MediaEnded -= OnMediaPlayerMediaEnded;
        player.MediaOpened -= OnMediaPlayerMediaOpened;
        player.MediaFailed -= OnMediaPlayerMediaFailed;
        player.PlaybackSession.PlaybackStateChanged -= OnMediaPlayerStateChanged;
        player.PlaybackSession.PlaybackRateChanged -= OnMediaPlayerPlaybackRateChanged;
        player.PlaybackSession.SeekCompleted -= OnMediaPlayerSeekCompleted;
    }

    private void CancelIdleRecycleTimer()
    {
        try { _idleRecycleTimer?.Stop(); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void ScheduleIdleRecycleTimer()
    {
        if (_disposed || _idleRecycleTimer == null)
        {
            return;
        }
        try
        {
            _idleRecycleTimer.Stop();
            _idleRecycleTimer.Interval = IdleMediaPlayerRecycleGrace;
            _idleRecycleTimer.Start();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    internal void RecycleIdleMediaPlayer(string reason)
    {
        if (!ShouldRecycleIdleMediaPlayer(CurrentTrack != null, _currentPlaybackSource != null, _isChangingSource, _disposed))
        {
            return;
        }

        if (App.MainDispatcher != null && !App.MainDispatcher.HasThreadAccess)
        {
            App.DispatchToMainUiThread(() => RecycleIdleMediaPlayer(reason));
            return;
        }

        if (!ShouldRecycleIdleMediaPlayer(CurrentTrack != null, _currentPlaybackSource != null, _isChangingSource, _disposed))
        {
            return;
        }

        CancelIdleRecycleTimer();
        var oldPlayer = _mediaPlayer;
        bool wasVideo = _lastStoppedTrackWasVideo;
        _lastStoppedTrackWasVideo = false;

        Windows.Devices.Enumeration.DeviceInformation? audioDevice = null;
        MediaPlayerAudioCategory category = MediaPlayerAudioCategory.Media;
        bool isMuted = false;
        try
        {
            audioDevice = oldPlayer.AudioDevice;
            category = oldPlayer.AudioCategory;
            isMuted = oldPlayer.IsMuted;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        try
        {
            DetachMediaPlayerEvents(oldPlayer);
            Display.LumenVideoFrameService.Instance.DetachMediaPlayer(oldPlayer);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        var freshPlayer = CreateConfiguredMediaPlayer(audioDevice, category);
        try
        {
            freshPlayer.IsMuted = isMuted;
            freshPlayer.Volume = GetEffectiveMediaPlayerVolume();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        _mediaPlayer = freshPlayer;

        // Rebind UI hosts (GlobalVideoPlayer, event hooks, presenter) before disposing oldPlayer
        // so WinUI releases its COM reference to the old MFMediaEngine topology first.
        try { MediaPlayerRecycled?.Invoke(this, freshPlayer); }
        catch (Exception ex) { Log($"MediaPlayerRecycled handler error: {ex.Message}"); }

        try
        {
            oldPlayer.Pause();
            oldPlayer.Source = null;
            oldPlayer.Dispose();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        Log($"[Playback.Recycle] reason={reason} wasVideo={wasVideo}");
        if (wasVideo)
        {
            Helpers.MemoryTrimHelper.TrimAsync(Helpers.MemoryTrimTier.Normal, delayMs: 250);
        }
    }

    private int BeginPlaybackRequest()

    {

        CancelIdleRecycleTimer();
        CancelActiveTransition();

        if (_preloadedNextSource != null)

        {

            try
            {
                CleanupPlaybackSource(ref _preloadedNextSource);
            }
            catch (Exception ex)
            {
                Log($"Cleaning up preloaded next source error: {ex.Message}");
            }
            _preloadedNextSource = null;
            _preloadedTrackId = null;
        }

        return System.Threading.Interlocked.Increment(ref _playbackRequestVersion);
    }

    private bool IsCurrentPlaybackRequest(int requestVersion) =>
        requestVersion == System.Threading.Volatile.Read(ref _playbackRequestVersion);

    public sealed record LastPlayedTrackSnapshot(
        string Id,
        string Title,
        string Artist,
        string Album,
        string SourcePath,
        MediaKind Kind,
        long DurationTicks);

    internal static double ResolveEffectiveResumePosition(double savedPositionSeconds, double durationSeconds)
        => Lumiere.Core.Playback.ResumePositionPolicy.ResolveEffectiveResumePosition(savedPositionSeconds, durationSeconds);

    private static void SaveLastPlayedTrack(MediaItem track)
    {
        try
        {
            if (!AppServices.Settings.Current.RememberLastPlayedTrack)
            {
                return;
            }

            var localSettings = Windows.Storage.ApplicationData.Current.LocalSettings;
            localSettings.Values["LastPlayedTrackId"] = track.Id;
            if (!string.IsNullOrWhiteSpace(track.SourcePath))
            {
                var snapshot = new LastPlayedTrackSnapshot(
                    track.Id,
                    track.Title ?? string.Empty,
                    track.Artist ?? string.Empty,
                    track.Album ?? string.Empty,
                    track.SourcePath,
                    track.Kind,
                    track.Duration.Ticks);
                localSettings.Values["LastPlayedTrackFallback"] = System.Text.Json.JsonSerializer.Serialize(snapshot);
            }
        }
        catch (Exception ex)
        {
            Log($"SaveLastPlayedTrack error: {ex.Message}");
        }
    }

    private static void ClearTrackResumePosition(string? trackId)
    {
        if (string.IsNullOrEmpty(trackId)) return;
        try
        {
            Windows.Storage.ApplicationData.Current.LocalSettings.Values.Remove("TrackPos_" + trackId);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static double GetResumePositionSeconds(MediaItem track)
    {
        try
        {
            if (!AppServices.Settings.Current.ResumePlaybackPosition ||
                !AppServices.Settings.Current.RememberPlaybackPositionPerTrack)
            {
                return 0;
            }

            var localSettings = Windows.Storage.ApplicationData.Current.LocalSettings;
            if (localSettings.Values["TrackPos_" + track.Id] is double pos)
            {
                return ResolveEffectiveResumePosition(pos, track.Duration.TotalSeconds);
            }
        }
        catch (Exception ex)
        {
            Log($"GetResumePositionSeconds error: {ex.Message}");
        }

        return 0;
    }



    private async System.Threading.Tasks.Task LoadCurrentTrackSourceAsync(

        int requestVersion,

        bool startPlayback,

        bool saveLastPlayed,

        double? resumePositionOverrideSeconds = null)

    {

        _isChangingSource = true;

        try
        {
            try
            {
                if (_mediaPlayer.PlaybackSession?.PlaybackState == MediaPlaybackState.Playing)
                {
                    _mediaPlayer.Pause();
                }
            }
            catch (Exception ex)
            {
                Log($"Pausing media player error: {ex.Message}");
            }

            try
            {
                _mediaPlayer.Source = null; // Unbind first before stream disposal!
            }
            catch (Exception ex)
            {
                Log($"Unbinding media player source error: {ex.Message}");
            }

            CleanupPlaybackSource(ref _currentPlaybackSource);
        }
        catch (Exception ex)
        {
            Log($"Resetting current playback source error: {ex.Message}");
        }

        var track = CurrentTrack;
        _runtimeAiMatchedPreset = null;
        if (track is null)
        {
            _isChangingSource = false;
            RaiseStateChanged();
            return;
        }

        _selectedSubtitleTrackIndex = -1;
        _hasManualSubtitleOverride = false;
        SubtitleDelaySeconds = 0;

        if (saveLastPlayed)
        {
            SaveLastPlayedTrack(track);
        }

        if (!track.IsVideo)
        {
            try
            {
                _prefetchCts?.Cancel();
                _prefetchCts = null;
            }
            catch (Exception ex)
            {
                Log($"Canceling prefetch CTS error: {ex.Message}");
            }

            lock (VideoThumbnailCacheLock)
            {
                _videoThumbnailCache.Clear();
            }

            CleanupActiveComposition();



            AppServices.HdrPipeline.ResetContentState();

        }



        Log($"LoadCurrentTrackSourceAsync: Track ID {track.Id}, SourcePath: {track.SourcePath}");



        IMediaPlaybackSource? source = null;

        if (track.IsVideo)
        {
            if (_preloadedNextSource != null)
            {
                CleanupPlaybackSource(ref _preloadedNextSource);
                _preloadedTrackId = null;
            }
        }

        if (!track.IsVideo && _preloadedNextSource != null && _preloadedTrackId == track.Id)

        {

            source = _preloadedNextSource;

            _preloadedNextSource = null;

            _preloadedTrackId = null;

            Log("LoadCurrentTrackSourceAsync: Using preloaded source (Gapless playback achieved).");

        }

        else

        {

            source = await CreatePlaybackSourceAsync(track);

        }

        if (!IsCurrentPlaybackRequest(requestVersion) || CurrentTrack?.Id != track.Id)

        {

            Log("LoadCurrentTrackSourceAsync: Request version changed or track changed. Aborting.");

            // Dispose the orphaned source to release file locks (Rule 6: MediaSource File Unlocking)

            if (source != null) CleanupPlaybackSource(source);

            _isChangingSource = false;

            return;

        }



        if (source is not null)

        {

            Log("LoadCurrentTrackSourceAsync: Source created successfully. Assigning to MediaPlayer.");



            // Configure frame server vs native hardware MPO pipeline before setting source.
            bool enableFrameServer = Display.LumenVideoFrameService.IsVideoFrameServerNeededForVideo && track.IsVideo;
            try
            {
                if (_mediaPlayer.IsVideoFrameServerEnabled != enableFrameServer)
                {
                    _mediaPlayer.IsVideoFrameServerEnabled = enableFrameServer;
                    Log($"LoadCurrentTrackSourceAsync: Set VideoFrameServer={enableFrameServer}.");
                }
                if (enableFrameServer)
                {
                    Display.LumenVideoFrameService.Instance.AttachMediaPlayer(_mediaPlayer);
                }
                else
                {
                    Display.LumenVideoFrameService.Instance.ClearFrames();
                }
            }
            catch (Exception ex)
            {
                Log($"LoadCurrentTrackSourceAsync: Failed to configure VideoFrameServer: {ex.Message}");
            }



            var targetPos = resumePositionOverrideSeconds ?? GetResumePositionSeconds(track);
            _pendingResumeTrackId = targetPos > 0 ? track.Id : null;
            _pendingResumePositionSeconds = targetPos > 0 ? targetPos : 0;

            try { _mediaPlayer.Source = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            CleanupPlaybackSource(ref _currentPlaybackSource);
            _currentPlaybackSource = source;
            _mediaPlayer.Source = source;

            if (targetPos > 0)
            {
                Log($"LoadCurrentTrackSourceAsync: Resuming at {targetPos}s");
                try
                {
                    if (_mediaPlayer?.PlaybackSession?.CanSeek == true)
                    {
                        _mediaPlayer.PlaybackSession.Position = TimeSpan.FromSeconds(targetPos);
                    }
                    if (_externalAudioPlayer?.PlaybackSession?.CanSeek == true)
                    {
                        _externalAudioPlayer.PlaybackSession.Position = TimeSpan.FromSeconds(targetPos);
                    }
                }
                catch (Exception ex)
                {
                    Log($"LoadCurrentTrackSourceAsync: Failed to set resume position: {ex.Message}");
                }
            }



            if (startPlayback)
            {
                Log("LoadCurrentTrackSourceAsync: Calling Play()");
                try
                {
                    _mediaPlayer?.Play();
                    AccessibilityHelper.NotifySoundCue(
                        string.IsNullOrWhiteSpace(track.Title) ? "Now playing" : $"Now playing: {track.Title}",
                        SoundCueKind.Playback);
                }
                catch (Exception exPlay)
                {
                    Log($"LoadCurrentTrackSourceAsync _mediaPlayer.Play() error: {exPlay.Message}");
                }
            }
            SyncCrossfadeTimer(isPlaying: startPlayback);

            // Run audio effects and equalizer matching asynchronously without delaying playback start
            _ = Task.Run(async () =>
            {
                try { await RunAiEqualizerMatcherAsync(track); } catch (Exception ex) { Log($"RunAiEqualizerMatcherAsync error: {ex.Message}"); }
            });

            try { ApplyAudioEffects(); } catch (Exception ex) { Log($"ApplyAudioEffects error: {ex.Message}"); }

            if (_mediaPlayer != null)
            {
                try { AccessibilityHelper.ApplyCaptionsPreference(_mediaPlayer); } catch (Exception ex) { Log($"ApplyCaptionsPreference error: {ex.Message}"); }
            }

            if (saveLastPlayed && !string.Equals(track.Album, "Lumex P2P", StringComparison.Ordinal))
            {
                _ = Task.Run(async () =>
                {
                    try { await AppServices.History.AddToHistoryAsync(track); } catch (Exception ex) { Log($"AddToHistoryAsync error: {ex.Message}"); }
                });
            }

        }

        else

        {

            Log("LoadCurrentTrackSourceAsync: CreatePlaybackSourceAsync returned null!");

            _isChangingSource = false;

            if (!string.IsNullOrEmpty(track.SourcePath) && Path.IsPathRooted(track.SourcePath) && !File.Exists(track.SourcePath))

            {

                _ = MediaLibraryService.RemoveTrackAsync(track);

                _ = AppServices.History.RemoveFromHistoryAsync(track);

                lock (_queueLock)
                {
                    _queue.RemoveAll(t => t.Id == track.Id || t.SourcePath == track.SourcePath);
                }

            }

        }



        UpdateDisplayRequestState();

        RaiseStateChanged();

    }



    private void OnMediaPlayerMediaOpened(MediaPlayer sender, object args)

    {

        try

        {

            Log("OnMediaPlayerMediaOpened triggered.");

            _isChangingSource = false;

            App.MainDispatcher?.TryEnqueue(() =>

            {

                try

                {

                    if (CurrentTrack != null)

                    {

                        bool trackChanged = false;

                        var naturalDuration = sender.PlaybackSession?.NaturalDuration ?? TimeSpan.Zero;

                        Log($"OnMediaPlayerMediaOpened: CurrentTrack={CurrentTrack.Title}, naturalDuration={naturalDuration}");

                        bool isVariableLumex = IsActiveVariableLumexTrack;
                        if (!isVariableLumex && naturalDuration.TotalSeconds > 0 && CurrentTrack.Duration != naturalDuration)

                        {

                            CurrentTrack.Duration = naturalDuration;

                            trackChanged = true;

                        }
                        else if (isVariableLumex && CurrentTrack.Duration <= TimeSpan.Zero && naturalDuration.TotalSeconds > 0)

                        {

                            CurrentTrack.Duration = TimeSpan.FromSeconds(_streamStartOffsetSeconds + naturalDuration.TotalSeconds);

                            trackChanged = true;

                        }

                        if (_pendingResumePositionSeconds > 0 &&
                            string.Equals(_pendingResumeTrackId, CurrentTrack.Id, StringComparison.Ordinal))
                        {
                            double pendingPos = _pendingResumePositionSeconds;
                            _pendingResumePositionSeconds = 0;
                            _pendingResumeTrackId = null;

                            double effectiveDuration = naturalDuration.TotalSeconds > 0
                                ? naturalDuration.TotalSeconds
                                : CurrentTrack.Duration.TotalSeconds;
                            double validatedPos = ResolveEffectiveResumePosition(pendingPos, effectiveDuration);

                            if (validatedPos > 0 && sender.PlaybackSession?.CanSeek == true)
                            {
                                var targetTime = TimeSpan.FromSeconds(validatedPos);
                                sender.PlaybackSession.Position = targetTime;
                                if (_dspHandlesAudio)
                                {
                                    _dspEngine.Seek(targetTime);
                                }
                                if (_externalAudioPlayer?.PlaybackSession?.CanSeek == true)
                                {
                                    _externalAudioPlayer.PlaybackSession.Position = targetTime;
                                }
                            }
                        }



                        if (CurrentTrack.IsVideo)

                        {

                            var w = sender.PlaybackSession?.NaturalVideoWidth ?? 0;

                            var h = sender.PlaybackSession?.NaturalVideoHeight ?? 0;

                            if (w > 0 && h > 0)

                            {

                                var resStr = $"{w}x{h}";

                                if (CurrentTrack.Resolution != resStr)

                                {

                                    CurrentTrack.Resolution = resStr;

                                    trackChanged = true;

                                }

                            }



                            if (sender.Source is MediaPlaybackItem mpi && mpi.VideoTracks.Count > 0)

                            {

                                try

                                {

                                    var selectedIndex = mpi.VideoTracks.SelectedIndex >= 0 ? mpi.VideoTracks.SelectedIndex : 0;

                                    var vTrack = mpi.VideoTracks[selectedIndex];

                                    var encProps = vTrack.GetEncodingProperties();

                                    if (encProps != null)

                                    {

                                        if (CurrentTrack.Bitrate == 0 && encProps.Bitrate > 0)

                                        {

                                            CurrentTrack.Bitrate = encProps.Bitrate;

                                            trackChanged = true;

                                        }

                                        if (CurrentTrack.FrameRate == 0 && encProps.FrameRate != null && encProps.FrameRate.Denominator > 0)

                                        {

                                            CurrentTrack.FrameRate = (double)encProps.FrameRate.Numerator / encProps.FrameRate.Denominator;

                                            trackChanged = true;

                                        }

                                    }

                                }
                                catch (Exception ex)
                                {
                                    Log($"Reading track video properties error: {ex.Message}");
                                }
                            }

                            if (CurrentTrack.FileSize == 0 && !string.IsNullOrEmpty(CurrentTrack.SourcePath) && File.Exists(CurrentTrack.SourcePath))
                            {
                                try
                                {
                                    CurrentTrack.FileSize = new FileInfo(CurrentTrack.SourcePath).Length;
                                }
                                catch (Exception ex)
                                {
                                    Log($"Reading track file size error: {ex.Message}");
                                }
                            }



                            if (CurrentTrack.Bitrate == 0 && CurrentTrack.FileSize > 0 && CurrentTrack.Duration.TotalSeconds > 0)

                            {

                                CurrentTrack.Bitrate = (uint)((CurrentTrack.FileSize * 8) / CurrentTrack.Duration.TotalSeconds);

                                trackChanged = true;

                            }

                        }



                        if (trackChanged)

                        {

                            RaiseStateChanged();

                        }



                        // Ensure deep container and HDR metadata is scanned

                        _ = MediaMetadataScanner.ScanMetadataAsync(CurrentTrack);



                        if (CurrentTrack.IsVideo)
                        {
                            PrefetchVideoThumbnails(CurrentTrack);
                        }

                    }



                    // Configure the HDR pipeline for the newly opened media.

                    // This runs for both windowed and fullscreen playback.

                    try

                    {

                        MediaPlaybackItem? item = null;

                        if (sender.Source is MediaPlaybackItem mpi) item = mpi;

                        else if (sender.Source is MediaPlaybackList mpl) item = mpl.CurrentItem;

                        if (item != null)
                        {
                            TryAutoSelectDecodableAudioTrack(item, isMediaOpened: true, trigger: "MediaOpened");
                        }

                        AppServices.HdrPipeline.ConfigurePipeline(sender, item);

                    }

                    catch (Exception ex)

                    {

                        System.Diagnostics.Debug.WriteLine($"[HDR] PlaybackSession pipeline config failed: {ex.Message}");

                    }

                }

                catch (Exception ex)

                {

                    Log($"OnMediaPlayerMediaOpened UI task error: {ex.Message}");

                }

            });

        }

        catch (Exception ex)

        {

            Log($"OnMediaPlayerMediaOpened error: {ex.Message}");

        }

    }



    private void OnMediaPlayerMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)

    {

        Log($"OnMediaPlayerMediaFailed triggered. Error: {args.Error}, Message: {args.ErrorMessage}, HResult: 0x{args.ExtendedErrorCode.HResult:X}");

        _isChangingSource = false;

        try { AccessibilityHelper.NotifySoundCue("Playback error", SoundCueKind.Error); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

    }



    private void OnMediaPlayerMediaEnded(MediaPlayer sender, object args)

    {

        int endedVersion = System.Threading.Volatile.Read(ref _playbackRequestVersion);

        var endedTrack = CurrentTrack;

        Log($"OnMediaPlayerMediaEnded triggered. CurrentTrack={endedTrack?.Title}, requestVersion={endedVersion}");



        if (_isChangingSource || endedTrack == null)

        {

            Log("OnMediaPlayerMediaEnded: Ignored because _isChangingSource is true or endedTrack is null.");

            return;

        }



        // Verify if the track has actually reached near the end of its duration (natural end)

        try

        {

            var session = sender.PlaybackSession;

            if (session == null)

            {

                Log("OnMediaPlayerMediaEnded: Ignored because PlaybackSession is null.");

                return;

            }



            var dur = session.NaturalDuration;

            var pos = session.Position;



            // A track has only naturally ended if its natural duration is valid (> 1.0s)

            // and the playback position is within 3.5 seconds of the natural duration.

            // Any event firing when position is at the start (pos < 1.0s) or duration is 0

            // is a premature/interrupted transition event and must be ignored.

            bool isNearEnd = dur.TotalSeconds > 1.0 && pos.TotalSeconds >= Math.Max(0.5, dur.TotalSeconds - 3.5);

            if (!isNearEnd)

            {

                Log($"OnMediaPlayerMediaEnded: Ignored premature/interrupted ended event (pos: {pos.TotalSeconds:F2}s, dur: {dur.TotalSeconds:F2}s).");

                return;

            }
        }
        catch (Exception ex)
        {
            Log($"Checking near-end position failed: {ex.Message}");
        }

        var dispatcher = App.MainDispatcher;
        dispatcher?.TryEnqueue(() =>
        {
            if (_isChangingSource || !IsCurrentPlaybackRequest(endedVersion) || CurrentTrack?.Id != endedTrack.Id)
            {
                Log("OnMediaPlayerMediaEnded: Ignored inside DispatcherQueue because source changed or request version mutated.");
                return;
            }

            ClearTrackResumePosition(endedTrack.Id);



            UpdateDisplayRequestState();

            AccessibilityHelper.NotifySoundCue("Track ended", SoundCueKind.Info);

            AppServices.HdrPipeline.ResetContentState();



            if (AppServices.Settings.Current.SleepAtEndOfTrack)

            {

                Log("OnMediaPlayerMediaEnded: SleepAtEndOfTrack is active. Stopping playback.");

                StartSleepTimer(0, false);

                Stop();

                return;

            }



            if (RepeatMode == PlaybackRepeatMode.One)

            {

                Log("OnMediaPlayerMediaEnded: RepeatMode is One. Repeating track.");

                Seek(0);

                Play();

                return;

            }



            // For standalone video items or non-looping queues

            int queueCount;
            lock (_queueLock) { queueCount = _queue.Count; }

            if (endedTrack.IsVideo && RepeatMode == PlaybackRepeatMode.Off)
            {
                if (queueCount <= 1 || _currentIndex >= queueCount - 1)
                {
                    Log("OnMediaPlayerMediaEnded: Video finished at end of queue. Stopping.");
                    Stop();
                    return;
                }
            }

            if (RepeatMode == PlaybackRepeatMode.Off && _currentIndex >= queueCount - 1)
            {
                Log("OnMediaPlayerMediaEnded: Reached end of queue with RepeatMode Off. Stopping.");
                Stop();
                return;
            }



            if (AppServices.Settings.Current.AutoAdvanceToNextTrack && CurrentTrack != null)

            {

                Log("OnMediaPlayerMediaEnded: AutoAdvanceToNextTrack is true. Calling Next().");

                Next();

            }

            else

            {

                Log("OnMediaPlayerMediaEnded: AutoAdvanceToNextTrack is false or CurrentTrack is null. Pausing cleanly at start.");

                Pause();

                Seek(0);

                RaiseStateChanged();

            }

        });

    }



    private void OnMediaPlayerStateChanged(MediaPlaybackSession sender, object args)
    {
        try
        {
            var state = sender.PlaybackState;
            if (state == MediaPlaybackState.Playing && _requestedPlaybackPlaying == true)
            {
                _requestedPlaybackPlaying = null;
            }
            else if (state is MediaPlaybackState.Paused or MediaPlaybackState.None && _requestedPlaybackPlaying == false)
            {
                _requestedPlaybackPlaying = null;
            }
            else if (state is MediaPlaybackState.Playing or MediaPlaybackState.Paused or MediaPlaybackState.None &&
                     Environment.TickCount64 - _requestedPlaybackTicks > 600)
            {
                _requestedPlaybackPlaying = null;
            }
            Log($"OnMediaPlayerStateChanged triggered. State={state}");
            try
            {
                Diagnostics.LumiereDiagnosticsLogger.Log(
                    $"[Playback.State] state={state} pos={sender.Position:hh\\:mm\\:ss\\.ff} buf={sender.BufferingProgress:P0}");
            }
            catch (Exception diagEx)
            {
                // MediaPlaybackSession can throw E_NOINTERFACE (0x80004002) when queried on the callback thread during transitions;
                // keep state propagation (DSP sync, display request, RaiseStateChanged) running uninterrupted.
                Diagnostics.LumiereDiagnosticsLogger.Log($"[Playback.State] state={state} (telemetry unavailable: 0x{diagEx.HResult:X8})");
            }

            if (_dspHandlesAudio && !_isCrossfading)
            {
                if (state == MediaPlaybackState.Playing)
                {
                    _dspEngine.SyncDriftIfNeeded(sender.Position, true);
                }
                else if (state is MediaPlaybackState.Buffering or MediaPlaybackState.Opening or MediaPlaybackState.Paused or MediaPlaybackState.None)
                {
                    _dspEngine.Pause();
                }
            }

            if (_externalAudioPlayer != null)
            {
                try
                {
                    var extSession = _externalAudioPlayer.PlaybackSession;
                    if (extSession != null)
                    {
                        if (state == MediaPlaybackState.Playing)
                        {
                            if (extSession.CanSeek && Math.Abs((extSession.Position - sender.Position).TotalMilliseconds) > 50)
                            {
                                extSession.Position = sender.Position;
                            }
                            extSession.PlaybackRate = sender.PlaybackRate;

                            if (extSession.PlaybackState != MediaPlaybackState.Playing)
                            {
                                _externalAudioPlayer.Play();
                            }
                        }
                        else if (state is MediaPlaybackState.Buffering or MediaPlaybackState.Opening or MediaPlaybackState.Paused or MediaPlaybackState.None)
                        {
                            if (extSession.PlaybackState == MediaPlaybackState.Playing)
                            {
                                _externalAudioPlayer.Pause();
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log($"Syncing external player state error: {ex.Message}");
                }
            }

            var dispatcher = App.MainDispatcher;
            dispatcher?.TryEnqueue(() =>
            {
                try
                {
                    UpdateDisplayRequestState();
                    RaiseStateChanged();
                }
                catch (Exception ex)
                {
                    Log($"State change UI update error: {ex.Message}");
                }
            });

        }

        catch (Exception ex)

        {

            Log($"OnMediaPlayerStateChanged handled error: {ex.Message}");

        }

    }



    private static string GetMediaContentType(string path)
        => Lumiere.Core.Playback.MediaContentTypeResolver.Resolve(path);

    private async System.Threading.Tasks.Task<IMediaPlaybackSource?> CreatePlaybackSourceAsync(MediaItem track)

    {

        if (string.IsNullOrEmpty(track.SourcePath))

        {

            Log("CreatePlaybackSourceAsync: SourcePath is empty.");

            return null;

        }



        MediaSource? mediaSource = null;



        if (Uri.TryCreate(track.SourcePath, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            Log($"CreatePlaybackSourceAsync: Treating as web URI: {uri}");
            if (uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var amsResult = await AdaptiveMediaSource.CreateFromUriAsync(uri);
                    if (amsResult.Status == AdaptiveMediaSourceCreationStatus.Success && amsResult.MediaSource != null)
                    {
                        var adaptiveSource = amsResult.MediaSource;
                        adaptiveSource.DownloadFailed += (_, dfArgs) =>
                        {
                            Log($"AdaptiveMediaSource download failed ({dfArgs.ResourceType} {dfArgs.ResourceUri}): status={dfArgs.HttpResponseMessage?.StatusCode}, hr=0x{(dfArgs.ExtendedError?.HResult ?? 0):X}");
                        };
                        mediaSource = MediaSource.CreateFromAdaptiveMediaSource(adaptiveSource);
                        mediaSource.CustomProperties["ActiveStreams"] = new List<IDisposable> { adaptiveSource };
                        Log($"CreatePlaybackSourceAsync: Created AdaptiveMediaSource cleanly for HLS URI: {uri}");
                    }
                    else
                    {
                        Log($"CreatePlaybackSourceAsync: AdaptiveMediaSource failed ({amsResult.Status}, HResult=0x{(amsResult.ExtendedError?.HResult ?? 0):X}).");
                        return null;
                    }
                }
                catch (Exception amsEx)
                {
                    Log($"CreatePlaybackSourceAsync: AdaptiveMediaSource exception: {amsEx.Message}");
                    return null;
                }
            }
            else
            {
                mediaSource = MediaSource.CreateFromUri(uri);
            }
            if (_peerSubtitlesByUri.TryGetValue(uri.ToString(), out var peerSubs))
            {
                int attachedCount = 0;
                foreach (var (subUri, lang, title) in peerSubs)
                {
                    try
                    {
                        var timedText = !string.IsNullOrWhiteSpace(lang)
                            ? TimedTextSource.CreateFromUri(subUri, lang)
                            : TimedTextSource.CreateFromUri(subUri);
                        timedText.Resolved += (_, resolvedArgs) =>
                        {
                            if (resolvedArgs.Error != null)
                            {
                                Log($"Peer subtitle resolve error ({title}): {resolvedArgs.Error.ErrorCode}");
                                return;
                            }
                            foreach (var t in resolvedArgs.Tracks)
                            {
                                if (!string.IsNullOrWhiteSpace(title)) t.Label = title;
                            }
                        };
                        mediaSource.ExternalTimedTextSources.Add(timedText);
                        attachedCount++;
                    }
                    catch (Exception subEx)
                    {
                        Log($"Attach peer subtitle failed: {subEx.Message}");
                    }
                }
                if (attachedCount > 0)
                {
                    Log($"Attached {attachedCount} Lumex peer subtitle source(s).");
                }
            }
        }

        else

        {

            // Get playable path (transcodes OGG/OPUS if needed)

            string? playablePath = await AudioPipelineHelper.GetPlayableFileAsync(track.SourcePath);

            if (string.IsNullOrEmpty(playablePath)) playablePath = track.SourcePath;



            Log($"CreatePlaybackSourceAsync: Local playablePath: {playablePath}");



            // If it's a local file path
            try
            {
                Windows.Storage.StorageFile? storageFile = null;

                // Tier 1: Try FutureAccessList first (fast, retains broker access for picked files)
                try
                {
                    if (!string.IsNullOrEmpty(track.Id) &&
                        Windows.Storage.AccessCache.StorageApplicationPermissions.FutureAccessList.ContainsItem(track.Id))
                    {
                        storageFile = await Windows.Storage.AccessCache.StorageApplicationPermissions.FutureAccessList.GetFileAsync(track.Id);
                        if (storageFile != null)
                        {
                            Log($"CreatePlaybackSourceAsync: Obtained StorageFile from FutureAccessList for: {playablePath}");
                        }
                    }
                }
                catch (Exception exFal)
                {
                    Log($"CreatePlaybackSourceAsync: FutureAccessList lookup error: {exFal.Message}");
                }

                // Tier 2: Try StorageFile.GetFileFromPathAsync (standard WinRT brokered access)
                if (storageFile == null)
                {
                    try
                    {
                        storageFile = await Windows.Storage.StorageFile.GetFileFromPathAsync(playablePath);
                        if (storageFile != null)
                        {
                            Log($"CreatePlaybackSourceAsync: Obtained StorageFile from path for: {playablePath}");
                        }
                    }
                    catch (Exception exStorage)
                    {
                        Log($"CreatePlaybackSourceAsync: StorageFile.GetFileFromPathAsync fallback needed: {exStorage.Message}");
                    }
                }

                if (storageFile != null)
                {
                    mediaSource = MediaSource.CreateFromStorageFile(storageFile);
                    Log($"CreatePlaybackSourceAsync: StorageFile MediaSource created successfully for: {playablePath}");
                }
                else if (System.IO.File.Exists(playablePath))
                {
                    // Tier 3: Direct Win32 FileStream (bypasses WinRT storage broker, works for arbitrary disk paths)
                    var fileStream = new System.IO.FileStream(playablePath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete);
                    var randomAccessStream = System.IO.WindowsRuntimeStreamExtensions.AsRandomAccessStream(fileStream);
                    var contentType = GetMediaContentType(playablePath);
                    mediaSource = MediaSource.CreateFromStream(randomAccessStream, contentType);
                    var activeStreams = new List<IDisposable> { randomAccessStream, fileStream };
                    mediaSource.CustomProperties["ActiveStreams"] = activeStreams;
                    Log($"CreatePlaybackSourceAsync: Direct Win32 stream created successfully for: {playablePath}");
                }

                if (track.IsVideo && mediaSource != null)
                {
                    // Pre-warm container track cache (HDR/audio/subtitle layout) off the UI thread so OnMediaOpened pays 0ms disk I/O
                    string trackPathForWarm = playablePath;
                    _ = System.Threading.Tasks.Task.Run(() =>
                    {
                        try { Helpers.MediaTrackFormatHelper.GetContainerTracks(trackPathForWarm); }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    });

                    // Scan metadata in background
                    _ = Helpers.MediaMetadataScanner.ScanMetadataAsync(track);

                    // Scan and attach sidecar subtitles asynchronously to avoid blocking media playback start
                    AttachExternalSubtitlesAsync(mediaSource, playablePath);
                }
            }
            catch (Exception ex)
            {
                Log($"CreatePlaybackSourceAsync direct load failed: {ex.Message}. Attempting stream fallback.");

                if (mediaSource != null)
                {
                    try { mediaSource.Reset(); mediaSource.Dispose(); } catch (Exception resetEx) { Log($"Resetting mediaSource failed: {resetEx.Message}"); }
                    mediaSource = null;
                }

                try
                {
                    if (System.IO.File.Exists(playablePath))
                    {
                        var fileStream = new System.IO.FileStream(playablePath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete);
                        var randomAccessStream = System.IO.WindowsRuntimeStreamExtensions.AsRandomAccessStream(fileStream);
                        var contentType = GetMediaContentType(playablePath);
                        mediaSource = MediaSource.CreateFromStream(randomAccessStream, contentType);
                        var activeStreams = new List<IDisposable> { randomAccessStream, fileStream };
                        mediaSource.CustomProperties["ActiveStreams"] = activeStreams;
                        Log($"CreatePlaybackSourceAsync: Fallback stream created successfully for: {playablePath}");
                    }
                }
                catch (Exception fallbackEx)
                {
                    Log($"CreatePlaybackSourceAsync: Fallback failed: {fallbackEx.Message}\n{fallbackEx.StackTrace}");
                    System.Diagnostics.Debug.WriteLine($"Fallback load failed: {fallbackEx.Message}");
                    return null;
                }
            }
        }

        if (mediaSource != null)
        {
            var playbackItem = new MediaPlaybackItem(mediaSource);
            playbackItem.TimedMetadataTracksChanged += (sender, args) =>
            {
                if (args.CollectionChange == Windows.Foundation.Collections.CollectionChange.ItemInserted)
                {
                    var dispatcher = App.MainDispatcher;
                    dispatcher?.TryEnqueue(() =>
                    {
                        try
                        {
                            AccessibilityHelper.ApplyCaptionsPreference(_mediaPlayer);
                        }
                        catch (Exception ex)
                        {
                            Log($"ApplyCaptionsPreference on track change error: {ex.Message}");
                        }
                    });
                }
            };

            playbackItem.AudioTracksChanged += (sender, args) =>
            {
                TryAutoSelectDecodableAudioTrack(sender, isMediaOpened: false, trigger: "AudioTracksChanged");
            };
            return playbackItem;
        }



        return null;

    }



    private static void AttachExternalSubtitlesAsync(MediaSource mediaSource, string playablePath) =>
        Playback.PlaybackChapterService.AttachExternalSubtitlesAsync(mediaSource, playablePath, Log);

    public int GetActiveSubtitleTrackIndex() =>
        Playback.PlaybackChapterService.GetActiveSubtitleTrackIndex(_mediaPlayer, ref _selectedSubtitleTrackIndex);

    public void SetSubtitleTrack(int trackIndex)
    {
        _hasManualSubtitleOverride = true;
        Playback.PlaybackChapterService.SetSubtitleTrack(_mediaPlayer, trackIndex, ref _selectedSubtitleTrackIndex, Log);
    }

    internal void ApplyAutoSubtitleTrack(int trackIndex) =>
        Playback.PlaybackChapterService.SetSubtitleTrack(_mediaPlayer, trackIndex, ref _selectedSubtitleTrackIndex, Log);

    internal void ClearManualSubtitleOverride()
    {
        _hasManualSubtitleOverride = false;
        _selectedSubtitleTrackIndex = -1;
    }

    public double SubtitleDelaySeconds { get; set; }

    public void AdjustSubtitleDelay(double deltaSeconds)
    {
        SubtitleDelaySeconds += deltaSeconds;
        Playback.PlaybackChapterService.AdjustSubtitleDelay(_mediaPlayer, _selectedSubtitleTrackIndex, deltaSeconds);
        RaiseStateChanged();
    }



    public void TogglePlayPause()
    {
        try
        {
            if (IsPlaying)
            {
                Pause();
            }
            else
            {
                Play();
            }
        }
        catch (Exception ex)
        {
            Log($"TogglePlayPause handled error: {ex.Message}");
        }
    }



    public void Play()

    {
        try
        {
            if (_mediaPlayer.Source != null)
            {
                _requestedPlaybackPlaying = true;
                _requestedPlaybackTicks = Environment.TickCount64;
                Diagnostics.LumiereDiagnosticsLogger.Log(
                    $"[Playback.Toggle] action=Play prevState={_mediaPlayer.PlaybackSession?.PlaybackState}");
                try
                {
                    _mediaPlayer.Play();
                }
                catch (Exception exPlay)
                {
                    Log($"_mediaPlayer.Play() error: {exPlay.Message}");
                }

                if (_dspHandlesAudio)
                {
                    _dspEngine.Play();
                }

                if (_externalAudioPlayer != null)
                {
                    try
                    {
                        _externalAudioPlayer.Play();
                    }
                    catch (Exception exExt)
                    {
                        Log($"_externalAudioPlayer.Play() error: {exExt.Message}");
                    }
                }

                SyncCrossfadeTimer(isPlaying: true);
                try { UpdateDisplayRequestState(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                RaiseStateChanged();
                try { AccessibilityHelper.NotifySoundCue("Playback resumed", SoundCueKind.Playback); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
        }
        catch (Exception ex)
        {
            Log($"Play handled error: {ex.Message}");
        }
    }



    public void Pause()
    {
        try
        {
            if (_mediaPlayer.Source != null)
            {
                _requestedPlaybackPlaying = false;
                _requestedPlaybackTicks = Environment.TickCount64;
                Diagnostics.LumiereDiagnosticsLogger.Log(
                    $"[Playback.Toggle] action=Pause prevState={_mediaPlayer.PlaybackSession?.PlaybackState}");
                try
                {
                    _mediaPlayer.Pause();
                }
                catch (Exception exPause)
                {
                    Log($"_mediaPlayer.Pause() error: {exPause.Message}");
                }

                if (_dspHandlesAudio)
                {
                    _dspEngine.Pause();
                }

                if (_externalAudioPlayer != null)
                {
                    try
                    {
                        _externalAudioPlayer.Pause();
                    }
                    catch (Exception exExt)
                    {
                        Log($"_externalAudioPlayer.Pause() error: {exExt.Message}");
                    }
                }
                SyncCrossfadeTimer(isPlaying: false);
                try { SaveCurrentResumePosition(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                try { UpdateDisplayRequestState(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                RaiseStateChanged();
                try { AccessibilityHelper.NotifySoundCue("Playback paused", SoundCueKind.Info); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
        }
        catch (Exception ex)
        {
            Log($"Pause handled error: {ex.Message}");
        }
    }



    public void PlayTrack(MediaItem track)

    {

        _ = PlayTrackAsync(track);

    }



    public async Task PlayTrackAsync(MediaItem track)
    {
        if (track.IsLumexStream && string.IsNullOrWhiteSpace(track.SourcePath))
        {
            _ = AppServices.LumexPlayback.TryPlayHistoryItemAsync(track);
            return;
        }

        _hasExplicitPlaybackStarted = true;
        try
        {
            if (!string.IsNullOrEmpty(track.SourcePath) && Path.IsPathRooted(track.SourcePath) && !File.Exists(track.SourcePath))

            {

                Log($"PlayTrack: Local file '{track.SourcePath}' no longer exists on disk. Pruning from library and queue.");

                _ = MediaLibraryService.RemoveTrackAsync(track);

                _ = AppServices.History.RemoveFromHistoryAsync(track);

                MediaItem? nextTrackToPlay = null;
                lock (_queueLock)
                {
                    _queue.RemoveAll(t => t.Id == track.Id || t.SourcePath == track.SourcePath);
                    if (_queue.Count > 0)
                    {
                        if (_currentIndex >= _queue.Count) _currentIndex = 0;
                        nextTrackToPlay = _queue[_currentIndex];
                    }
                }

                if (nextTrackToPlay != null)
                {
                    PlayTrack(nextTrackToPlay);
                }
                else
                {
                    CurrentTrack = null;
                    _currentIndex = -1;
                    RaiseStateChanged();
                }
                return;
            }

            var requestVersion = BeginPlaybackRequest();

            lock (_queueLock)
            {
                var index = _queue.FindIndex(t => t.Equals(track) || t.Id == track.Id);
                if (index >= 0)
                {
                    _queue[index] = track;
                    _currentIndex = index;
                }
                else
                {
                    if (track.IsVideo)
                    {
                        var libVideos = MediaLibraryService.VideoTracks;
                        var libIndex = libVideos.ToList().FindIndex(t => t.Equals(track) || t.Id == track.Id);
                        if (libIndex >= 0)
                        {
                            _queue.Clear();
                            _queue.AddRange(libVideos);
                            _currentIndex = libIndex;
                        }
                        else
                        {
                            _queue.Clear();
                            _queue.Add(track);
                            _currentIndex = 0;
                        }
                    }
                    else
                    {
                        var libAudio = MediaLibraryService.AudioTracks;
                        var libIndex = libAudio.ToList().FindIndex(t => t.Equals(track) || t.Id == track.Id);
                        if (libIndex >= 0)
                        {
                            _queue.Clear();
                            _queue.AddRange(libAudio);
                            _currentIndex = libIndex;
                        }
                        else
                        {
                            _queue.Add(track);
                            _currentIndex = _queue.Count - 1;
                        }
                    }
                }
            }



            CurrentTrack = track;

            double? peerResumeOverride = null;
            if (string.Equals(_pendingPeerResumeOverrideTrackId, track.Id, StringComparison.Ordinal))
            {
                peerResumeOverride = _pendingPeerResumeOverrideSeconds;
                _pendingPeerResumeOverrideTrackId = null;
                _pendingPeerResumeOverrideSeconds = null;
            }

            if (string.Equals(_pendingPeerStreamOffsetTrackId, track.Id, StringComparison.Ordinal))
            {
                _streamStartOffsetSeconds = Math.Max(0.0, _pendingPeerStreamOffsetSeconds);
                _pendingPeerStreamOffsetTrackId = null;
                _pendingPeerStreamOffsetSeconds = 0.0;
            }
            else
            {
                _streamStartOffsetSeconds = 0.0;
            }

            await LoadCurrentTrackSourceAsync(requestVersion, startPlayback: true, saveLastPlayed: true, resumePositionOverrideSeconds: peerResumeOverride);

        }

        catch (Exception ex)

        {

            Log($"PlayTrack error: {ex.Message}");
        }
    }



    /// <summary>

    /// Plays an in-app direct stream URL (HLS / DASH / MP4) in video mode.

    /// </summary>

    private const int MaxPeerSubtitleCacheEntries = 64;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<(Uri SubtitleUri, string Language, string Title)>> _peerSubtitlesByUri = new(StringComparer.OrdinalIgnoreCase);

    internal void TrimPeerSubtitleCache(int maxEntries = MaxPeerSubtitleCacheEntries)
    {
        if (maxEntries <= 0)
        {
            _peerSubtitlesByUri.Clear();
            return;
        }
        while (_peerSubtitlesByUri.Count > maxEntries)
        {
            var firstKey = _peerSubtitlesByUri.Keys.FirstOrDefault();
            if (firstKey == null) break;
            _peerSubtitlesByUri.TryRemove(firstKey, out _);
        }
    }

    public void PlayPeerStream(
        Uri streamUri,
        string title,
        string peerSubtitle,
        string? codec = null,
        string? resolution = null,
        string? hdrFormat = null,
        long fileSizeBytes = 0,
        uint bitrate = 0,
        TimeSpan duration = default,
        IReadOnlyList<(Uri SubtitleUri, string Language, string Title)>? sidecarSubtitles = null,
        string? posterUrl = null,
        string? backdropUrl = null,
        string? logoUrl = null,
        string? releaseYear = null,
        string? lumexPeerId = null,
        Guid? lumexVirtualMediaId = null,
        string? seriesTitle = null,
        int seasonNumber = 0,
        int episodeNumber = 0,
        string? episodeTitle = null,
        double? resumePositionOverrideSeconds = null,
        double streamStartOffsetSeconds = 0.0)
    {
        if (streamUri == null) return;

        if (sidecarSubtitles != null && sidecarSubtitles.Count > 0)
        {
            _peerSubtitlesByUri[streamUri.ToString()] = sidecarSubtitles;
        }
        else
        {
            _peerSubtitlesByUri.TryRemove(streamUri.ToString(), out _);
        }

        string stableId = (!string.IsNullOrWhiteSpace(lumexPeerId) && lumexVirtualMediaId.HasValue)
            ? $"lumex:{lumexPeerId}:{lumexVirtualMediaId.Value:N}"
            : lumexVirtualMediaId.HasValue
                ? $"lumex:{lumexVirtualMediaId.Value:N}"
                : $"lumex:{(title ?? "stream").Trim().ToLowerInvariant()}:{fileSizeBytes}";

        var mediaItem = new MediaItem
        {
            Id = stableId,
            Title = title ?? string.Empty,
            SeriesTitle = seriesTitle,
            SeasonNumber = seasonNumber,
            EpisodeNumber = episodeNumber,
            EpisodeTitle = episodeTitle,
            Artist = peerSubtitle,
            Album = "Lumex P2P",
            SourcePath = streamUri.ToString(),
            Kind = MediaKind.Video,
            Codec = codec,
            Resolution = resolution,
            HdrFormat = hdrFormat,
            FileSize = fileSizeBytes,
            Bitrate = bitrate,
            Duration = duration,
            PosterUrl = posterUrl,
            BackdropUrl = backdropUrl ?? posterUrl,
            LogoUrl = logoUrl,
            ReleaseYear = releaseYear,
            LumexPeerId = lumexPeerId,
            LumexVirtualMediaId = lumexVirtualMediaId
        };

        double? effectiveOverride = resumePositionOverrideSeconds;
        if (!effectiveOverride.HasValue && streamUri.AbsolutePath.Contains("/variable/", StringComparison.OrdinalIgnoreCase))
        {
            // Relative seeked HLS playlists start at segment 0 on the host transcoder; never apply saved TrackPos_.
            effectiveOverride = 0.0;
        }
        _pendingPeerResumeOverrideTrackId = mediaItem.Id;
        _pendingPeerResumeOverrideSeconds = effectiveOverride;
        _pendingPeerStreamOffsetTrackId = mediaItem.Id;
        _pendingPeerStreamOffsetSeconds = streamUri.AbsolutePath.Contains("/variable/", StringComparison.OrdinalIgnoreCase)
            ? Math.Max(0.0, streamStartOffsetSeconds)
            : 0.0;

        AppServices.PlaybackViewModel.PlayTrack(mediaItem);
    }

    public void PlayStream(Uri streamUri, string title, string? subtitle = null, string? thumbnail = null)

    {

        if (streamUri == null) return;



        var mediaItem = new MediaItem

        {

            Id = Guid.NewGuid().ToString(),

            Title = title,

            Artist = subtitle ?? "Stream",

            Album = "Live Stream",

            SourcePath = streamUri.ToString(),

            Kind = MediaKind.Video,

            PosterUrl = thumbnail

        };



        AppServices.PlaybackViewModel.PlayTrack(mediaItem);

    }



    public void SetQueue(IEnumerable<MediaItem> items, int startIndex = 0)

    {

        _ = SetQueueAsync(items, startIndex);

    }



    public async Task SetQueueAsync(IEnumerable<MediaItem> items, int startIndex = 0)
    {
        _hasExplicitPlaybackStarted = true;
        try
        {
            var requestVersion = BeginPlaybackRequest();

            lock (_queueLock)
            {
                _unshuffledQueue = null;
                _queue.Clear();
                _queue.AddRange(items);
                _currentIndex = _queue.Count == 0 ? -1 : Math.Clamp(startIndex, 0, _queue.Count - 1);
                CurrentTrack = _currentIndex >= 0 ? _queue[_currentIndex] : null;

                if (_isShuffleEnabled && _queue.Count > 1)
                {
                    ApplyShuffleState();
                }
            }

            if (CurrentTrack is not null)
            {
                await LoadCurrentTrackSourceAsync(requestVersion, startPlayback: true, saveLastPlayed: true);
                return;
            }
            else
            {
                try
                {
                    _mediaPlayer.Pause();
                    _mediaPlayer.Source = null;
                }
                catch (Exception ex) { Log($"Pausing _mediaPlayer failed: {ex.Message}"); }
                CleanupPlaybackSource(ref _currentPlaybackSource);
            }

            RaiseStateChanged();
        }
        catch (Exception ex)
        {
            Log($"SetQueue error: {ex.Message}");
        }
    }

    public void AddToQueue(MediaItem track)
    {
        lock (_queueLock)
        {
            _queue.Add(track);
            _unshuffledQueue?.Add(track);
        }
        RaiseStateChanged();
    }

    public void RemoveFromQueueAt(int index)
    {
        int count;
        int nextIndexToPlay = -1;
        lock (_queueLock)
        {
            if (index < 0 || index >= _queue.Count)
            {
                return;
            }

            var removedItem = _queue[index];
            _unshuffledQueue?.Remove(removedItem);
            _queue.RemoveAt(index);
            count = _queue.Count;

            if (count == 0)
            {
                _currentIndex = -1;
                CurrentTrack = null;
            }
            else if (index < _currentIndex)
            {
                _currentIndex--;
            }
            else if (index == _currentIndex)
            {
                _currentIndex = Math.Min(_currentIndex, _queue.Count - 1);
                nextIndexToPlay = _currentIndex;
            }
        }

        if (count == 0)
        {
            try
            {
                _mediaPlayer.Pause();
                _mediaPlayer.Source = null;
            }
            catch (Exception ex) { Log($"Pausing mediaPlayer in RemoveFromQueueAt failed: {ex.Message}"); }
            CleanupPlaybackSource(ref _currentPlaybackSource);
        }
        else if (nextIndexToPlay >= 0)
        {
            PlayQueueItemAt(nextIndexToPlay);
            return;
        }

        RaiseStateChanged();
    }



    public void MoveQueueItem(int oldIndex, int newIndex)
    {
        lock (_queueLock)
        {
            if (oldIndex < 0 || oldIndex >= _queue.Count || newIndex < 0 || newIndex >= _queue.Count || oldIndex == newIndex)
            {
                return;
            }

            var item = _queue[oldIndex];
            _queue.RemoveAt(oldIndex);
            _queue.Insert(newIndex, item);

            if (_currentIndex == oldIndex)
            {
                _currentIndex = newIndex;
            }
            else if (oldIndex < _currentIndex && newIndex >= _currentIndex)
            {
                _currentIndex--;
            }
            else if (oldIndex > _currentIndex && newIndex <= _currentIndex)
            {
                _currentIndex++;
            }
        }

        RaiseStateChanged();
    }

    public void ReorderQueue(IEnumerable<MediaItem> items)
    {
        if (items == null) return;
        var currentTrack = CurrentTrack;
        lock (_queueLock)
        {
            _queue.Clear();
            _queue.AddRange(items);
            if (currentTrack != null)
            {
                int newIndex = _queue.FindIndex(t => t.Id == currentTrack.Id || (!string.IsNullOrEmpty(t.SourcePath) && t.SourcePath == currentTrack.SourcePath));
                if (newIndex >= 0)
                {
                    _currentIndex = newIndex;
                }
            }
        }

        RaiseStateChanged();
    }

    public void Enqueue(MediaItem track)
    {
        if (track == null) return;
        lock (_queueLock)
        {
            _queue.Add(track);
            _unshuffledQueue?.Add(track);
        }
        RaiseStateChanged();
    }

    public void EnqueueRange(IEnumerable<MediaItem> tracks)
    {
        if (tracks == null) return;
        var list = tracks.ToList();
        if (list.Count == 0) return;
        lock (_queueLock)
        {
            _queue.AddRange(list);
            _unshuffledQueue?.AddRange(list);
        }
        RaiseStateChanged();
    }

    public void PlayNext(MediaItem track)
    {
        if (track == null) return;
        bool shouldPlayDirect;
        lock (_queueLock)
        {
            shouldPlayDirect = _queue.Count == 0 || _currentIndex < 0;
            if (!shouldPlayDirect)
            {
                _queue.Insert(_currentIndex + 1, track);
                _unshuffledQueue?.Add(track);
            }
        }

        if (shouldPlayDirect)
        {
            PlayTrack(track);
            return;
        }

        RaiseStateChanged();
    }

    public void PlayNextRange(IEnumerable<MediaItem> tracks)
    {
        if (tracks == null) return;
        var list = tracks.ToList();
        if (list.Count == 0) return;
        bool shouldSetQueue;
        lock (_queueLock)
        {
            shouldSetQueue = _queue.Count == 0 || _currentIndex < 0;
            if (!shouldSetQueue)
            {
                _queue.InsertRange(_currentIndex + 1, list);
                _unshuffledQueue?.AddRange(list);
            }
        }

        if (shouldSetQueue)
        {
            SetQueue(list, 0);
            return;
        }

        RaiseStateChanged();
    }

    public void PlayQueueItemAt(int index)
    {
        _ = PlayQueueItemAtAsync(index);
    }

    public async Task PlayQueueItemAtAsync(int index)
    {
        _hasExplicitPlaybackStarted = true;
        try
        {
            lock (_queueLock)
            {
                if (index < 0 || index >= _queue.Count)
                {
                    return;
                }

                _currentIndex = index;
                CurrentTrack = _queue[_currentIndex];
            }

            var requestVersion = BeginPlaybackRequest();
            await LoadCurrentTrackSourceAsync(requestVersion, startPlayback: true, saveLastPlayed: true);
        }
        catch (Exception ex)
        {
            Log($"PlayQueueItemAt error: {ex.Message}");
        }
    }



    public void Previous()
    {
        int count;
        lock (_queueLock) { count = _queue.Count; }
        if (count == 0)
        {
            return;
        }

        if (PositionSeconds > 3.0 || count == 1)
        {
            Seek(0);
            Play();
            return;
        }

        if (_currentIndex > 0)
        {
            PlayQueueItemAt(_currentIndex - 1);
        }
        else if (RepeatMode == PlaybackRepeatMode.All)
        {
            PlayQueueItemAt(count - 1);
        }
        else
        {
            Seek(0);
            Play();
        }
    }

    public void Next()
    {
        int count;
        lock (_queueLock) { count = _queue.Count; }
        if (count == 0)
        {
            return;
        }

        if (RepeatMode == PlaybackRepeatMode.One)
        {
            Seek(0);
            Play();
            return;
        }

        if (_currentIndex < count - 1)
        {
            PlayQueueItemAt(_currentIndex + 1);
        }
        else if (RepeatMode == PlaybackRepeatMode.All)
        {
            PlayQueueItemAt(0);
        }
        else
        {
            Stop();
        }
    }



    public void Seek(double seconds)
    {
        if (CurrentTrack is null || !double.IsFinite(seconds)) return;

        try
        {
            var session = _mediaPlayer?.PlaybackSession;
            if (session == null) return;

            bool isVariableLumex = IsActiveVariableLumexTrack;

            if (!session.CanSeek && !(isVariableLumex && VariableSeekRequested != null)) return;

            double maxDuration = 0;
            if (isVariableLumex)
            {
                if (CurrentTrack != null && CurrentTrack.Duration.TotalSeconds > 0)
                {
                    maxDuration = CurrentTrack.Duration.TotalSeconds;
                }
                else
                {
                    try { maxDuration = _streamStartOffsetSeconds + session.NaturalDuration.TotalSeconds; } catch (Exception ex) { Log($"Getting NaturalDuration in Seek failed: {ex.Message}"); }
                }
            }
            else
            {
                try { maxDuration = session.NaturalDuration.TotalSeconds; } catch (Exception ex) { Log($"Getting NaturalDuration in Seek failed: {ex.Message}"); }
                if ((!double.IsFinite(maxDuration) || maxDuration <= 0) && CurrentTrack != null) maxDuration = CurrentTrack.Duration.TotalSeconds;
            }
            if (!double.IsFinite(maxDuration) || maxDuration <= 0) maxDuration = 100; // fallback

            double clampedSeconds = Math.Clamp(seconds, 0, maxDuration);

            // Variable/Hybrid P2P HLS sessions produce 2s fMP4 segments sequentially on the Host starting at _streamStartOffsetSeconds.
            // Seeking backwards before the active segment window, jumping > 20s ahead, or seeking while unseekable reloads the Host transcoder at the exact movie timestamp.
            if (isVariableLumex)
            {
                double relativeTarget = clampedSeconds - _streamStartOffsetSeconds;
                double relativeNow = 0.0;
                try { relativeNow = session.Position.TotalSeconds; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

                if (VariableSeekRequested != null &&
                    (!session.CanSeek || relativeTarget < 0.0 || Math.Abs(relativeTarget - relativeNow) > 20.0))
                {
                    VariableSeekRequested.Invoke(this, clampedSeconds);
                    return;
                }

                if (!session.CanSeek || relativeTarget < 0.0)
                {
                    return;
                }

                clampedSeconds = relativeTarget;
            }

            var targetTime = TimeSpan.FromSeconds(clampedSeconds);
            session.Position = targetTime;

            if (_dspHandlesAudio)
            {
                _dspEngine.Seek(targetTime);
            }

            if (_externalAudioPlayer != null)
            {
                try
                {
                    if (_externalAudioPlayer.PlaybackSession?.CanSeek == true)
                    {
                        _externalAudioPlayer.PlaybackSession.Position = targetTime;
                    }
                }
                catch (Exception ex)
                {
                    Log($"Syncing external audio player in Seek failed: {ex.Message}");
                }
            }

            // Do not invoke RaiseStateChanged() here.
            // Calling RaiseStateChanged() on every seek tick forces a complete UI/Queue rebuild,
            // image reloads, and invokes NavigateForTrack/UpdateLayoutForVideoMode during scrubbing.
        }
        catch (Exception ex)
        {
            Log($"[PlaybackSession] Seek error: {ex.Message}");
        }
    }

    public void SaveCurrentResumePosition()
    {
        try
        {
            if (AppServices.Settings.Current.ResumePlaybackPosition &&
                AppServices.Settings.Current.RememberPlaybackPositionPerTrack &&
                CurrentTrack != null &&
                !string.IsNullOrEmpty(CurrentTrack.Id))
            {
                var localSettings = Windows.Storage.ApplicationData.Current.LocalSettings;
                double dur = CurrentTrack.Duration.TotalSeconds;
                if (!IsActiveVariableLumexTrack)
                {
                    try
                    {
                        double nat = _mediaPlayer?.PlaybackSession?.NaturalDuration.TotalSeconds ?? 0;
                        if (nat > 0) dur = nat;
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }

                if (dur > 1.0 && PositionSeconds >= Math.Max(0.5, dur - 5.0))
                {
                    localSettings.Values.Remove("TrackPos_" + CurrentTrack.Id);
                }
                else
                {
                    localSettings.Values["TrackPos_" + CurrentTrack.Id] = PositionSeconds;
                }
            }
        }
        catch (Exception ex)
        {
            Log($"Saving resume position failed: {ex.Message}");
        }
    }

    public void SetVolume(double volume)
    {
        Volume = volume;
        if (_externalAudioPlayer != null)
        {
            try { _externalAudioPlayer.Volume = _volume / 100.0; } catch (Exception ex) { Log($"Setting external player volume failed: {ex.Message}"); }
        }

        // Do not invoke StateChanged here. It forces a complete UI/Queue rebuild and Image reload on every slider tick.
    }



    internal async System.Threading.Tasks.Task<(IMediaPlaybackSource? Source, int RequestVersion)> PrepareModeSwitchSourceAsync(MediaItem track)
    {
        int requestVersion = BeginPlaybackRequest();
        var source = await CreatePlaybackSourceAsync(track);
        if (!IsCurrentPlaybackRequest(requestVersion) || CurrentTrack?.Id != track.Id)
        {
            if (source != null)
            {
                CleanupPlaybackSource(ref source);
            }
            return (null, requestVersion);
        }
        return (source, requestVersion);
    }

    internal void DiscardPreparedSource(ref IMediaPlaybackSource? source) =>
        CleanupPlaybackSource(ref source);

    internal bool CommitPreparedFrameServerSwitch(
        IMediaPlaybackSource preparedSource,
        int requestVersion,
        bool enabled,
        bool startPlayback,
        out double committedResumePos)
    {
        committedResumePos = PositionSeconds;
        var track = CurrentTrack;
        if (track == null || !track.IsVideo || !IsCurrentPlaybackRequest(requestVersion))
        {
            CleanupPlaybackSource(ref preparedSource);
            return false;
        }

        if (_mediaPlayer.IsVideoFrameServerEnabled == enabled)
        {
            CleanupPlaybackSource(ref preparedSource);
            if (enabled)
            {
                Display.LumenVideoFrameService.Instance.AttachMediaPlayer(_mediaPlayer);
            }
            return false;
        }

        int preservedSubtitleIndex = _selectedSubtitleTrackIndex;
        bool preservedManualSubtitleOverride = _hasManualSubtitleOverride;
        _isChangingSource = true;

        try
        {
            if (_mediaPlayer.PlaybackSession?.PlaybackState == MediaPlaybackState.Playing)
            {
                _mediaPlayer.Pause();
            }
        }
        catch (Exception ex)
        {
            Log($"CommitPreparedFrameServerSwitch pause error: {ex.Message}");
        }

        committedResumePos = PositionSeconds;

        try { _mediaPlayer.Source = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        CleanupPlaybackSource(ref _currentPlaybackSource);

        try
        {
            _mediaPlayer.IsVideoFrameServerEnabled = enabled;
            Log($"CommitPreparedFrameServerSwitch: Set VideoFrameServer={enabled}.");
            App.MainDispatcher?.TryEnqueue(() => AccessibilityHelper.ApplyCaptionsPreference(_mediaPlayer));
            if (enabled)
            {
                Display.LumenVideoFrameService.Instance.AttachMediaPlayer(_mediaPlayer);
            }
            else
            {
                Display.LumenVideoFrameService.Instance.ClearFrames();
            }
        }
        catch (Exception ex)
        {
            Log($"CommitPreparedFrameServerSwitch failed to configure VideoFrameServer: {ex.Message}");
        }

        _currentPlaybackSource = preparedSource;
        _selectedSubtitleTrackIndex = preservedSubtitleIndex;
        _hasManualSubtitleOverride = preservedManualSubtitleOverride;
        _mediaPlayer.Source = preparedSource;

        if (committedResumePos > 0)
        {
            try
            {
                if (_mediaPlayer?.PlaybackSession != null)
                {
                    _mediaPlayer.PlaybackSession.Position = TimeSpan.FromSeconds(committedResumePos);
                }
                if (_externalAudioPlayer?.PlaybackSession?.CanSeek == true)
                {
                    _externalAudioPlayer.PlaybackSession.Position = TimeSpan.FromSeconds(committedResumePos);
                }
            }
            catch (Exception ex)
            {
                Log($"CommitPreparedFrameServerSwitch resume seek error: {ex.Message}");
            }
        }

        if (startPlayback)
        {
            try { _mediaPlayer?.Play(); }
            catch (Exception exPlay) { Log($"CommitPreparedFrameServerSwitch Play error: {exPlay.Message}"); }
        }

        try { ApplyAudioEffects(); } catch (Exception ex) { Log($"CommitPreparedFrameServerSwitch ApplyAudioEffects error: {ex.Message}"); }
        try
        {
            if (_mediaPlayer != null)
            {
                AccessibilityHelper.ApplyCaptionsPreference(_mediaPlayer);
            }
        }
        catch (Exception ex)
        {
            Log($"CommitPreparedFrameServerSwitch ApplyCaptionsPreference error: {ex.Message}");
        }

        UpdateDisplayRequestState();
        RaiseStateChanged();
        return true;
    }

    internal bool TryToggleFrameServerInline(bool enabled)
    {
        var track = CurrentTrack;
        if (track == null || !track.IsVideo || _mediaPlayer == null || _mediaPlayer.Source == null)
        {
            return false;
        }

        if (enabled)
        {
            // Inline activation emits live VideoFrameAvailable callbacks only while actively playing.
            MediaPlaybackState state = MediaPlaybackState.None;
            try { state = _mediaPlayer.PlaybackSession?.PlaybackState ?? MediaPlaybackState.None; }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            if (state != MediaPlaybackState.Playing)
            {
                return false;
            }
        }

        try
        {
            if (_mediaPlayer.IsVideoFrameServerEnabled != enabled)
            {
                _mediaPlayer.IsVideoFrameServerEnabled = enabled;
                Log($"TryToggleFrameServerInline: Switched VideoFrameServer={enabled} live without reloading source.");
                App.MainDispatcher?.TryEnqueue(() => AccessibilityHelper.ApplyCaptionsPreference(_mediaPlayer));
            }

            if (enabled)
            {
                Display.LumenVideoFrameService.Instance.AttachMediaPlayer(_mediaPlayer);
            }
            else
            {
                Display.LumenVideoFrameService.Instance.ClearFrames();
            }

            return true;
        }
        catch (Exception ex)
        {
            Log($"TryToggleFrameServerInline fallback required ({enabled}): {ex.Message}");
            return false;
        }
    }

    public async System.Threading.Tasks.Task ApplyLumenRefractionModeAsync(bool enabled)
    {
        var track = CurrentTrack;
        if (track == null || !track.IsVideo || _mediaPlayer.Source == null)
        {
            try
            {
                bool target = enabled && track?.IsVideo == true;
                if (_mediaPlayer.IsVideoFrameServerEnabled != target)
                {
                    _mediaPlayer.IsVideoFrameServerEnabled = target;
                }
                if (target)
                {
                    Display.LumenVideoFrameService.Instance.AttachMediaPlayer(_mediaPlayer);
                }
                else
                {
                    Display.LumenVideoFrameService.Instance.ClearFrames();
                }
            }
            catch (Exception ex)
            {
                Log($"ApplyLumenRefractionModeAsync idle toggle error: {ex.Message}");
            }
            return;
        }

        if (_mediaPlayer.IsVideoFrameServerEnabled == enabled)
        {
            if (enabled)
            {
                Display.LumenVideoFrameService.Instance.AttachMediaPlayer(_mediaPlayer);
            }
            return;
        }

        if (TryToggleFrameServerInline(enabled))
        {
            return;
        }

        // Prepare new MediaSource while current playback remains active so MediaPlayer.Source is never unbound before opening.
        var (preparedSource, requestVersion) = await PrepareModeSwitchSourceAsync(track);
        if (preparedSource == null)
        {
            return;
        }

        bool isPlaying = false;
        try { isPlaying = _mediaPlayer.PlaybackSession?.PlaybackState == MediaPlaybackState.Playing; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        CommitPreparedFrameServerSwitch(preparedSource, requestVersion, enabled, isPlaying, out _);
    }

    public void Stop()
    {
        BeginPlaybackRequest();

        // Save resume position immediately while CurrentTrack and PositionSeconds are still intact
        SaveCurrentResumePosition();
        _streamStartOffsetSeconds = 0.0;

        try
        {
            _prefetchCts?.Cancel();
            _prefetchCts?.Dispose();
            _prefetchCts = null;
        }
        catch (Exception ex)
        {
            Log($"Canceling prefetch CTS in Stop failed: {ex.Message}");
        }

        lock (VideoThumbnailCacheLock)
        {
            _videoThumbnailCache.Clear();
        }

        CleanupActiveComposition();

        try
        {
            Interlocked.Increment(ref _dspSyncVersion);
            _dspHandlesAudio = false;
            _dspEngine.ReleaseSource(releaseGraph: true);

            DisposeExternalAudioPlayer();
            _externalAudioTrackPath = null;

            try
            {
                _mediaPlayer.Pause();
                _mediaPlayer.Source = null;
                Display.LumenVideoFrameService.Instance.ClearFrames();
            }
            catch (Exception ex)
            {
                Log($"Pausing mediaPlayer in Stop failed: {ex.Message}");
            }
        }
        catch (Exception ex)
        {
            Log($"Stopping players failed: {ex.Message}");
        }

        bool wasVideo = CurrentTrack?.IsVideo == true;
        CurrentTrack = null;
        _currentIndex = -1;
        _requestedPlaybackPlaying = null;
        CleanupPlaybackSource(ref _currentPlaybackSource);

        if (_crossfadeCheckTimer != null)
        {
            _crossfadeCheckTimer.Stop();
        }

        if (_sleepCheckTimer != null)
        {
            _sleepCheckTimer.Stop();
            _sleepCheckTimer = null;
        }

        try { AppServices.HdrPipeline.ResetContentState(); } catch (Exception ex) { Log($"ResetContentState in Stop failed: {ex.Message}"); }

        UpdateDisplayRequestState();
        RaiseStateChanged();

        if (App.Services?.GetService(typeof(IShellChromeService)) is IShellChromeService shellChrome)
        {
            App.DispatchToMainUiThread(() => shellChrome.NotifyPlaybackStopped());
        }

        if (_preloadedNextSource != null)
        {
            CleanupPlaybackSource(ref _preloadedNextSource);
            _preloadedTrackId = null;
        }

        if (wasVideo)
        {
            _lastStoppedTrackWasVideo = true;
            ScheduleIdleRecycleTimer();
        }

        TrimThumbnailCache(0);
        TrimPeerSubtitleCache(0);
        Helpers.MemoryTrimHelper.TrimAsync(Helpers.MemoryTrimTier.Normal, delayMs: 150);
    }



    public Task RestoreStartupPlaybackAsync() => RestoreLastPlayedTrackAsync();

    private async Task RestoreLastPlayedTrackAsync()
    {
        try
        {
            if (_startupRestoreAttempted || _hasExplicitPlaybackStarted || CurrentTrack != null)
            {
                return;
            }
            _startupRestoreAttempted = true;

            if (!AppServices.Settings.Current.RememberLastPlayedTrack)
            {
                return;
            }

            var localSettings = Windows.Storage.ApplicationData.Current.LocalSettings;
            MediaItem? track = null;
            if (localSettings.Values["LastPlayedTrackId"] is string trackId && !string.IsNullOrEmpty(trackId))
            {
                track = MediaLibraryService.AllTracks.FirstOrDefault(t => t.Id == trackId);
            }

            if (track == null &&
                localSettings.Values.TryGetValue("LastPlayedTrackFallback", out var rawFallback) &&
                rawFallback is string fallbackJson &&
                !string.IsNullOrWhiteSpace(fallbackJson))
            {
                try
                {
                    var snap = System.Text.Json.JsonSerializer.Deserialize<LastPlayedTrackSnapshot>(fallbackJson);
                    if (snap != null && !string.IsNullOrWhiteSpace(snap.SourcePath) && File.Exists(snap.SourcePath))
                    {
                        track = new MediaItem
                        {
                            Id = snap.Id,
                            Title = snap.Title,
                            Artist = snap.Artist,
                            Album = snap.Album,
                            SourcePath = snap.SourcePath,
                            Kind = snap.Kind,
                            Duration = TimeSpan.FromTicks(snap.DurationTicks)
                        };
                    }
                }
                catch (Exception jsonEx)
                {
                    Log($"RestoreLastPlayedTrackAsync fallback deserialize error: {jsonEx.Message}");
                }
            }

            if (track == null &&
                AppServices.Settings.Current.AutoplayOnLaunch &&
                ((App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)?.IsAppLocked != true))
            {
                track = MediaLibraryService.AudioTracks.FirstOrDefault();
            }

            if (track != null && !_hasExplicitPlaybackStarted && CurrentTrack == null)
            {
                lock (_queueLock)
                {
                    var index = _queue.FindIndex(t => t.Id == track.Id);
                    if (index >= 0)
                    {
                        _currentIndex = index;
                    }
                    else
                    {
                        _queue.Add(track);
                        _currentIndex = _queue.Count - 1;
                    }
                }

                CurrentTrack = track;

                bool autoPlay = AppServices.Settings.Current.AutoplayOnLaunch &&
                                ((App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)?.IsAppLocked != true);
                var requestVersion = BeginPlaybackRequest();
                await LoadCurrentTrackSourceAsync(requestVersion, startPlayback: autoPlay, saveLastPlayed: false);
            }
        }
        catch (Exception ex)
        {
            Log($"RestoreLastPlayedTrackAsync error: {ex.Message}");
        }
    }



    public void Dispose()

    {

        if (_disposed)

        {

            return;

        }



        _disposed = true;

        CancelIdleRecycleTimer();
        _idleRecycleTimer = null;
        try { _memoryTrimToken?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _memoryTrimToken = null;
        try { _memoryStatsToken?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _memoryStatsToken = null;

        BeginPlaybackRequest();

        try
        {
            DetachMediaPlayerEvents(_mediaPlayer);
            Display.LumenVideoFrameService.Instance.DetachMediaPlayer(_mediaPlayer);
            try { _mediaPlayer.Pause(); _mediaPlayer.Source = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        catch (Exception ex)
        {
            Log($"Dispose unhooking media player events failed: {ex.Message}");
        }

        CleanupPlaybackSource(ref _currentPlaybackSource);
        CleanupPlaybackSource(ref _preloadedNextSource);
        _preloadedTrackId = null;



        if (_crossfadeCheckTimer != null)

        {

            _crossfadeCheckTimer.Stop();

            _crossfadeCheckTimer = null;

        }



        if (_sleepCheckTimer != null)

        {

            _sleepCheckTimer.Stop();

            _sleepCheckTimer = null;

        }




        CleanupActiveComposition();

        try

        {

            _prefetchCts?.Cancel();

            _prefetchCts = null;

        }

        catch (Exception ex)
        {
            Log($"Dispose cancelling prefetch token failed: {ex.Message}");
        }



        try

        {

            if (_displayRequestActive)

            {

                _displayRequest.RequestRelease();

                _displayRequestActive = false;

            }

        }

        catch (Exception ex)
        {
            Log($"Dispose releasing display request failed: {ex.Message}");
        }



        try

        {

            DisposeExternalAudioPlayer();
            _externalAudioTrackPath = null;

            _dspHandlesAudio = false;
            _dspEngine.Dispose();

            _mediaPlayer.Dispose();

        }

        catch (Exception ex)
        {
            Log($"Dispose disposing media players failed: {ex.Message}");
        }

    }



    public void ApplyAudioEffects()
    {
        try
        {
            var settings = AppServices.Settings.Current;
            var dspManager = AppServices.AudioDsp;
            EqualizerPreset? eqOverride = settings.AiEqualizerMatcherEnabled ? _runtimeAiMatchedPreset : null;
            var profile = AudioDspManager.BuildProfile(settings, CurrentTrack, eqOverride);
            dspManager?.ApplyEffects(_mediaPlayer, settings);

            int activeAudioTrackIndex = 0;
            try
            {
                if (_mediaPlayer?.Source is MediaPlaybackItem mpi && mpi.AudioTracks.Count > 1 && mpi.AudioTracks.SelectedIndex >= 0)
                {
                    activeAudioTrackIndex = mpi.AudioTracks.SelectedIndex;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            bool wantDspGraph = profile.HasActiveDsp &&
                                CurrentTrack != null &&
                                AudioDspManager.CanRouteTrackThroughDspGraph(CurrentTrack, activeAudioTrackIndex) &&
                                string.IsNullOrEmpty(_externalAudioTrackPath) &&
                                _mediaPlayer?.Source != null;

            long syncVersion = Interlocked.Increment(ref _dspSyncVersion);

            if (!wantDspGraph)
            {
                _dspHandlesAudio = false;
                _dspEngine.ReleaseSource();
                if (_mediaPlayer != null)
                {
                    _mediaPlayer.Volume = GetEffectiveMediaPlayerVolume();
                }
            }
            else
            {
                _ = ActivateDspGraphForCurrentTrackAsync(CurrentTrack!, profile, syncVersion);
            }

            Log($"ApplyAudioEffects: Equalizer={eqOverride ?? settings.Equalizer}, VoiceClarity={settings.VoiceClarityEnabled}, NightMode={settings.NightModeEnabled}, Reverb={profile.ReverbPreset}, UseDspGraph={wantDspGraph}");
        }
        catch (Exception ex)
        {
            Log($"ApplyAudioEffects error: {ex.Message}");
        }
    }

    private async Task ActivateDspGraphForCurrentTrackAsync(MediaItem track, AudioDspProfile profile, long syncVersion)
    {
        try
        {
            TimeSpan position = TimeSpan.Zero;
            double rate = 1.0;
            bool shouldPlay = false;
            Windows.Devices.Enumeration.DeviceInformation? device = null;

            try
            {
                if (_mediaPlayer != null)
                {
                    device = _mediaPlayer.AudioDevice;
                    var session = _mediaPlayer.PlaybackSession;
                    if (session != null)
                    {
                        position = session.Position;
                        rate = session.PlaybackRate;
                        shouldPlay = IsActivePlaybackState(session.PlaybackState);
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            bool activated = await _dspEngine.ActivateSourceAsync(
                track.SourcePath,
                track.Id,
                device,
                profile,
                _volume,
                IsMuted,
                position,
                rate,
                shouldPlay).ConfigureAwait(false);

            void ApplyRoutingOnUi()
            {
                if (_disposed || syncVersion != Interlocked.Read(ref _dspSyncVersion) || !ReferenceEquals(CurrentTrack, track))
                {
                    if (!activated) return;
                    _dspEngine.ReleaseSource();
                    return;
                }

                if (activated)
                {
                    _dspHandlesAudio = true;
                    if (_mediaPlayer != null)
                    {
                        _mediaPlayer.Volume = 0.0;
                        try
                        {
                            var liveSession = _mediaPlayer.PlaybackSession;
                            if (liveSession != null)
                            {
                                _dspEngine.Seek(liveSession.Position);
                                if (liveSession.PlaybackState == MediaPlaybackState.Playing)
                                {
                                    _dspEngine.Play();
                                }
                                else
                                {
                                    _dspEngine.Pause();
                                }
                            }
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    }
                }
                else
                {
                    _dspHandlesAudio = false;
                    _dspEngine.ReleaseSource();
                    if (_mediaPlayer != null)
                    {
                        _mediaPlayer.Volume = GetEffectiveMediaPlayerVolume();
                    }
                }
            }

            if (App.MainDispatcher?.HasThreadAccess == true)
            {
                ApplyRoutingOnUi();
            }
            else
            {
                App.MainDispatcher?.TryEnqueue(ApplyRoutingOnUi);
            }
        }
        catch (Exception ex)
        {
            Log($"ActivateDspGraphForCurrentTrackAsync error: {ex.Message}");
        }
    }



    public void ApplyVoiceClarity(bool enabled) => ApplyAudioEffects();

    public void ApplyNightMode(bool enabled) => ApplyAudioEffects();



    public void RefreshAiEqualizerMatch(bool enabled)
    {
        if (!enabled)
        {
            _runtimeAiMatchedPreset = null;
            // Audio effects depend on an active media source / user preset and are applied when playback loads.
            StartupProfiler.Mark("PbSess.AudioFx");
            return;
        }
        var track = CurrentTrack;
        if (track != null)
        {
            _ = RunAiEqualizerMatcherAsync(track);
        }
    }

    private async Task RunAiEqualizerMatcherAsync(MediaItem track)
    {
        try
        {
            var settings = AppServices.Settings.Current;
            if (!settings.AiEqualizerMatcherEnabled) return;

            var dspManager = AppServices.AudioDsp;
            if (dspManager == null) return;

            var matchedPreset = await dspManager.DetermineEqualizerPresetAsync(track, settings).ConfigureAwait(false);

            // Drop if track changed or feature disabled while matching
            if (CurrentTrack != track || !AppServices.Settings.Current.AiEqualizerMatcherEnabled)
            {
                return;
            }

            if (matchedPreset != EqualizerPreset.Flat && _runtimeAiMatchedPreset != matchedPreset)
            {
                _runtimeAiMatchedPreset = matchedPreset;
                Log($"AI Equalizer Matcher: Runtime preset '{matchedPreset}' active for track '{track.Title}'");
                var dispatcher = App.MainDispatcher;
                dispatcher?.TryEnqueue(() =>
                {
                    if (CurrentTrack == track && AppServices.Settings.Current.AiEqualizerMatcherEnabled)
                    {
                        // Audio effects depend on an active media source / user preset and are applied when playback loads.
                        StartupProfiler.Mark("PbSess.AudioFx");
                    }
                });
            }
        }
        catch (Exception ex)
        {
            Log($"RunAiEqualizerMatcher error: {ex.Message}");
        }
    }



    private int GetNextTrackIndex()
    {
        lock (_queueLock)
        {
            return Lumiere.Core.Playback.PlaybackQueuePolicy.GetNextWrapIndex(_currentIndex, _queue.Count);
        }
    }



    private void CancelActiveTransition()

    {

        if (_isCrossfading)

        {

            _isCrossfading = false;

            Log("CancelActiveTransition: Aborting crossfade.");

        }



        if (_transitionPlayer != null)
        {
            var transPlayer = _transitionPlayer;
            _transitionPlayer = null;
            try
            {
                transPlayer.Pause();
            }
            catch (Exception ex)
            {
                Log($"CancelActiveTransition pausing transition player failed: {ex.Message}");
            }

            _ = Task.Run(() =>
            {
                try
                {
                    transPlayer.Source = null;
                    transPlayer.Dispose();
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            });
        }



        try
        {
            _dspEngine.CompleteCrossfade();
            _mediaPlayer.Volume = GetEffectiveMediaPlayerVolume();
        }
        catch (Exception ex)
        {
            Log($"CancelActiveTransition resetting volume failed: {ex.Message}");
        }

    }



    private async Task InitiateCrossfadeAsync(int nextIndex)
    {
        if (_isCrossfading) return;

        MediaItem? nextTrack = null;
        lock (_queueLock)
        {
            if (nextIndex >= 0 && nextIndex < _queue.Count)
            {
                nextTrack = _queue[nextIndex];
            }
        }
        if (nextTrack == null) return;

        Log($"InitiateCrossfade: Starting crossfade from current track to '{nextTrack.Title}'");

        // Bypass crossfader for Video formats since headless MediaPlayers break the hardware rendering pipeline
        if (CurrentTrack?.IsVideo == true || nextTrack.IsVideo)
        {
            _currentIndex = nextIndex;
            CurrentTrack = nextTrack;
            PlayTrack(nextTrack);
            return;
        }

        try
        {
            var requestVersion = BeginPlaybackRequest();
            _isCrossfading = true;
            _isMutedBeforeCrossfade = IsMuted;
            bool useDspCrossfade = _dspHandlesAudio && AudioDspManager.CanRouteTrackThroughDspGraph(nextTrack);

            if (useDspCrossfade)
            {
                bool dspStarted = await _dspEngine.BeginCrossfadeToAsync(
                    nextTrack.SourcePath,
                    nextTrack.Id,
                    _mediaPlayer?.PlaybackSession?.PlaybackRate ?? 1.0);
                if (!dspStarted)
                {
                    useDspCrossfade = false;
                }
            }

            if (!useDspCrossfade)
            {
                _transitionPlayer = new MediaPlayer
                {
                    AudioCategory = _mediaPlayer?.AudioCategory ?? MediaPlayerAudioCategory.Media,
                    AutoPlay = false,
                    IsMuted = _isMutedBeforeCrossfade
                };

                try
                {
                    _transitionPlayer.Source = _mediaPlayer?.Source;
                }
                catch (Exception ex)
                {
                    Log($"Setting transition player source failed: {ex.Message}");
                }

                try
                {
                    if (_mediaPlayer?.PlaybackSession != null && _transitionPlayer?.PlaybackSession != null)
                    {
                        _transitionPlayer.PlaybackSession.Position = _mediaPlayer.PlaybackSession.Position;
                    }
                }
                catch (Exception ex)
                {
                    Log($"Syncing transition player position failed: {ex.Message}");
                }

                if (_mediaPlayer != null && _transitionPlayer != null)
                {
                    _transitionPlayer.Volume = GetEffectiveMediaPlayerVolume();
                    _transitionPlayer.Play();
                }
            }

            _currentIndex = nextIndex;
            CurrentTrack = nextTrack;
            _runtimeAiMatchedPreset = null;
            _selectedSubtitleTrackIndex = -1;
            _hasManualSubtitleOverride = false;
            SubtitleDelaySeconds = 0;

            IMediaPlaybackSource? nextSource = null;

            if (_preloadedNextSource != null && _preloadedTrackId == nextTrack.Id)
            {
                nextSource = _preloadedNextSource;
                _preloadedNextSource = null;
                _preloadedTrackId = null;
            }
            else
            {
                nextSource = await CreatePlaybackSourceAsync(nextTrack);
                if (!IsCurrentPlaybackRequest(requestVersion))
                {
                    _isCrossfading = false;
                    CancelActiveTransition();
                    return;
                }
            }

            if (nextSource != null)
            {
                if (_mediaPlayer != null)
                {
                    _mediaPlayer.Source = nextSource;
                    _mediaPlayer.Volume = 0.0;
                    _mediaPlayer.IsMuted = _isMutedBeforeCrossfade;
                    try
                    {
                        _mediaPlayer.Play();
                    }
                    catch (Exception exPlay)
                    {
                        Log($"Crossfade _mediaPlayer.Play() error: {exPlay.Message}");
                    }
                }

                RaiseStateChanged();
                SaveLastPlayedTrack(nextTrack);

                double currentDurSec = nextTrack.Duration.TotalSeconds;
                double effectiveFadeSec = currentDurSec > 0
                    ? Math.Clamp(AppServices.Settings.Current.CrossfadeDuration, 1.0, Math.Max(1.0, currentDurSec * 0.45))
                    : Math.Max(1, AppServices.Settings.Current.CrossfadeDuration);
                int durationMs = (int)Math.Round(effectiveFadeSec * 1000.0);
                int intervalMs = 50;
                int steps = Math.Max(1, durationMs / intervalMs);
                double initialTransitionVolume = _transitionPlayer?.Volume ?? GetEffectiveMediaPlayerVolume();

                int currentStep = 0;
                var fadeTimer = App.MainDispatcher?.CreateTimer();
                if (fadeTimer != null)
                {
                    fadeTimer.Interval = TimeSpan.FromMilliseconds(intervalMs);
                    fadeTimer.Tick += (s, ev) =>
                    {
                        if (!_isCrossfading || (!useDspCrossfade && _transitionPlayer == null))
                        {
                            fadeTimer.Stop();
                            return;
                        }

                        currentStep++;
                        double progress = Math.Clamp((double)currentStep / steps, 0.0, 1.0);
                        double outCurve = Math.Cos(progress * Math.PI * 0.5);
                        double inCurve = Math.Sin(progress * Math.PI * 0.5);
                        bool mutedNow = IsMuted;

                        if (useDspCrossfade)
                        {
                            _dspEngine.UpdateCrossfadeGains(outCurve, inCurve);
                            if (_mediaPlayer != null) _mediaPlayer.Volume = 0.0;
                        }
                        else if (_transitionPlayer != null)
                        {
                            _transitionPlayer.IsMuted = mutedNow;
                            _transitionPlayer.Volume = mutedNow ? 0.0 : Math.Clamp(initialTransitionVolume * outCurve, 0.0, 1.0);

                            if (_mediaPlayer != null)
                            {
                                double liveTargetVolume = GetEffectiveMediaPlayerVolume();
                                _mediaPlayer.Volume = mutedNow ? 0.0 : Math.Clamp(liveTargetVolume * inCurve, 0.0, 1.0);
                            }
                        }

                        if (currentStep >= steps)
                        {
                            fadeTimer.Stop();
                            CancelActiveTransition();
                            _ = RunAiEqualizerMatcherAsync(nextTrack);
                        }
                    };
                    fadeTimer.Start();
                }
            }

            else

            {

                _isCrossfading = false;

                CancelActiveTransition();

                Log("InitiateCrossfade failed: Next track source is null.");

            }

        }

        catch (Exception ex)

        {

            _isCrossfading = false;

            CancelActiveTransition();

            Log($"InitiateCrossfade exception: {ex.Message}");
        }
    }



    private void OnCrossfadeCheckTimerTick(object sender, object e)
    {
        try
        {
            if (!IsPlaying) return; // Rule 5: conserve CPU/battery when paused

            // [Finding 3.1] Prevent clock drift between external audio and main video
            CheckExternalAudioDrift();

            var settings = AppServices.Settings.Current;
            var track = CurrentTrack;
            if (track == null || _isChangingSource || _isCrossfading) return;

            double pos = PositionSeconds;
            double dur = 0;
            try
            {
                dur = _mediaPlayer?.PlaybackSession?.NaturalDuration.TotalSeconds ?? 0;
            }
            catch (Exception ex)
            {
                Log($"Reading NaturalDuration in OnCrossfadeCheckTimerTick failed: {ex.Message}");
            }

            if (dur <= 0) return;

            int nextIndex = GetNextTrackIndex();
            MediaItem? nextTrack = null;
            lock (_queueLock)
            {
                if (nextIndex >= 0 && nextIndex < _queue.Count)
                {
                    nextTrack = _queue[nextIndex];
                }
            }

            if (nextTrack != null && !track.IsVideo && !nextTrack.IsVideo)
            {
                if (_preloadedTrackId != nextTrack.Id && pos >= dur * 0.8)
                {
                    _preloadedTrackId = nextTrack.Id;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var src = await CreatePlaybackSourceAsync(nextTrack);
                            if (nextTrack.Id == _preloadedTrackId)
                            {
                                CleanupPlaybackSource(ref _preloadedNextSource);
                                _preloadedNextSource = src;
                                Log($"Pre-loaded next track '{nextTrack.Title}' for gapless playback.");
                            }
                            else
                            {
                                CleanupPlaybackSource(src);
                            }
                        }
                        catch (Exception ex)
                        {
                            Log($"Preload failed: {ex.Message}");
                        }
                    });
                }
            }

            bool canCrossfade = false;
            lock (_queueLock)
            {
                canCrossfade = nextIndex >= 0 && nextIndex < _queue.Count;
            }

            if (settings.CrossfadeEnabled &&
                settings.AutoAdvanceToNextTrack &&
                RepeatMode != PlaybackRepeatMode.One &&
                !track.IsVideo &&
                canCrossfade)
            {
                double effectiveFade = Math.Clamp(settings.CrossfadeDuration, 1.0, dur * 0.45);
                double fadeThreshold = dur - effectiveFade;
                if (pos >= fadeThreshold && fadeThreshold > 0)
                {
                    _ = InitiateCrossfadeAsync(nextIndex);
                }
            }
        }
        catch (Exception ex)
        {
            Log($"OnCrossfadeCheckTimerTick error: {ex.Message}");
        }
    }



    public void StartSleepTimer(int minutes, bool stopAtEnd)

    {

        var settings = AppServices.Settings.Current;

        settings.SleepTimerMinutes = minutes;

        settings.SleepAtEndOfTrack = stopAtEnd;

        AppServices.Settings.Save();



        if (_sleepCheckTimer == null)

        {

            _sleepCheckTimer = App.MainDispatcher?.CreateTimer();

            if (_sleepCheckTimer != null)

            {

                _sleepCheckTimer.Interval = TimeSpan.FromSeconds(1);

                _sleepCheckTimer.Tick += OnSleepCheckTimerTick;

            }

        }



        if (minutes > 0)

        {

            _sleepExpireTime = DateTime.Now.AddMinutes(minutes);

            _sleepCheckTimer?.Start();

            Log($"Sleep Timer started: stops in {minutes} minutes.");

        }

        else if (stopAtEnd)

        {

            _sleepExpireTime = null;

            _sleepCheckTimer?.Start();

            Log("Sleep Timer started: stops at end of current track.");

        }

        else

        {

            _sleepExpireTime = null;

            _sleepCheckTimer?.Stop();

            Log("Sleep Timer stopped.");

        }

    }



    private void OnSleepCheckTimerTick(object sender, object e)
    {
        try
        {
            var settings = AppServices.Settings.Current;
            if (settings.SleepTimerMinutes <= 0 && !settings.SleepAtEndOfTrack)
            {
                _sleepCheckTimer?.Stop();
                return;
            }

            if (_sleepExpireTime.HasValue && DateTime.Now >= _sleepExpireTime.Value)
            {
                Log("Sleep Timer expired. Stopping playback.");
                _sleepExpireTime = null;
                StartSleepTimer(0, false);
                try { AccessibilityHelper.NotifySoundCue("Sleep timer stopping playback", SoundCueKind.SleepTimer); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                _ = FadeOutAndStopAsync();
            }
        }
        catch (Exception ex)
        {
            Log($"OnSleepCheckTimerTick error: {ex.Message}");
        }
    }



    private async Task FadeOutAndStopAsync()
    {
        try
        {
            try
            {
                double startVol = GetEffectiveMediaPlayerVolume();
                int steps = 20;
                int intervalMs = 100;
                for (int i = 0; i <= steps; i++)
                {
                    double factor = 1.0 - ((double)i / steps);
                    _mediaPlayer.Volume = IsMuted ? 0.0 : Math.Clamp(startVol * factor, 0.0, 1.0);
                    await Task.Delay(intervalMs);
                }
            }
            catch (Exception ex)
            {
                Log($"FadeOut volume ramp error: {ex.Message}");
            }

            Stop();

            try
            {
                _mediaPlayer.Volume = GetEffectiveMediaPlayerVolume();
            }
            catch (Exception ex)
            {
                Log($"Restoring volume after FadeOut error: {ex.Message}");
            }
        }
        catch (Exception ex)
        {
            Log($"FadeOutAndStopAsync error: {ex.Message}");
        }
    }



    public readonly object VideoThumbnailCacheLock = new();

    private readonly List<(TimeSpan Time, Microsoft.UI.Xaml.Media.ImageSource Image)> _videoThumbnailCache = new();

    private System.Threading.CancellationTokenSource? _prefetchCts;

    public bool HasActiveComposition => false;



    public IReadOnlyList<(TimeSpan Time, Microsoft.UI.Xaml.Media.ImageSource Image)> VideoThumbnailCache
    {
        get
        {
            lock (VideoThumbnailCacheLock)
            {
                return _videoThumbnailCache.ToList();
            }
        }
    }

    public void TrimThumbnailCache(int targetCount = 0)
    {
        lock (VideoThumbnailCacheLock)
        {
            // If playing a video track, always preserve at least the baseline 0:00 Shell thumbnail (~57 KB)
            // so the seekbar preview thumbnail is never wiped out by background memory trims
            int minPreserve = (CurrentTrack?.IsVideo == true) ? 1 : 0;
            int effectiveTarget = Math.Max(minPreserve, targetCount);

            while (_videoThumbnailCache.Count > effectiveTarget)
            {
                int removeIdx = _videoThumbnailCache.FindIndex(x => x.Time > TimeSpan.Zero);
                if (removeIdx >= 0)
                {
                    _videoThumbnailCache.RemoveAt(removeIdx);
                }
                else
                {
                    _videoThumbnailCache.RemoveAt(0);
                }
            }
        }
    }

    public void AddCachedThumbnail(TimeSpan time, Microsoft.UI.Xaml.Media.ImageSource image)
    {
        lock (VideoThumbnailCacheLock)
        {
            _videoThumbnailCache.RemoveAll(x => Math.Abs((x.Time - time).TotalSeconds) < 0.5);
            _videoThumbnailCache.Add((time, image));
            while (_videoThumbnailCache.Count > 30)
            {
                _videoThumbnailCache.RemoveAt(0);
            }
        }
    }



    public void CleanupActiveComposition()
    {
        try
        {
            Helpers.MediaFoundationThumbnailExtractor.CleanupActiveReader();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public void CancelThumbnailPrefetch()
    {
        try
        {
            _prefetchCts?.Cancel();
            _prefetchCts?.Dispose();
            _prefetchCts = null;
        }
        catch (Exception ex)
        {
            Log($"CancelThumbnailPrefetch error: {ex.Message}");
        }
        CleanupActiveComposition();
    }

    public void ClearThumbnailCache()
    {
        lock (VideoThumbnailCacheLock)
        {
            _videoThumbnailCache.Clear();
        }
    }

    public void PrefetchVideoThumbnails(MediaItem track)
    {
        CancelThumbnailPrefetch();

        if (AppServices.Settings?.Current?.PreciseSeekThumbnails != true)
        {
            ClearThumbnailCache();
            return;
        }

        _prefetchCts = new System.Threading.CancellationTokenSource();
        var token = _prefetchCts.Token;

        lock (VideoThumbnailCacheLock)
        {
            _videoThumbnailCache.Clear();
        }

        if (track == null ||
            !track.IsVideo ||
            string.IsNullOrEmpty(track.SourcePath) ||
            track.IsLumexStream ||
            (Uri.TryCreate(track.SourcePath, UriKind.Absolute, out var sourceUri) &&
             (sourceUri.Scheme == Uri.UriSchemeHttp || sourceUri.Scheme == Uri.UriSchemeHttps)))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                if (token.IsCancellationRequested) return;

                // Rapidly extract shell thumbnail for 0:00 without allocating MediaComposition transcode pipeline
                var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(track.SourcePath);
                if (token.IsCancellationRequested) return;

                var thumb = await file.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.VideosView, 160);
                if (thumb != null && !token.IsCancellationRequested)
                {
                    var dispatcher = App.MainDispatcher;
                    dispatcher?.SafeEnqueueAsync(async () =>
                    {
                        try
                        {
                            using (thumb)
                            {
                                var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage() { DecodePixelWidth = 160 };
                                await bitmap.SetSourceAsync(thumb);
                                AddCachedThumbnail(TimeSpan.Zero, bitmap);
                            }
                        }
                        catch (Exception ex)
                        {
                            Log($"Setting initial thumbnail source failed: {ex.Message}");
                        }
                    });
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Log($"PrefetchVideoThumbnails error: {ex.Message}");
            }
        });
    }

    public Task<Windows.Storage.Streams.IRandomAccessStreamWithContentType?> GetExactThumbnailAsync(double seconds)
    {
        // MediaComposition transcode pipeline removed to prevent 1.5GB memory spikes on 4K video.
        // Fast, bounded thumbnail extraction is handled via GetExactThumbnailImageAsync (Hardware Media Foundation).
        return Task.FromResult<Windows.Storage.Streams.IRandomAccessStreamWithContentType?>(null);
    }


    public async Task<Microsoft.UI.Xaml.Media.ImageSource?> GetExactThumbnailImageAsync(double seconds)
    {
        var track = CurrentTrack;
        if (track == null || !track.IsVideo || string.IsNullOrEmpty(track.SourcePath))
            return null;

        if (AppServices.Settings?.Current?.PreciseSeekThumbnails != true)
            return null;

        double duration = track.Duration.TotalSeconds;
        if (duration > 0)
        {
            seconds = Math.Clamp(seconds, 0.0, duration);
        }

        // 1. Check in-memory thumbnail cache (within 2 seconds tolerance)
        var cached = GetCachedThumbnail(seconds, 2.0);
        if (cached != null) return cached;

        // 2. High-speed Hardware Media Foundation Extraction (57.6 KB)
        try
        {
            if (File.Exists(track.SourcePath))
            {
                var extracted = await Task.Run(() =>
                {
                    return Helpers.MediaFoundationThumbnailExtractor.ExtractThumbnailAspectFitBgra(track.SourcePath, seconds, 160, 90);
                });

                if (extracted is { Pixels: var pixelBytes, Width: int w, Height: int h } &&
                    pixelBytes.Length == w * h * 4)
                {
                    var writeableBmp = new Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap(w, h);
                    using (var pixelStream = writeableBmp.PixelBuffer.AsStream())
                    {
                        await pixelStream.WriteAsync(pixelBytes, 0, pixelBytes.Length);
                    }
                    writeableBmp.Invalidate();
                    AddCachedThumbnail(TimeSpan.FromSeconds(seconds), writeableBmp);
                    return writeableBmp;
                }
            }
        }
        catch (Exception ex)
        {
            Log($"MediaFoundation fast thumbnail extraction fallback: {ex.Message}");
        }

        // 3. Fallback: Return nearest cached thumbnail (e.g. 0:00 shell thumbnail) without spinning up a 1.5GB MediaComposition pipeline
        var fallbackCached = GetCachedThumbnail(seconds, 120.0);
        if (fallbackCached != null) return fallbackCached;

        return null;
    }

    public Microsoft.UI.Xaml.Media.ImageSource? GetCachedThumbnail(double seconds, double maxToleranceSeconds = 120.0)

    {

        lock (VideoThumbnailCacheLock)

        {

            if (_videoThumbnailCache.Count == 0) return null;



            var target = TimeSpan.FromSeconds(seconds);

            (TimeSpan Time, Microsoft.UI.Xaml.Media.ImageSource Image)? bestMatch = null;

            double minDiff = double.MaxValue;



            for (int i = 0; i < _videoThumbnailCache.Count; i++)

            {

                var item = _videoThumbnailCache[i];

                double diff = Math.Abs((item.Time - target).TotalSeconds);

                if (diff < minDiff)

                {

                    minDiff = diff;

                    bestMatch = item;

                }

            }



            // Only return a thumbnail if it is closely representative of the requested scene

            if (bestMatch.HasValue && minDiff <= maxToleranceSeconds)

            {

                return bestMatch.Value.Image;

            }



            return null;

        }

    }



    private void CleanupPlaybackSource(IMediaPlaybackSource? source)
    {
        if (source == null) return;
        var src = source;
        CleanupPlaybackSource(ref src);
    }

}





