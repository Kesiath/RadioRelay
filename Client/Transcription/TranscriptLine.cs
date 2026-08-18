using System;
using System.Drawing;
using RadioRelay.Client.Radio;

namespace RadioRelay.Client.Transcription
{
    /// <summary>
    /// One line of transcript, ready to render or log.
    /// <para>
    /// A line first appears <see cref="IsPending"/> the moment a transmission ends, so
    /// the viewer sees <em>who</em> spoke immediately, then is replaced in place by the
    /// same <see cref="Id"/> once the words are ready.
    /// </para>
    /// </summary>
    public sealed class TranscriptLine
    {
        public required long Id { get; init; }
        public required string Speaker { get; init; }
        public required TranscriptSource Source { get; init; }

        /// <summary>Null for local transmissions, which belong to no single radio.</summary>
        public RadioChannel? Channel { get; init; }

        /// <summary>Radio colour, or a neutral colour for local transmissions.</summary>
        public required Color Color { get; init; }

        public string Text { get; init; } = "";

        public bool IsPending { get; init; }

        public DateTime CreatedUtc { get; init; }

        public bool IsLocal => Source == TranscriptSource.LocalTx;

        public TranscriptLine WithText(string text) => new()
        {
            Id = Id,
            Speaker = Speaker,
            Source = Source,
            Channel = Channel,
            Color = Color,
            Text = text,
            IsPending = false,
            CreatedUtc = CreatedUtc
        };
    }
}
