using System.Collections.Immutable;
using Verifiable.Contracts;

namespace DeckSim.Kernel;

/// <summary>
/// The scoring axioms of section 4, in exact integers.
/// A pillar score is a fraction in [0, 1] stored in thousandths ("milli").
/// Damage is stored in tenths, so the evasion multiplier 1.4 stays exact (14 tenths per point of power).
/// </summary>
public static class Scoring
{
    public const int Scale = 1_000;
    public const int LethalTenths = 400;
    public const int EvasiveTenthsPerPower = 14;
    public const int PlainTenthsPerPower = 10;
    public const long SynergyHalfPointMilli = 25_000L;

    /// <summary>TTK_40: the first turn whose cumulative pressure reaches lethal, or turns + 1.</summary>
    public static int TurnToKill(ImmutableArray<int> cumulativeTenths, int lethalTenths)
    {
        Spec.Requires(!cumulativeTenths.IsDefault, "The pressure history is a real array.");
        Spec.Requires(cumulativeTenths.Length >= 1 && cumulativeTenths.Length <= 20, "A trial runs 1 to 20 turns.");
        Spec.Requires(lethalTenths >= 1, "Lethal is a positive amount of damage.");
        Spec.Ensures<int>(
            result => result >= 1 && result <= cumulativeTenths.Length + 1,
            "TTK is a turn number, or one past the last turn when the deck never reaches lethal.");
        Spec.Ensures<int>(
            result => Spec.ForAll(0, result - 1, k => cumulativeTenths[k] < lethalTenths),
            "No earlier turn reached lethal.");
        Spec.Ensures<int>(
            result => result == cumulativeTenths.Length + 1 || cumulativeTenths[result - 1] >= lethalTenths,
            "A TTK inside the trial is a turn that reached lethal.");

        var i = 0;
        while (i < cumulativeTenths.Length)
        {
            Spec.LoopInvariant(
                i >= 0 && i <= cumulativeTenths.Length && Spec.ForAll(0, i, k => cumulativeTenths[k] < lethalTenths),
                "Every turn checked so far stayed below lethal.");
            Spec.Decreases(cumulativeTenths.Length - i, "One turn is checked on each pass.");

            if (cumulativeTenths[i] >= lethalTenths)
            {
                return i + 1;
            }

            i = i + 1;
        }

        return cumulativeTenths.Length + 1;
    }

    /// <summary>
    /// S_close: half for speed (how early TTK lands) and half for reach (final pressure as a share of lethal).
    /// </summary>
    public static int CloseoutMilli(int turnToKill, int finalPressureTenths, int lethalTenths, int maxTurns)
    {
        Spec.Requires(maxTurns >= 1 && maxTurns <= 20, "A trial runs 1 to 20 turns.");
        Spec.Requires(turnToKill >= 1 && turnToKill <= maxTurns + 1, "TTK is a turn number or one past the last turn.");
        Spec.Requires(lethalTenths >= 1 && lethalTenths <= 100_000, "Lethal is a positive, bounded amount of damage.");
        Spec.Requires(finalPressureTenths >= 0 && finalPressureTenths <= 1_000_000, "Pressure is non-negative and bounded.");
        Spec.Requires(
            (turnToKill <= maxTurns) == (finalPressureTenths >= lethalTenths),
            "Pressure only grows, so the deck reached lethal in the trial exactly when its final pressure is lethal.");
        Spec.Ensures<int>(result => result >= 0 && result <= 1_000, "S_close is a fraction in [0, 1].");
        Spec.Ensures<int>(
            result => Spec.Implies(finalPressureTenths == 0, result == 0),
            "VC-4: a deck that deals no damage has zero closing power.");
        Spec.Ensures<int>(
            result => result == (500 * (maxTurns + 1 - turnToKill)) / maxTurns
                + (500 * (finalPressureTenths < lethalTenths ? finalPressureTenths : lethalTenths)) / lethalTenths,
            "S_close is speed plus reach, each worth at most one half.");

        var speed = (500 * (maxTurns + 1 - turnToKill)) / maxTurns;
        var reached = finalPressureTenths < lethalTenths ? finalPressureTenths : lethalTenths;
        var reach = (500 * reached) / lethalTenths;
        return speed + reach;
    }

    /// <summary>S_int: the mean resilience of the disruption checks faced; 1 when none were faced.</summary>
    public static int ResilienceMilli(int resilienceSumMilli, int checks)
    {
        Spec.Requires(checks >= 0 && checks <= 1_000, "A trial faces a bounded number of checks.");
        Spec.Requires(
            resilienceSumMilli >= 0 && resilienceSumMilli <= 1_000 * checks,
            "Each check scores between 0 and 1.");
        Spec.Ensures<int>(result => result >= 0 && result <= 1_000, "S_int is a fraction in [0, 1].");
        Spec.Ensures<int>(
            result => result == (checks == 0 ? 1_000 : resilienceSumMilli / checks),
            "S_int is the mean score of the checks, and 1 when the trial faced none.");

        if (checks == 0)
        {
            return Scale;
        }

        return resilienceSumMilli / checks;
    }

    /// <summary>
    /// Normalised S_syn: raw synergy points squashed into [0, 1), worth one half at 25 points.
    /// A negative raw score (dead draws outweigh synergy) counts as zero.
    /// </summary>
    public static int SynergyMilli(long rawMilli)
    {
        Spec.Requires(
            rawMilli >= -1_000_000_000L && rawMilli <= 1_000_000_000L,
            "Raw synergy is bounded so the scaled value fits a long.");
        Spec.Ensures<int>(result => result >= 0 && result < 1_000, "Normalised synergy is a fraction in [0, 1).");
        Spec.Ensures<int>(
            result => Spec.Implies(rawMilli <= 0L, result == 0),
            "No net synergy scores zero.");
        Spec.Ensures<int>(
            result => Spec.Implies(rawMilli > 0L, (long)result == (1_000L * rawMilli) / (rawMilli + 25_000L)),
            "Positive synergy is raw / (raw + 25 points).");

        if (rawMilli <= 0L)
        {
            return 0;
        }

        var scaled = (1_000L * rawMilli) / (rawMilli + SynergyHalfPointMilli);
        return (int)scaled;
    }

    /// <summary>
    /// The anti-cantrip-trap composite F (section 4.4): the product of the three pillars, in thousandths.
    /// </summary>
    public static int FitnessMilli(int synergyMilli, int closeoutMilli, int resilienceMilli)
    {
        Spec.Requires(synergyMilli >= 0 && synergyMilli <= 1_000, "S_syn is a fraction in [0, 1].");
        Spec.Requires(closeoutMilli >= 0 && closeoutMilli <= 1_000, "S_close is a fraction in [0, 1].");
        Spec.Requires(resilienceMilli >= 0 && resilienceMilli <= 1_000, "S_int is a fraction in [0, 1].");
        Spec.Ensures<int>(result => result >= 0 && result <= 1_000, "F is a fraction in [0, 1].");
        Spec.Ensures<int>(
            result => Spec.Implies(closeoutMilli == 0 || resilienceMilli == 0 || synergyMilli == 0, result == 0),
            "VC-4: a deck with no closing power, no resilience or no synergy has zero fitness.");
        Spec.Ensures<int>(
            result => result == ((synergyMilli * closeoutMilli) / 1_000 * resilienceMilli) / 1_000,
            "F multiplies the three pillars, rounding down after each product.");

        var synergyTimesClose = (synergyMilli * closeoutMilli) / Scale;
        return (synergyTimesClose * resilienceMilli) / Scale;
    }
}
