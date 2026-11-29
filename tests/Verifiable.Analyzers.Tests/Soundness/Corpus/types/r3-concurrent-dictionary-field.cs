// ConcurrentDictionary is a mutable collection shared between threads: it cannot live in a [Verifiable] type (VER002),
// like Dictionary. (Before #146 only the System.Collections.Generic collections were on the list.)
// @expect: rejected
// @no-witness: holding the collection is the fault; another thread can change it between two reads.
using System.Collections.Concurrent;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record Cache3(ConcurrentDictionary<int, int> Map);
