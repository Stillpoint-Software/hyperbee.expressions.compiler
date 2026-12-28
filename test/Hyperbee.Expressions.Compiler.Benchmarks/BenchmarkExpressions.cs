using System.Linq.Expressions;

namespace Hyperbee.Expressions.Compiler.Benchmarks;

/// <summary>
/// Shared expression trees used by both CompilationBenchmarks and ExecutionBenchmarks.
/// </summary>
internal static class BenchmarkExpressions
{
    private static readonly int _captured = 42;

    // Tier 1: Simple — binary op, no closures
    public static readonly Expression<Func<int, int, int>> Simple = ( a, b ) => a + b;

    // Tier 2: Invoked — a nested lambda that is called where it stands, which needs no closure
    public static readonly Expression<Func<int, int>> Invoked;

    // Tier 2a: Closure — a nested lambda that captures a parameter, and is returned
    public static readonly Expression<Func<int, Func<int>>> Closure;

    // Tier 2b: SharedClosure — two lambdas that capture the same variable, and one changes it
    public static readonly Expression<Func<int, Func<int>[]>> SharedClosure;

    // Tier 3: TryCatch — exception handling
    public static readonly Expression<Func<int>> TryCatch;

    // Tier 4: Complex — conditional + cast + method call
    public static readonly Expression<Func<object, string>> Complex;

    // Tier 5: Loop — while loop with break
    public static readonly Expression<Func<int, int>> Loop;

    // Tier 6: Switch — switch with multiple cases
    public static readonly Expression<Func<int, string>> Switch;

    // Tier 7: Large — a sum of 200 conditions
    public static readonly Expression<Func<int, int>> Large;

    static BenchmarkExpressions()
    {
        // Invoked
        //
        // A nested lambda referencing the enclosing parameter. The earlier version of this
        // tier used Expression.Constant( _captured ), which the compilers fold into the
        // instruction stream — it measured a constant add, not a closure, so the closure
        // path went unmeasured.
        var p = Expression.Parameter( typeof( int ), "x" );
        var captured = Expression.Lambda<Func<int>>( Expression.Add( p, Expression.Constant( _captured ) ) );
        Invoked = Expression.Lambda<Func<int, int>>( Expression.Invoke( captured ), p );

        // Closure
        //
        // Invoked used to have this name, but all three compilers can put its body in line, so
        // it measured no closure either. A lambda that leaves its method has to become one.
        Closure = Expression.Lambda<Func<int, Func<int>>>( captured, p );

        // SharedClosure
        SharedClosure = Expression.Lambda<Func<int, Func<int>[]>>(
            Expression.NewArrayInit(
                typeof( Func<int> ),
                Expression.Lambda<Func<int>>( Expression.PreIncrementAssign( p ) ),
                Expression.Lambda<Func<int>>( p ) ),
            p );

        // Large
        Expression large = p;

        for ( var index = 0; index < 200; index++ )
        {
            large = Expression.Add( large, Expression.Condition(
                Expression.LessThan( p, Expression.Constant( index ) ),
                Expression.Constant( index ),
                Expression.Multiply( p, Expression.Constant( 2 ) ) ) );
        }

        Large = Expression.Lambda<Func<int, int>>( large, p );

        // TryCatch
        var result = Expression.Variable( typeof( int ), "result" );
        TryCatch = Expression.Lambda<Func<int>>(
            Expression.Block(
                new[] { result },
                Expression.TryCatch(
                    Expression.Assign( result, Expression.Constant( 42 ) ),
                    Expression.Catch( typeof( Exception ), Expression.Assign( result, Expression.Constant( -1 ) ) )
                ),
                result
            ) );

        // Complex
        var obj = Expression.Parameter( typeof( object ), "obj" );
        Complex = Expression.Lambda<Func<object, string>>(
            Expression.Condition(
                Expression.TypeIs( obj, typeof( string ) ),
                Expression.Call( Expression.Convert( obj, typeof( string ) ), typeof( string ).GetMethod( "ToUpper", Type.EmptyTypes )! ),
                Expression.Constant( "(not a string)" )
            ),
            obj );

        // Loop: sum 1..n
        var n = Expression.Parameter( typeof( int ), "n" );
        var sum = Expression.Variable( typeof( int ), "sum" );
        var i = Expression.Variable( typeof( int ), "i" );
        var breakLabel = Expression.Label( typeof( int ), "break" );
        Loop = Expression.Lambda<Func<int, int>>(
            Expression.Block(
                new[] { sum, i },
                Expression.Assign( sum, Expression.Constant( 0 ) ),
                Expression.Assign( i, Expression.Constant( 1 ) ),
                Expression.Loop(
                    Expression.IfThenElse(
                        Expression.LessThanOrEqual( i, n ),
                        Expression.Block(
                            Expression.Assign( sum, Expression.Add( sum, i ) ),
                            Expression.Assign( i, Expression.Add( i, Expression.Constant( 1 ) ) )
                        ),
                        Expression.Break( breakLabel, sum )
                    ),
                    breakLabel
                )
            ),
            n );

        // Switch
        var val = Expression.Parameter( typeof( int ), "val" );
        Switch = Expression.Lambda<Func<int, string>>(
            Expression.Switch(
                val,
                Expression.Constant( "other" ),
                Expression.SwitchCase( Expression.Constant( "one" ), Expression.Constant( 1 ) ),
                Expression.SwitchCase( Expression.Constant( "two" ), Expression.Constant( 2 ) ),
                Expression.SwitchCase( Expression.Constant( "three" ), Expression.Constant( 3 ) )
            ),
            val );
    }
}
