using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

/// <summary>
/// Compares each operator with the System compiler, for each pair of types that it takes. The
/// operator runs in a loop, with other operands in each round, so that a value that is left
/// over from the round before shows up as a difference.
/// </summary>
[TestClass]
public class OperatorParityTests
{
    public enum Small { A, B, C = -1 }
    public enum Wide : long { A, B, C = long.MinValue }

    private const int Rounds = 8;

    private static readonly Dictionary<Type, object[]> Values = new()
    {
        [typeof( bool )] = [false, true],
        [typeof( byte )] = [(byte) 0, (byte) 1, (byte) 3, byte.MaxValue],
        [typeof( sbyte )] = [(sbyte) 0, (sbyte) 1, (sbyte) -1, sbyte.MinValue, sbyte.MaxValue],
        [typeof( short )] = [(short) 0, (short) 1, (short) -1, short.MinValue, short.MaxValue],
        [typeof( ushort )] = [(ushort) 0, (ushort) 1, ushort.MaxValue],
        [typeof( char )] = ['\0', 'a', char.MaxValue],
        [typeof( int )] = [0, 1, -1, 33, int.MinValue, int.MaxValue],
        [typeof( uint )] = [0u, 1u, 33u, uint.MaxValue],
        [typeof( long )] = [0L, 1L, -1L, 65L, long.MinValue, long.MaxValue],
        [typeof( ulong )] = [0UL, 1UL, ulong.MaxValue],
        [typeof( float )] = [0f, 1.5f, -1f, float.NaN, float.PositiveInfinity],
        [typeof( double )] = [0d, 1.5, -1d, double.NaN, double.NegativeInfinity],
        [typeof( decimal )] = [0m, 1.5m, -1m, decimal.MaxValue],
        [typeof( Small )] = [Small.A, Small.B, Small.C],
        [typeof( Wide )] = [Wide.A, Wide.B, Wide.C],
        [typeof( DateTime )] = [DateTime.MinValue, DateTime.MaxValue],
        [typeof( TimeSpan )] = [TimeSpan.Zero, TimeSpan.MaxValue, TimeSpan.FromHours( -1 )]
    };

    private static readonly Type[] Types =
    [
        .. Values.Keys,
        .. Values.Keys.Select( type => typeof( Nullable<> ).MakeGenericType( type ) )
    ];

    [TestMethod]
    [DataRow( ExpressionType.Negate )]
    [DataRow( ExpressionType.NegateChecked )]
    [DataRow( ExpressionType.UnaryPlus )]
    [DataRow( ExpressionType.Not )]
    [DataRow( ExpressionType.OnesComplement )]
    [DataRow( ExpressionType.IsTrue )]
    [DataRow( ExpressionType.IsFalse )]
    [DataRow( ExpressionType.Increment )]
    [DataRow( ExpressionType.Decrement )]
    [DataRow( ExpressionType.PreIncrementAssign )]
    [DataRow( ExpressionType.PreDecrementAssign )]
    [DataRow( ExpressionType.PostIncrementAssign )]
    [DataRow( ExpressionType.PostDecrementAssign )]
    public void Unary_ShouldMatchTheSystemCompiler( ExpressionType operation )
    {
        CompareAll( Types.Select( type => (type, typeof( int )) ), ( x, _ ) => MakeUnary( operation, x, x.Type ) );
    }

    [TestMethod]
    [DataRow( ExpressionType.Convert )]
    [DataRow( ExpressionType.ConvertChecked )]
    public void Convert_ShouldMatchTheSystemCompiler( ExpressionType operation )
    {
        CompareAll( Pairs(), ( x, y ) => MakeUnary( operation, x, y.Type ) );
    }

    [TestMethod]
    [DataRow( ExpressionType.Add )]
    [DataRow( ExpressionType.AddChecked )]
    [DataRow( ExpressionType.Subtract )]
    [DataRow( ExpressionType.SubtractChecked )]
    [DataRow( ExpressionType.Multiply )]
    [DataRow( ExpressionType.MultiplyChecked )]
    [DataRow( ExpressionType.Divide )]
    [DataRow( ExpressionType.Modulo )]
    [DataRow( ExpressionType.Power )]
    [DataRow( ExpressionType.And )]
    [DataRow( ExpressionType.AndAlso )]
    [DataRow( ExpressionType.Or )]
    [DataRow( ExpressionType.OrElse )]
    [DataRow( ExpressionType.ExclusiveOr )]
    [DataRow( ExpressionType.LeftShift )]
    [DataRow( ExpressionType.RightShift )]
    [DataRow( ExpressionType.Equal )]
    [DataRow( ExpressionType.NotEqual )]
    [DataRow( ExpressionType.LessThan )]
    [DataRow( ExpressionType.LessThanOrEqual )]
    [DataRow( ExpressionType.GreaterThan )]
    [DataRow( ExpressionType.GreaterThanOrEqual )]
    [DataRow( ExpressionType.Coalesce )]
    [DataRow( ExpressionType.AddAssign )]
    [DataRow( ExpressionType.SubtractAssign )]
    [DataRow( ExpressionType.MultiplyAssign )]
    [DataRow( ExpressionType.DivideAssign )]
    [DataRow( ExpressionType.AndAssign )]
    [DataRow( ExpressionType.OrAssign )]
    [DataRow( ExpressionType.LeftShiftAssign )]
    [DataRow( ExpressionType.RightShiftAssign )]
    public void Binary_ShouldMatchTheSystemCompiler( ExpressionType operation )
    {
        CompareAll( Pairs().Where( pair => IsSupported( operation, pair.Left, pair.Right ) ),
            ( x, y ) => MakeBinary( operation, x, y, false, null ),
            ( x, y ) => MakeBinary( operation, x, y, true, null ) );
    }

    private static IEnumerable<(Type Left, Type Right)> Pairs() => Types.SelectMany( _ => Types, ( left, right ) => (left, right) );

    // C# has no ?? of a decimal and an enum, and this compiler doesn't take one

    private static bool IsSupported( ExpressionType operation, Type left, Type right )
    {
        left = Nullable.GetUnderlyingType( left ) ?? left;
        right = Nullable.GetUnderlyingType( right ) ?? right;

        return operation != ExpressionType.Coalesce ||
               !( left == typeof( decimal ) && right.IsEnum || left.IsEnum && right == typeof( decimal ) );
    }

    private static void CompareAll( IEnumerable<(Type Left, Type Right)> pairs, params Func<Expression, Expression, Expression>[] operations )
    {
        var random = new Random( 1 );
        var compared = 0;

        foreach ( var (left, right) in pairs )
        {
            foreach ( var operation in operations )
            {
                var lambda = CreateLoop( left, right, operation );

                if ( lambda == null )
                    continue;

                var expected = lambda.Compile();
                var actual = lambda.Compile( CompilerType.Hyperbee );

                for ( var i = 0; i < 6; i++ )
                {
                    var lefts = Pick( random, left );
                    var rights = Pick( random, right );

                    Assert.AreEqual( Run( expected, lefts, rights ), Run( actual, lefts, rights ),
                        $"{lambda.Body}: {left}, {right}: {string.Join( ",", lefts )} and {string.Join( ",", rights )}" );
                }

                compared++;
            }
        }

        Assert.AreNotEqual( 0, compared );
    }

    private static Expression<Func<object[], object[], List<object>, int>> CreateLoop( Type left, Type right, Func<Expression, Expression, Expression> operation )
    {
        var x = Variable( left, "x" );
        var y = Variable( right, "y" );
        Expression result;

        try
        {
            result = operation( x, y );
            result.Reduce(); // throws when the result does not fit the variable it is assigned to
        }
        catch ( Exception ex ) when ( ex is InvalidOperationException or ArgumentException )
        {
            return null; // the types have no such operator
        }

        var lefts = Parameter( typeof( object[] ), "lefts" );
        var rights = Parameter( typeof( object[] ), "rights" );
        var results = Parameter( typeof( List<object> ), "results" );
        var round = Variable( typeof( int ), "round" );
        var done = Label( typeof( int ) );
        var add = typeof( List<object> ).GetMethod( nameof( List<object>.Add ) )!;

        return Lambda<Func<object[], object[], List<object>, int>>(
            Block(
                [x, y, round],
                Loop( Block(
                    IfThen( Equal( round, Constant( Rounds ) ), Break( done, round ) ),
                    Assign( x, Convert( ArrayIndex( lefts, round ), left ) ),
                    Assign( y, Convert( ArrayIndex( rights, round ), right ) ),
                    PreIncrementAssign( round ),
                    Call( results, add, Convert( result, typeof( object ) ) ),
                    Call( results, add, Convert( x, typeof( object ) ) ) ), done ) ),
            lefts, rights, results );
    }

    private static object[] Pick( Random random, Type type )
    {
        // A nullable is null in one round of three

        var underlying = Nullable.GetUnderlyingType( type );
        var values = Values[underlying ?? type];

        return [.. Enumerable.Range( 0, Rounds ).Select( _ =>
            underlying != null && random.Next( 3 ) == 0 ? null : values[random.Next( values.Length )] )];
    }

    private static string Run( Func<object[], object[], List<object>, int> loop, object[] lefts, object[] rights )
    {
        var results = new List<object>();
        var end = "";

        try
        {
            loop( lefts, rights, results );
        }
        catch ( Exception ex )
        {
            end = ex.GetType().Name; // such as an overflow or a division by zero
        }

        return string.Join( ";", results.Select( result => $"{result?.GetType().Name} {result}" ) ) + end;
    }
}
