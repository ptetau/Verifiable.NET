using System;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace InventoryPricing;

public static class PricingEngine
{
    [CheckedArithmetic]
    public static Result<StockCount, PricingError> TryDeductStock(
        StockCount current,
        OrderQuantity requested)
    {
        Spec.Ensures<Result<StockCount, PricingError>>(
            result => !result.IsSuccess || result.Value == current - requested,
            "Deducting requested units reduces stock by the exact quantity without underflow.");
        Spec.Ensures<Result<StockCount, PricingError>>(
            result => result.IsSuccess == (current >= requested),
            "The deduction succeeds exactly when stock covers the requested quantity.");
        Spec.Ensures<Result<StockCount, PricingError>>(
            result => result.IsSuccess || result.Error == PricingError.InsufficientStock,
            "The only failure is InsufficientStock.");

        if (current < requested)
        {
            return Result<StockCount, PricingError>.Fail(PricingError.InsufficientStock);
        }

        return Result<StockCount, PricingError>.Ok(StockCount.From(current - requested));
    }

    [CheckedArithmetic]
    public static Result<StockCount, PricingError> TryAddStock(
        StockCount current,
        OrderQuantity added)
    {
        Spec.Ensures<Result<StockCount, PricingError>>(
            result => !result.IsSuccess || result.Value == current + added,
            "Adding units increases stock up to 1,000,000 without 32-bit overflow.");
        Spec.Ensures<Result<StockCount, PricingError>>(
            result => result.IsSuccess == (current + added <= 1_000_000),
            "The addition succeeds exactly when the new stock stays within the 1,000,000 capacity.");
        Spec.Ensures<Result<StockCount, PricingError>>(
            result => result.IsSuccess || result.Error == PricingError.CapacityExceeded,
            "The only failure is CapacityExceeded.");

        if (current > 1_000_000 - added)
        {
            return Result<StockCount, PricingError>.Fail(PricingError.CapacityExceeded);
        }

        return Result<StockCount, PricingError>.Ok(StockCount.From(current + added));
    }

    [InboundPort]
    public static Result<WarehouseInventory, PricingError> ReserveStock(
        WarehouseInventory inventory,
        WarehouseBin bin,
        OrderQuantity requested)
    {
        Spec.Ensures<Result<WarehouseInventory, PricingError>>(
            result => !result.IsSuccess || (
                result.Value.Stock.ContainsKey(bin) &&
                inventory.Stock.ContainsKey(bin) &&
                result.Value.Stock[bin] == inventory.Stock[bin] - requested),
            "Reserving stock strictly decreases only the requested bin by the exact quantity.");
        Spec.Ensures<Result<WarehouseInventory, PricingError>>(
            result => result.IsSuccess == (inventory.Stock.ContainsKey(bin) && inventory.Stock[bin] >= requested),
            "A reservation succeeds exactly when the bin is tracked and holds at least the requested quantity.");
        Spec.Ensures<Result<WarehouseInventory, PricingError>>(
            result => result.IsSuccess
                || (!inventory.Stock.ContainsKey(bin) && result.Error == PricingError.BinNotTracked)
                || (inventory.Stock.ContainsKey(bin) && result.Error == PricingError.InsufficientStock),
            "A failed reservation reports BinNotTracked for an unknown bin and InsufficientStock otherwise.");

        if (!inventory.Stock.ContainsKey(bin))
        {
            return Result<WarehouseInventory, PricingError>.Fail(PricingError.BinNotTracked);
        }

        var current = inventory.Stock[bin];
        var nextStock = TryDeductStock(current, requested);
        if (!nextStock.IsSuccess)
        {
            return Result<WarehouseInventory, PricingError>.Fail(nextStock.Error);
        }

        return Result<WarehouseInventory, PricingError>.Ok(
            inventory with { Stock = inventory.Stock.SetItem(bin, nextStock.Value) });
    }

    [InboundPort]
    public static Result<WarehouseInventory, PricingError> RestockBin(
        WarehouseInventory inventory,
        WarehouseBin bin,
        OrderQuantity added)
    {
        var existing = inventory.Stock.ContainsKey(bin) ? inventory.Stock[bin] : StockCount.From(0);
        var nextStock = TryAddStock(existing, added);
        if (!nextStock.IsSuccess)
        {
            return Result<WarehouseInventory, PricingError>.Fail(nextStock.Error);
        }

        return Result<WarehouseInventory, PricingError>.Ok(
            inventory with { Stock = inventory.Stock.SetItem(bin, nextStock.Value) });
    }

    [CheckedArithmetic]
    public static int CombineQuantities(OrderQuantity a, OrderQuantity b)
    {
        Spec.Ensures<int>(
            result => result == a + b && result >= 2 && result <= 20_000,
            "Combining two order quantities never overflows a 32-bit int.");

        return a + b;
    }

    public static long CalculateLineSubtotal(PriceCents unitPrice, OrderQuantity quantity)
    {
        Spec.Ensures<long>(
            result => result >= 0L && result <= 1_000_000_000_000L,
            "Line subtotals are non-negative cents, at most $1,000,000 x 10,000 units.");
        Spec.Ensures<long>(
            result => result == unitPrice.Value * quantity.Value,
            "A line subtotal is exactly the unit price in cents times the quantity.");

        return unitPrice.Value * quantity.Value;
    }

    public static long ComputeBasisPointsShare(long amountCents, BasisPoints rateBps)
    {
        Spec.Requires(
            amountCents >= 0L && amountCents <= 922_337_203_685_477L,
            "Percentage shares apply only to non-negative amounts small enough that amount x 10,000 fits a long.");
        Spec.Ensures<long>(
            result => result >= 0L && result <= amountCents,
            "A basis-point share (0% to 100%) is non-negative and never exceeds the base amount.");
        Spec.Ensures<long>(
            result => result == (amountCents * rateBps.Value) / 10_000L,
            "The share is amount x rate / 10,000, rounded down to whole cents.");

        return (amountCents * rateBps.Value) / 10_000L;
    }

    [InboundPort]
    public static Result<PriceBreakdown, PricingError> PriceCart(
        ImmutableList<CartLine> lines,
        BasisPoints discountBps,
        BasisPoints taxBps)
    {
        if (lines.Count == 0)
        {
            return Result<PriceBreakdown, PricingError>.Fail(PricingError.EmptyCart);
        }

        if (lines.Count > 100)
        {
            return Result<PriceBreakdown, PricingError>.Fail(PricingError.CartTooLarge);
        }

        long subtotal = 0L;
        var i = 0;

        while (i < lines.Count)
        {
            Spec.LoopInvariant(
                i >= 0 && i <= lines.Count && subtotal >= 0L && subtotal <= i * 1_000_000_000_000L,
                "Running subtotal stays non-negative and grows by at most one maximum line subtotal per item.");
            Spec.Decreases(lines.Count - i, "Remaining cart lines shrink by one on each iteration.");

            var line = lines[i];
            subtotal = subtotal + CalculateLineSubtotal(line.UnitPrice, line.Quantity);
            i = i + 1;
        }

        var discount = ComputeBasisPointsShare(subtotal, discountBps);
        var discountedSubtotal = subtotal - discount;
        var tax = ComputeBasisPointsShare(discountedSubtotal, taxBps);
        var grandTotal = discountedSubtotal + tax;

        return Result<PriceBreakdown, PricingError>.Ok(
            new PriceBreakdown(subtotal, discount, tax, grandTotal));
    }

    [Unverifiable]
    public static bool TryReadBinStockFast(ReadOnlySpan<int> binSnapshot, WarehouseBin bin, out int count)
    {
        if (binSnapshot.Length < WarehouseBin.UpperBoundExclusive)
        {
            count = 0;
            return false;
        }

        count = bin.ReadUnchecked(binSnapshot);
        return true;
    }
}
