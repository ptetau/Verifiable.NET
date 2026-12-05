using GalaxyCheck;
using Verifiable.Analyzers.Tests.TranslationValidation;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The differential check across an assembly boundary (#229). Each property generates a library, compiled with ContractMetadataGenerator, that
/// exports methods with preconditions and postconditions (plain, generic, and on a record with an <c>[Invariant]</c>), and a caller in one
/// arithmetic mode that uses them; the library's own mode is drawn from all three. The CLR runs the caller against that same library image, and
/// the analyzer, which sees the library only through its exported metadata, must agree: it refutes a call-site obligation exactly when the run
/// broke it, never proves a result the run did not return, and refuses every use of a contract the library could not export.
/// Each property fails when more than a tenth of its programs are set aside.
/// </summary>
public class TranslationValidationCrossAssemblyProperties
{
    private const int Iterations = 40;

    [Property(Iterations = Iterations, Seed = 22901, ShrinkLimit = 40)]
    public Property Int_AnalyzerAgreesWithClr() => TvProperty.AgreesAcrossAssemblies(TvType.Int, TvArith.Default);

    [Property(Iterations = Iterations, Seed = 22902, ShrinkLimit = 40)]
    public Property Long_AnalyzerAgreesWithClr() => TvProperty.AgreesAcrossAssemblies(TvType.Long, TvArith.Default);

    [Property(Iterations = Iterations, Seed = 22903, ShrinkLimit = 40)]
    public Property CheckedArithmeticInt_AnalyzerAgreesWithClr() => TvProperty.AgreesAcrossAssemblies(TvType.Int, TvArith.Checked);

    [Property(Iterations = Iterations, Seed = 22904, ShrinkLimit = 40)]
    public Property UncheckedArithmeticInt_AnalyzerAgreesWithClr() => TvProperty.AgreesAcrossAssemblies(TvType.Int, TvArith.Unchecked);

    [Property(Iterations = Iterations, Seed = 22905, ShrinkLimit = 40)]
    public Property UncheckedArithmeticLong_AnalyzerAgreesWithClr() => TvProperty.AgreesAcrossAssemblies(TvType.Long, TvArith.Unchecked);
}
