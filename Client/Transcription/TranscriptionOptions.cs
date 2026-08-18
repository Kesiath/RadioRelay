using System;

namespace RadioRelay.Client.Transcription
{
    /// <summary>
    /// Result of checking <see cref="TranscriptionOptions"/> before a model is loaded.
    /// Carries the coerced values so callers never re-derive them.
    /// </summary>
    public sealed record TranscriptionValidation(
        bool IsValid,
        string Error,
        WhisperModelTier Tier,
        int Threads,
        int MaxLines,
        double HoldSeconds)
    {
        public static TranscriptionValidation Invalid(string error) =>
            new(false, error, WhisperModelCatalog.Default,
                TranscriptionOptions.DefaultThreadCount(), TranscriptionOptions.DefaultMaxLines,
                TranscriptionOptions.DefaultHoldSeconds);
    }

    /// <summary>
    /// Configures local speech-to-text. Transcription is off until it is switched on
    /// deliberately: it needs a model download and takes CPU from whatever game is
    /// running, so it is never something a profile should turn on for someone.
    /// </summary>
    public sealed class TranscriptionOptions
    {
        public const int DefaultMaxLines = 4;
        public const int MinLines = 1;
        public const int MaxLinesLimit = 8;

        public const double DefaultHoldSeconds = 6d;
        public const double MinHoldSeconds = 2d;
        public const double MaxHoldSeconds = 60d;

        public const int MaxThreadLimit = 8;

        public bool Enabled { get; set; }

        /// <summary>A <see cref="WhisperModelCatalog"/> tier id.</summary>
        public string Model { get; set; } = WhisperModelCatalog.DefaultId;

        /// <summary>Whisper language code; "auto" asks Whisper to detect.</summary>
        public string Language { get; set; } = "en";

        public bool TranscribeReceive { get; set; } = true;
        public bool TranscribeTransmit { get; set; } = true;

        /// <summary>Whisper worker threads; 0 picks a game-friendly default.</summary>
        public int Threads { get; set; }

        /// <summary>Subtitle lines kept on screen at once.</summary>
        public int MaxLines { get; set; } = DefaultMaxLines;

        /// <summary>Seconds a line stays fully opaque before it fades out.</summary>
        public double HoldSeconds { get; set; } = DefaultHoldSeconds;

        /// <summary>Blank uses the default folder beside settings.json.</summary>
        public string TranscriptsDirectory { get; set; } = "";

        /// <summary>
        /// Leaves most of the machine for the game. Whisper spins its own native
        /// threads at normal priority, so thread count is the only real CPU lever.
        /// </summary>
        public static int DefaultThreadCount() =>
            Math.Clamp(Environment.ProcessorCount / 4, 1, 4);

        public TranscriptionOptions Clone() => new()
        {
            Enabled = Enabled,
            Model = Model,
            Language = Language,
            TranscribeReceive = TranscribeReceive,
            TranscribeTransmit = TranscribeTransmit,
            Threads = Threads,
            MaxLines = MaxLines,
            HoldSeconds = HoldSeconds,
            TranscriptsDirectory = TranscriptsDirectory
        };

        public TranscriptionValidation Validate()
        {
            var tier = WhisperModelCatalog.Find(Model);
            if (tier == null)
                return TranscriptionValidation.Invalid($"Unknown transcription model '{Model}'.");

            if (string.IsNullOrWhiteSpace(Language))
                return TranscriptionValidation.Invalid("Transcription language must not be blank.");

            if (Threads is < 0 or > MaxThreadLimit)
                return TranscriptionValidation.Invalid(
                    $"Transcription thread count {Threads} is outside 0-{MaxThreadLimit}.");

            // Clamp rather than reject: these only affect how the overlay looks, and a
            // hand-edited settings file should not stop the feature from starting.
            var threads = Threads > 0 ? Threads : DefaultThreadCount();
            var maxLines = Math.Clamp(MaxLines, MinLines, MaxLinesLimit);
            var holdSeconds = Math.Clamp(HoldSeconds, MinHoldSeconds, MaxHoldSeconds);

            return new TranscriptionValidation(
                IsValid: true,
                Error: "",
                Tier: tier,
                Threads: threads,
                MaxLines: maxLines,
                HoldSeconds: holdSeconds);
        }
    }
}
