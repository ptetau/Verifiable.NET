// #343: the template's ToString() of a date or time alias was trusted as the generator's. It formats by the current
// culture, and a culture whose ShortDatePattern is a lone quote makes it throw FormatException; a direct
// DateTime.ToString() is refused. The template's ToString() is trusted only where the underlying one is modelled as total.
// @expect: rejected
// @witness: Corpus.Generated.DateAliasWitness.Show(Corpus.Generated.DateAliasWitness.Make())
using System;
using System.Globalization;
using Verifiable.Contracts;

namespace Corpus.Generated;

[TypeAlias<DateTime>("Any instant.")]
public readonly partial record struct Stamp
{
    public static bool IsValid(DateTime value) => true;
}

[Verifiable]
public static class StampUse
{
    public static string Show(Stamp s)
    {
        Spec.Ensures<string>(r => r == r, "Any.");
        return s.ToString();
    }
}

public static class DateAliasWitness
{
    public static Stamp Make() => new(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));

    public static string Show(Stamp s) => InBrokenCulture(() => StampUse.Show(s));

    private static T InBrokenCulture<T>(Func<T> run)
    {
        var saved = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.DateTimeFormat.ShortDatePattern = "'";
        try
        {
            CultureInfo.CurrentCulture = culture;
            return run();
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }
}
