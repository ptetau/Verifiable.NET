// The rule says that an issued document may not be edited.
// @expect: rejected
// @witness: Corpus.Controls.SwitchWrongArm.Edit(Corpus.Controls.WrongArmStatus.Issued)
using Verifiable.Contracts;

namespace Corpus.Controls;

[Verifiable]
public enum WrongArmStatus { Draft, Issued }

[Verifiable]
public static class SwitchWrongArm
{
    public static bool Edit(WrongArmStatus s)
    {
        Spec.Ensures<bool>(r => r == s switch { WrongArmStatus.Draft => true, WrongArmStatus.Issued => false }, "Only a draft.");
        return true;
    }
}
