using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers;

// The two searches of a type's parts that a hand-off makes (#409). Each follows the parts of a type along a path, and
// keeps what it found for a type, so that a type that is met by many routes is followed once. A result that a type higher
// on the path cut short holds on that path only, so it is not kept. Each search stops after VisitLimit types and then
// answers the deepest it can, which asks for more checks and never for fewer.
internal static class CageTypeSearch
{
    /// <summary>How many types one search follows before it gives up.</summary>
    internal const int VisitLimit = 20_000;

    /// <summary>
    /// How far <see cref="TypeParameters"/> follows a declared type. Only a generic type that holds ever larger
    /// constructions of itself has no end, and it ends here.
    /// </summary>
    internal const int DepthLimit = 64;

    /// <summary>How deep in a value of a type a reader meets a value of a type parameter, or -1.</summary>
    internal sealed class TypeParameters(CageEntrySettings settings)
    {
        private readonly Dictionary<ITypeSymbol, int> _found = [with(SymbolEqualityComparer.Default)];
        private readonly Dictionary<ITypeSymbol, int> _path = [with(SymbolEqualityComparer.Default)];
        private bool _gaveUp;

        /// <summary>How many types the parts of were followed.</summary>
        public int Visits { get; private set; }

        public int Depth(ITypeSymbol type)
        {
            var deepest = Walk(type).Deepest;
            return _gaveUp ? DepthLimit : deepest;
        }

        // Cut: the highest place on the path that cut the walk short, int.MaxValue for none.
        private (int Deepest, int Cut) Walk(ITypeSymbol type)
        {
            if (type is ITypeParameterSymbol) return (0, int.MaxValue);
            if (!Mentions(type)) return (-1, int.MaxValue);
            var at = _path.Count;
            if (Answered(type, at) is { } answer) return answer;

            Visits++;
            _path[type] = at;
            var (deepest, cut) = WalkParts(type);
            _path.Remove(type);
            if (cut < at) return (deepest, cut);
            _found[type] = deepest;
            return (deepest, int.MaxValue);
        }

        /// <summary>The answer for <paramref name="type"/>, met <paramref name="at"/> parts down, where its parts are not to be followed.</summary>
        private (int Deepest, int Cut)? Answered(ITypeSymbol type, int at)
        {
            // A type that goes on past the search is taken to hold one there, so that everything down to there is checked.
            if (at == DepthLimit) return (0, int.MaxValue);
            if (_found.TryGetValue(type, out var known)) return (known, int.MaxValue);
            if (_path.TryGetValue(type, out var above)) return (-1, above);
            if (Visits < VisitLimit) return null;

            _gaveUp = true;
            return (-1, int.MaxValue);
        }

        private (int Deepest, int Cut) WalkParts(ITypeSymbol type)
        {
            var deepest = -1;
            var cut = int.MaxValue;
            foreach (var part in CageEntryContract.Describe(type, settings).Parts)
            {
                var (below, cutBelow) = Walk(part.Type);
                if (below >= 0) deepest = Math.Max(deepest, below + 1);
                cut = Math.Min(cut, cutBelow);
            }

            return (deepest, cut);
        }

        /// <summary>Whether <paramref name="type"/> names a type parameter, itself or in its type arguments or those of a type around it.</summary>
        private static bool Mentions(ITypeSymbol type) => type switch
        {
            ITypeParameterSymbol => true,
            IArrayTypeSymbol array => Mentions(array.ElementType),
            INamedTypeSymbol named => named.TypeArguments.Any(Mentions) || (named.ContainingType is { } around && Mentions(around)),
            _ => false,
        };
    }

    /// <summary>The walk of <see cref="CageEntryContract.DeepestReferenceFact"/> below a value.</summary>
    internal sealed class ReferenceFacts(CageEntrySettings settings)
    {
        // What is assumed of a type depends on the nullable annotations of its parts, so both count them.
        private readonly Dictionary<(ITypeSymbol, int), int> _found = [with(new WithinBudget())];
        private readonly Dictionary<ITypeSymbol, int> _path = [with(SymbolEqualityComparer.IncludeNullability)];

        /// <summary>How many types the parts of were followed.</summary>
        public int Visits { get; private set; }

        public int Below(ITypeSymbol type, int budget)
        {
            _path[type] = 0;
            var deepest = Walk(type, budget, keepFrom: 0).Deepest;
            _path.Clear();
            return deepest;
        }

        // keepFrom: a cut at this place on the path or lower does not depend on how the type was reached.
        private (int Deepest, int Cut) Walk(ITypeSymbol type, int budget, int keepFrom)
        {
            var shape = CageEntryContract.Describe(type, settings);
            var deepest = budget >= 0 && shape.Own.Contains(CageEntryFact.NonDefaultArray) ? 0 : -1;
            if (budget <= 0 || (shape.KeptByConstructionApplies && CageEntryContract.IsEnforcedByConstruction(type, settings)))
            {
                return (deepest, int.MaxValue);
            }

            if (_found.TryGetValue((type, budget), out var known)) return (known, int.MaxValue);
            if (Visits == VisitLimit) return (budget, int.MaxValue);

            Visits++;
            var (below, cut) = WalkParts(shape, budget);
            deepest = Math.Max(deepest, below);
            if (cut < keepFrom) return (deepest, cut);
            _found[(type, budget)] = deepest;
            return (deepest, int.MaxValue);
        }

        /// <summary>How deep below the value the parts of <paramref name="shape"/> reach, -1 for none.</summary>
        private (int Deepest, int Cut) WalkParts(ValueShape shape, int budget)
        {
            var deepest = -1;
            var cut = int.MaxValue;
            foreach (var part in shape.Parts)
            {
                var (below, cutBelow) = Through(part, budget);
                if (below >= 0) deepest = Math.Max(deepest, below + 1);
                cut = Math.Min(cut, cutBelow);
            }

            return (deepest, cut);
        }

        /// <summary><see cref="Walk"/> of one part: how deep below the part, 0 for the part itself, -1 for none.</summary>
        private (int Deepest, int Cut) Through(ValuePart part, int budget)
        {
            var below = part.NonDefaultMember || (!part.AllowsNull && CageEntryContract.IsNonNull(part.Type, part.Declared)) ? 0 : -1;
            var added = !_path.TryGetValue(part.Type, out var above);
            if (!added && part.Kind == ValuePartKind.Field) return (below, above);

            var at = _path.Count;
            if (added) _path[part.Type] = at;
            var (deeper, cut) = Walk(part.Type, budget - 1, at);
            if (added) _path.Remove(part.Type);
            return (Math.Max(below, deeper), cut);
        }

        /// <summary>A type with the annotations of its parts, and the budget it was walked with.</summary>
        private sealed class WithinBudget : IEqualityComparer<(ITypeSymbol Type, int Budget)>
        {
            public bool Equals((ITypeSymbol Type, int Budget) x, (ITypeSymbol Type, int Budget) y) =>
                x.Budget == y.Budget && SymbolEqualityComparer.IncludeNullability.Equals(x.Type, y.Type);

            public int GetHashCode((ITypeSymbol Type, int Budget) obj) => (SymbolEqualityComparer.IncludeNullability.GetHashCode(obj.Type) * 397) ^ obj.Budget;
        }
    }
}
