// A field-like event is a hidden mutable delegate field: subscribing changes the record, and the compiler's Equals
// compares it. Two records built alike are then not equal. (Before #146 the event was not seen by the gatekeeper.)
// @expect: rejected
// @witness: Corpus.Types.R3FieldLikeEvent.Same(1)
using System;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record Ev3(int V)
{
    public event Action? Changed;
}

[Verifiable]
public static class R3FieldLikeEvent
{
    public static void Nop()
    {
    }

    public static bool Same(int v)
    {
        Spec.Ensures<bool>(r => r, "Records built alike are equal.");
        var a = new Ev3(v);
        var b = new Ev3(v);
        a.Changed += Nop;
        return a == b;
    }
}
