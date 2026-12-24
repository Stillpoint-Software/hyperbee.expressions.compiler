using System.Linq.Expressions;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

/// <summary>
/// Runs every operator over values at the edges of every type, nullable and not, and expects what
/// the System compiler gives.
/// </summary>
[TestClass]
public class OperatorMatrixTests
{
    private static readonly object[][] Values =
    [
        [(byte) 0, (byte) 1, (byte) 200, byte.MaxValue],
        [sbyte.MinValue, (sbyte) -1, (sbyte) 0, (sbyte) 3, sbyte.MaxValue],
        [short.MinValue, (short) -1, (short) 0, (short) 3, short.MaxValue],
        [(ushort) 0, (ushort) 3, ushort.MaxValue],
        [int.MinValue, -1, 0, 3, int.MaxValue],
        [0u, 3u, 2147483648u, uint.MaxValue],
        [long.MinValue, -1L, 0L, 3L, long.MaxValue],
        [0UL, 3UL, 9223372036854775808UL, ulong.MaxValue],
        [float.NaN, -1.5F, 0F, 3F, float.MaxValue],
        [double.NaN, -1.5, 0.0, 3.0, double.PositiveInfinity],
        [-1.5M, 0M, 3M, decimal.MaxValue],
        [true, false],
        [DayOfWeek.Sunday, DayOfWeek.Friday],
        ["", "a"],
        [DateTime.MinValue, new DateTime( 2026, 1, 1 )]
    ];

    private static readonly ExpressionType[] Binary =
    [
        ExpressionType.Add, ExpressionType.AddChecked, ExpressionType.Subtract, ExpressionType.SubtractChecked, ExpressionType.Multiply, ExpressionType.MultiplyChecked,
        ExpressionType.Divide, ExpressionType.Modulo, ExpressionType.Power, ExpressionType.And, ExpressionType.Or, ExpressionType.ExclusiveOr, ExpressionType.AndAlso, ExpressionType.OrElse,
        ExpressionType.LeftShift, ExpressionType.RightShift, ExpressionType.Equal, ExpressionType.NotEqual,
        ExpressionType.LessThan, ExpressionType.LessThanOrEqual, ExpressionType.GreaterThan, ExpressionType.GreaterThanOrEqual, ExpressionType.Coalesce,
        ExpressionType.AddAssign, ExpressionType.SubtractAssign, ExpressionType.MultiplyAssign, ExpressionType.DivideAssign, ExpressionType.ModuloAssign,
        ExpressionType.AndAssign, ExpressionType.OrAssign, ExpressionType.ExclusiveOrAssign, ExpressionType.LeftShiftAssign, ExpressionType.RightShiftAssign, ExpressionType.AddAssignChecked
    ];

    private static readonly ExpressionType[] Unary =
    [
        ExpressionType.Negate, ExpressionType.NegateChecked, ExpressionType.UnaryPlus, ExpressionType.Not, ExpressionType.OnesComplement, ExpressionType.IsTrue, ExpressionType.IsFalse,
        ExpressionType.Increment, ExpressionType.Decrement, ExpressionType.PreIncrementAssign, ExpressionType.PostIncrementAssign, ExpressionType.PreDecrementAssign, ExpressionType.PostDecrementAssign
    ];

    [TestMethod]
    [DataRow( false, false )]
    [DataRow( true, false )]
    [DataRow( true, true )]
    public void BinaryOperator_ShouldMatchSystem( bool isNullable, bool liftToNull )
    {
        var cases = new List<(string, LambdaExpression, object[][])>();

        foreach ( var values in Values )
        {
            if ( !TryGetType( values, isNullable, out var type, out var given ) )
                continue;

            foreach ( var op in Binary )
            {
                var isShift = op is ExpressionType.LeftShift or ExpressionType.RightShift or ExpressionType.LeftShiftAssign or ExpressionType.RightShiftAssign;
                var left = Parameter( type, "a" );
                var right = Parameter( isShift ? isNullable ? typeof( int? ) : typeof( int ) : type, "b" );

                object[] others = isShift ? isNullable ? [0, 3, 33, 65, -1, null] : [0, 3, 33, 65, -1] : given;

                try
                {
                    var body = MakeBinary( op, left, right, liftToNull, null );
                    cases.Add( ($"{op} {type}", WithTarget( body, left, right ), [.. given.SelectMany( _ => others, ( a, b ) => new[] { a, b } )]) );
                }
                catch ( Exception ex ) when ( ex is InvalidOperationException or ArgumentException )
                {
                    // the type has no such operator
                }
            }
        }

        Compare( cases );
    }

    [TestMethod]
    [DataRow( false )]
    [DataRow( true )]
    public void UnaryOperator_ShouldMatchSystem( bool isNullable )
    {
        var cases = new List<(string, LambdaExpression, object[][])>();

        foreach ( var values in Values )
        {
            if ( !TryGetType( values, isNullable, out var type, out var given ) )
                continue;

            foreach ( var op in Unary )
            {
                var operand = Parameter( type, "a" );

                try
                {
                    cases.Add( ($"{op} {type}", WithTarget( MakeUnary( op, operand, type ), operand ), [.. given.Select( a => new[] { a } )]) );
                }
                catch ( Exception ex ) when ( ex is InvalidOperationException or ArgumentException )
                {
                    // the type has no such operator
                }
            }
        }

        Compare( cases );
    }

    // Every pair of types that ?? accepts. An int? in the place of an int corrupts memory, which
    // only shows once the garbage collector runs.
    [TestMethod]
    public void Coalesce_ShouldMatchSystem_ForMixedTypes()
    {
        var cases = new List<(string, LambdaExpression, object[][])>();
        var types = Values.Select( values => values[0].GetType() ).Append( typeof( object ) ).ToArray();
        Type[] all = [.. types, .. types.Where( type => type.IsValueType ).Select( type => typeof( Nullable<> ).MakeGenericType( type ) )];

        foreach ( var leftType in all )
        {
            foreach ( var rightType in all )
            {
                // System accepts a decimal with an enum, which it can't convert

                if ( IsEither( typeof( decimal ) ) && IsEither( typeof( DayOfWeek ) ) )
                    continue;

                var left = Parameter( leftType, "a" );
                var right = Parameter( rightType, "b" );

                bool IsEither( Type type ) => type.IsAssignableFrom( leftType ) || type.IsAssignableFrom( rightType ) || Nullable.GetUnderlyingType( leftType ) == type || Nullable.GetUnderlyingType( rightType ) == type;

                try
                {
                    cases.Add( ($"{leftType} ?? {rightType}", WithTarget( Coalesce( left, right ), left, right ), [.. Given( leftType ).SelectMany( _ => Given( rightType ), ( a, b ) => new[] { a, b } )]) );
                }
                catch ( Exception ex ) when ( ex is InvalidOperationException or ArgumentException )
                {
                    // no such ??
                }
            }
        }

        Compare( cases );
        GC.Collect();
        GC.WaitForPendingFinalizers();

        static object[] Given( Type type )
        {
            var value = Values.FirstOrDefault( values => values[0].GetType() == ( Nullable.GetUnderlyingType( type ) ?? type ) )?[1] ?? "text";
            return type.IsValueType && Nullable.GetUnderlyingType( type ) == null ? [value] : [value, null];
        }
    }

    public readonly record struct Ternary( int Value )
    {
        public static Ternary operator &( Ternary a, Ternary b ) => new( Math.Min( a.Value, b.Value ) );
        public static Ternary operator |( Ternary a, Ternary b ) => new( Math.Max( a.Value, b.Value ) );
        public static bool operator true( Ternary a ) => a.Value > 0;
        public static bool operator false( Ternary a ) => a.Value < 0;
    }

    // && and || run the right side only when the left side doesn't settle the result
    [TestMethod]
    [DataRow( typeof( bool ) )]
    [DataRow( typeof( bool? ) )]
    [DataRow( typeof( Ternary ) )]
    [DataRow( typeof( Ternary? ) )]
    public void ShortCircuit_ShouldRunTheRightSide_OnlyWhenNeeded( Type type )
    {
        var cases = new List<(string, LambdaExpression, object[][])>();
        var isNullable = Nullable.GetUnderlyingType( type ) != null;
        object[] given = ( Nullable.GetUnderlyingType( type ) ?? type ) == typeof( bool ) ? [true, false] : [new Ternary( -1 ), new Ternary( 0 ), new Ternary( 1 )];

        if ( isNullable )
            given = [.. given, null];

        foreach ( var op in new[] { ExpressionType.AndAlso, ExpressionType.OrElse } )
        {
            var left = Parameter( type, "a" );
            var right = Parameter( type, "b" );
            var ran = Variable( typeof( bool ), "ran" );
            var result = Variable( typeof( object ), "result" );

            var body = Block(
                [ran, result],
                Assign( result, Convert( MakeBinary( op, left, Block( Assign( ran, Constant( true ) ), right ) ), typeof( object ) ) ),
                NewArrayInit( typeof( object ), result, Convert( ran, typeof( object ) ) ) );

            cases.Add( ($"{op} {type}", Lambda( body, left, right ), [.. given.SelectMany( _ => given, ( a, b ) => new[] { a, b } )]) );
        }

        Compare( cases, atLeast: 8 );
    }

    // The result, and what the first operand holds after it
    private static LambdaExpression WithTarget( Expression body, params ParameterExpression[] parameters )
    {
        var result = Variable( typeof( object ) );

        return Lambda(
            Block( [result],
                Assign( result, Convert( body, typeof( object ) ) ),
                NewArrayInit( typeof( object ), result, Convert( parameters[0], typeof( object ) ) ) ),
            parameters );
    }

    private static bool TryGetType( object[] values, bool isNullable, out Type type, out object[] given )
    {
        type = values[0].GetType();
        given = isNullable || !type.IsValueType ? [.. values, null] : values;

        if ( !isNullable )
            return true;

        if ( !type.IsValueType )
            return false;

        type = typeof( Nullable<> ).MakeGenericType( type );
        return true;
    }

    private static void Compare( List<(string Name, LambdaExpression Lambda, object[][] Arguments)> cases, int atLeast = 100 )
    {
        var differences = new List<string>();
        var count = 0;

        foreach ( var (name, lambda, arguments) in cases )
        {
            var system = lambda.Compile();
            Delegate compiled;

            try
            {
                compiled = HyperbeeCompiler.Compile( lambda );
            }
            catch ( Exception ex )
            {
                differences.Add( $"{name}: works, not {ex.GetType().Name} {ex.Message}" );
                continue;
            }

            foreach ( var args in arguments )
            {
                count++;

                var expected = Run( system, args );
                var actual = Run( compiled, args );

                if ( actual != expected )
                    differences.Add( $"{name} ({string.Join( ", ", args.Select( arg => arg ?? "null" ) )}): {expected}, not {actual}" );
            }
        }

        Assert.IsGreaterThanOrEqualTo( atLeast, count );
        Assert.HasCount( 0, differences, $"{differences.Count} of {count} differ:\n{string.Join( "\n", differences )}" );
    }

    private static string Run( Delegate run, object[] args )
    {
        try
        {
            return string.Join( " then ", ((object[]) run.DynamicInvoke( args )!).Select( value => $"{value?.GetType()} {value ?? "null"}" ) );
        }
        catch ( System.Reflection.TargetInvocationException ex )
        {
            return ex.InnerException!.GetType().Name;
        }
    }
}
