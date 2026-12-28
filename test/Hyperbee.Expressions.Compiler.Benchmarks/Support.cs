using System.Linq.Expressions;

namespace Hyperbee.Expressions.Compiler.Benchmarks;

/// <summary>
/// Checks that each compiler gives the right answer for what is measured, and that a tier without a
/// number for a compiler is still one that the compiler can't do.
/// </summary>
internal static class Support
{
    public static void Verify()
    {
        Check( "Invoked", BenchmarkExpressions.Invoked, f => f( 5 ) == 47 );
        Check( "Closure", BenchmarkExpressions.Closure, f => f( 5 )() == 47 );
        Check( "TryCatch", BenchmarkExpressions.TryCatch, f => f() == 42 );
        Check( "Complex", BenchmarkExpressions.Complex, f => f( "a" ) == "A" && f( 1 ) == "(not a string)" );
        Check( "Loop", BenchmarkExpressions.Loop, f => f( 4 ) == 10 );
        Check( "Switch", BenchmarkExpressions.Switch, f => f( 2 ) == "two" && f( 9 ) == "other" );
        Check( "Large", BenchmarkExpressions.Large, f => f( 200 ) == 200 + 200 * 400 );

        Check( "SharedClosure", BenchmarkExpressions.SharedClosure, f => f( 5 ) is var pair && pair[0]() == 6 && pair[1]() == 6, fec: false );

        Check( "AsyncNoCapture", () => CoroutineExpressions.AsyncNoCapture(), f => f( 3 ).Result == 14 );
        Check( "AsyncCapture", CoroutineExpressions.AsyncCapture, f => f( 3 ).Result == 6 );
        Check( "AsyncSuspending", () => CoroutineExpressions.AsyncSuspending(), f => f( 3 ).Result == 16 );
        Check( "EnumerableNoCapture", () => CoroutineExpressions.EnumerableNoCapture(), f => f( 3 ).Sum() == 15 );
        Check( "EnumerableCapture", CoroutineExpressions.EnumerableCapture, f => f( 3 ).Sum() == 7 );
        Check( "NestedClosure", CoroutineExpressions.NestedClosure, f => f( 3 ) == 8 );
    }

    private static void Check<T>( string tier, Expression<T> expression, Func<T, bool> isRight, bool fec = true ) where T : Delegate =>
        Check( tier, () => expression, isRight, fec );

    private static void Check<T>( string tier, Func<Expression<T>> expression, Func<T, bool> isRight, bool fec = true ) where T : Delegate
    {
        Expect( tier, "System", true, () => isRight( expression().Compile() ) );
        Expect( tier, "FEC", fec, () => isRight( Fec.Compile( expression() ) ) );
        Expect( tier, "Hyperbee", true, () => isRight( HyperbeeCompiler.Compile( expression() ) ) );
    }

    private static void Expect( string tier, string compiler, bool supported, Func<bool> isRight )
    {
        bool right;

        try
        {
            right = isRight();
        }
        catch ( Exception ) when ( !supported )
        {
            right = false;
        }

        if ( right != supported )
        {
            throw new InvalidOperationException( supported
                ? $"{compiler} gives a wrong answer for {tier}, so its time means nothing. Remove its benchmark."
                : $"{compiler} now supports {tier}. Add its benchmark." );
        }
    }
}
