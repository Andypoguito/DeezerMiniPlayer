using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DeezerMiniPlayer.Services;

[SupportedOSPlatform("windows10.0.19041.0")]
public sealed class WindowsDeezerVolumeService : IAudioVolumeService, IAudioSessionEventsHandler, IMMNotificationClient
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = false)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, int dwFlags, char[] lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = false)]
    private static extern bool CloseHandle(IntPtr hObject);

    private static readonly char[] PathBuffer = new char[512];

    private readonly object _syncLock = new();
    private readonly List<AudioSessionControl> _deezerSessions = new();

    private MMDeviceEnumerator? _deviceEnumerator;
    private MMDevice? _defaultDevice;
    private AudioSessionControl? _primarySession;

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
                    if (IsDeezerSessionZeroAllocLocked(session))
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

    public void ToggleMute() => SetMuted(!_isMuted);

    /// <summary>
    /// Checks process image path via lightweight Win32 QueryFullProcessImageNameW instead of
    /// Process.GetProcessById (which allocates ~500 KB of NtQuerySystemInformation snapshots per call!).
    /// Must be called inside _syncLock (reuses static PathBuffer).
    /// </summary>
    private static bool IsDeezerSessionZeroAllocLocked(AudioSessionControl session)
    {
        try
        {
            var pid = (int)session.GetProcessID;
            if (pid > 0)
            {
                IntPtr hProc = OpenProcess(ProcessQueryLimitedInformation, false, pid);
                if (hProc != IntPtr.Zero)
                {
                    try
                    {
                        int len = PathBuffer.Length;
                        if (QueryFullProcessImageNameW(hProc, 0, PathBuffer, ref len) && len > 0)
                        {
                            var span = new ReadOnlySpan<char>(PathBuffer, 0, len);
                            if (span.Contains("deezer".AsSpan(), StringComparison.OrdinalIgnoreCase))
                                return true;
                        }
                    }
                    finally
                    {
                        CloseHandle(hProc);
                    }
                }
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
            try { _primarySession.UnRegisterEventClient(this); } catch { }
            _primarySession = null;
        }

        foreach (var session in _deezerSessions)
        {
            try { session.Dispose(); } catch { }
        }
        _deezerSessions.Clear();

        if (_defaultDevice is not null)
        {
            try { _defaultDevice.AudioSessionManager?.Dispose(); } catch { }
            try { _defaultDevice.Dispose(); } catch { }
            _defaultDevice = null;
        }
    }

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

    public void OnSessionDisconnected(AudioSessionDisconnectReason disconnectReason) => RefreshSession();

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
            ReleaseSessionsLocked();

            if (_deviceEnumerator is not null)
            {
                try { _deviceEnumerator.UnregisterEndpointNotificationCallback(this); } catch { }
                _deviceEnumerator.Dispose();
                _deviceEnumerator = null;
            }
        }
    }
}
