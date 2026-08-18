using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using RadioRelay.Client.Radio;

namespace RadioRelay.Client.Transcription
{
    /// <summary>
    /// Lays out the comms log. Pure formatting with no file access, so the column
    /// alignment, truncation and wrapping rules are all directly testable.
    /// </summary>
    public static class CommsLogFormatter
    {
        public const int RadioColumnWidth = 8;
        public const int SpeakerColumnWidth = 10;

        /// <summary>Wrap column for the body text, chosen to stay readable in Notepad.</summary>
        public const int WrapColumn = 100;

        public const string LocalMarker = "> ";
        private const string Ellipsis = "…";

        /// <summary>Column the body starts at, which continuation lines line up under.</summary>
        public static int BodyIndent =>
            "[00:00:00] ".Length + RadioColumnWidth + 1 + 8 + 2 + SpeakerColumnWidth + 3;

        public static string Header(
            DateTime startedLocal,
            string callsign,
            string version,
            IReadOnlyList<RadioChannel> radios)
        {
            var builder = new StringBuilder();
            builder.AppendLine(
                $"=== RadioRelay comms log — {startedLocal:yyyy-MM-dd HH:mm:ss} ===");
            builder.AppendLine(
                $"=== Callsign: {Blank(callsign, "(not set)")} | RadioRelay {Blank(version, "?")} ===");

            if (radios is { Count: > 0 })
            {
                var lineup = string.Join(
                    " | ",
                    radios.Select(r => $"{r.DisplayName} {r.Frequency.ToString("0.000", CultureInfo.InvariantCulture)}"));
                builder.AppendLine($"=== {lineup} ===");
            }

            builder.AppendLine();
            return builder.ToString();
        }

        public static string Footer(DateTime endedLocal, int transmissionCount)
        {
            var noun = transmissionCount == 1 ? "transmission" : "transmissions";
            return Environment.NewLine +
                   $"=== Session ended {endedLocal:HH:mm:ss} — {transmissionCount} {noun} ===" +
                   Environment.NewLine;
        }

        /// <summary>
        /// Formats one transmission, wrapping the body and indenting any continuation
        /// lines under the text column.
        /// </summary>
        public static string Line(TranscriptLine line, DateTime timestampLocal)
        {
            if (line == null) return "";

            var radio = line.Channel?.DisplayName ?? "";
            var frequency = line.Channel is { } channel
                ? channel.Frequency.ToString("0.000", CultureInfo.InvariantCulture)
                : "";

            var speaker = line.IsLocal ? LocalMarker + line.Speaker : line.Speaker;

            var prefix = new StringBuilder()
                .Append('[').Append(timestampLocal.ToString("HH:mm:ss")).Append("] ")
                .Append(Pad(radio, RadioColumnWidth)).Append(' ')
                .Append(frequency.PadRight(8)).Append("  ")
                .Append(Pad(speaker, SpeakerColumnWidth)).Append(" : ")
                .ToString();

            var body = string.IsNullOrWhiteSpace(line.Text) ? "" : line.Text.Trim();
            var available = Math.Max(20, WrapColumn - prefix.Length);
            var wrapped = Wrap(body, available);

            var builder = new StringBuilder();
            builder.Append(prefix).Append(wrapped[0]);
            for (int i = 1; i < wrapped.Count; i++)
                builder.AppendLine().Append(new string(' ', prefix.Length)).Append(wrapped[i]);

            return builder.ToString();
        }

        /// <summary>Pads to width, truncating anything longer with an ellipsis.</summary>
        internal static string Pad(string value, int width)
        {
            value ??= "";
            if (value.Length == width) return value;
            if (value.Length < width) return value.PadRight(width);
            return value[..(width - 1)] + Ellipsis;
        }

        /// <summary>
        /// Greedy word wrap. A word longer than the line is broken rather than allowed
        /// to run past the margin.
        /// </summary>
        internal static List<string> Wrap(string text, int width)
        {
            var lines = new List<string>();
            if (string.IsNullOrEmpty(text))
            {
                lines.Add("");
                return lines;
            }

            var current = new StringBuilder();
            foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var piece = word;
                while (piece.Length > width)
                {
                    if (current.Length > 0)
                    {
                        lines.Add(current.ToString());
                        current.Clear();
                    }

                    lines.Add(piece[..width]);
                    piece = piece[width..];
                }

                if (current.Length == 0) current.Append(piece);
                else if (current.Length + 1 + piece.Length <= width) current.Append(' ').Append(piece);
                else
                {
                    lines.Add(current.ToString());
                    current.Clear().Append(piece);
                }
            }

            if (current.Length > 0 || lines.Count == 0) lines.Add(current.ToString());
            return lines;
        }

        private static string Blank(string? value, string fallback) =>
            string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }
}
