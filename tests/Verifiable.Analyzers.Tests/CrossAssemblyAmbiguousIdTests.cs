using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// A documentation ID that more than one member of a library shares cannot be matched to one of them, so every one of
/// them fails closed (#152). C# cannot write two such members (they differ only in their return type, or are two types
/// of one name), but IL can, so the library here is emitted directly.
/// </summary>
public class CrossAssemblyAmbiguousIdTests
{
    private const string AssemblyName = "DupLib";

    private static (Compilation Compilation, INamespaceSymbol Namespace) Reference()
    {
        var ab = new PersistedAssemblyBuilder(new AssemblyName(AssemblyName), typeof(object).Assembly);
        var module = ab.DefineDynamicModule(AssemblyName);

        var api = module.DefineType("Dup.Api", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.Class);
        foreach (var returns in new[] { typeof(int), typeof(long) })
        {
            var method = api.DefineMethod("F", MethodAttributes.Public | MethodAttributes.Static, returns, [typeof(int)]);
            method.DefineParameter(1, ParameterAttributes.None, "x");
            WriteZeroBody(method.GetILGenerator(), returns);

            var getter = api.DefineMethod("get_P", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.SpecialName, returns, Type.EmptyTypes);
            WriteZeroBody(getter.GetILGenerator(), returns);
            api.DefineProperty("P", PropertyAttributes.None, returns, null).SetGetMethod(getter);
        }

        var single = api.DefineMethod("G", MethodAttributes.Public | MethodAttributes.Static, typeof(int), [typeof(int)]);
        single.DefineParameter(1, ParameterAttributes.None, "x");
        WriteZeroBody(single.GetILGenerator(), typeof(int));
        api.CreateType();

        for (var i = 0; i < 2; i++)
        {
            module.DefineType("Dup.Box", TypeAttributes.Public | TypeAttributes.Class).CreateType();
        }

        var ctor = typeof(VerifiableContractMetadataAttribute).GetConstructors().Single();
        void Entry(string id, string kind, string expression) =>
            ab.SetCustomAttribute(new CustomAttributeBuilder(ctor, [id, kind, expression, "From the library."]));

        Entry("M:Dup.Api.F(System.Int32)", "Requires", "x > 0");
        Entry("P:Dup.Api.P", "Body", "1");
        Entry("T:Dup.Box", "IsValid", "true");
        Entry("M:Dup.Api.G(System.Int32)", "Requires", "x > 0");
        // The record a checked build of this version writes: without it none of the entries is read (#394).
        Entry(AssemblyName, "CheckedBuild", Verifiable.Shared.CheckedCodeRules.CheckedBuildStamp);

        using var stream = new MemoryStream();
        ab.Save(stream);
        var reference = MetadataReference.CreateFromImage(stream.ToArray());

        var compilation = CSharpCompilation.Create(
            "Caller",
            [CSharpSyntaxTree.ParseText("class C { }")],
            [.. AnalyzerTestHarness.CollectDefaultReferences(null), reference]);
        var assembly = (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(reference)!;
        return (compilation, assembly.GlobalNamespace.GetNamespaceMembers().Single(n => n.Name == "Dup"));
    }

    private static void WriteZeroBody(ILGenerator il, Type returns)
    {
        il.Emit(OpCodes.Ldc_I4_0);
        if (returns == typeof(long))
        {
            il.Emit(OpCodes.Conv_I8);
        }
        il.Emit(OpCodes.Ret);
    }

    private static string Reason(string id, int count) =>
        $"its contract metadata names it by the documentation ID `{id}`, which {count.ToString(CultureInfo.InvariantCulture)} members of '{AssemblyName}' share, " +
        "so its contracts cannot be told apart from theirs";

    [Fact]
    public void MethodsSharingAnId_AreEachRefusedWithTheReason()
    {
        var (compilation, ns) = Reference();
        var methods = ns.GetTypeMembers("Api").Single().GetMembers("F").OfType<IMethodSymbol>().ToList();
        Assert.Equal(2, methods.Count);

        foreach (var method in methods)
        {
            Assert.True(CrossAssemblyContractCache.TryGetUnexportedPrecondition(compilation, method, out var reason));
            Assert.Equal(Reason("M:Dup.Api.F(System.Int32)", 2), reason);
            Assert.True(CrossAssemblyContractCache.HasRequires(compilation, method));
        }
    }

    [Fact]
    public void PropertiesSharingAnId_AreRefusedWithTheReason_AccessorsToo()
    {
        var (compilation, ns) = Reference();
        var properties = ns.GetTypeMembers("Api").Single().GetMembers("P").OfType<IPropertySymbol>().ToList();
        Assert.Equal(2, properties.Count);

        foreach (var property in properties)
        {
            Assert.True(CrossAssemblyContractCache.TryGetUnexportedValue(compilation, property, out var reason));
            Assert.Equal(Reason("P:Dup.Api.P", 2), reason);
            Assert.True(CrossAssemblyContractCache.TryGetUnexportedPrecondition(compilation, property.GetMethod!, out var accessorReason));
            Assert.Equal(Reason("P:Dup.Api.P", 2), accessorReason);
        }
    }

    [Fact]
    public void TypesSharingAnId_AreRefusedWithTheReason()
    {
        var (compilation, ns) = Reference();
        var types = ns.GetTypeMembers("Box").ToList();
        Assert.Equal(2, types.Count);

        foreach (var type in types)
        {
            Assert.True(CrossAssemblyContractCache.TryGetUnexportedRule(compilation, type, out var reason));
            Assert.Contains(Reason("T:Dup.Box", 2), reason);
        }
    }

    [Fact]
    public void AnIdOneMemberHas_IsNotAmbiguous()
    {
        var (compilation, ns) = Reference();
        var method = ns.GetTypeMembers("Api").Single().GetMembers("G").OfType<IMethodSymbol>().Single();

        // Its entry is read as usual: the precondition loads, so nothing is refused.
        Assert.False(CrossAssemblyContractCache.TryGetUnexportedPrecondition(compilation, method, out _));
        Assert.True(CrossAssemblyContractCache.HasRequires(compilation, method));
    }
}
