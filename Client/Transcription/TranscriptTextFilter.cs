using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RadioRelay.Client.Transcription
{
    /// <summary>
    /// Removes the text Whisper invents when handed silence or radio noise.
    /// <para>
    /// Without this the overlay prints "Thank you." after every squelch blip and the
    /// feature looks broken. Pure string logic, so every rule is directly testable.
    /// </para>
    /// <para>
    /// The stop-list is deliberately narrow. Real radio traffic is full of very short
    /// transmissions — "Roger.", "Copy.", "Contact left." — and dropping one of those
    /// is far worse than letting an occasional artefact through.
    /// </para>
    /// </summary>
    public static class TranscriptTextFilter
    {
        /// <summary>
        /// Above this, the engine itself believes the span is not speech. Measured at
        /// 0.95 for pure silence during the Whisper spike.
        /// </summary>
        public const float NoSpeechCutoff = 0.5f;

        private const int MaxRepeatedTokens = 3;

        // Annotations Whisper emits for non-speech: [BLANK_AUDIO], (upbeat music), ♪♪♪.
        private static readonly Regex Annotation =
            new(@"[\[\(\{][^\]\)\}]*[\]\)\}]", RegexOptions.Compiled);

        private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

        /// <summary>
        /// Whole-utterance artefacts only. Matching is against the fully normalised
        /// text, so an entry here can never suppress a longer sentence containing it.
        /// </summary>
        private static readonly HashSet<string> Artefacts = new(StringComparer.Ordinal)
        {
            "",
            "you",
            "thank you",
            "thank you very much",
            "thanks for watching",
            "thanks for watching and dont forget to subscribe",
            "please subscribe",
            "subscribe to my channel",
            "bye",
            "bye bye",
            "goodbye",
            "the end",
            "subtitles by the amaraorg community",
            "subtitles by the amara org community",
            "transcription by castingwords",
            "www mooji org",
            "uh",
            "um",
            "hmm",
            "mm",
            "mmm",
            "ah",
            "oh"
        };

        /// <summary>
        /// Cleans a raw segment. Returns an empty string when nothing worth showing is
        /// left, which the caller treats as "drop this".
        /// </summary>
        public static string Clean(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";

            var text = Annotation.Replace(raw, " ");
            text = text.Replace("♪", " ").Replace("♫", " ");
            text = Whitespace.Replace(text, " ").Trim();
            if (text.Length == 0) return "";

            if (Artefacts.Contains(Normalise(text))) return "";
            if (IsRepeatedToken(text)) return "";

            return text;
        }

        /// <summary>
        /// True when a whole utterance should be discarded: the engine flagged it as
        /// non-speech, or nothing survives cleaning.
        /// </summary>
        public static bool ShouldDrop(RecognizedSegment segment) =>
            segment.NoSpeechProbability > NoSpeechCutoff || Clean(segment.Text).Length == 0;

        /// <summary>
        /// Joins the surviving segments of one utterance into a single line.
        /// </summary>
        public static string Join(IEnumerable<RecognizedSegment> segments)
        {
            if (segments == null) return "";

            var parts = segments
                .Where(s => !ShouldDrop(s))
                .Select(s => Clean(s.Text))
                .Where(t => t.Length > 0);

            return Whitespace.Replace(string.Join(" ", parts), " ").Trim();
        }

        /// <summary>
        /// Lowercases and strips punctuation so "Thank you." and "thank you" compare
        /// equal without the stop-list needing every punctuated variant.
        /// </summary>
        internal static string Normalise(string text)
        {
            var builder = new StringBuilder(text.Length);
            foreach (var ch in text)
            {
                if (char.IsLetterOrDigit(ch)) builder.Append(char.ToLowerInvariant(ch));
                else if (char.IsWhiteSpace(ch)) builder.Append(' ');
            }

            return Whitespace.Replace(builder.ToString(), " ").Trim();
        }

        /// <summary>
        /// Catches Whisper's stutter loop — "you you you you" — without touching a
        /// genuine repeat like "say again say again".
        /// </summary>
        private static bool IsRepeatedToken(string text)
        {
            var tokens = Normalise(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length <= MaxRepeatedTokens) return false;

            var first = tokens[0];
            return tokens.All(t => string.Equals(t, first, StringComparison.Ordinal));
        }
    }
}
