using RaceEngineer.Core;

namespace RaceEngineer.App;

public partial class MainWindow
{
    private sealed class StreamedSpeechState
    {
        public SpeechPlaybackCoordinator.StreamedSpeechState Inner { get; } = new();
    }

    private Task SpeakReplyAsync(string answer, string singleRadioMode = "full") =>
        _speechPlayback.SpeakAsync(
            answer,
            _settings,
            _strings.LocalVoiceUnavailable,
            _strings.TtsFallback,
            singleRadioMode);

    private Task PlayPreAudioIfSlowAsync(Task pendingTask, bool preferCopy) =>
        _speechPlayback.PlayPreAudioIfSlowAsync(pendingTask, _settings, preferCopy);

    private void BeginStreamedSpeech(StreamedSpeechState state, AiStreamSentence streamed, bool enabled = true) =>
        _speechPlayback.BeginStreamedSpeech(state.Inner, streamed, _settings, enabled);

    private Task CompleteStreamedSpeechAsync(string answer, StreamedSpeechState state) =>
        _speechPlayback.CompleteStreamedSpeechAsync(
            answer,
            state.Inner,
            _settings,
            _strings.LocalVoiceUnavailable,
            _strings.TtsFallback);
}
