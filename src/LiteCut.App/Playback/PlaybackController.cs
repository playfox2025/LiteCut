using System.Diagnostics;
using System.Windows.Threading;
using LiteCut.Core.Model;
using LiteCut.Media;

namespace LiteCut.Playback;

public enum PlaybackState
{
    Stopped,
    Starting,
    Playing,
    Ended,
    Error
}

/// <summary>序列播放：音频为主时钟，播放头按真实时间推进；空格/按钮共用。</summary>
public sealed class PlaybackController : IDisposable
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch _clock = new();
    private ProjectDocument? _document;
    private string _ffmpeg = "";
    private AudioPlayer? _audio;
    private long _endUs;
    private long _startUs;
    private long _positionUs;
    private double _lastPeak;
    private long _lastAudioPos;
    private string _lastAudioError = "";


    public PlaybackController()
    {
        _timer.Tick += OnTick;
    }

    public PlaybackState State { get; private set; } = PlaybackState.Stopped;

    public long PositionUs
    {
        get => _positionUs;
        private set
        {
            if (value == _positionUs) return;
            _positionUs = value;
            PositionChanged?.Invoke();
        }
    }

    public event Action? PositionChanged;

    public event Action? StateChanged;

    public bool IsActive => State is PlaybackState.Starting or PlaybackState.Playing;

    public string? AudioError { get; private set; }

    public bool AudioStarted => _audio is not null;

    /// <summary>本次播放投喂 PCM 的峰值（0..1）；用于日志自证不是静音流。</summary>
    public double AudioPeak => _audio?.Peak ?? _lastPeak;

    /// <summary>音频设备自打开起已播放的时长（微秒）；用于播放停止日志。</summary>
    public long AudioPositionUs => _audio?.PositionUs ?? _lastAudioPos;

    public string AudioLastError => _audio?.LastError ?? _lastAudioError;

    public void Configure(ProjectDocument document, string ffmpeg)
    {
        Stop();
        _document = document;
        _ffmpeg = ffmpeg;
    }

    public void Toggle(long playheadUs)
    {
        if (IsActive) Pause();
        else Play(playheadUs);
    }

    public void Play(long fromUs)
    {
        if (_document is null) return;
        var end = _document.Tracks.SelectMany(t => t.Clips).Select(c => c.End).DefaultIfEmpty(0).Max();
        if (end <= 0) return;
        if (fromUs >= end) fromUs = 0;

        DisposeAudio();
        _startUs = fromUs;
        _endUs = end;
        PositionUs = fromUs;
        _audio = AudioPlayer.TryStart(_document, fromUs, _ffmpeg, out var error);
        AudioError = error;
        if (error is not null && error != "ffmpeg-missing")
        {
            State = PlaybackState.Error;
        }
        else
        {
            State = PlaybackState.Starting;
        }
        _clock.Restart();
        _timer.Start();
        StateChanged?.Invoke();
    }

    public void Pause()
    {
        if (!IsActive) return;
        _timer.Stop();
        _clock.Stop();
        DisposeAudio();
        State = PlaybackState.Stopped;
        StateChanged?.Invoke();
    }

    public void Stop()
    {
        _timer.Stop();
        _clock.Stop();
        DisposeAudio();
        if (State != PlaybackState.Stopped)
        {
            State = PlaybackState.Stopped;
            StateChanged?.Invoke();
        }
    }

    public void Seek(long us)
    {
        if (_document is null) return;
        if (!IsActive)
        {
            PositionUs = Math.Max(0, us);
            return;
        }
        Play(us);
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_document is null) return;
        if (State == PlaybackState.Starting && _clock.ElapsedMilliseconds > 30)
        {
            State = PlaybackState.Playing;
            StateChanged?.Invoke();
        }

        var clockUs = _clock.ElapsedTicks * 1_000_000L / Stopwatch.Frequency;
        var audioUs = _audio?.PositionUs ?? 0;
        var elapsed = Math.Max(clockUs, audioUs);
        var next = _startUs + elapsed;
        if (next >= _endUs)
        {
            PositionUs = _endUs;
            _timer.Stop();
            _clock.Stop();
            DisposeAudio();
            State = PlaybackState.Ended;
            StateChanged?.Invoke();
            return;
        }
        PositionUs = next;
    }

    private void DisposeAudio()
    {
        if (_audio is { } audio)
        {
            _lastPeak = audio.Peak;
            _lastAudioPos = audio.PositionUs;
            _lastAudioError = audio.LastError;
            audio.Dispose();
        }
        _audio = null;
    }

    public void Dispose()
    {
        _timer.Stop();
        DisposeAudio();
    }
}


