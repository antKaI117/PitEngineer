using System.Windows;
using System.Windows.Input;

namespace RaceEngineer.App;

public partial class MainWindow
{
    private bool _replayDragging;
    private bool _replaySeeking;

    private void UpdateReplayBar(RaceEngineer.Core.RaceSnapshot? snapshot)
    {
        var visible = _demoTelemetry.ReplayEnabled && _telemetry.SimulationEnabled && snapshot?.IsSimulated == true;
        ReplayBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible || _replaySeeking) return;
        var state = _demoTelemetry.Playback;
        ReplayTimeline.Maximum = Math.Max(1, state.Duration.TotalSeconds);
        if (!_replayDragging) ReplayTimeline.Value = state.Position.TotalSeconds;
        UpdateReplayTimeLabel();
        ReplayPauseButton.Content = state.Paused ? Stage("播放", "Play") : Stage("暂停", "Pause");
        ReplayClockText.Text = Stage("录制回放 · 1x", "Recorded replay · 1x");
    }

    private void UpdateReplayTimeLabel()
    {
        static string Format(double seconds) => TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss");
        ReplayTimeText.Text = $"{Format(ReplayTimeline.Value)} / {Format(ReplayTimeline.Maximum)}";
    }

    private void ReplayTimelineChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ReplayTimeText is not null) UpdateReplayTimeLabel();
    }

    private void ReplaySeekDown(object sender, MouseButtonEventArgs e) => _replayDragging = true;

    private async void ReplaySeekUp(object sender, MouseButtonEventArgs e)
    {
        if (!_replayDragging) return;
        _replayDragging = false;
        await SeekReplayAsync();
    }

    private async void ReplaySeekKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End)
            await SeekReplayAsync();
    }

    private async Task SeekReplayAsync()
    {
        if (_replaySeeking || !_demoTelemetry.ReplayEnabled) return;
        if (_driverInteractions.IsPttDown || !_interactionGate.TryEnter())
        {
            RadioStatus.Text = Stage("请在通话结束后跳转回放。", "Seek after the radio interaction finishes.");
            return;
        }
        var position = TimeSpan.FromSeconds(ReplayTimeline.Value);
        _replaySeeking = true;
        ReplayBar.IsEnabled = false;
        try
        {
            RadioStatus.Text = Stage("正在跳转回放…", "Seeking recording…");
            await Task.Run(() => _demoTelemetry.Seek(position));
            _interactions.ClearClarification();
            RadioStatus.Text = Stage("已跳转，分析历史重新累积。", "Seek complete; analysis history is rebuilding.");
        }
        catch (Exception ex)
        {
            RadioStatus.Text = Stage("无法跳转回放：", "Cannot seek recording: ") + ex.Message;
        }
        finally
        {
            _replaySeeking = false;
            ReplayBar.IsEnabled = true;
            _interactionGate.Exit();
        }
    }

    private void ReplayPauseClick(object sender, RoutedEventArgs e)
    {
        if (_interactionGate.IsBusy || _driverInteractions.IsPttDown) return;
        _demoTelemetry.SetPaused(!_demoTelemetry.Playback.Paused);
        UpdateReplayBar(GetLatestSnapshot());
    }
}
