using Verifiable.Contracts;

namespace DeckSim.Kernel;

/// <summary>Terra, Herald of Hope's reanimation rule (VC-3).</summary>
public static class TerraRules
{
    public const int MaxReanimatePower = 3;
    public const int ReanimateCost = 2;
    public const int TranceMill = 2;

    public static bool IsTerraLegal(CardType type, int power)
    {
        Spec.Ensures<bool>(
            result => result == (type == CardType.Creature && power <= 3),
            "VC-3: Terra returns only a creature card with power 3 or less.");

        return type == CardType.Creature && power <= MaxReanimatePower;
    }
}

/// <summary>How a cost is paid (Phase 3 and INV-3).</summary>
public static class ManaRules
{
    public const int MaxMana = 1_000;

    public static Result<ManaPayment, ManaError> Pay(int pool, int treasures, int cost)
    {
        Spec.Requires(pool >= 0 && pool <= 1_000, "The mana pool is a small non-negative count.");
        Spec.Requires(treasures >= 0 && treasures <= 1_000, "The Treasure count is a small non-negative count.");
        Spec.Requires(cost >= 0 && cost <= 1_000, "A cost is a small non-negative mana value.");
        Spec.Ensures<Result<ManaPayment, ManaError>>(
            result => result.IsSuccess == (pool + treasures >= cost),
            "A payment succeeds exactly when the pool and the Treasures together cover the cost.");
        Spec.Ensures<Result<ManaPayment, ManaError>>(
            result => result.IsSuccess || result.Error == ManaError.NotEnoughMana,
            "The only failure is NotEnoughMana.");
        Spec.Ensures<Result<ManaPayment, ManaError>>(
            result => !result.IsSuccess || (
                result.Value.PoolAfter == (cost <= pool ? pool - cost : 0)
                && result.Value.TreasuresSpent == (cost <= pool ? 0 : cost - pool)
                && result.Value.TreasuresAfter == treasures - result.Value.TreasuresSpent),
            "The pool is spent before any Treasure, and only the shortfall is paid with Treasures.");

        if (pool + treasures < cost)
        {
            return Result<ManaPayment, ManaError>.Fail(ManaError.NotEnoughMana);
        }

        if (cost <= pool)
        {
            return Result<ManaPayment, ManaError>.Ok(new ManaPayment(pool - cost, treasures, 0));
        }

        var shortfall = cost - pool;
        return Result<ManaPayment, ManaError>.Ok(new ManaPayment(0, treasures - shortfall, shortfall));
    }
}
