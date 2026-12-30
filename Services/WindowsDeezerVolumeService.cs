using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using System;
using System.Collections.Generic;
using System.IO;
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
    private readonly List<AudioSessionControl> _targetSessions = new();

    private MMDeviceEnumerator? _deviceEnumerator;
    private MMDevice? _defaultDevice;
    private AudioSessionControl? _primarySession;
    private string? _activeMediaAppHint;
    private bool _hasPendingUserVolume;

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

    public void SetActiveMediaAppHint(string? sourceAppId)
    {
        string? normalized = NormalizeAppToken(sourceAppId);
        bool changed;
        lock (_syncLock)
        {
            changed = !string.Equals(_activeMediaAppHint, normalized, StringComparison.OrdinalIgnoreCase);
            _activeMediaAppHint = normalized;
        }

        if (changed || !_isAvailable)
        {
            RefreshSession();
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
                _defaultDevice = _deviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var sessionManager = _defaultDevice.AudioSessionManager;
                var sessions = sessionManager.Sessions;

                var deezerMatches = new List<AudioSessionControl>();
                var hintMatches = new List<AudioSessionControl>();
                var activeFallbacks = new List<AudioSessionControl>();

                for (int i = 0; i < sessions.Count; i++)
                {
                    var session = sessions[i];
                    if (MatchesTokenZeroAllocLocked(session, "deezer"))
                    {
                        deezerMatches.Add(session);
                    }
                    else if (!string.IsNullOrEmpty(_activeMediaAppHint) &&
                             MatchesTokenZeroAllocLocked(session, _activeMediaAppHint))
                    {
                        hintMatches.Add(session);
                    }
                    else if (session.State == AudioSessionState.AudioSessionStateActive && !session.IsSystemSoundsSession)
                    {
                        activeFallbacks.Add(session);
                    }
                    else
                    {
                        session.Dispose();
                    }
                }

                // Priority 1: Deezer Desktop native / Electron / Store process
                // Priority 2: Active SMTC media app process (e.g. Deezer PWA / WebView2 / Browser)
                // Priority 3: Currently playing non-system audio stream
                List<AudioSessionControl> chosen;
                if (deezerMatches.Count > 0)
                {
                    chosen = deezerMatches;
                    DisposeList(hintMatches);
                    DisposeList(activeFallbacks);
                }
                else if (hintMatches.Count > 0)
                {
                    chosen = hintMatches;
                    DisposeList(activeFallbacks);
                }
                else
                {
                    chosen = activeFallbacks;
                }

                AudioSessionControl? bestActive = null;
                foreach (var s in chosen)
                {
                    _targetSessions.Add(s);
                    if (bestActive is null || s.State == AudioSessionState.AudioSessionStateActive)
                    {
                        bestActive = s;
                    }
                }

                if (bestActive is not null)
                {
                    _primarySession = bestActive;
                    _primarySession.RegisterEventClient(this);

                    if (_hasPendingUserVolume)
                    {
                        // Apply volume user set while session was paused/inactive
                        _hasPendingUserVolume = false;
                        foreach (var s in _targetSessions)
                        {
                            try
                            {
                                s.SimpleAudioVolume.Volume = _volume;
                                s.SimpleAudioVolume.Mute = _isMuted;
                            }
                            catch { }
                        }
                        vol = _volume;
                        muted = _isMuted;
                    }
                    else
                    {
                        vol = Math.Clamp(_primarySession.SimpleAudioVolume.Volume, 0f, 1f);
                        muted = _primarySession.SimpleAudioVolume.Mute;
                    }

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

        lock (_syncLock)
        {
            if (_disposed)
                return;

            _volume = clamped;
            if (clamped > 0f)
                _isMuted = false;

            if (_targetSessions.Count == 0)
            {
                _hasPendingUserVolume = true;
            }
        }

        if (_targetSessions.Count == 0)
        {
            RefreshSession();
        }

        lock (_syncLock)
        {
            if (_targetSessions.Count > 0)
            {
                bool anySucceeded = false;
                foreach (var session in _targetSessions)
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
                    _hasPendingUserVolume = true;
                }
            }
        }

        VolumeChanged?.Invoke(_volume, _isMuted, _isAvailable);
    }

    public void SetMuted(bool muted)
    {
        lock (_syncLock)
        {
            if (_disposed)
                return;

            _isMuted = muted;
            if (_targetSessions.Count == 0)
            {
                _hasPendingUserVolume = true;
            }
        }

        if (_targetSessions.Count == 0)
        {
            RefreshSession();
        }

        lock (_syncLock)
        {
            foreach (var session in _targetSessions)
            {
                try
                {
                    session.SimpleAudioVolume.Mute = muted;
                }
                catch
                {
                }
            }
        }

        VolumeChanged?.Invoke(_volume, _isMuted, _isAvailable);
    }

    public void ToggleMute() => SetMuted(!_isMuted);

    private static string? NormalizeAppToken(string? sourceAppId)
    {
        if (string.IsNullOrWhiteSpace(sourceAppId))
            return null;

        var s = sourceAppId.Trim();
        if (s.Contains("deezer", StringComparison.OrdinalIgnoreCase))
            return "deezer";
        if (s.Contains("msedge", StringComparison.OrdinalIgnoreCase) || s.Contains("edge", StringComparison.OrdinalIgnoreCase))
            return "msedge";
        if (s.Contains("chrome", StringComparison.OrdinalIgnoreCase))
            return "chrome";
        if (s.Contains("firefox", StringComparison.OrdinalIgnoreCase))
            return "firefox";
        if (s.Contains("brave", StringComparison.OrdinalIgnoreCase))
            return "brave";
        if (s.Contains("opera", StringComparison.OrdinalIgnoreCase))
            return "opera";

        // Extract executable stem if path or AUMID
        var fileName = Path.GetFileNameWithoutExtension(s);
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            var bangIdx = fileName.IndexOf('!');
            if (bangIdx > 0)
                fileName = fileName[..bangIdx];
            var underIdx = fileName.IndexOf('_');
            if (underIdx > 2)
                fileName = fileName[..underIdx];
            return fileName;
        }

        return s;
    }

    private static bool MatchesTokenZeroAllocLocked(AudioSessionControl session, string token)
    {
        try
        {
            var tokenSpan = token.AsSpan();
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
                            if (span.Contains(tokenSpan, StringComparison.OrdinalIgnoreCase))
                                return true;
                        }
                    }
                    finally
                    {
                        CloseHandle(hProc);
                    }
                }
            }

            var displayName = session.DisplayName;
            if (!string.IsNullOrEmpty(displayName) &&
                displayName.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var identifier = session.GetSessionIdentifier;
            if (!string.IsNullOrEmpty(identifier) &&
                identifier.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        catch
        {
        }

        return false;
    }

    private static void DisposeList(List<AudioSessionControl> list)
    {
        foreach (var s in list)
        {
            try { s.Dispose(); } catch { }
        }
        list.Clear();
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

        DisposeList(_targetSessions);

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
