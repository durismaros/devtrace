namespace DevTrace.Util;

static class Log
{
    static readonly object Gate = new();
    static string Ts => DateTime.Now.ToString("HH:mm:ss");

    public static void Info(string message) => Write(message, null, Console.Out);
    public static void Step(string message) => Write($"== {message}", ConsoleColor.Cyan, Console.Out);
    public static void Warn(string message) => Write($"WARN  {message}", ConsoleColor.Yellow, Console.Out);
    public static void Error(string message) => Write($"ERROR {message}", ConsoleColor.Red, Console.Error);

    /// <summary>Single-line progress that overwrites itself on a terminal and is throttled when output is redirected.</summary>
    public static void Progress(string label, int done, int total)
    {
        if (Console.IsOutputRedirected)
        {
            if (total > 0 && (done == total || done % Math.Max(1, total / 5) == 0)) Info($"{label}: {done:N0}/{total:N0}");
            return;
        }
        lock (Gate)
        {
            Console.Write($"\r  {label}: {done:N0}/{total:N0}        ");
            if (done >= total) Console.WriteLine();
        }
    }

    /// <summary>Running count with no known total (e.g. downloading a history of unknown length).</summary>
    public static void Counter(string label, int count, bool finished)
    {
        if (Console.IsOutputRedirected)
        {
            if (finished || count % 2000 < 100) Info($"{label}: {count:N0}{(finished ? " (done)" : "")}");
            return;
        }
        lock (Gate)
        {
            Console.Write($"\r  {label}: {count:N0}{(finished ? " (done)" : "")}        ");
            if (finished) Console.WriteLine();
        }
    }

    static void Write(string message, ConsoleColor? color, TextWriter writer)
    {
        lock (Gate)
        {
            if (color is { } c) Console.ForegroundColor = c;
            writer.WriteLine($"[{Ts}] {message}");
            if (color is not null) Console.ResetColor();
        }
    }
}
