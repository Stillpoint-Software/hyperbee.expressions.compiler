using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;
using static Hyperbee.Expressions.ExpressionExtensions;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

/// <summary>
/// Compares the switches and null checks of this compiler with those of the System compiler, for
/// each type of value, in a lambda and in an async block that is emitted into its own type.
/// </summary>
[TestClass]
public class EqualityParityTests
{
    public enum Small { A, B, C, D }
    public enum Wide : long { A, B, C, D, Far = 1L + uint.MaxValue }
    public enum Unsigned : uint { A, B, C, D, Far = uint.MaxValue }

    public struct Plain
    {
        public int Value;
    }

    public readonly record struct Comparable( int Value );

    private static readonly Dictionary<string, Action> Cases = new()
    {
        // The first case that matches runs. Four cases or more can become a jump table.

        ["switch, repeated constant"] = () => Switches( [1, 2, 3, 2, 4, 1], 1, 2, 3, 4, 5 ),
        ["switch, repeated constant, two cases"] = () => Switches( [1, 1], 1, 2 ),
        ["switch, int"] = () => Switches( [-2, -1, 0, 1], -3, -2, -1, 0, 1, 2 ),
        ["switch, int limits"] = () => Switches( [int.MaxValue - 1, int.MaxValue, int.MaxValue - 2], int.MinValue, int.MaxValue, 0 ),
        ["switch, int lower limits"] = () => Switches( [int.MinValue, int.MinValue + 1, int.MinValue + 2], int.MinValue, int.MaxValue, 0 ),
        ["switch, byte"] = () => Switches<byte>( [1, 2, 3, 255], 0, 1, 3, 255 ),
        ["switch, sbyte"] = () => Switches<sbyte>( [-1, 0, 1, 2], -2, -1, 2, 3 ),
        ["switch, short"] = () => Switches<short>( [-1, 0, 1, 2], -2, -1, 2, 3 ),
        ["switch, ushort"] = () => Switches<ushort>( [1, 2, 3, 4], 0, 1, 4, ushort.MaxValue ),
        ["switch, uint"] = () => Switches<uint>( [1, 2, 3, uint.MaxValue], 0, 1, 3, uint.MaxValue ),
        ["switch, long"] = () => Switches<long>( [1, 2, 3, 4], 0, 1, 4, 1L << 32 | 1 ),
        ["switch, ulong"] = () => Switches<ulong>( [1, 2, 3, ulong.MaxValue], 0, 1, 3, ulong.MaxValue ),
        ["switch, char"] = () => Switches( ['a', 'b', 'c', 'd'], 'a', 'd', 'e' ),
        ["switch, bool"] = () => Switches( [true, false], true, false ),
        ["switch, double"] = () => Switches( [0.0, 1.5, double.NaN], -0.0, 1.5, double.NaN, 2 ),
        ["switch, enum"] = () => Switches( [Small.A, Small.B, Small.C], Small.A, Small.C, Small.D ),
        ["switch, long enum"] = () => Switches( [Wide.A, Wide.B, Wide.C, Wide.D], Wide.A, Wide.D, Wide.Far ),
        ["switch, uint enum"] = () => Switches( [Unsigned.A, Unsigned.B, Unsigned.C, Unsigned.D], Unsigned.A, Unsigned.D, Unsigned.Far ),
        ["switch, string"] = () => Switches( ["a", "b", null, "a"], "a", "b", "c", null ),
        ["switch, decimal"] = () => Switches( [1m, 2m, 3m], 1.0m, 3m, 4m ),
        ["switch, nullable int"] = () => Switches<int?>( [1, 2, null, 3], 1, 3, 4, null, 0 ),
        ["switch, nullable enum"] = () => Switches<Small?>( [Small.B, null, Small.C], Small.A, Small.B, Small.C, null ),
        ["switch, nullable decimal"] = () => Switches<decimal?>( [1m, null, 3m], 1m, 3m, 4m, null ),
        ["switch, nullable struct with =="] = () => Switches<Comparable?>( [new( 1 ), null, new( 3 )], new( 1 ), new( 3 ), new( 4 ), null ),

        // A method that takes the values inside the nullables, and one that takes the nullables

        ["switch, comparison of values"] = () => Compared( nameof( SameParity ), 0, 1, 2, 3, null ),
        ["switch, comparison of nullables"] = () => Compared( nameof( SameNullability ), 0, 1, null ),
        ["equal, comparison of nullables"] = () => Compare<int?>( x => Equal( x, Constant( 1, typeof( int? ) ), false, Method( nameof( SameNullability ) ) ), [0, 1, null] ),
        ["add, method of nullables"] = () => Compare<int?>( x => Add( x, Constant( 1, typeof( int? ) ), Method( nameof( AddOrZero ) ) ), [0, 1, null] ),
        ["power, method of nullables"] = () => Compare<int?>( x => Power( x, Constant( 1, typeof( int? ) ), Method( nameof( AddOrZero ) ) ), [0, 1, null] ),
        ["negate, method of nullables"] = () => Compare<int?>( x => Negate( x, Method( nameof( NegateOrZero ) ) ), [0, 1, null] ),

        // A nullable needs no == of its own to be compared with null

        ["null check, struct"] = () => NullChecks<Plain?>( new Plain { Value = 1 }, null ),
        ["null check, struct with =="] = () => NullChecks<Comparable?>( new Comparable( 1 ), null ),
        ["null check, int"] = () => NullChecks<int?>( 0, 1, null ),
        ["null check, enum"] = () => NullChecks<Small?>( Small.A, null ),
        ["null check, decimal"] = () => NullChecks<decimal?>( 0m, null ),
        ["null check, string"] = () => NullChecks( "", null ),

        // Only one side of a shift may be nullable

        ["shift, nullable value"] = () => Compare<int?>( x => LeftShift( x, Constant( 2 ) ), [5, null] ),
        ["shift, nullable count"] = () => Compare<int?>( x => RightShift( Constant( 20L ), x ), [2, null] ),
        ["shift, nullable value assigned"] = () => Compare<int?>( x => LeftShiftAssign( x, Constant( 2 ) ), [5, null] ),

        // A null result in a loop is not the result of the round before it

        ["loop, add"] = () => Loops<int?>( x => Add( x, x ), 5 ),
        ["loop, shift"] = () => Loops<int?>( x => LeftShift( x, Constant( 1 ) ), 5 ),
        ["loop, compare"] = () => Loops<int?>( x => LessThan( x, x, true, null ), 5 ),
        ["loop, compare to bool"] = () => Loops<int?>( x => LessThanOrEqual( x, x ), 5 ),
        ["loop, equal"] = () => Loops<int?>( x => Equal( x, x, true, null ), 5 ),
        ["loop, and"] = () => Loops<bool?>( x => And( x, x ), true ),
        ["loop, or"] = () => Loops<bool?>( x => Or( x, x ), false ),
        ["loop, negate"] = () => Loops<int?>( x => Negate( x ), 5 ),
        ["loop, not"] = () => Loops<bool?>( x => Not( x ), true ),
        ["loop, convert"] = () => Loops<int?>( x => Convert( x, typeof( long? ) ), 5 ),
        ["loop, convert decimal"] = () => Loops<int?>( x => Convert( x, typeof( decimal? ) ), 5 ),
        ["loop, coalesce"] = () => Loops<int?>( x => Coalesce( x, Constant( 7L, typeof( long? ) ) ), 5 ),
        ["loop, increment"] = () => Loops<int?>( x => Increment( x ), 5 ),
        ["loop, assigned"] = () => Loops<int?>( x => PostIncrementAssign( x ), 5 ),
        ["loop, unbox"] = () => Loops<int?>( x => Convert( Convert( x, typeof( object ) ), typeof( int? ) ), 5 )
    };

    public static IEnumerable<object[]> Names => Cases.Keys.Select( name => new object[] { name } );

    [TestMethod]
    [DynamicData( nameof( Names ) )]
    public void Equality_ShouldMatchTheSystemCompiler( string name ) => Cases[name]();

    public static bool SameParity( int left, int right ) => left % 2 == right % 2;
    public static bool SameNullability( int? left, int? right ) => left.HasValue == right.HasValue;
    public static int? AddOrZero( int? left, int? right ) => ( left ?? 0 ) + ( right ?? 0 );
    public static int? NegateOrZero( int? value ) => -( value ?? 0 );

    private static System.Reflection.MethodInfo Method( string name ) => typeof( EqualityParityTests ).GetMethod( name )!;

    private static void Loops<T>( Func<Expression, Expression> create, T value )
    {
        // Evaluates with the value, then with null, then with the value, and joins the results

        Compare( x =>
        {
            var round = Variable( typeof( int ), "round" );
            var item = Variable( typeof( T ), "item" );
            var log = Variable( typeof( string ), "log" );
            var done = Label( typeof( string ) );
            var concat = typeof( string ).GetMethod( nameof( string.Concat ), [typeof( object ), typeof( object ), typeof( object )] )!;

            return Block(
                [round, item, log],
                Assign( round, Constant( 0 ) ),
                Assign( log, Constant( "" ) ),
                Loop( Block(
                    IfThen( Equal( round, Constant( 3 ) ), Break( done, log ) ),
                    Assign( item, Condition( Equal( round, Constant( 1 ) ), Default( typeof( T ) ), x ) ),
                    Assign( log, Call( concat, log, Convert( create( item ), typeof( object ) ), Constant( ";" ) ) ),
                    PreIncrementAssign( round ) ), done ) );
        }, [value] );
    }

    private static void Compared( string method, params int?[] values )
    {
        Compare( x => Switch(
            x,
            Constant( -1 ),
            Method( method ),
            SwitchCase( Constant( 0 ), Constant( 2, typeof( int? ) ) ),
            SwitchCase( Constant( 1 ), Constant( null, typeof( int? ) ) ) ), values );
    }

    private static void Switches<T>( T[] tests, params T[] values )
    {
        Compare<T>( x => Switch(
            x,
            Constant( -1 ),
            [.. tests.Select( ( test, index ) => SwitchCase( Constant( index ), Constant( test, typeof( T ) ) ) )] ), values );
    }

    private static void NullChecks<T>( params T[] values )
    {
        var none = Constant( null, typeof( T ) );

        Compare( x => Condition( Equal( x, none ), Constant( 1 ), Constant( 0 ) ), values );
        Compare( x => Condition( Equal( none, x ), Constant( 1 ), Constant( 0 ) ), values );
        Compare( x => Condition( NotEqual( x, none ), Constant( 1 ), Constant( 0 ) ), values );
        Compare( x => Condition( NotEqual( none, x ), Constant( 1 ), Constant( 0 ) ), values );

        if ( default( T ) != null || !typeof( T ).IsValueType )
            return;

        // An untyped null, and a comparison that gives null when either side is null

        Compare( x => Condition( Equal( x, Constant( null ) ), Constant( 1 ), Constant( 0 ) ), values );
        Compare( x => Condition( NotEqual( Constant( null ), x ), Constant( 1 ), Constant( 0 ) ), values );
        Compare( x => Coalesce( Convert( Equal( x, none, true, null ), typeof( bool? ) ), Constant( true ) ), values );
    }

    private static void Compare<T>( Func<Expression, Expression> create, T[] values )
    {
        foreach ( var value in values )
        {
            var x = Variable( typeof( T ), "x" );
            var body = Convert( Block( [x], Assign( x, Constant( value, typeof( T ) ) ), create( x ) ), typeof( object ) );
            var expected = Lambda<Func<object>>( body ).Compile()();

            Assert.AreEqual( expected, Lambda<Func<object>>( body ).Compile( CompilerType.Hyperbee )(), $"{value}" );

            var block = BlockAsync( Await( Constant( Task.CompletedTask, typeof( Task ) ) ), body );
            var run = Lambda<Func<Task<object>>>( block ).Compile( CompilerType.Hyperbee );

            Assert.AreEqual( expected, run().GetAwaiter().GetResult(), $"{value}, in an async block" );
        }
    }
}
