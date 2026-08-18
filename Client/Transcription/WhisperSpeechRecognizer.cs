using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Whisper.net;

namespace RadioRelay.Client.Transcription
{
    /// <summary>
    /// Whisper.net implementation of <see cref="ISpeechRecognizer"/>.
    /// <para>
    /// The only file in the project that references Whisper.net, and deliberately thin:
    /// pure adaptation, no policy. Utterance sizing, hallucination filtering and
    /// scheduling all live upstream where they can be tested without a native library.
    /// </para>
    /// </summary>
    public sealed class WhisperSpeechRecognizer : ISpeechRecognizer
    {
        private readonly WhisperFactory _factory;
        private readonly WhisperProcessor _processor;
        private bool _disposed;

        private WhisperSpeechRecognizer(WhisperFactory factory, WhisperProcessor processor)
        {
            _factory = factory;
            _processor = processor;
        }

        public bool IsReady => !_disposed;

        /// <summary>
        /// Loads a model and builds a processor. Blocking and measurably slow on the
        /// larger models, so callers keep this off the UI thread.
        /// </summary>
        /// <param name="modelPath">A verified ggml model file.</param>
        /// <param name="nativeDirectory">Probe root for the extracted native libraries.</param>
        /// <param name="settings">Validated options supplying language and thread count.</param>
        public static WhisperSpeechRecognizer Load(
            string modelPath, string nativeDirectory, TranscriptionValidation settings, string language)
        {
            WhisperNativeRuntime.Prepare(nativeDirectory);

            var factory = WhisperFactory.FromPath(modelPath);
            try
            {
                var builder = factory.CreateBuilder()
                    .WithThreads(settings.Threads)
                    // Each transmission is an independent utterance, so carrying context
                    // between them only lets one bad decode bias the next.
                    .WithNoContext()
                    // Populates NoSpeechProbability, which is the primary signal for
                    // discarding the text Whisper invents from silence.
                    .WithProbabilities()
                    .WithNoSpeechThreshold(TranscriptTextFilter.NoSpeechCutoff + 0.1f);

                builder = string.Equals(language, "auto", StringComparison.OrdinalIgnoreCase)
                    ? builder.WithLanguageDetection()
                    : builder.WithLanguage(language);

                return new WhisperSpeechRecognizer(factory, builder.Build());
            }
            catch
            {
                factory.Dispose();
                throw;
            }
        }

        public async IAsyncEnumerable<RecognizedSegment> TranscribeAsync(
            ReadOnlyMemory<float> samples,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            if (_disposed || samples.Length == 0) yield break;

            // ProcessAsync rather than the synchronous Process: the sync path passes
            // CancellationToken.None internally and cannot be interrupted at shutdown.
            await foreach (var segment in _processor
                .ProcessAsync(samples, cancellationToken)
                .ConfigureAwait(false))
            {
                yield return new RecognizedSegment(
                    segment.Text ?? "",
                    segment.Start,
                    segment.End,
                    segment.Probability,
                    segment.NoSpeechProbability);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // Processor before factory: the factory owns the native context the
            // processor holds a handle into.
            try { _processor.Dispose(); } catch (Exception) { }
            try { _factory.Dispose(); } catch (Exception) { }
        }
    }
}
