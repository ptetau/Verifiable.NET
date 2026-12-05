using System;

namespace Verifiable.Analyzers.Bcl;

// The data of the manifest (see BclManifest.cs), grouped by area; one line per member. Throws: the exception, the obligation
// the lowerer emits for it (NoCheck: none, a gap), and a call that throws it on .NET 8 to 11.

internal static partial class BclManifest
{
    private static BclEntry[][] Areas() =>
    [
        Area0(),
        Area1(),
        Area2(),
        Area3(),
        AreaChars(),
        AreaParsing(),
        AreaFormatting(),
        Area4(),
        Area5(),
        Area6(),
        Area7(),
        Area8(),
        Area9(),
        AreaSpans(),
        Area10(),
        Area11(),
        AreaHalf(),
    ];

}
