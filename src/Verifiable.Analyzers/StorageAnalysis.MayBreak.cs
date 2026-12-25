using System;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers;

/// <summary>What the generators can judge of a default without the settings of a build (#366).</summary>
internal static partial class StorageAnalysis
{
    /// <summary>Whether the default of <paramref name="type"/> may break a fact, for some type argument; the caller judges again.</summary>
    internal static bool MayBreak(ITypeSymbol type)
    {
        if (type.NullableAnnotation == NullableAnnotation.Annotated || type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return false;
        }

        if (type is ITypeParameterSymbol)
        {
            return true;
        }

        if (type.IsReferenceType)
        {
            // A string is not assumed not null (#268), and neither is a reference of a file without nullable annotations.
            return type.NullableAnnotation == NullableAnnotation.NotAnnotated && type.SpecialType != SpecialType.System_String;
        }

        return type is INamedTypeSymbol { TypeKind: TypeKind.Enum } named
            ? !named.GetMembers().OfType<IFieldSymbol>().Any(f => f.HasConstantValue && Convert.ToDecimal(f.ConstantValue, CultureInfo.InvariantCulture) == 0m)
            : type.SpecialType is < SpecialType.System_Boolean or > SpecialType.System_UIntPtr and not SpecialType.System_DateTime;
    }
}
