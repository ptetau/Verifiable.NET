// #343 control: the template's ToString() is still trusted where the underlying ToString() is modelled as total (bool,
// char, Guid, TimeSpan), and for a string alias, whose ToString() returns its Value.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Generated;

[TypeAlias<bool>("Any flag.")]
public readonly partial record struct Flag
{
    public static bool IsValid(bool value) => true;
}

[TypeAlias<Guid>("Any id.")]
public readonly partial record struct TicketId
{
    public static bool IsValid(Guid value) => true;
}

[TypeAlias<TimeSpan>("Any span.")]
public readonly partial record struct Delay
{
    public static bool IsValid(TimeSpan value) => true;
}

[TypeAlias<string>("Not empty.")]
public readonly partial record struct Label
{
    public static bool IsValid(string value) => value is not null && value.Length > 0;
}

[Verifiable]
public static class TotalToStringUse
{
    public static string ShowFlag(Flag f)
    {
        Spec.Ensures<string>(r => r == r, "Any.");
        return f.ToString();
    }

    public static string ShowTicket(TicketId t)
    {
        Spec.Ensures<string>(r => r == r, "Any.");
        return t.ToString();
    }

    public static string ShowDelay(Delay d)
    {
        Spec.Ensures<string>(r => r == r, "Any.");
        return d.ToString();
    }

    public static string ShowLabel(Label l)
    {
        Spec.Ensures<string>(r => r == r, "Any.");
        return l.ToString();
    }
}
