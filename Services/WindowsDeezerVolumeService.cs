using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Threading;

namespace DeezerMiniPlayer.Services;

[SupportedOSPlatform("windows10.0.19041.0")]
public sealed class WindowsDeezerVolumeService : IAudioVolumeService, IAudioSessionEventsHandler, IMMNotificationClient
{
    private readonly object _syncLock = new();
    private readonly List<AudioSessionControl> _deezerSessions = new();

    private MMDeviceEnumerator? _deviceEnumerator;
    private MMDevice? _defaultDevice;
    private AudioSessionControl? _primarySession;
    private Timer? _discoveryTimer;

    private float _volume = 1.0f;
    private bool _isMuted;
    private bool _isAvailable;
    private bool _disposed;

    public event Action<float, bool, bool>? VolumeChanged;

    public float Volume => _volume;
    public bool IsMuted => _isMuted;
    public bool IsAvailable => _isAvailable;

    public WindowsDeezerVolumeService()
    {
        try
        {
            _deviceEnumerator = new MMDeviceEnumerator();
            _deviceEnumerator.RegisterEndpointNotificationCallback(this);
            _discoveryTimer = new Timer(_ => RefreshSession(), null, Timeout.Infinite, Timeout.Infinite);
            RefreshSession();
        }
        catch
        {
            NotifyChanged(1.0f, false, false);
        }
    }

    public void RefreshSession()
    {
        if (_disposed)
            return;

        float vol = _volume;
        bool muted = _isMuted;
        bool available = false;

        lock (_syncLock)
        {
            if (_disposed || _deviceEnumerator is null)
                return;

            ReleaseSessionsLocked();

            try
            {
                _defaultDevice?.Dispose();
                _defaultDevice = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var sessionManager = _defaultDevice.AudioSessionManager;
                var sessions = sessionManager.Sessions;

                AudioSessionControl? bestActive = null;

                for (int i = 0; i < sessions.Count; i++)
                {
                    var session = sessions[i];
                    if (IsDeezerSession(session))
                    {
                        _deezerSessions.Add(session);
                        if (bestActive is null || session.State == AudioSessionState.AudioSessionStateActive)
                        {
                            bestActive = session;
                        }
                    }
                    else
                    {
                        session.Dispose();
                    }
                }

                if (bestActive is not null)
                {
                    _primarySession = bestActive;
                    _primarySession.RegisterEventClient(this);
                    vol = Math.Clamp(_primarySession.SimpleAudioVolume.Volume, 0f, 1f);
                    muted = _primarySession.SimpleAudioVolume.Mute;
                    available = true;
                }
            }
            catch
            {
                ReleaseSessionsLocked();
                available = false;
            }

            // Poll gently ONLY when Deezer's audio session isn't present yet
            if (_discoveryTimer is not null)
            {
                if (available)
                    _discoveryTimer.Change(Timeout.Infinite, Timeout.Infinite);
                else
                    _discoveryTimer.Change(2500, 2500);
            }
        }

        NotifyChanged(vol, muted, available);
    }

    public void SetVolume(float volume)
    {
        var clamped = Math.Clamp(volume, 0f, 1f);
        bool shouldRefresh = false;

        lock (_syncLock)
        {
            if (_disposed)
                return;

            if (_deezerSessions.Count == 0)
            {
                shouldRefresh = true;
            }
            else
            {
                bool anySucceeded = false;
                foreach (var session in _deezerSessions)
                {
                    try
                    {
                        session.SimpleAudioVolume.Volume = clamped;
                        if (clamped > 0f && session.SimpleAudioVolume.Mute)
                        {
                            session.SimpleAudioVolume.Mute = false;
                        }
                        anySucceeded = true;
                    }
                    catch
                    {
                        // Session may have died
                    }
                }

                if (!anySucceeded)
                {
                    shouldRefresh = true;
                }
                else
                {
                    _volume = clamped;
                    if (clamped > 0f)
                        _isMuted = false;
                }
            }
        }

        if (shouldRefresh)
        {
            RefreshSession();
            return;
        }

        VolumeChanged?.Invoke(_volume, _isMuted, _isAvailable);
    }

    public void SetMuted(bool muted)
    {
        bool shouldRefresh = false;

        lock (_syncLock)
        {
            if (_disposed)
                return;

            if (_deezerSessions.Count == 0)
            {
                shouldRefresh = true;
            }
            else
            {
                bool anySucceeded = false;
                foreach (var session in _deezerSessions)
                {
                    try
                    {
                        session.SimpleAudioVolume.Mute = muted;
                        anySucceeded = true;
                    }
                    catch
                    {
                        // Session may have died
                    }
                }

                if (!anySucceeded)
                    shouldRefresh = true;
                else
                    _isMuted = muted;
            }
        }

        if (shouldRefresh)
        {
            RefreshSession();
            return;
        }

        VolumeChanged?.Invoke(_volume, _isMuted, _isAvailable);
    }

    public void ToggleMute()
    {
        SetMuted(!_isMuted);
    }

    private static bool IsDeezerSession(AudioSessionControl session)
    {
        try
        {
            var pid = (int)session.GetProcessID;
            if (pid > 0)
            {
                try
                {
                    using var process = Process.GetProcessById(pid);
                    if (process.ProcessName.Contains("deezer", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch
                {
                    // Process exited or access denied
                }
            }

            var displayName = session.DisplayName;
            if (!string.IsNullOrEmpty(displayName) &&
                displayName.Contains("deezer", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var identifier = session.GetSessionIdentifier;
            if (!string.IsNullOrEmpty(identifier) &&
                identifier.Contains("deezer", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        catch
        {
            // Ignore malformed session
        }

        return false;
    }

    private void NotifyChanged(float volume, bool isMuted, bool isAvailable)
    {
        _volume = volume;
        _isMuted = isMuted;
        _isAvailable = isAvailable;
        VolumeChanged?.Invoke(volume, isMuted, isAvailable);
    }

    private void ReleaseSessionsLocked()
    {
        if (_primarySession is not null)
        {
            try
            {
                _primarySession.UnRegisterEventClient(this);
            }
            catch
            {
                // Ignore
            }
            _primarySession = null;
        }

        foreach (var session in _deezerSessions)
        {
            try
            {
                session.Dispose();
            }
            catch
            {
                // Ignore
            }
        }
        _deezerSessions.Clear();
    }

    // IAudioSessionEventsHandler
    public void OnVolumeChanged(float volume, bool isMuted)
    {
        NotifyChanged(Math.Clamp(volume, 0f, 1f), isMuted, true);
    }

    public void OnDisplayNameChanged(string displayName) { }
    public void OnIconPathChanged(string iconPath) { }
    public void OnChannelVolumeChanged(uint channelCount, IntPtr newVolumes, uint channelIndex) { }
    public void OnGroupingParamChanged(ref Guid groupingId) { }

    public void OnStateChanged(AudioSessionState state)
    {
        if (state == AudioSessionState.AudioSessionStateExpired)
        {
            RefreshSession();
        }
    }

    public void OnSessionDisconnected(AudioSessionDisconnectReason disconnectReason)
    {
        RefreshSession();
    }

    // IMMNotificationClient
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        if (flow == DataFlow.Render && role == Role.Multimedia)
        {
            RefreshSession();
        }
    }

    public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
    public void OnDeviceAdded(string pwstrDeviceId) { }
    public void OnDeviceRemoved(string deviceId) { }
    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        lock (_syncLock)
        {
            _discoveryTimer?.Dispose();
            _discoveryTimer = null;

            ReleaseSessionsLocked();

            _defaultDevice?.Dispose();
            _defaultDevice = null;

            if (_deviceEnumerator is not null)
            {
                try
                {
                    _deviceEnumerator.UnregisterEndpointNotificationCallback(this);
                }
                catch
                {
                    // Ignore
                }
                _deviceEnumerator.Dispose();
                _deviceEnumerator = null;
            }
        }
    }
}
