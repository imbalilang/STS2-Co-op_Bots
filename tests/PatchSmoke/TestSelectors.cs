using System;
using System.Reflection;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.TestSupport;

/// <summary>
/// Game 0.114 replaced CardSelectCmd's global selector stack with
/// CardSelectorStack: one stack per player plus a static test selector used as
/// the fallback for every seat with no per-player selector. The harness tests
/// used the old global API; this wraps the static replacement and reads the
/// same private field the game consults.
/// </summary>
internal static class TestSelectors
{
    private static readonly FieldInfo TestSelectorField = typeof(CardSelectorStack)
        .GetField("_testSelector", BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(
            typeof(CardSelectorStack).FullName, "_testSelector");

    internal static ICardSelector? Current => (ICardSelector?)TestSelectorField.GetValue(null);

    internal static IDisposable Install(ICardSelector selector)
        => CardSelectorStack.SetTestSelector(selector);
}
