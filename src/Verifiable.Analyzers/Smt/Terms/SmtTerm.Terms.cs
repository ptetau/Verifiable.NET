using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Verifiable.Analyzers.Smt;

internal sealed partial class SmtTerm
{
    /// <summary>
    /// The factories for <see cref="SmtTerm"/>. Each one checks the sorts of its operands when it builds the term and throws
    /// <see cref="ContractLoweringException"/> on a mismatch. Each conversion between sorts has exactly one factory here.
    /// </summary>
    internal static class Terms
    {
        /// <summary>Refuses a null argument, as the other sort checks refuse a wrong sort.</summary>
        internal static T NotNull<T>(T? value, string what)
            where T : class =>
            value ?? throw new ContractLoweringException($"{what} must not be null.");

        public static SmtTerm Var(string name, SmtSort sort)
        {
            NotNull(name, nameof(name));
            NotNull(sort, nameof(sort));
            return SmtSort.IsSymbol(name)
                ? new SmtTerm(sort, SmtTermKind.Var, name)
                : throw new ContractLoweringException($"'{name}' is not an SMT-LIB symbol.");
        }

        public static SmtTerm Bool(bool value) => new(SmtSort.Bool, SmtTermKind.BoolLit, string.Empty, value);

        public static SmtTerm IntLit(BigInteger value) => new(SmtSort.Int, SmtTermKind.IntLit, string.Empty, value);

        public static SmtTerm RealLit(BigInteger value) => new(SmtSort.Real, SmtTermKind.RealInt, string.Empty, value);

        public static SmtTerm RealLit(decimal value) => new(SmtSort.Real, SmtTermKind.RealDecimal, string.Empty, value);

        public static SmtTerm BitVecLit(BigInteger value, int width) => new(SmtSort.BitVec(width), SmtTermKind.BitVecLit, string.Empty, value);

        public static SmtTerm FloatLit(double value, SmtSort sort) =>
            NotNull(sort, nameof(sort)).Kind == SmtSortKind.Float && (sort.Width, sort.Significand) is (11, 53) or (8, 24) or (5, 11)
                ? new SmtTerm(sort, SmtTermKind.FloatLit, string.Empty, value)
                : throw new ContractLoweringException($"A float literal needs the Float64, Float32 or Float16 sort, not {sort}.");

        public static SmtTerm StringLit(string text) => new(SmtSort.String, SmtTermKind.StringLit, string.Empty, NotNull(text, nameof(text)));

        public static SmtTerm Eq(SmtTerm left, SmtTerm right) => Apply("=", SmtSort.Bool, Same("=", left, right));

        public static SmtTerm Distinct(params SmtTerm[] terms) =>
            NotNull(terms, nameof(terms)).Length < 2 ? throw new ContractLoweringException("distinct needs at least two operands.") : Apply("distinct", SmtSort.Bool, Same("distinct", terms));

        /// <summary>No operands print as <see langword="true"/>; one operand is that operand.</summary>
        public static SmtTerm And(params SmtTerm[] terms) => Junction("and", terms, whenEmpty: true);

        public static SmtTerm And(IEnumerable<SmtTerm> terms) => Junction("and", NotNull(terms, nameof(terms)).ToArray(), whenEmpty: true);

        /// <summary>No operands print as <see langword="false"/>; one operand is that operand.</summary>
        public static SmtTerm Or(params SmtTerm[] terms) => Junction("or", terms, whenEmpty: false);

        public static SmtTerm Or(IEnumerable<SmtTerm> terms) => Junction("or", NotNull(terms, nameof(terms)).ToArray(), whenEmpty: false);

        public static SmtTerm Not(SmtTerm term) => Apply("not", SmtSort.Bool, Of("not", SmtSort.Bool, term));

        public static SmtTerm Implies(SmtTerm premise, SmtTerm conclusion) => Apply("=>", SmtSort.Bool, Of("=>", SmtSort.Bool, premise, conclusion));

        public static SmtTerm Ite(SmtTerm condition, SmtTerm whenTrue, SmtTerm whenFalse)
        {
            Of("ite", SmtSort.Bool, condition);
            Same("ite", whenTrue, whenFalse);
            return Apply("ite", whenTrue.Sort, condition, whenTrue, whenFalse);
        }

        public static SmtTerm Add(SmtTerm left, SmtTerm right) => Arithmetic("+", left, right);

        public static SmtTerm Sub(SmtTerm left, SmtTerm right) => Arithmetic("-", left, right);

        public static SmtTerm Mul(SmtTerm left, SmtTerm right) => Arithmetic("*", left, right);

        public static SmtTerm Neg(SmtTerm term) => Apply("-", Numeric("-", term).Sort, term);

        /// <summary><c>div</c> on integers, <c>/</c> on reals.</summary>
        public static SmtTerm Div(SmtTerm left, SmtTerm right) => Arithmetic(Numeric("div", left).Sort.Kind == SmtSortKind.Int ? "div" : "/", left, right);

        public static SmtTerm Mod(SmtTerm left, SmtTerm right) => Apply("mod", SmtSort.Int, Of("mod", SmtSort.Int, left, right));

        public static SmtTerm Lt(SmtTerm left, SmtTerm right) => Comparison("<", left, right);

        public static SmtTerm Le(SmtTerm left, SmtTerm right) => Comparison("<=", left, right);

        public static SmtTerm Gt(SmtTerm left, SmtTerm right) => Comparison(">", left, right);

        public static SmtTerm Ge(SmtTerm left, SmtTerm right) => Comparison(">=", left, right);

        public static SmtTerm BvAdd(SmtTerm left, SmtTerm right) => BvBinary("bvadd", left, right);

        public static SmtTerm BvSub(SmtTerm left, SmtTerm right) => BvBinary("bvsub", left, right);

        public static SmtTerm BvMul(SmtTerm left, SmtTerm right) => BvBinary("bvmul", left, right);

        public static SmtTerm BvAnd(SmtTerm left, SmtTerm right) => BvBinary("bvand", left, right);

        public static SmtTerm BvOr(SmtTerm left, SmtTerm right) => BvBinary("bvor", left, right);

        public static SmtTerm BvXor(SmtTerm left, SmtTerm right) => BvBinary("bvxor", left, right);

        public static SmtTerm BvShl(SmtTerm left, SmtTerm right) => BvBinary("bvshl", left, right);

        public static SmtTerm BvLshr(SmtTerm left, SmtTerm right) => BvBinary("bvlshr", left, right);

        public static SmtTerm BvAshr(SmtTerm left, SmtTerm right) => BvBinary("bvashr", left, right);

        public static SmtTerm BvNeg(SmtTerm term) => Apply("bvneg", BitVecOf("bvneg", term).Sort, term);

        public static SmtTerm BvNot(SmtTerm term) => Apply("bvnot", BitVecOf("bvnot", term).Sort, term);

        public static SmtTerm BvUlt(SmtTerm left, SmtTerm right) => BvCompare("bvult", left, right);

        public static SmtTerm BvUle(SmtTerm left, SmtTerm right) => BvCompare("bvule", left, right);

        public static SmtTerm BvSlt(SmtTerm left, SmtTerm right) => BvCompare("bvslt", left, right);

        public static SmtTerm BvSle(SmtTerm left, SmtTerm right) => BvCompare("bvsle", left, right);

        /// <summary>Int to Real: <c>to_real</c>.</summary>
        public static SmtTerm IntToReal(SmtTerm term) => Apply("to_real", SmtSort.Real, Of("to_real", SmtSort.Int, term));

        /// <summary>Int to a bit-vector of <paramref name="width"/> bits, wrapping: <c>(_ int2bv w)</c>.</summary>
        public static SmtTerm IntToBitVec(SmtTerm term, int width) =>
            new(SmtSort.BitVec(width), SmtTermKind.App, "int2bv", indices: new[] { width }, args: Of("int2bv", SmtSort.Int, term));

        /// <summary>Bit-vector to its unsigned Int: <c>bv2int</c>.</summary>
        public static SmtTerm BitVecToInt(SmtTerm term) => Apply("bv2int", SmtSort.Int, BitVecOf("bv2int", term));

        /// <summary>Widening a bit-vector to <paramref name="width"/> bits, by zero or sign extension.</summary>
        public static SmtTerm Widen(SmtTerm term, int width, bool signed)
        {
            var from = BitVecOf("widen", term).Sort.Width;
            if (width <= from)
            {
                throw new ContractLoweringException(FormattableString.Invariant($"widen needs a width above {from}, not {width}."));
            }

            var op = signed ? "sign_extend" : "zero_extend";
            return new SmtTerm(SmtSort.BitVec(width), SmtTermKind.App, op, indices: new[] { width - from }, args: new[] { term });
        }

        /// <summary>Narrowing a bit-vector to its low <paramref name="width"/> bits: <c>(_ extract w-1 0)</c>.</summary>
        public static SmtTerm Narrow(SmtTerm term, int width)
        {
            var from = BitVecOf("narrow", term).Sort.Width;
            if (width <= 0 || width >= from)
            {
                throw new ContractLoweringException(FormattableString.Invariant($"narrow needs a width between 1 and {from - 1}, not {width}."));
            }

            return new SmtTerm(SmtSort.BitVec(width), SmtTermKind.App, "extract", indices: new[] { width - 1, 0 }, args: new[] { term });
        }

        /// <summary>To a float, rounded to nearest, ties to even, from a signed bit-vector, a real or another float: <c>((_ to_fp e s) RNE x)</c>.</summary>
        public static SmtTerm ToFloat(SmtTerm term, SmtSort floatSort)
        {
            NotNull(term, nameof(term));
            if (NotNull(floatSort, nameof(floatSort)).Kind != SmtSortKind.Float || term.Sort.Kind is not (SmtSortKind.BitVec or SmtSortKind.Real or SmtSortKind.Float))
            {
                throw new ContractLoweringException($"to_fp needs a float target and a bit-vector, real or float operand, not {floatSort} from {term.Sort}.");
            }

            return new SmtTerm(floatSort, SmtTermKind.App, "to_fp", indices: new[] { floatSort.Width, floatSort.Significand }, args: new[] { term }, rounded: true);
        }

        /// <summary>The exact rational value of a float: <c>fp.to_real</c>.</summary>
        public static SmtTerm FloatToReal(SmtTerm term) => Apply("fp.to_real", SmtSort.Real, FloatOf("fp.to_real", term));

        public static SmtTerm FpAdd(SmtTerm left, SmtTerm right) => FpRounded("fp.add", left, right);

        public static SmtTerm FpSub(SmtTerm left, SmtTerm right) => FpRounded("fp.sub", left, right);

        public static SmtTerm FpMul(SmtTerm left, SmtTerm right) => FpRounded("fp.mul", left, right);

        public static SmtTerm FpDiv(SmtTerm left, SmtTerm right) => FpRounded("fp.div", left, right);

        public static SmtTerm FpNeg(SmtTerm term) => Apply("fp.neg", FloatOf("fp.neg", term).Sort, term);

        public static SmtTerm FpAbs(SmtTerm term) => Apply("fp.abs", FloatOf("fp.abs", term).Sort, term);

        public static SmtTerm FpEq(SmtTerm left, SmtTerm right) => FpCompare("fp.eq", left, right);

        public static SmtTerm FpLt(SmtTerm left, SmtTerm right) => FpCompare("fp.lt", left, right);

        public static SmtTerm FpLeq(SmtTerm left, SmtTerm right) => FpCompare("fp.leq", left, right);

        public static SmtTerm FpGt(SmtTerm left, SmtTerm right) => FpCompare("fp.gt", left, right);

        public static SmtTerm FpIsNaN(SmtTerm term) => Apply("fp.isNaN", SmtSort.Bool, FloatOf("fp.isNaN", term));

        public static SmtTerm FpIsInfinite(SmtTerm term) => Apply("fp.isInfinite", SmtSort.Bool, FloatOf("fp.isInfinite", term));

        public static SmtTerm FpIsZero(SmtTerm term) => Apply("fp.isZero", SmtSort.Bool, FloatOf("fp.isZero", term));

        public static SmtTerm StrLen(SmtTerm term) => Apply("str.len", SmtSort.Int, Of("str.len", SmtSort.String, term));

        public static SmtTerm StrConcat(SmtTerm left, SmtTerm right) => Apply("str.++", SmtSort.String, Of("str.++", SmtSort.String, left, right));

        /// <summary>A call of a function the prover declared itself, as <c>(f a b)</c>. The caller states the result sort.</summary>
        public static SmtTerm Call(string function, SmtSort result, params SmtTerm[] args) => Apply(NotNull(function, nameof(function)), NotNull(result, nameof(result)), Checked(args));

        /// <summary><c>(declare-fun f (A B) R)</c>: a function of which nothing is known. A sort is the text of a sort.</summary>
        public static SmtTerm DeclareFun(string function, IEnumerable<string> parameterSorts, string resultSort)
        {
            var parameters = new SmtTerm(SmtSort.Bool, SmtTermKind.List, string.Empty,
                args: NotNull(parameterSorts, nameof(parameterSorts)).Select(s => SmtTerm.Raw(NotNull(s, "a parameter sort"), SmtSort.Bool)).ToArray());
            return Apply("declare-fun", SmtSort.Bool, SmtTerm.Raw(NotNull(function, nameof(function)), SmtSort.Bool), parameters, SmtTerm.Raw(NotNull(resultSort, nameof(resultSort)), SmtSort.Bool));
        }

        /// <summary><c>(define-fun f ((x A)) R body)</c>: a name for <paramref name="body"/>. A sort is the text of a sort.</summary>
        public static SmtTerm DefineFun(string function, IEnumerable<(string Name, string Sort)> parameters, string resultSort, SmtTerm body) =>
            Apply("define-fun", SmtSort.Bool, SmtTerm.Raw(NotNull(function, nameof(function)), SmtSort.Bool), Binders(parameters),
                SmtTerm.Raw(NotNull(resultSort, nameof(resultSort)), SmtSort.Bool), NotNull(body, nameof(body)));

        /// <summary><c>(declare-datatype S ((c (slot A)) (d)))</c>: a sort whose values are what its constructors build. A sort is the text of a sort.</summary>
        public static SmtTerm DeclareDatatype(string sort, IEnumerable<(string Constructor, IEnumerable<(string Name, string Sort)> Slots)> constructors) =>
            Apply("declare-datatype", SmtSort.Bool, SmtTerm.Raw(NotNull(sort, nameof(sort)), SmtSort.Bool),
                new SmtTerm(SmtSort.Bool, SmtTermKind.List, string.Empty,
                    args: NotNull(constructors, nameof(constructors)).Select(c => Apply(NotNull(c.Constructor, "a constructor"), SmtSort.Bool, Binders(c.Slots).Args.ToArray())).ToArray()));

        /// <summary><c>((_ is c) x)</c>: whether the constructor <paramref name="constructor"/> built the value.</summary>
        public static SmtTerm IsBuiltBy(string constructor, SmtTerm term) =>
            Apply("(_ is " + NotNull(constructor, nameof(constructor)) + ")", SmtSort.Bool, Checked([term]));

        /// <summary>The value <paramref name="constructor"/> builds: <c>(c a b)</c>, or <c>c</c> when it takes nothing.</summary>
        public static SmtTerm Built(string constructor, SmtSort sort, params SmtTerm[] args) =>
            NotNull(args, nameof(args)).Length == 0 ? Var(constructor, sort) : Call(constructor, sort, args);

        /// <summary><c>(assert formula)</c>: a premise.</summary>
        public static SmtTerm Assert(SmtTerm formula) => Apply("assert", SmtSort.Bool, Of("assert", SmtSort.Bool, formula));

        /// <summary><c>(! formula :named id)</c>: names a premise, so an unsat core can report it.</summary>
        public static SmtTerm Named(SmtTerm formula, string id) =>
            Apply("!", SmtSort.Bool, Of("!", SmtSort.Bool, formula)[0], SmtTerm.Raw(":named " + NotNull(id, nameof(id)), SmtSort.Bool));

        /// <summary><c>(! formula :pattern (trigger))</c>: the trigger is the text of one term, which is put in parentheses.</summary>
        public static SmtTerm Pattern(SmtTerm formula, string trigger) =>
            Apply("!", SmtSort.Bool, Of("!", SmtSort.Bool, formula)[0], SmtTerm.Raw(":pattern", SmtSort.Bool), Apply(NotNull(trigger, nameof(trigger)), SmtSort.Bool));

        /// <summary><c>(forall ((x Sort) ...) body)</c>. A sort is the text of a sort.</summary>
        public static SmtTerm Forall(IEnumerable<(string Name, string Sort)> binders, SmtTerm body) =>
            Apply("forall", SmtSort.Bool, Binders(binders), Of("forall", SmtSort.Bool, body)[0]);

        /// <summary><c>(lambda ((x Int)) body)</c>: the array whose item at each index <paramref name="index"/> is <paramref name="body"/>.</summary>
        public static SmtTerm ArrayOf(string index, SmtTerm body) =>
            Apply("lambda", SmtSort.Array(SmtSort.Int, NotNull(body, nameof(body)).Sort), Binders([(index, "Int")]), body);

        private static SmtTerm Binders(IEnumerable<(string Name, string Sort)> binders) =>
            new(SmtSort.Bool, SmtTermKind.List, string.Empty,
                args: NotNull(binders, nameof(binders)).Select(b => Apply(NotNull(b.Name, "a binder name"), SmtSort.Bool, SmtTerm.Raw(NotNull(b.Sort, "a binder sort"), SmtSort.Bool))).ToArray());

        private static SmtTerm[] Checked(SmtTerm[] terms)
        {
            CheckAll(terms);
            return terms;
        }

        private static SmtTerm Apply(string head, SmtSort sort, params SmtTerm[] args) => new(sort, SmtTermKind.App, head, args: args);

        private static SmtTerm Junction(string head, SmtTerm[] terms, bool whenEmpty)
        {
            NotNull(terms, nameof(terms));
            Of(head, SmtSort.Bool, terms);
            if (terms.Length == 0)
            {
                return Bool(whenEmpty);
            }

            return terms.Length == 1 ? terms[0] : Apply(head, SmtSort.Bool, terms);
        }

        private static SmtTerm[] Of(string op, SmtSort sort, params SmtTerm[] terms)
        {
            CheckAll(terms);
            var wrong = terms.FirstOrDefault(t => !t.Sort.Equals(sort));
            return wrong is null ? terms : throw new ContractLoweringException($"{op} needs {sort} operands, not {wrong.Sort} ({wrong}).");
        }

        private static SmtTerm[] Same(string op, params SmtTerm[] terms)
        {
            CheckAll(terms);
            var wrong = terms.FirstOrDefault(t => !t.Sort.Equals(terms[0].Sort));
            return wrong is null ? terms : throw new ContractLoweringException($"{op} needs operands of one sort, not {terms[0].Sort} and {wrong.Sort}.");
        }

        private static void CheckAll(SmtTerm[] terms)
        {
            foreach (var term in NotNull(terms, nameof(terms)))
            {
                NotNull(term, "an operand");
            }
        }

        private static SmtTerm Numeric(string op, SmtTerm term) =>
            NotNull(term, "an operand").Sort.IsNumeric ? term : throw new ContractLoweringException($"{op} needs an Int or Real operand, not {term.Sort} ({term}).");

        private static SmtTerm BitVecOf(string op, SmtTerm term) =>
            NotNull(term, "an operand").Sort.Kind == SmtSortKind.BitVec ? term : throw new ContractLoweringException($"{op} needs a bit-vector operand, not {term.Sort} ({term}).");

        private static SmtTerm FloatOf(string op, SmtTerm term) =>
            NotNull(term, "an operand").Sort.Kind == SmtSortKind.Float ? term : throw new ContractLoweringException($"{op} needs a float operand, not {term.Sort} ({term}).");

        private static SmtTerm Arithmetic(string op, SmtTerm left, SmtTerm right)
        {
            Numeric(op, left);
            return Apply(op, left.Sort, Same(op, left, right));
        }

        private static SmtTerm Comparison(string op, SmtTerm left, SmtTerm right)
        {
            Numeric(op, left);
            return Apply(op, SmtSort.Bool, Same(op, left, right));
        }

        private static SmtTerm BvBinary(string op, SmtTerm left, SmtTerm right)
        {
            BitVecOf(op, left);
            return Apply(op, left.Sort, Same(op, left, right));
        }

        private static SmtTerm BvCompare(string op, SmtTerm left, SmtTerm right)
        {
            BitVecOf(op, left);
            return Apply(op, SmtSort.Bool, Same(op, left, right));
        }

        private static SmtTerm FpRounded(string op, SmtTerm left, SmtTerm right)
        {
            FloatOf(op, left);
            return new SmtTerm(left.Sort, SmtTermKind.App, op, args: Same(op, left, right), rounded: true);
        }

        private static SmtTerm FpCompare(string op, SmtTerm left, SmtTerm right)
        {
            FloatOf(op, left);
            return Apply(op, SmtSort.Bool, Same(op, left, right));
        }
    }
}
