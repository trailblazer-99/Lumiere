using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using Windows.Devices.Enumeration;
using Windows.Media.Audio;
using Windows.Media.Core;
using Windows.Media.Render;
using Windows.Storage;

namespace LumiereMediaPlayer.Services.Audio;

/// <summary>
/// Manages a real-time Windows <see cref="AudioGraph"/> DSP master bus applying 10-band EQ,
/// Voice Clarity spectral shaping, Night Mode loudness limiting, and spatial Reverb.
/// </summary>
public sealed class AudioGraphDspEngine : IDisposable
{
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private AudioGraph? _graph;
    private AudioDeviceOutputNode? _outputNode;
    private AudioSubmixNode? _masterSubmix;
    private MediaSourceAudioInputNode? _activeInputNode;
    private MediaSource? _activeMediaSource;
    private MediaSourceAudioInputNode? _outgoingCrossfadeNode;
    private MediaSource? _outgoingCrossfadeMediaSource;

    private string? _loadedSourceKey;
    private string? _activeDeviceId;
    private AudioDspProfile _currentProfile = AudioDspProfile.FlatBypass;
    private double _volumeScalar = 1.0;
    private bool _isMuted;
    private bool _isPlaying;
    private bool _disposed;

    public bool HasActiveSource
    {
        get
        {
            return _activeInputNode != null && _graph != null;
        }
    }

    public bool IsPlaying => _isPlaying && HasActiveSource;

    public async Task<bool> ActivateSourceAsync(
        string? sourcePathOrUri,
        string? trackFalId,
        DeviceInformation? outputDevice,
        AudioDspProfile profile,
        double volumePercent,
        bool isMuted,
        TimeSpan position,
        double playbackRate,
        bool shouldPlay,
        CancellationToken cancellationToken = default)
    {
        if (_disposed || string.IsNullOrWhiteSpace(sourcePathOrUri))
        {
            return false;
        }

        await _syncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_disposed || cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            _volumeScalar = Math.Clamp(volumePercent / 100.0, 0.0, 1.0);
            _isMuted = isMuted;
            _currentProfile = profile;

            string? targetDeviceId = outputDevice?.Id;
            bool deviceChanged = !string.Equals(_activeDeviceId, targetDeviceId, StringComparison.OrdinalIgnoreCase);

            if (_graph == null || _outputNode == null || _masterSubmix == null || deviceChanged)
            {
                bool rebuilt = await RebuildGraphInternalAsync(outputDevice, cancellationToken).ConfigureAwait(false);
                if (!rebuilt || _graph == null || _masterSubmix == null)
                {
                    return false;
                }
            }
            else
            {
                RebuildSubmixEffectsInternal(profile);
            }

            ApplyOutputGainInternal();

            string sourceKey = $"{sourcePathOrUri}|{trackFalId ?? ""}";
            if (_activeInputNode == null || !string.Equals(_loadedSourceKey, sourceKey, StringComparison.Ordinal))
            {
                ReleaseActiveInputInternal();

                var mediaSource = await CreateMediaSourceAsync(sourcePathOrUri, trackFalId, cancellationToken).ConfigureAwait(false);
                if (mediaSource == null || cancellationToken.IsCancellationRequested || _graph == null || _masterSubmix == null)
                {
                    CleanupMediaSource(mediaSource);
                    return false;
                }

                var nodeResult = await _graph.CreateMediaSourceAudioInputNodeAsync(mediaSource).AsTask(cancellationToken).ConfigureAwait(false);
                if (nodeResult.Status != MediaSourceAudioInputNodeCreationStatus.Success || nodeResult.Node == null)
                {
                    CleanupMediaSource(mediaSource);
                    return false;
                }

                _activeMediaSource = mediaSource;
                _activeInputNode = nodeResult.Node;
                _loadedSourceKey = sourceKey;
                _activeInputNode.AddOutgoingConnection(_masterSubmix);

                if (position > TimeSpan.Zero)
                {
                    try { _activeInputNode.Seek(position); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }

                ApplyPlaybackRateInternal(_activeInputNode, playbackRate);
            }
            else
            {
                if (_activeInputNode != null)
                {
                    ApplyPlaybackRateInternal(_activeInputNode, playbackRate);
                    if (Math.Abs((_activeInputNode.Position - position).TotalMilliseconds) > 90)
                    {
                        try { _activeInputNode.Seek(position); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    }
                }
            }

            if (shouldPlay)
            {
                _activeInputNode?.Start();
                _graph?.Start();
                _isPlaying = true;
            }
            else
            {
                _activeInputNode?.Stop();
                _isPlaying = false;
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AudioGraphDspEngine] ActivateSourceAsync error: {ex.Message}");
            ReleaseActiveInputInternal();
            return false;
        }
        finally
        {
            _syncLock.Release();
        }
    }

    public async Task ApplyProfileAsync(AudioDspProfile profile, CancellationToken cancellationToken = default)
    {
        if (_disposed) return;

        await _syncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _currentProfile = profile;
            if (_graph == null || _outputNode == null) return;

            RebuildSubmixEffectsInternal(profile);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AudioGraphDspEngine] ApplyProfileAsync error: {ex.Message}");
        }
        finally
        {
            _syncLock.Release();
        }
    }

    public async Task SwitchDeviceAsync(DeviceInformation? device, TimeSpan position, double playbackRate, bool shouldPlay)
    {
        if (_disposed || string.IsNullOrWhiteSpace(_loadedSourceKey))
        {
            _activeDeviceId = device?.Id;
            return;
        }

        var parts = _loadedSourceKey.Split('|', 2);
        string path = parts[0];
        string? falId = parts.Length > 1 && !string.IsNullOrEmpty(parts[1]) ? parts[1] : null;
        await ActivateSourceAsync(path, falId, device, _currentProfile, _volumeScalar * 100.0, _isMuted, position, playbackRate, shouldPlay).ConfigureAwait(false);
    }

    public async Task<bool> BeginCrossfadeToAsync(
        string? nextSourcePathOrUri,
        string? nextFalId,
        double playbackRate,
        CancellationToken cancellationToken = default)
    {
        if (_disposed || string.IsNullOrWhiteSpace(nextSourcePathOrUri)) return false;

        await _syncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_disposed || _graph == null || _masterSubmix == null) return false;

            ReleaseOutgoingCrossfadeInternal();

            if (_activeInputNode != null)
            {
                _outgoingCrossfadeNode = _activeInputNode;
                _outgoingCrossfadeMediaSource = _activeMediaSource;
                _activeInputNode = null;
                _activeMediaSource = null;
                _loadedSourceKey = null;
            }

            var nextMediaSource = await CreateMediaSourceAsync(nextSourcePathOrUri, nextFalId, cancellationToken).ConfigureAwait(false);
            if (nextMediaSource == null) return false;

            var nodeResult = await _graph.CreateMediaSourceAudioInputNodeAsync(nextMediaSource).AsTask(cancellationToken).ConfigureAwait(false);
            if (nodeResult.Status != MediaSourceAudioInputNodeCreationStatus.Success || nodeResult.Node == null)
            {
                CleanupMediaSource(nextMediaSource);
                return false;
            }

            _activeMediaSource = nextMediaSource;
            _activeInputNode = nodeResult.Node;
            _loadedSourceKey = $"{nextSourcePathOrUri}|{nextFalId ?? ""}";
            _activeInputNode.OutgoingGain = 0.0;
            _activeInputNode.AddOutgoingConnection(_masterSubmix);
            ApplyPlaybackRateInternal(_activeInputNode, playbackRate);
            _activeInputNode.Start();
            _graph.Start();
            _isPlaying = true;
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AudioGraphDspEngine] BeginCrossfadeToAsync error: {ex.Message}");
            return false;
        }
        finally
        {
            _syncLock.Release();
        }
    }

    public void UpdateCrossfadeGains(double outgoingGain, double incomingGain)
    {
        try
        {
            if (_outgoingCrossfadeNode != null)
                _outgoingCrossfadeNode.OutgoingGain = Math.Clamp(outgoingGain, 0.0, 1.0);
            if (_activeInputNode != null)
                _activeInputNode.OutgoingGain = Math.Clamp(incomingGain, 0.0, 1.0);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public void CompleteCrossfade()
    {
        try
        {
            ReleaseOutgoingCrossfadeInternal();
            if (_activeInputNode != null)
                _activeInputNode.OutgoingGain = 1.0;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public void SetVolumeAndMute(double volumePercent, bool isMuted)
    {
        _volumeScalar = Math.Clamp(volumePercent / 100.0, 0.0, 1.0);
        _isMuted = isMuted;
        ApplyOutputGainInternal();
    }

    public void Play()
    {
        try
        {
            if (_activeInputNode == null || _graph == null) return;
            _outgoingCrossfadeNode?.Start();
            _activeInputNode.Start();
            _graph.Start();
            _isPlaying = true;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public void Pause()
    {
        try
        {
            _isPlaying = false;
            _outgoingCrossfadeNode?.Stop();
            _activeInputNode?.Stop();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    public void Seek(TimeSpan position)
    {
        try
        {
            if (_activeInputNode == null) return;
            _activeInputNode.Seek(position < TimeSpan.Zero ? TimeSpan.Zero : position);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public void SetPlaybackRate(double rate)
    {
        ApplyPlaybackRateInternal(_activeInputNode, rate);
    }

    public void SyncDriftIfNeeded(TimeSpan masterPosition, bool masterIsPlaying)
    {
        try
        {
            if (_activeInputNode == null || _graph == null) return;

            if (masterIsPlaying && !_isPlaying)
            {
                Play();
            }
            else if (!masterIsPlaying && _isPlaying)
            {
                Pause();
                return;
            }

            if (masterIsPlaying)
            {
                double driftMs = Math.Abs((_activeInputNode.Position - masterPosition).TotalMilliseconds);
                if (driftMs > 90.0)
                {
                    _activeInputNode.Seek(masterPosition < TimeSpan.Zero ? TimeSpan.Zero : masterPosition);
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public void ReleaseSource(bool releaseGraph = false)
    {
        if (!_syncLock.Wait(250))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _syncLock.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        if (releaseGraph) ReleaseGraphInternal();
                        else
                        {
                            ReleaseOutgoingCrossfadeInternal();
                            ReleaseActiveInputInternal();
                        }
                    }
                    finally
                    {
                        _syncLock.Release();
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            });
            return;
        }

        try
        {
            if (releaseGraph)
            {
                ReleaseGraphInternal();
            }
            else
            {
                ReleaseOutgoingCrossfadeInternal();
                ReleaseActiveInputInternal();
            }
        }
        finally
        {
            _syncLock.Release();
        }
    }

    private async Task<bool> RebuildGraphInternalAsync(DeviceInformation? device, CancellationToken ct)
    {
        ReleaseGraphInternal();

        var settings = new AudioGraphSettings(AudioRenderCategory.Media)
        {
            MaxPlaybackSpeedFactor = 4.0
        };
        if (device != null)
        {
            settings.PrimaryRenderDevice = device;
        }

        var result = await AudioGraph.CreateAsync(settings).AsTask(ct).ConfigureAwait(false);
        if (result.Status != AudioGraphCreationStatus.Success || result.Graph == null)
        {
            return false;
        }

        // XAudio2 EQ and Reverb require sample rate <= 48000 Hz. If hardware runs higher (e.g. 96kHz),
        // fall back to a 48kHz graph so WASAPI shared-mode resamples cleanly instead of failing effect init.
        if (result.Graph.EncodingProperties.SampleRate > 48000)
        {
            try
            {
                result.Graph.Dispose();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }

            settings.EncodingProperties = Windows.Media.MediaProperties.AudioEncodingProperties.CreatePcm(48000, 2, 16);
            result = await AudioGraph.CreateAsync(settings).AsTask(ct).ConfigureAwait(false);
            if (result.Status != AudioGraphCreationStatus.Success || result.Graph == null)
            {
                return false;
            }
        }

        var graph = result.Graph;
        var outResult = await graph.CreateDeviceOutputNodeAsync().AsTask(ct).ConfigureAwait(false);
        if (outResult.Status != AudioDeviceNodeCreationStatus.Success || outResult.DeviceOutputNode == null)
        {
            graph.Dispose();
            return false;
        }

        _graph = graph;
        _outputNode = outResult.DeviceOutputNode;
        _activeDeviceId = device?.Id;

        AttachFreshSubmixInternal(_currentProfile);
        ApplyOutputGainInternal();
        return true;
    }

    private void AttachFreshSubmixInternal(AudioDspProfile profile)
    {
        if (_graph == null || _outputNode == null) return;

        var submix = _graph.CreateSubmixNode();
        uint sampleRate = _graph.EncodingProperties?.SampleRate ?? 48000u;

        // XAPOFX EQ requires framerate in [22000, 48000] Hz
        if (sampleRate >= 22000 && sampleRate <= 48000)
        {
            AddTenBandEqualizerEffects(_graph, submix, profile.BandGainsDb);

            if (profile.VoiceClarityEnabled)
            {
                AddVoiceClarityEffect(_graph, submix);
            }
        }

        if (profile.NightModeEnabled)
        {
            var (loudness, release) = AudioDspManager.GetNightModeLimiterParameters(true);
            var limiter = new LimiterEffectDefinition(_graph)
            {
                Loudness = loudness,
                Release = release
            };
            submix.EffectDefinitions.Add(limiter);
        }
        else if (profile.VoiceClarityEnabled || profile.BandGainsDb.Any(g => g > 0.5f))
        {
            var (headroomLoudness, headroomRelease) = AudioDspManager.GetNightModeLimiterParameters(false);
            submix.EffectDefinitions.Add(new LimiterEffectDefinition(_graph)
            {
                Loudness = headroomLoudness,
                Release = headroomRelease
            });
        }

        if (sampleRate >= 20000 && sampleRate <= 48000 &&
            !string.Equals(profile.ReverbPreset, "None", StringComparison.OrdinalIgnoreCase))
        {
            AddReverbEffect(_graph, submix, profile.ReverbPreset);
        }

        submix.AddOutgoingConnection(_outputNode);

        if (_activeInputNode != null)
        {
            if (_masterSubmix != null)
            {
                try { _activeInputNode.RemoveOutgoingConnection(_masterSubmix); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            }
            _activeInputNode.AddOutgoingConnection(submix);
        }

        if (_outgoingCrossfadeNode != null)
        {
            if (_masterSubmix != null)
            {
                try { _outgoingCrossfadeNode.RemoveOutgoingConnection(_masterSubmix); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            }
            _outgoingCrossfadeNode.AddOutgoingConnection(submix);
        }

        if (_masterSubmix != null)
        {
            try { _masterSubmix.RemoveOutgoingConnection(_outputNode); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            try { _masterSubmix.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }

        _masterSubmix = submix;
        _masterSubmix.Start();
    }

    private void RebuildSubmixEffectsInternal(AudioDspProfile profile)
    {
        if (_graph == null || _outputNode == null) return;

        bool wasGraphRunning = _isPlaying;
        if (wasGraphRunning)
        {
            try { _graph.Stop(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }

        AttachFreshSubmixInternal(profile);

        if (wasGraphRunning)
        {
            try { _graph.Start(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
    }

    private static void AddTenBandEqualizerEffects(AudioGraph graph, AudioSubmixNode submix, float[] bandGainsDb)
    {
        // Chain 3 x 4-band EqualizerEffectDefinitions to cover all 10 graphic bands cleanly.
        for (int stage = 0; stage < 3; stage++)
        {
            bool stageActive = false;
            int baseIdx = stage * 4;
            for (int b = 0; b < 4; b++)
            {
                int idx = baseIdx + b;
                if (idx < bandGainsDb.Length && Math.Abs(bandGainsDb[idx]) > 0.05f)
                {
                    stageActive = true;
                    break;
                }
            }

            if (!stageActive)
            {
                continue;
            }

            var eq = new EqualizerEffectDefinition(graph);
            for (int b = 0; b < 4 && b < eq.Bands.Count; b++)
            {
                int idx = baseIdx + b;
                double freq = idx < AudioDspManager.EqualizerBandFrequencies.Length
                    ? AudioDspManager.EqualizerBandFrequencies[idx]
                    : 16000.0;
                float db = idx < bandGainsDb.Length ? bandGainsDb[idx] : 0f;

                eq.Bands[b].FrequencyCenter = freq;
                eq.Bands[b].Bandwidth = 1.0;
                eq.Bands[b].Gain = AudioDspManager.DbToLinearGain(db);
            }

            submix.EffectDefinitions.Add(eq);
        }
    }

    private static void AddVoiceClarityEffect(AudioGraph graph, AudioSubmixNode submix)
    {
        var voiceEq = new EqualizerEffectDefinition(graph);
        ReadOnlySpan<(double Freq, double Bandwidth, double Db)> voiceBands =
        [
            (100.0, 1.2, -5.0),  // Low-frequency rumble reduction
            (1500.0, 1.1, 3.5),  // Vocal presence
            (3200.0, 1.1, 4.5),  // Speech consonant articulation
            (6500.0, 1.0, 1.8)   // Air / clarity
        ];

        for (int i = 0; i < voiceBands.Length && i < voiceEq.Bands.Count; i++)
        {
            voiceEq.Bands[i].FrequencyCenter = voiceBands[i].Freq;
            voiceEq.Bands[i].Bandwidth = voiceBands[i].Bandwidth;
            voiceEq.Bands[i].Gain = AudioDspManager.DbToLinearGain(voiceBands[i].Db);
        }

        submix.EffectDefinitions.Add(voiceEq);
    }

    private static void AddReverbEffect(AudioGraph graph, AudioSubmixNode submix, string presetName)
    {
        var p = AudioDspManager.GetReverbParameters(presetName);
        if (!p.IsEnabled) return;

        var reverb = new ReverbEffectDefinition(graph)
        {
            WetDryMix = p.WetDryMix,
            RoomSize = p.RoomSize,
            DecayTime = p.DecayTime,
            ReflectionsDelay = p.ReflectionsDelay,
            ReverbDelay = p.ReverbDelay,
            RearDelay = p.RearDelay,
            ReflectionsGain = p.ReflectionsGain,
            ReverbGain = p.ReverbGain,
            Density = p.Density,
            EarlyDiffusion = p.EarlyDiffusion,
            LateDiffusion = p.LateDiffusion,
            LowEQGain = p.LowEQGain,
            LowEQCutoff = p.LowEQCutoff,
            HighEQGain = p.HighEQGain,
            HighEQCutoff = p.HighEQCutoff,
            RoomFilterFreq = p.RoomFilterFreq,
            RoomFilterMain = p.RoomFilterMain,
            RoomFilterHF = p.RoomFilterHF
        };
        submix.EffectDefinitions.Add(reverb);
    }

    private void ApplyOutputGainInternal()
    {
        try
        {
            if (_outputNode != null)
            {
                _outputNode.OutgoingGain = _isMuted ? 0.0 : _volumeScalar;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void ApplyPlaybackRateInternal(MediaSourceAudioInputNode? node, double rate)
    {
        if (node == null) return;
        try
        {
            node.PlaybackSpeedFactor = Math.Clamp(double.IsFinite(rate) ? rate : 1.0, 0.25, 4.0);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static async Task<MediaSource?> CreateMediaSourceAsync(string pathOrUri, string? falId, CancellationToken ct)
    {
        if (Uri.TryCreate(pathOrUri, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return MediaSource.CreateFromUri(uri);
        }

        string? playablePath = await AudioPipelineHelper.GetPlayableFileAsync(pathOrUri).ConfigureAwait(false);
        if (string.IsNullOrEmpty(playablePath)) playablePath = pathOrUri;
        if (ct.IsCancellationRequested) return null;

        StorageFile? file = null;
        try
        {
            if (!string.IsNullOrEmpty(falId) &&
                Windows.Storage.AccessCache.StorageApplicationPermissions.FutureAccessList.ContainsItem(falId))
            {
                file = await Windows.Storage.AccessCache.StorageApplicationPermissions.FutureAccessList.GetFileAsync(falId).AsTask(ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        if (file == null)
        {
            try
            {
                file = await StorageFile.GetFileFromPathAsync(playablePath).AsTask(ct).ConfigureAwait(false);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        return file != null ? MediaSource.CreateFromStorageFile(file) : null;
    }

    private void ReleaseActiveInputInternal()
    {
        _isPlaying = false;
        _loadedSourceKey = null;

        var node = _activeInputNode;
        _activeInputNode = null;
        if (node != null)
        {
            try { node.Stop(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            if (_masterSubmix != null)
            {
                try { node.RemoveOutgoingConnection(_masterSubmix); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            }
            try { node.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }

        var ms = _activeMediaSource;
        _activeMediaSource = null;
        CleanupMediaSource(ms);
    }

    private void ReleaseOutgoingCrossfadeInternal()
    {
        var node = _outgoingCrossfadeNode;
        _outgoingCrossfadeNode = null;
        if (node != null)
        {
            try { node.Stop(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            if (_masterSubmix != null)
            {
                try { node.RemoveOutgoingConnection(_masterSubmix); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            }
            try { node.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }

        var ms = _outgoingCrossfadeMediaSource;
        _outgoingCrossfadeMediaSource = null;
        CleanupMediaSource(ms);
    }

    private static void CleanupMediaSource(MediaSource? ms)
    {
        if (ms == null) return;
        try
        {
            ms.Reset();
            ms.Dispose();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void ReleaseGraphInternal()
    {
        ReleaseOutgoingCrossfadeInternal();
        ReleaseActiveInputInternal();

        var submix = _masterSubmix;
        _masterSubmix = null;
        if (submix != null)
        {
            if (_outputNode != null)
            {
                try { submix.RemoveOutgoingConnection(_outputNode); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            }
            try { submix.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }

        var output = _outputNode;
        _outputNode = null;
        if (output != null)
        {
            try { output.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }

        var graph = _graph;
        _graph = null;
        if (graph != null)
        {
            try { graph.Stop(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            try { graph.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _syncLock.Wait(250);
        try
        {
            ReleaseGraphInternal();
        }
        finally
        {
            try { _syncLock.Release(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _syncLock.Dispose();
        }
    }
}
