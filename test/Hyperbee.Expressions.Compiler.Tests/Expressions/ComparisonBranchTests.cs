using System.Linq.Expressions;
using System.Numerics;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

/// <summary>
/// Every comparison in every place that can branch on it. With NaN, neither <c>&lt;</c> nor
/// <c>&gt;=</c> is true, so a branch must not swap one for the opposite of the other. The integer
/// types are here because the jumps that are right for NaN are wrong for a negative number.
/// </summary>
[TestClass]
public class ComparisonBranchTests
{
    private static readonly ExpressionType[] Operators =
    [
        ExpressionType.LessThan, ExpressionType.LessThanOrEqual,
        ExpressionType.GreaterThan, ExpressionType.GreaterThanOrEqual,
        ExpressionType.Equal, ExpressionType.NotEqual
    ];

    // Each gives 1 when the condition is true and 2 when it is false

    private static readonly Dictionary<string, Func<Expression, Expression>> Shapes = new()
    {
        ["value"] = test => Convert( test, typeof( object ) ),
        ["conditional"] = test => Condition( test, Constant( 1 ), Constant( 2 ) ),
        ["negated"] = test => Condition( Not( test ), Constant( 2 ), Constant( 1 ) ),
        ["negated twice"] = test => Condition( Not( Not( test ) ), Constant( 1 ), Constant( 2 ) ),
        ["and"] = test => Condition( AndAlso( test, Constant( true ) ), Constant( 1 ), Constant( 2 ) ),
        ["and, on the right"] = test => Condition( AndAlso( Constant( true ), test ), Constant( 1 ), Constant( 2 ) ),
        ["or"] = test => Condition( OrElse( test, Constant( false ) ), Constant( 1 ), Constant( 2 ) ),
        ["or, on the right"] = test => Condition( OrElse( Constant( false ), test ), Constant( 1 ), Constant( 2 ) ),
        ["compared with true"] = test => Condition( Equal( test, Constant( true ) ), Constant( 1 ), Constant( 2 ) ),
        ["nested"] = test => Condition( Condition( test, Constant( true ), Constant( false ) ), Constant( 1 ), Constant( 2 ) ),
        ["if"] = test => WithResult( result => IfThen( test, Assign( result, Constant( 1 ) ) ) ),
        ["if else"] = test => WithResult( result => IfThenElse( test, Assign( result, Constant( 1 ) ), Empty() ) ),
        ["if else, nothing when true"] = test => WithResult( result =>
            Block( Assign( result, Constant( 1 ) ), IfThenElse( test, Empty(), Assign( result, Constant( 2 ) ) ) ) ),
        ["stored"] = test =>
        {
            var stored = Variable( typeof( bool ) );
            return Block( [stored], Assign( stored, test ), Condition( stored, Constant( 1 ), Constant( 2 ) ) );
        },
        ["while"] = test => WithResult( result =>
        {
            var end = Label();
            return Loop( IfThenElse( test, Block( Assign( result, Constant( 1 ) ), Break( end ) ), Break( end ) ), end );
        } ),
        ["switch"] = test => Switch( test, Constant( 2 ), SwitchCase( Constant( 1 ), Constant( true ) ) ),
        ["in a try"] = test => TryFinally( Condition( test, Constant( 1 ), Constant( 2 ) ), Empty() )
    };

    private static BlockExpression WithResult( Func<ParameterExpression, Expression> body )
    {
        var result = Variable( typeof( int ) );
        return Block( [result], Assign( result, Constant( 2 ) ), body( result ), result );
    }

    private static readonly Dictionary<string, Action<ExpressionType, string, CompilerType>> Types = new()
    {
        ["double"] = ( op, shape, compiler ) => Check( op, shape, compiler, -1.5, 0.0, 5.0, double.PositiveInfinity, double.NegativeInfinity, double.NaN ),
        ["float"] = ( op, shape, compiler ) => Check( op, shape, compiler, -1.5f, 0f, 5f, float.PositiveInfinity, float.NegativeInfinity, float.NaN ),
        ["int"] = ( op, shape, compiler ) => Check( op, shape, compiler, -1, 0, 5, int.MinValue, int.MaxValue ),
        ["long"] = ( op, shape, compiler ) => Check( op, shape, compiler, -1L, 0L, 5L, long.MinValue, long.MaxValue ),
        ["uint"] = ( op, shape, compiler ) => Check( op, shape, compiler, 0u, 5u, uint.MaxValue ),
        ["ulong"] = ( op, shape, compiler ) => Check( op, shape, compiler, 0ul, 5ul, ulong.MaxValue )
    };

    // FEC compares unsigned values as signed ones. See FecKnownIssues.Pattern29.

    private static bool IsFecGap( string type, ExpressionType op, CompilerType compiler ) =>
        compiler == CompilerType.Fast && type is ("uint" or "ulong") && op is (ExpressionType.LessThan or ExpressionType.GreaterThan);

    public static IEnumerable<object[]> Data =>
        from type in Types.Keys
        from op in Operators
        from shape in Shapes.Keys
        from compiler in new[] { CompilerType.System, CompilerType.Fast, CompilerType.Hyperbee }
        where !IsFecGap( type, op, compiler )
        select new object[] { type, op, shape, compiler };

    [TestMethod]
    [DynamicData( nameof( Data ) )]
    public void Comparison( string type, ExpressionType op, string shape, CompilerType compiler )
        => Types[type]( op, shape, compiler );

    private static void Check<T>( ExpressionType op, string shape, CompilerType compiler, params T[] values )
        where T : struct, IComparisonOperators<T, T, bool>
    {
        var wrong = new List<string>();

        // From parameters, from constants, and from nullable parameters with and without a value

        var left = Parameter( typeof( T ) );
        var right = Parameter( typeof( T ) );
        var compare = Lambda<Func<T, T, object>>( Body( left, right ), left, right ).Compile( compiler );

        var nullableLeft = Parameter( typeof( T? ) );
        var nullableRight = Parameter( typeof( T? ) );
        var compareNullable = Lambda<Func<T?, T?, object>>( Body( nullableLeft, nullableRight ), nullableLeft, nullableRight ).Compile( compiler );

        foreach ( var l in values )
        {
            foreach ( var r in values )
            {
                Add( "parameters", l, r, compare( l, r ) );
                Add( "nullable", l, r, compareNullable( l, r ) );
            }

            Add( "constant on the right", l, values[^1], Lambda<Func<T, object>>( Body( left, Constant( values[^1] ) ), left ).Compile( compiler )( l ) );
            Add( "constant on the left", values[^1], l, Lambda<Func<T, object>>( Body( Constant( values[^1] ), right ), right ).Compile( compiler )( l ) );
            Add( "nullable", l, null, compareNullable( l, null ) );
            Add( "nullable", null, l, compareNullable( null, l ) );
        }

        Add( "nullable", null, null, compareNullable( null, null ) );

        Assert.AreEqual( "", string.Join( "; ", wrong ) );
        return;

        Expression Body( Expression l, Expression r )
            => Convert( Shapes[shape]( MakeBinary( op, l, r ) ), typeof( object ) );

        void Add( string from, T? l, T? r, object actual )
        {
            var isTrue = IsTrue( op, l, r );
            object expected = shape == "value" ? isTrue : isTrue ? 1 : 2;

            if ( !Equals( expected, actual ) )
                wrong.Add( $"{from}: {l?.ToString() ?? "null"} {op} {r?.ToString() ?? "null"} gives {actual}" );
        }
    }

    private static bool IsTrue<T>( ExpressionType op, T? left, T? right ) where T : struct, IComparisonOperators<T, T, bool>
    {
        if ( left is not { } l || right is not { } r )
        {
            var same = left.HasValue == right.HasValue;
            return op switch { ExpressionType.Equal => same, ExpressionType.NotEqual => !same, _ => false };
        }

        return op switch
        {
            ExpressionType.LessThan => l < r,
            ExpressionType.LessThanOrEqual => l <= r,
            ExpressionType.GreaterThan => l > r,
            ExpressionType.GreaterThanOrEqual => l >= r,
            ExpressionType.Equal => l == r,
            _ => l != r
        };
    }
}
