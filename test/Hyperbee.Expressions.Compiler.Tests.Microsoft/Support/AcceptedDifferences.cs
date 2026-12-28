using System.Reflection;
using Xunit;

namespace Hyperbee.Expressions.Compiler.Tests.Microsoft;

/// <summary>
/// The tests that are left out, and why. Everything else has to pass.
/// </summary>
public class AcceptedDifferences
{
    // The reason, and then the tests, each by its file and method

    private static readonly Dictionary<string, string[]> Differences = new()
    {
#if !NET11_0_OR_GREATER
        ["It reads a type that the reference assembly of .NET 10 doesn't have. ClosureBindingTests covers it."] =
        [
            "CompilerTests.EmitConstantsToIL_NonNullableValueTypes",
            "CompilerTests.EmitConstantsToIL_NullableValueTypes",
            "CompilerTests.EmitConstantsToIL_ReferenceTypes",
            "CompilerTests.EmitConstantsToIL_Enums",
            "CompilerTests.EmitConstantsToIL_ShareReferences",
            "CompilerTests.EmitConstantsToIL_LiftedToClosure"
        ],
#endif
        ["It compares the IL that .NET's compiler writes."] =
        [
            "CompilerTests.VerifyIL_Closure1",
            "CompilerTests.VerifyIL_Closure2",
            "CompilerTests.VerifyIL_Closure3",
            "LambdaTests.AboveByteMaxArityArgAddressIL",
            "Return.TailCallThenReturn",
            "StackSpillerTests.Spill_RefArgs_Call_CodeGen",
            "StackSpillerTests.Spill_RefArgs_Invoke_CodeGen",
            "StackSpillerTests.Spill_RefArgs_New_CodeGen",
            "StackSpillerTests.Spill_RefInstance_Call_CodeGen",
            "StackSpillerTests.Spill_RefInstance_Index_CodeGen",
            "StackSpillerTests.Spill_RefInstance_IndexAssignment_CodeGen",
            "StackSpillerTests.Spill_RefInstance_ListInit_CodeGen",
            "StackSpillerTests.Spill_RefInstance_MemberAssignment_CodeGen",
            "StackSpillerTests.Spill_RefInstance_MemberInit_Assign_Field_CodeGen",
            "StackSpillerTests.Spill_RefInstance_MemberInit_Assign_Property_CodeGen",
            "StackSpillerTests.Spill_RefInstance_MemberInit_ListBind_CodeGen",
            "StackSpillerTests.Spill_RefInstance_MemberInit_MemberBind_CodeGen"
        ],
        [".NET makes an invalid program for a static member in an initializer. This compiler sets the member."] =
        [
            "BindTests.StaticProperty",
            "ListBindTests.StaticListField",
            "ListBindTests.StaticListProperty",
            "MemberBindTests.StaticInnerField",
            "MemberBindTests.StaticInnerProperty",
            "MemberBindTests.StaticReadonlyInnerField",
            "MemberBindTests.StaticReadonlyInnerProperty"
        ],
        ["A lambda with 65,535 parameters is refused when it is called, and .NET refuses it when it is compiled."] =
        [
            "LambdaTests.ExcessiveArity"
        ],
        ["It fails with .NET's compiler too: dotnet/runtime issue 19094."] =
        [
            "Assign.Left_ValueTypeContainsChildTryExpression",
            "Assign.ValueTypeIndexAssign"
        ],
        ["It fails with .NET's compiler too: dotnet/runtime issue 20083."] =
        [
            "ExceptionHandlingExpressions.TryFinallyWithinFilterCompiled",
            "ExceptionHandlingExpressions.TryCatchWithinFilterCompiled",
            "ExceptionHandlingExpressions.TryCatchThrowingWithinFilterCompiled"
        ],
        ["It is about .NET's interpreter, and fails there: dotnet/runtime issue 19286."] =
        [
            "NewWithByRefParameterTests.CreateByRefAliasingInterpreted"
        ]
    };

    private static readonly Dictionary<string, string> Reasons =
        Differences.SelectMany( x => x.Value, ( x, name ) => (Name: name, Reason: x.Key) ).ToDictionary( x => x.Name, x => x.Reason );

    public static string? Find( string file, string method ) =>
        HyperbeeCompile.IsSystem ? null : Reasons.GetValueOrDefault( $"{Path.GetFileNameWithoutExtension( file.Replace( '\\', '/' ) )}.{method}" );

    /// <summary>
    /// A name that matches nothing leaves nothing out, and says that something still is.
    /// </summary>
    [Xunit.Fact]
    public void EachDifference_ShouldNameATest()
    {
        var skipped = typeof( AcceptedDifferences ).Assembly.GetTypes()
            .SelectMany( x => x.GetMethods( BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly ) )
            .Select( x => x.GetCustomAttribute<Xunit.FactAttribute>()?.Skip )
            .Count( x => x != null );

        Assert.Equal( HyperbeeCompile.IsSystem ? 0 : Reasons.Count, skipped );
    }
}
