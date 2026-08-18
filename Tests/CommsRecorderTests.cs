using System;
using System.Drawing;
using System.IO;
using System.Linq;
using RadioRelay.Client.Radio;
using RadioRelay.Client.Transcription;

namespace RadioRelay.Tests;

public class CommsLogFormatterTests
{
    private static readonly DateTime Stamp = new(2026, 8, 17, 14, 32, 5, DateTimeKind.Local);

    private static RadioChannel Radio(string name, float frequency)
    {
        var radio = new RadioChannel { Name = name };
        radio.ConfigurePresets(frequency);
        return radio;
    }

    private static TranscriptLine Line(
        string speaker = "VIPER 1-1",
        string text = "Contact, two bandits.",
        RadioChannel? channel = null,
        TranscriptSource source = TranscriptSource.RemoteRx) => new()
        {
            Id = 1,
            Speaker = speaker,
            Source = source,
            Channel = channel,
            Color = Color.White,
            Text = text,
            IsPending = false,
            CreatedUtc = DateTime.UtcNow
        };

    [Fact]
    public void A_line_carries_the_time_radio_frequency_speaker_and_text()
    {
        var text = CommsLogFormatter.Line(Line(channel: Radio("RADIO 1", 251.000f)), Stamp);

        Assert.StartsWith("[14:32:05] ", text);
        Assert.Contains("RADIO 1", text);
        Assert.Contains("251.000", text);
        Assert.Contains("VIPER 1-1", text);
        Assert.EndsWith("Contact, two bandits.", text);
    }

    [Fact]
    public void Own_transmissions_are_marked_so_they_stand_out_when_reading_back()
    {
        var text = CommsLogFormatter.Line(
            Line(speaker: "YOU", text: "Copy, engaging.", source: TranscriptSource.LocalTx), Stamp);

        Assert.Contains("> YOU", text);
    }

    // Columns are what make a log skimmable, so they must hold across name lengths.
    [Fact]
    public void Columns_line_up_across_different_radio_and_speaker_names()
    {
        var a = CommsLogFormatter.Line(
            Line(speaker: "A", channel: Radio("R1", 251.000f)), Stamp);
        var b = CommsLogFormatter.Line(
            Line(speaker: "LONGCALLSIGN", channel: Radio("INTERCOM", 100.000f)), Stamp);

        Assert.Equal(a.IndexOf(" : ", StringComparison.Ordinal), b.IndexOf(" : ", StringComparison.Ordinal));
    }

    [Fact]
    public void An_over_long_name_is_truncated_rather_than_pushing_the_columns_out()
    {
        var padded = CommsLogFormatter.Pad("ABSURDLY-LONG-CALLSIGN", CommsLogFormatter.SpeakerColumnWidth);

        Assert.Equal(CommsLogFormatter.SpeakerColumnWidth, padded.Length);
        Assert.EndsWith("…", padded);
    }

    [Fact]
    public void A_short_name_is_padded_to_its_column()
    {
        Assert.Equal("AB      ", CommsLogFormatter.Pad("AB", 8));
    }

    [Fact]
    public void A_local_transmission_has_no_radio_or_frequency_column_content()
    {
        var text = CommsLogFormatter.Line(
            Line(speaker: "YOU", source: TranscriptSource.LocalTx), Stamp);

        Assert.DoesNotContain("251.000", text);
        Assert.Contains("> YOU", text);
    }

    [Fact]
    public void Long_text_wraps_and_continuation_lines_indent_under_the_body_column()
    {
        var body = string.Join(" ", Enumerable.Repeat("bullseye two seven zero for forty", 6));
        var text = CommsLogFormatter.Line(Line(text: body, channel: Radio("RADIO 1", 251.000f)), Stamp);

        var lines = text.Split(Environment.NewLine);
        Assert.True(lines.Length > 1, "long text did not wrap");

        // Continuations line up under where the body starts on the first line.
        var indent = lines[0].IndexOf("bullseye", StringComparison.Ordinal);
        Assert.True(indent > 0, "the body column could not be located");

        foreach (var continuation in lines.Skip(1))
        {
            Assert.StartsWith(new string(' ', indent), continuation);
            Assert.NotEqual(' ', continuation[indent]);
        }
    }

    [Fact]
    public void Every_wrapped_line_stays_within_the_wrap_column()
    {
        var body = string.Join(" ", Enumerable.Repeat("alpha bravo charlie delta", 12));
        var text = CommsLogFormatter.Line(Line(text: body, channel: Radio("RADIO 1", 251.000f)), Stamp);

        foreach (var line in text.Split(Environment.NewLine))
            Assert.True(line.Length <= CommsLogFormatter.WrapColumn, $"line ran to {line.Length} chars");
    }

    [Fact]
    public void A_word_longer_than_the_line_is_broken_rather_than_overflowing()
    {
        var wrapped = CommsLogFormatter.Wrap(new string('x', 25), width: 10);

        Assert.Equal(3, wrapped.Count);
        Assert.All(wrapped, l => Assert.True(l.Length <= 10));
    }

    [Fact]
    public void Wrapping_nothing_yields_one_empty_line()
    {
        Assert.Equal(new[] { "" }, CommsLogFormatter.Wrap("", 40));
    }

    [Fact]
    public void The_header_names_the_session_and_the_radio_lineup()
    {
        var header = CommsLogFormatter.Header(
            Stamp,
            "VIPER 1-2",
            "1.6.7",
            new[] { Radio("RADIO 1", 251.000f), Radio("RADIO 2", 305.000f) });

        Assert.Contains("2026-08-17 14:32:05", header);
        Assert.Contains("VIPER 1-2", header);
        Assert.Contains("1.6.7", header);
        Assert.Contains("RADIO 1 251.000", header);
        Assert.Contains("RADIO 2 305.000", header);
    }

    [Fact]
    public void A_missing_callsign_reads_as_not_set_rather_than_blank()
    {
        var header = CommsLogFormatter.Header(Stamp, "", "1.6.7", Array.Empty<RadioChannel>());

        Assert.Contains("(not set)", header);
    }

    [Theory]
    [InlineData(1, "1 transmission ")]
    [InlineData(37, "37 transmissions ")]
    [InlineData(0, "0 transmissions ")]
    public void The_footer_counts_what_was_recorded(int count, string expected)
    {
        var footer = CommsLogFormatter.Footer(Stamp, count);

        Assert.Contains("Session ended 14:32:05", footer);
        Assert.Contains(expected, footer);
    }

    [Fact]
    public void A_null_line_formats_to_nothing_rather_than_throwing()
    {
        Assert.Equal("", CommsLogFormatter.Line(null!, Stamp));
    }
}

public class CommsRecorderTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "RadioRelayTests", Guid.NewGuid().ToString("N"));

    private static readonly DateTime Started = new(2026, 8, 17, 14, 31, 2, DateTimeKind.Local);

    public void Dispose()
    {
        try { if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }
    }

    private static RadioChannel Radio(string name, float frequency)
    {
        var radio = new RadioChannel { Name = name };
        radio.ConfigurePresets(frequency);
        return radio;
    }

    private static TranscriptLine Line(
        long id,
        string speaker = "VIPER 1-1",
        string text = "Contact, two bandits.",
        bool pending = false,
        RadioChannel? channel = null,
        TranscriptSource source = TranscriptSource.RemoteRx) => new()
        {
            Id = id,
            Speaker = speaker,
            Source = source,
            Channel = channel,
            Color = Color.White,
            Text = text,
            IsPending = pending,
            CreatedUtc = new DateTime(2026, 8, 17, 12, 32, 5, DateTimeKind.Utc)
        };

    private CommsRecorder StartRecorder(out string error, DateTime? clock = null)
    {
        var recorder = new CommsRecorder(() => clock ?? Started);
        Assert.True(recorder.Start(
            _directory, "VIPER 1-2", "1.6.7",
            new[] { Radio("RADIO 1", 251.000f) }, out error), error);
        return recorder;
    }

    [Fact]
    public void A_new_recorder_is_not_recording()
    {
        using var recorder = new CommsRecorder();

        Assert.False(recorder.IsRecording);
        Assert.Null(recorder.FilePath);
    }

    [Fact]
    public void Starting_creates_a_timestamped_file_with_a_header()
    {
        using var recorder = StartRecorder(out _);

        Assert.True(recorder.IsRecording);
        Assert.NotNull(recorder.FilePath);
        var path = recorder.FilePath!;
        Assert.Equal("comms-2026-08-17_143102.txt", Path.GetFileName(path));

        // FilePath tracks the file currently being written, so it clears on stop; the
        // path comes back from Stop() instead.
        Assert.Equal(path, recorder.Stop());
        Assert.Null(recorder.FilePath);
        Assert.Contains("RadioRelay comms log", File.ReadAllText(path));
    }

    [Fact]
    public void A_second_recording_does_not_clobber_the_first()
    {
        var first = StartRecorder(out _);
        var firstPath = first.FilePath!;
        first.Stop();

        var second = StartRecorder(out _);
        var secondPath = second.FilePath!;
        second.Stop();

        Assert.NotEqual(firstPath, secondPath);
        Assert.True(File.Exists(firstPath));
        Assert.True(File.Exists(secondPath));
        Assert.EndsWith("-2.txt", secondPath);
    }

    [Fact]
    public void Transmissions_are_written_and_counted()
    {
        var recorder = StartRecorder(out _);
        var path = recorder.FilePath!;

        recorder.Write(Line(1, text: "Contact, two bandits.", channel: Radio("RADIO 1", 251.000f)));
        recorder.Write(Line(2, speaker: "YOU", text: "Copy, engaging.", source: TranscriptSource.LocalTx));
        recorder.Stop();

        var content = File.ReadAllText(path);
        Assert.Contains("Contact, two bandits.", content);
        Assert.Contains("> YOU", content);
        Assert.Contains("2 transmissions", content);
    }

    [Fact]
    public void Pending_rows_are_not_logged()
    {
        var recorder = StartRecorder(out _);
        var path = recorder.FilePath!;

        recorder.Write(Line(1, pending: true, text: ""));
        recorder.Stop();

        Assert.Contains("0 transmissions", File.ReadAllText(path));
    }

    // The pending row and the finished row share an id; only the finished one counts.
    [Fact]
    public void A_transmission_is_logged_once_even_if_its_line_arrives_twice()
    {
        var recorder = StartRecorder(out _);
        var path = recorder.FilePath!;

        recorder.Write(Line(1, text: "Contact."));
        recorder.Write(Line(1, text: "Contact."));
        recorder.Stop();

        var content = File.ReadAllText(path);
        Assert.Contains("1 transmission ", content);
    }

    [Fact]
    public void Empty_text_is_not_logged()
    {
        var recorder = StartRecorder(out _);
        var path = recorder.FilePath!;

        recorder.Write(Line(1, text: "   "));
        recorder.Stop();

        Assert.Contains("0 transmissions", File.ReadAllText(path));
    }

    [Fact]
    public void A_null_line_is_ignored()
    {
        var recorder = StartRecorder(out _);

        recorder.Write(null!);

        Assert.Equal(0, recorder.TransmissionCount);
    }

    [Fact]
    public void Writing_before_recording_starts_is_ignored()
    {
        using var recorder = new CommsRecorder();

        recorder.Write(Line(1));

        Assert.Equal(0, recorder.TransmissionCount);
    }

    [Fact]
    public void Stopping_writes_a_footer_and_releases_the_file()
    {
        var recorder = StartRecorder(out _);
        var path = recorder.FilePath!;
        recorder.Write(Line(1));

        var stopped = recorder.Stop();

        Assert.Equal(path, stopped);
        Assert.False(recorder.IsRecording);
        Assert.Contains("Session ended", File.ReadAllText(path));
        // Released, so the user can open or move it immediately.
        File.Delete(path);
    }

    [Fact]
    public void Stopping_twice_returns_nothing_the_second_time()
    {
        var recorder = StartRecorder(out _);

        Assert.NotNull(recorder.Stop());
        Assert.Null(recorder.Stop());
    }

    [Fact]
    public void The_footer_is_written_only_once()
    {
        var recorder = StartRecorder(out _);
        var path = recorder.FilePath!;

        recorder.Stop();
        recorder.Stop();

        var occurrences = File.ReadAllText(path).Split("Session ended").Length - 1;
        Assert.Equal(1, occurrences);
    }

    // Everything up to a crash must survive, so nothing may sit in a buffer.
    [Fact]
    public void Each_line_reaches_the_file_immediately()
    {
        using var recorder = StartRecorder(out _);
        var path = recorder.FilePath!;

        recorder.Write(Line(1, text: "Contact, two bandits."));

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        Assert.Contains("Contact, two bandits.", reader.ReadToEnd());
    }

    [Fact]
    public void Disposing_closes_the_file_with_its_footer()
    {
        var recorder = StartRecorder(out _);
        var path = recorder.FilePath!;
        recorder.Write(Line(1));

        recorder.Dispose();

        Assert.False(recorder.IsRecording);
        Assert.Contains("Session ended", File.ReadAllText(path));
    }

    [Fact]
    public void Disposing_twice_is_safe()
    {
        var recorder = StartRecorder(out _);

        recorder.Dispose();
        recorder.Dispose();
    }

    [Fact]
    public void A_disposed_recorder_will_not_start_again()
    {
        var recorder = StartRecorder(out _);
        recorder.Dispose();

        Assert.False(recorder.Start(_directory, "VIPER", "1.6.7", Array.Empty<RadioChannel>(), out var error));
        Assert.NotEqual("", error);
    }

    // An unwritable location must leave subtitles and audio completely alone.
    [Fact]
    public void An_unusable_directory_is_reported_instead_of_throwing()
    {
        using var recorder = new CommsRecorder();
        var blocked = Path.Combine(_directory, "blocked");
        Directory.CreateDirectory(_directory);
        File.WriteAllText(blocked, "not a directory");

        var started = recorder.Start(blocked, "VIPER", "1.6.7", Array.Empty<RadioChannel>(), out var error);

        Assert.False(started);
        Assert.NotEqual("", error);
        Assert.False(recorder.IsRecording);
        Assert.Null(recorder.FilePath);
    }

    [Fact]
    public void Writing_after_a_failed_start_is_ignored()
    {
        using var recorder = new CommsRecorder();
        var blocked = Path.Combine(_directory, "blocked");
        Directory.CreateDirectory(_directory);
        File.WriteAllText(blocked, "not a directory");
        recorder.Start(blocked, "VIPER", "1.6.7", Array.Empty<RadioChannel>(), out _);

        recorder.Write(Line(1));

        Assert.Equal(0, recorder.TransmissionCount);
    }

    [Fact]
    public void Starting_twice_keeps_the_first_file()
    {
        using var recorder = StartRecorder(out _);
        var path = recorder.FilePath;

        Assert.True(recorder.Start(_directory, "VIPER", "1.6.7", Array.Empty<RadioChannel>(), out _));

        Assert.Equal(path, recorder.FilePath);
    }
}
