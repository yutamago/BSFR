using System;
using System.Text;

namespace BSFR
{
    // BSFR's messages: written to BSIPA's log, and the last few kept for the in-game panel. Main thread only.
    internal static class Log
    {
        private const int Kept = 6;
        private static readonly string[] s_lines = new string[Kept];
        private static int s_next;
        private static int s_count;

        internal static void Info(string message) => Add("", message, Plugin.Log.Info);

        internal static void Warn(string message) => Add("<color=#ffd040>", message, Plugin.Log.Warn);

        internal static void Error(string message) => Add("<color=#ff6050>", message, Plugin.Log.Error);

        // Oldest first.
        internal static void AppendTo(StringBuilder text)
        {
            for (int i = 0; i < s_count; i++)
            {
                text.Append(s_lines[(s_next - s_count + i + Kept) % Kept]).Append('\n');
            }
        }

        private static void Add(string color, string message, Action<string> write)
        {
            write(message);
            s_lines[s_next] = $"{color}{DateTime.Now:HH:mm:ss} {message}{(color.Length > 0 ? "</color>" : "")}";
            s_next = (s_next + 1) % Kept;
            s_count = Math.Min(s_count + 1, Kept);
        }
    }
}
