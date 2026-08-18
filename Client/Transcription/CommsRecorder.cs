using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using RadioRelay.Client.Diagnostics;
using RadioRelay.Client.Radio;
using RadioRelay.Shared.Diagnostics;

namespace RadioRelay.Client.Transcription
{
    /// <summary>
    /// Writes a session's radio traffic to a timestamped text file.
    /// <para>
    /// A second consumer of the transcript stream, so it costs no extra audio tap and
    /// no extra thread. Writes arrive on the transcription worker, which is already
    /// serialised; only start and stop race the UI thread.
    /// </para>
    /// <para>
    /// Flushed on every line: a mission log that loses the last ten minutes to a crash
    /// is worth very little, and the traffic is a few short lines per second.
    /// </para>
    /// </summary>
    public sealed class CommsRecorder : IDisposable
    {
        private readonly object _lock = new();
        private readonly Func<DateTime> _clock;

        private StreamWriter? _writer;
        private int _transmissionCount;
        private bool _disposed;

        /// <summary>Records line ids already written, so a pending row is not logged twice.</summary>
        private readonly HashSet<long> _written = new();

        public CommsRecorder(Func<DateTime>? clock = null)
            => _clock = clock ?? (() => DateTime.Now);

        public bool IsRecording
        {
            get { lock (_lock) return _writer != null; }
        }

        /// <summary>Full path of the file being written, or null when not recording.</summary>
        public string? FilePath { get; private set; }

        public int TransmissionCount
        {
            get { lock (_lock) return _transmissionCount; }
        }

        /// <summary>
        /// Opens a new log file and writes its header. Returns false and reports
        /// <see cref="ErrorCodes.ClientTranscriptRecordingFailure"/> when the file
        /// cannot be created, leaving transcription and audio untouched.
        /// </summary>
        public bool Start(
            string directory,
            string callsign,
            string version,
            IReadOnlyList<RadioChannel> radios,
            out string error)
        {
            error = "";

            lock (_lock)
            {
                if (_disposed)
                {
                    error = "The recorder has been shut down.";
                    return false;
                }

                if (_writer != null) return true;

                try
                {
                    Directory.CreateDirectory(directory);
                    var started = _clock();
                    var path = NextAvailablePath(directory, started);

                    var writer = new StreamWriter(
                        new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
                        Encoding.UTF8)
                    {
                        AutoFlush = true
                    };

                    writer.Write(CommsLogFormatter.Header(started, callsign, version, radios));

                    _writer = writer;
                    _transmissionCount = 0;
                    _written.Clear();
                    FilePath = path;
                    return true;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    ClientDiagnostics.Current?.LogException(
                        ErrorCodes.ClientTranscriptRecordingFailure, "comms log could not be started", ex);
                    _writer = null;
                    FilePath = null;
                    return false;
                }
            }
        }

        /// <summary>
        /// Writes one finished transmission. Pending rows are skipped: the log records
        /// what was said, not that someone was about to be transcribed.
        /// </summary>
        public void Write(TranscriptLine line)
        {
            if (line == null || line.IsPending || string.IsNullOrWhiteSpace(line.Text)) return;

            lock (_lock)
            {
                if (_writer == null) return;
                if (!_written.Add(line.Id)) return;

                try
                {
                    _writer.WriteLine(CommsLogFormatter.Line(line, line.CreatedUtc.ToLocalTime()));
                    _transmissionCount++;
                }
                catch (Exception ex)
                {
                    // A failed write must never propagate into the transcript pipeline.
                    ClientDiagnostics.Current?.LogException(
                        ErrorCodes.ClientTranscriptRecordingFailure, "comms log write failed", ex);
                    CloseWriter();
                }
            }
        }

        /// <summary>Writes the footer and closes the file. Returns its path, or null.</summary>
        public string? Stop()
        {
            lock (_lock) return StopNoLock();
        }

        private string? StopNoLock()
        {
            if (_writer == null) return null;

            var path = FilePath;
            try { _writer.Write(CommsLogFormatter.Footer(_clock(), _transmissionCount)); }
            catch (Exception ex)
            {
                ClientDiagnostics.Current?.LogException(
                    ErrorCodes.ClientTranscriptRecordingFailure, "comms log footer failed", ex);
            }

            CloseWriter();
            return path;
        }

        /// <summary>
        /// Picks a free name for this recording. One file per recording, so a mission
        /// is one file and nothing ever grows without limit.
        /// </summary>
        internal static string NextAvailablePath(string directory, DateTime started)
        {
            var stem = $"comms-{started.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture)}";
            var path = Path.Combine(directory, stem + ".txt");

            // Two recordings inside one second, or a leftover file: never clobber.
            for (int suffix = 2; File.Exists(path) && suffix < 1000; suffix++)
                path = Path.Combine(directory, $"{stem}-{suffix}.txt");

            return path;
        }

        private void CloseWriter()
        {
            try { _writer?.Dispose(); }
            catch (Exception) { }
            _writer = null;
            FilePath = null;
        }

        public void Dispose()
        {
            // Held throughout, so a transcript arriving mid-shutdown cannot land in a
            // file that has already had its footer written.
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                StopNoLock();
            }
        }
    }
}
