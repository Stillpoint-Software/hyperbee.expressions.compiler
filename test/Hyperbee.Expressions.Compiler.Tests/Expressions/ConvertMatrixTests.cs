using System.Linq.Expressions;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

/// <summary>
/// Converts values at the edges of every number type to every other one, checked and unchecked,
/// and expects what the System compiler gives.
/// </summary>
[TestClass]
public class ConvertMatrixTests
{
    public enum Small : byte { None, One, Max = 255 }
    public enum Signed : sbyte { Min = -128, None = 0 }
    public enum Whole { Min = int.MinValue, None = 0, Two = 2 }
    public enum Unsigned : uint { None, Max = uint.MaxValue }
    public enum Large : ulong { None, Max = ulong.MaxValue }

    private static readonly object[] Values =
    [
        (byte) 0, (byte) 200, byte.MaxValue, sbyte.MinValue, (sbyte) -1, (sbyte) 5, short.MinValue, (short) -1, short.MaxValue, (ushort) 5, ushort.MaxValue,
        int.MinValue, -1, 0, 65, int.MaxValue, 5u, 2147483648u, uint.MaxValue, long.MinValue, -1L, 5L, 4294967296L, long.MaxValue, 5UL, 9223372036854775808UL, ulong.MaxValue,
        'a', char.MaxValue, 5.7F, -5.7F, 5.7, -5.7, 200.5, 3000000000.0, 5.7M, -5.7M,
        Small.Max, Signed.Min, Whole.Min, Whole.Two, Unsigned.Max, Large.Max
    ];

    private static readonly Type[] Targets =
    [
        typeof( byte ), typeof( sbyte ), typeof( short ), typeof( ushort ), typeof( int ), typeof( uint ), typeof( long ), typeof( ulong ), typeof( char ),
        typeof( float ), typeof( double ), typeof( decimal ), typeof( nint ), typeof( nuint ),
        typeof( Small ), typeof( Signed ), typeof( Whole ), typeof( Unsigned ), typeof( Large )
    ];

    [TestMethod]
    [DataRow( false, false, false )]
    [DataRow( false, false, true )]
    [DataRow( false, true, false )]
    [DataRow( false, true, true )]
    [DataRow( true, false, false )]
    [DataRow( true, false, true )]
    [DataRow( true, true, false )]
    [DataRow( true, true, true )]
    public void Convert_ShouldMatchSystem( bool isChecked, bool fromNullable, bool toNullable )
    {
        var differences = new List<string>();
        var count = 0;

        foreach ( var value in Values )
        {
            foreach ( var target in Targets )
            {
                var from = fromNullable ? typeof( Nullable<> ).MakeGenericType( value.GetType() ) : value.GetType();
                var to = toNullable ? typeof( Nullable<> ).MakeGenericType( target ) : target;
                var parameter = Parameter( from );

                Expression convert;

                try
                {
                    convert = isChecked ? ConvertChecked( parameter, to ) : Convert( parameter, to );
                }
                catch ( InvalidOperationException )
                {
                    continue; // no such conversion
                }

                foreach ( var given in fromNullable ? new[] { value, null } : [value] )
                {
                    count++;

                    var variable = Lambda( Block( typeof( object ), Convert( convert, typeof( object ) ) ), parameter );
                    var constant = Lambda( Convert( isChecked ? ConvertChecked( Constant( given, from ), to ) : Convert( Constant( given, from ), to ), typeof( object ) ) );

                    Compare( "variable", variable, given );
                    Compare( "constant", constant );

                    void Compare( string kind, LambdaExpression lambda, params object[] args )
                    {
                        var expected = Run( lambda.Compile, args );
                        var actual = Run( () => HyperbeeCompiler.Compile( lambda ), args );

                        if ( actual != expected )
                            differences.Add( $"{kind} {from} {given ?? "null"} to {to}: {expected}, not {actual}" );
                    }
                }
            }
        }

        Assert.IsGreaterThan( 500, count );
        Assert.HasCount( 0, differences, $"{differences.Count} of {count * 2} differ:\n{string.Join( "\n", differences )}" );
    }

    private static string Run( Func<Delegate> compile, object[] args )
    {
        try
        {
            var result = compile().DynamicInvoke( args is null ? [null] : args );
            return $"{result?.GetType()} {result ?? "null"}";
        }
        catch ( System.Reflection.TargetInvocationException ex )
        {
            return ex.InnerException!.GetType().Name;
        }
        catch ( Exception ex )
        {
            return $"{ex.GetType().Name} {ex.Message}";
        }
    }
}
