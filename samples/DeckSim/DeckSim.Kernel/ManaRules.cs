using Verifiable.Contracts;

namespace DeckSim.Kernel;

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
            result => !result.IsSuccess || result.Value.PoolAfter == (cost <= pool ? pool - cost : 0),
            "The pool is spent first: what is left of it is the pool less the cost, or nothing.");
        Spec.Ensures<Result<ManaPayment, ManaError>>(
            result => !result.IsSuccess || result.Value.TreasuresSpent == (cost <= pool ? 0 : cost - pool),
            "Treasures pay only the part of the cost the pool cannot cover.");
        Spec.Ensures<Result<ManaPayment, ManaError>>(
            result => !result.IsSuccess || result.Value.TreasuresAfter == treasures - result.Value.TreasuresSpent,
            "Each Treasure spent is used up.");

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
