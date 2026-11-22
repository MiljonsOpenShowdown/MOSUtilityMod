using System;
using System.Globalization;
using System.IO;
using System.Text;
using IPA.Utilities;

namespace MOSUtilityMod
{
    /// <summary>
    /// The mod's own log file, &lt;game&gt;/Logs/MOSUtilityMod.log (the previous run's is kept as MOSUtilityMod.prev.log).
    /// BSIPA concatenates its global console printers onto every plugin logger, so nothing logged here goes through
    /// BSIPA unless the file cannot be written: then messages go to <see cref="Plugin.Log"/> at Debug level, which only
    /// reaches the console when BSIPA's ShowDebug is on. Thread-safe (main thread and socket worker); never throws.
    /// Opens on the first write; closed by <see cref="Plugin.OnExit"/>.
    /// </summary>
    internal static class ModLog
    {
        private const string FileName = "MOSUtilityMod.log";
        private const string PreviousFileName = "MOSUtilityMod.prev.log";
        private const long MaxBytes = 5 * 1024 * 1024; // a reconnect loop must not fill the disk

        private static readonly object Gate = new object();
        private static StreamWriter _writer;
        private static bool _opened; // opening was attempted (once per run: a second attempt would rotate this run's file away)
        private static bool _full;
        private static long _bytes;

        public static void Debug(string message) => Write("DEBUG", message);

        public static void Debug(Exception e) => Write("DEBUG", e?.ToString());

        public static void Info(string message) => Write("INFO", message);

        public static void Warn(string message) => Write("WARN", message);

        public static void Error(string message) => Write("ERROR", message);

        /// <summary>Flushes and closes the file; later messages go to the BSIPA fallback.</summary>
        public static void Close()
        {
            lock (Gate)
            {
                _opened = true;
                try
                {
                    _writer?.Dispose();
                }
                catch
                {
                    // nothing left to report it to
                }

                _writer = null;
            }
        }

        private static void Write(string level, string message)
        {
            try
            {
                lock (Gate)
                {
                    if (!_opened)
                    {
                        Open();
                    }

                    if (_writer == null)
                    {
                        Plugin.Log?.Debug(message);
                        return;
                    }

                    if (_full)
                    {
                        return;
                    }

                    var line = "[" + level + " @ " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "] " + message;
                    WriteLine(line);
                    if (_bytes > MaxBytes)
                    {
                        _full = true;
                        WriteLine("[WARN @ " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "] Log size limit reached; further messages are dropped.");
                    }
                }
            }
            catch (Exception e)
            {
                Fallback(level, message, e);
            }
        }

        private static void WriteLine(string line)
        {
            _writer.WriteLine(line);
            _bytes += Encoding.UTF8.GetByteCount(line) + Environment.NewLine.Length;
        }

        // Under Gate. Moves the previous run's file aside, then starts a new one; leaves _writer null when that fails
        // (e.g. a second game instance holds the file).
        private static void Open()
        {
            _opened = true;
            try
            {
                var dir = Path.Combine(UnityGame.InstallPath, "Logs");
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, FileName);
                var previous = Path.Combine(dir, PreviousFileName);
                try
                {
                    if (File.Exists(path))
                    {
                        File.Delete(previous);
                        File.Move(path, previous);
                    }
                }
                catch
                {
                    // keep going: the open below fails too if the file is locked
                }

                var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
                _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
                WriteLine("MOSUtilityMod " + typeof(ModLog).Assembly.GetName().Version.ToString(3) + " on Beat Saber " + UnityGame.GameVersion
                    + ", started " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            }
            catch (Exception e)
            {
                _writer?.Dispose();
                _writer = null;
                Plugin.Log?.Debug("Could not open the MOSUtilityMod log file; logging to BSIPA (debug) instead: " + e.Message);
            }
        }

        // A write failed mid-run (disk full, file gone): stop using the file and keep the message in BSIPA's.
        private static void Fallback(string level, string message, Exception e)
        {
            try
            {
                lock (Gate)
                {
                    try
                    {
                        _writer?.Dispose();
                    }
                    catch
                    {
                        // already broken
                    }

                    _writer = null;
                }

                Plugin.Log?.Debug("MOSUtilityMod log file write failed (" + e.Message + "); " + level + ": " + message);
            }
            catch
            {
                // never throw from a log call
            }
        }
    }
}
