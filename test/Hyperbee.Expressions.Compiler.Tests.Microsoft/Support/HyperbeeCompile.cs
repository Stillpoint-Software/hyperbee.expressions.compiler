using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler;

/// <summary>
/// What the tests call where the originals call <c>Compile</c>.
/// </summary>
/// <remarks>
/// Set MICROSOFT_TESTS_COMPILER to "System" to run them with .NET's compiler, which tells whether a
/// failure is ours or comes from the way the tests run here.
/// </remarks>
internal static class HyperbeeCompile
{
    public static readonly bool IsSystem = Environment.GetEnvironmentVariable( "MICROSOFT_TESTS_COMPILER" ) == "System";

    public static T HecCompile<T>( this Expression<T> lambda, bool preferInterpretation = false ) where T : Delegate =>
        preferInterpretation || IsSystem ? lambda.Compile( preferInterpretation ) : HyperbeeCompiler.Compile( lambda );

    public static Delegate HecCompile( this LambdaExpression lambda, bool preferInterpretation = false ) =>
        preferInterpretation || IsSystem ? lambda.Compile( preferInterpretation ) : HyperbeeCompiler.Compile( lambda );
}
