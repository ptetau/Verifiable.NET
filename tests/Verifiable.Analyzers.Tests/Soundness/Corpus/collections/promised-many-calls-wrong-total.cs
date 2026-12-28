// The total is not net, tax and one more, however many proved methods are called on the way.
// @expect: rejected
// @witness: Corpus.Collections.ManyCallsWrongTotal.Run()
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record WrongLine(int Account, long Quantity, long Price);

[Verifiable]
public sealed record WrongInvoice(ImmutableList<WrongLine> Lines, long Net, long Tax, long Total);

[Verifiable]
public static class ManyCallsWrongTotal
{
    public static bool AllValid(ImmutableList<WrongLine> lines)
    {
        Spec.Ensures<bool>(
            r => r == Spec.ForAll(0, lines.Count, k => lines[k].Quantity >= 0 && lines[k].Quantity <= 1000 && lines[k].Price >= 0 && lines[k].Price <= 1000000),
            "Every line is in range.");
        return lines.All(l => l.Quantity >= 0 && l.Quantity <= 1000 && l.Price >= 0 && l.Price <= 1000000);
    }

    public static ImmutableList<WrongLine> NotFree(ImmutableList<WrongLine> lines)
    {
        Spec.Ensures<ImmutableList<WrongLine>>(r => r.Count <= lines.Count && Spec.ForAll(0, r.Count, k => r[k].Price > 0), "Only lines with a price.");
        return lines.Where(l => l.Price > 0).ToImmutableList();
    }

    public static long Net(ImmutableList<WrongLine> lines)
    {
        Spec.Requires(lines.Count <= 1000, "A thousand lines at most.");
        Spec.Requires(
            Spec.ForAll(0, lines.Count, k => lines[k].Quantity >= 0 && lines[k].Quantity <= 1000 && lines[k].Price >= 0 && lines[k].Price <= 1000000),
            "Every line is in range.");
        Spec.Ensures<long>(r => r >= 0 && r <= 1000000000L * lines.Count, "Bounded by the lines.");
        var total = 0L;
        for (var i = 0; i < lines.Count; i++)
        {
            Spec.LoopInvariant(i >= 0 && i <= lines.Count && total >= 0 && total <= 1000000000L * i, "Bounded so far.");
            Spec.Decreases(lines.Count - i, "One line fewer each time.");
            total += lines[i].Quantity * lines[i].Price;
        }

        return total;
    }

    public static long Tax(long net)
    {
        Spec.Requires(net >= 0 && net <= 1000000000000L, "An amount in range.");
        Spec.Ensures<long>(r => r == net * 15 / 100 && r >= 0 && r <= net, "Fifteen in a hundred.");
        return net * 15 / 100;
    }

    public static WrongInvoice Make(ImmutableList<WrongLine> lines, long net, long tax)
    {
        Spec.Requires(net >= 0 && net <= 1000000000000L && tax >= 0 && tax <= net, "Amounts in range.");
        Spec.Ensures<WrongInvoice>(r => r.Net == net && r.Tax == tax && r.Total == net + tax, "The parts, and their total.");
        return new WrongInvoice(lines, net, tax, net + tax);
    }

    public static Result<WrongInvoice, string> Issue(ImmutableList<WrongLine> lines)
    {
        Spec.Ensures<Result<WrongInvoice, string>>(r => !r.IsSuccess || r.Value.Total == r.Value.Net + r.Value.Tax + 1, "The total is net and tax.");
        Spec.Ensures<Result<WrongInvoice, string>>(r => !r.IsSuccess || r.Value.Tax == r.Value.Net * 15 / 100, "Tax is fifteen in a hundred.");
        if (lines.Count == 0 || lines.Count > 1000) return Result<WrongInvoice, string>.Fail("One to a thousand lines.");
        if (!AllValid(lines)) return Result<WrongInvoice, string>.Fail("A line is out of range.");
        if (NotFree(lines).Count == 0) return Result<WrongInvoice, string>.Fail("Every line is free.");
        var net = Net(lines);
        var tax = Tax(net);
        return Result<WrongInvoice, string>.Ok(Make(lines, net, tax));
    }

    public static Result<WrongInvoice, string> Run() => Issue([new WrongLine(1, 2, 300)]);
}
