namespace Verifiable.Analyzers;

/// <summary>What makes an <see cref="ExecutedCall"/>.</summary>
internal enum ExecutedCallKind
{
    /// <summary>A call written in the source (<c>F(x)</c>, <c>x.M()</c>), including the <c>Add</c> of a collection initializer.</summary>
    Invocation,

    /// <summary>A user-defined operator or conversion (<c>a + b</c>, <c>(T)x</c>, <c>x++</c>, <c>x += y</c>).</summary>
    Operator,

    /// <summary>
    /// A user-defined operator or conversion that runs though its operator is not written (#330): the <c>operator true</c>/<see langword="false"/>
    /// of <c>&amp;&amp;</c>/<c>||</c>, a conversion of a compound assignment or of the value of <c>??</c>, the conversion of each item of a
    /// <see langword="foreach"/>, and a conversion of an element of a tuple or of a deconstructed part (#349).
    /// </summary>
    ImplicitOperator,

    /// <summary>The <see langword="get"/> accessor of a property or indexer that is read.</summary>
    Getter,

    /// <summary>The constructor that <c>new T(...)</c> runs, or the member a collection expression (<c>[]</c>) builds its collection with: a <c>[CollectionBuilder]</c> method or the parameterless constructor.</summary>
    Construction,

    /// <summary>The <see langword="set"/>/<see langword="init"/> accessor of a property or indexer that is assigned: an assignment, an object or <see langword="with"/> initializer, <c>x.P += 1</c>, <c>x.P++</c>, a deconstruction into it.</summary>
    Setter,

    /// <summary>The <c>Dispose()</c> a <see langword="using"/> statement or declaration calls on the way out.</summary>
    Dispose,

    /// <summary>The <c>ToString()</c> of an operand of a string concatenation (<c>"a" + x</c>, <c>s += x</c>) or of an interpolation hole.</summary>
    ToString,

    /// <summary>The <c>GetEnumerator()</c>, <c>MoveNext()</c>, <c>Current</c> and <c>Dispose()</c> a <see langword="foreach"/> calls.</summary>
    Enumeration,

    /// <summary>The <c>Deconstruct</c> a deconstruction (<c>var (a, b) = x</c>) or a positional pattern (<c>x is (1, 2)</c>) calls.</summary>
    Deconstruct,

    /// <summary>The clone method a <see langword="with"/> expression on a record class calls.</summary>
    Clone,

    /// <summary>The length, indexer and <c>Slice</c> members a list pattern or an index with <c>^</c> or a range calls.</summary>
    PatternMember,
}
