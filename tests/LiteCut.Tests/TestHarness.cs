using System.Diagnostics;

namespace LiteCut.Tests;

public static class Check
{
    public static void True(bool condition, string message)
    {
        if (!condition) throw new CheckFailedException(message);
    }

    public static void False(bool condition, string message) => True(!condition, message);

    public static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new CheckFailedException($"{message}（期望 {expected}，实际 {actual}）");
    }

    public static void NotEqual<T>(T unexpected, T actual, string message)
    {
        if (EqualityComparer<T>.Default.Equals(unexpected, actual))
            throw new CheckFailedException($"{message}（不应等于 {unexpected}）");
    }

    public static void InRange(long value, long min, long max, string message)
    {
        if (value < min || value > max)
            throw new CheckFailedException($"{message}（{value} 不在 [{min}, {max}]）");
    }

    public static void Contains(string text, string fragment, string message)
    {
        if (!text.Contains(fragment, StringComparison.Ordinal))
            throw new CheckFailedException($"{message}（“{fragment}” 不在文本中）");
    }

    public static T Throws<T>(Action action, string message) where T : Exception
    {
        try
        {
            action();
        }
        catch (T ex)
        {
            return ex;
        }
        catch (Exception ex)
        {
            throw new CheckFailedException($"{message}（抛出了 {ex.GetType().Name} 而不是 {typeof(T).Name}）");
        }

        throw new CheckFailedException($"{message}（没有抛出 {typeof(T).Name}）");
    }
}

public sealed class CheckFailedException(string message) : Exception(message);

public static class TestRunner
{
    private sealed record Entry(string Name, Action Body);

    private static readonly List<Entry> Tests = new();
    private static readonly List<string> Failures = new();

    public static void Add(string name, Action body) => Tests.Add(new Entry(name, body));

    public static int Run(string? filter = null)
    {
        var watch = Stopwatch.StartNew();
        var passed = 0;
        var failed = 0;
        foreach (var (name, body) in Tests)
        {
            if (filter is not null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            var sw = Stopwatch.StartNew();
            try
            {
                body();
                passed++;
                Console.WriteLine($"  PASS  {name} ({sw.ElapsedMilliseconds} ms)");
            }
            catch (Exception ex)
            {
                failed++;
                var detail = ex is CheckFailedException ? ex.Message : ex.ToString();
                Failures.Add($"{name}: {detail}");
                Console.WriteLine($"  FAIL  {name} ({sw.ElapsedMilliseconds} ms)");
                Console.WriteLine("        " + detail.Replace("\n", "\n        "));
            }
        }

        watch.Stop();
        Console.WriteLine();
        Console.WriteLine($"测试: {passed + failed}，通过 {passed}，失败 {failed}，用时 {watch.Elapsed.TotalSeconds:0.0}s");
        if (failed > 0)
        {
            Console.WriteLine("失败列表：");
            foreach (var failure in Failures) Console.WriteLine("  - " + failure);
            return 1;
        }

        return 0;
    }

    public static int Count => Tests.Count;
}
