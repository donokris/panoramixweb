using System.Reflection;

namespace Panoramix.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute : Attribute;

public sealed class AssertFailed(string message) : Exception(message);

/// <summary>Aserciones minimas. Se usa un corredor propio porque el entorno no tiene acceso a NuGet (xUnit).</summary>
public static class Assert
{
    public static void Equal<T>(T expected, T actual, string? what = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new AssertFailed($"{what ?? "valor"}: se esperaba <{expected}> y llego <{actual}>");
    }

    public static void Near(double expected, double actual, string? what = null, double tolerance = 1e-9)
    {
        if (Math.Abs(expected - actual) > tolerance)
            throw new AssertFailed($"{what ?? "valor"}: se esperaba <{expected}> y llego <{actual}>");
    }

    public static void True(bool condition, string what)
    {
        if (!condition) throw new AssertFailed(what);
    }

    public static T NotNull<T>(T? value, string what) where T : class =>
        value ?? throw new AssertFailed($"{what}: llego null");
}

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var filter = args.FirstOrDefault();
        var tests = typeof(Program).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(m => m.GetCustomAttribute<TestAttribute>() is not null)
            .Where(m => filter is null || $"{m.DeclaringType!.Name}.{m.Name}".Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.DeclaringType!.Name).ThenBy(m => m.Name)
            .ToList();

        int passed = 0, failed = 0;
        foreach (var test in tests)
        {
            var name = $"{test.DeclaringType!.Name}.{test.Name}";
            try
            {
                var result = test.Invoke(null, null);
                if (result is Task task) await task;
                passed++;
                Console.WriteLine($"  OK    {name}");
            }
            catch (Exception ex)
            {
                failed++;
                var inner = ex is TargetInvocationException { InnerException: { } ie } ? ie : ex;
                Console.WriteLine($"  FALLA {name}\n        {inner.Message}");
                if (inner is not AssertFailed) Console.WriteLine(inner.StackTrace);
            }
        }
        Console.WriteLine($"\n{passed} correctas, {failed} con falla, {tests.Count} en total");
        return failed == 0 ? 0 : 1;
    }
}
