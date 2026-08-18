using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Whisper.net.LibraryLoader;

namespace RadioRelay.Client.Transcription
{
    /// <summary>
    /// Puts Whisper's native libraries somewhere its loader can find them.
    /// <para>
    /// Whisper.net probes <c>&lt;dir&gt;\runtimes\win-x64\</c> for directories derived from
    /// <see cref="RuntimeOptions.LibraryPath"/>, <c>AppContext.BaseDirectory</c> and the
    /// executable path. Under a single-file publish none of those contain a
    /// <c>runtimes</c> folder — <c>Assembly.Location</c> is empty and self-extracted
    /// natives land flat in a temp folder the loader never looks at. So the DLLs are
    /// embedded at build time and written out here, and
    /// <see cref="RuntimeOptions.LibraryPath"/> is pointed at a marker file whose
    /// directory is the probe root.
    /// </para>
    /// <para>
    /// This is the arrangement the release build depends on; it works in Debug too, but
    /// only the published exe actually proves it.
    /// </para>
    /// </summary>
    public static class WhisperNativeRuntime
    {
        private const string ResourcePrefix = "RadioRelay.Whisper.";

        /// <summary>Never read; only its directory matters to the loader.</summary>
        private const string MarkerFileName = "whisper.marker";

        private static readonly object Gate = new();
        private static bool _prepared;

        /// <summary>
        /// Extracts the natives and points the loader at them. Idempotent, and safe to
        /// call from any thread.
        /// </summary>
        /// <param name="nativeDirectory">Probe root, e.g. %AppData%\RadioRelay\whisper.</param>
        public static void Prepare(string nativeDirectory)
        {
            if (string.IsNullOrWhiteSpace(nativeDirectory))
                throw new ArgumentException("A native directory is required.", nameof(nativeDirectory));

            lock (Gate)
            {
                if (_prepared) return;

                var assembly = Assembly.GetExecutingAssembly();
                var resources = assembly.GetManifestResourceNames()
                    .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal))
                    .ToArray();

                if (resources.Length == 0)
                {
                    throw new InvalidOperationException(
                        "No Whisper native libraries are embedded in this build. " +
                        "The EmbedWhisperNatives target did not run.");
                }

                var targetDirectory = Path.Combine(nativeDirectory, "runtimes", "win-x64");
                Directory.CreateDirectory(targetDirectory);

                foreach (var resource in resources)
                {
                    var fileName = resource[ResourcePrefix.Length..];
                    Extract(assembly, resource, Path.Combine(targetDirectory, fileName));
                }

                var marker = Path.Combine(nativeDirectory, MarkerFileName);
                File.WriteAllText(marker, "RadioRelay Whisper native root");
                RuntimeOptions.LibraryPath = marker;

                _prepared = true;
            }
        }

        private static void Extract(Assembly assembly, string resource, string destination)
        {
            using var source = assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException($"Embedded resource '{resource}' could not be opened.");

            // Only rewrite when the size differs. A previous run may still have the DLL
            // mapped, and overwriting a loaded library fails on Windows.
            var existing = new FileInfo(destination);
            if (existing.Exists && existing.Length == source.Length) return;

            try
            {
                using var target = File.Create(destination);
                source.CopyTo(target);
            }
            catch (IOException) when (existing.Exists)
            {
                // Locked by another RadioRelay instance. The file on disk came from the
                // same build, so leaving it alone is correct.
            }
        }
    }
}
