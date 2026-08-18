using RadioRelay.Client.Radio;

namespace RadioRelay.Client.Transcription
{
    /// <summary>Which side of the radio a stream of speech came from.</summary>
    public enum TranscriptSource
    {
        /// <summary>Someone else, decoded from the network.</summary>
        RemoteRx,

        /// <summary>This client's own microphone while keyed.</summary>
        LocalTx
    }

    /// <summary>
    /// Identifies one stream of speech being accumulated.
    /// </summary>
    /// <param name="Source">Remote traffic or own transmission.</param>
    /// <param name="Channel">
    /// Radio the speech belongs to, used for colour and labelling. Null for
    /// <see cref="TranscriptSource.LocalTx"/>: the microphone feed is identical across
    /// every keyed radio, so keying three radios must still produce one transcript line
    /// rather than three copies of the same sentence.
    /// </param>
    /// <param name="RemoteClientId">Distinguishes concurrent talkers on one radio.</param>
    public readonly record struct VoiceStreamId(
        TranscriptSource Source,
        RadioChannel? Channel,
        string RemoteClientId);

    /// <summary>
    /// Receives decoded speech from the audio engine.
    /// <para>
    /// Implementations are called from the audio timer thread while the engine state
    /// lock is held, so every method must copy what it needs and return. Anything that
    /// blocks here stalls playback for every radio.
    /// </para>
    /// </summary>
    public interface IVoiceTap
    {
        /// <summary>
        /// A transmission started. The speaker is captured here rather than at the end
        /// because by the final frame the engine's pending fields may already describe
        /// the next transmission.
        /// </summary>
        void OnUtteranceStart(VoiceStreamId stream, string speaker);

        /// <summary>One frame of 16 kHz mono PCM. The array is reused; copy it.</summary>
        void OnFrame(VoiceStreamId stream, short[] pcm, int count);

        /// <summary>The transmission ended; queue whatever was accumulated.</summary>
        void OnUtteranceEnd(VoiceStreamId stream);
    }
}
