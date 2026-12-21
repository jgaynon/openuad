using System;

namespace OpenUad.Client.Tests;

/// <summary>A tiny assertion helper: a failed check throws, which GoDotTest reports as a test failure.</summary>
public static class Check
{
    public static void That(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
