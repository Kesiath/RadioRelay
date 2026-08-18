using System;
using System.Collections.Generic;
using System.Linq;

namespace RadioRelay.Client.Transcription
{
    /// <summary>
    /// One downloadable Whisper model, identified by the tier id stored in settings.
    /// </summary>
    /// <param name="Id">Stable settings value; never localise or rename.</param>
    /// <param name="DisplayName">Label shown in the setup dialog.</param>
    /// <param name="Summary">One-line speed/accuracy trade-off for the dialog.</param>
    /// <param name="FileName">ggml file name, also the name on disk.</param>
    /// <param name="SizeBytes">Exact published size; a mismatch fails the download.</param>
    /// <param name="Sha256">Lowercase hex digest of the published file.</param>
    public sealed record WhisperModelTier(
        string Id,
        string DisplayName,
        string Summary,
        string FileName,
        long SizeBytes,
        string Sha256)
    {
        public string DownloadUrl =>
            $"{WhisperModelCatalog.BaseUrl}/{WhisperModelCatalog.PinnedCommit}/{FileName}";

        /// <summary>Rounded size for UI text, e.g. "141 MB".</summary>
        public string SizeText => $"{SizeBytes / (1024d * 1024d):0} MB";
    }

    /// <summary>
    /// The Whisper models RadioRelay offers, with the digests used to prove a
    /// download arrived intact before it is handed to a native library.
    /// </summary>
    public static class WhisperModelCatalog
    {
        // ggerganov/whisper.cpp, not ggml-org/whisper.cpp: the latter returns 401.
        public const string BaseUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve";

        // Pinned to a commit rather than main so the digests below stay meaningful.
        // Hugging Face serves /resolve/<sha>/<file> for any reachable commit.
        public const string PinnedCommit = "5359861c739e955e79d9a303bcbc70fb988958b1";

        public const string TinyEnglishId = "tiny.en";
        public const string BaseEnglishId = "base.en";
        public const string SmallEnglishId = "small.en";

        /// <summary>
        /// Balances accuracy against the CPU budget of a machine also running a game.
        /// </summary>
        public const string DefaultId = BaseEnglishId;

        private static readonly WhisperModelTier[] TiersInternal =
        {
            new(TinyEnglishId,
                "Tiny (English)",
                "Fastest, lowest CPU. Struggles with callsigns and heavy accents.",
                "ggml-tiny.en.bin",
                77_704_715L,
                "921e4cf8686fdd993dcd081a5da5b6c365bfde1162e72b08d75ac75289920b1f"),
            new(BaseEnglishId,
                "Base (English)",
                "Recommended. Good accuracy at a modest CPU cost.",
                "ggml-base.en.bin",
                147_964_211L,
                "a03779c86df3323075f5e796cb2ce5029f00ec8869eee3fdfb897afe36c6d002"),
            new(SmallEnglishId,
                "Small (English)",
                "Best accuracy, noticeably heavier. Prefer a spare core or two.",
                "ggml-small.en.bin",
                487_614_201L,
                "c6138d6d58ecc8322097e0f987c32f1be8bb0a18532a3f88f734d1bbf9c41e5d")
        };

        public static IReadOnlyList<WhisperModelTier> Tiers => TiersInternal;

        public static WhisperModelTier Default => Find(DefaultId)!;

        /// <summary>Returns the tier for an id, or null when settings hold an unknown value.</summary>
        public static WhisperModelTier? Find(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            return TiersInternal.FirstOrDefault(
                t => string.Equals(t.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Falls back to <see cref="Default"/> so an edited settings file cannot break startup.</summary>
        public static WhisperModelTier Resolve(string? id) => Find(id) ?? Default;
    }
}
