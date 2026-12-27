using System.Linq.Expressions;
using System.Reflection;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using Microsoft.CSharp.RuntimeBinder;
using static System.Linq.Expressions.Expression;
using Binder = Microsoft.CSharp.RuntimeBinder.Binder;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

/// <summary>
/// Trees that the System compiler takes and that C# seldom or never writes: a type test of nothing
/// or of null, a lifted operator that gives another type, a constant in the place of a variable.
/// Each has one right answer, which .NET's compiler and interpreter have to give as well.
/// </summary>
[TestClass]
public class SystemParityTests
{
    public enum Size { None, Small, Large }

    public struct Counter
    {
        public int Count;
        public int Next() => ++Count;
        public override readonly string ToString() => $"#{Count}";
    }

    public readonly record struct Meters( int Value )
    {
        public static bool operator true( Meters a ) => a.Value != 0;
        public static bool operator false( Meters a ) => a.Value == 0;
        public static explicit operator decimal?( Meters a ) => a.Value == 1 ? null : a.Value;
    }

    /// <summary>A node of our own. The passes that only run when a tree has one, run.</summary>
    private sealed class Custom( Expression reduced ) : Expression
    {
        public override ExpressionType NodeType => ExpressionType.Extension;
        public override Type Type => reduced.Type;
        public override bool CanReduce => true;
        public override Expression Reduce() => reduced;
    }

    public static readonly List<object> Log = [];

    public static T Logged<T>( T value )
    {
        Log.Add( value );
        return value;
    }

    public static void LogNothing() => Log.Add( "nothing" );
    public static void Set<T>( ref T place, T value ) => place = value;
    public static int ToInt( Meters value ) => value.Value + 7;
    public static Meters Longer( Meters value ) => new( value.Value + 7 );

    public static int Shared { get; set; }
    public static Meters FromRef( ref int value ) => new( value++ );
    public static int AddRef( ref int left, ref int right ) => left++ * 10 + right++;
    public static int NegateRef( ref int value ) => -value++;
    public static Expression<Func<int, int>> MakeLambda() => x => x + 1;

    private static MethodInfo Method( string name, params Type[] types )
    {
        var method = typeof( SystemParityTests ).GetMethod( name )!;
        return types.Length == 0 ? method : method.MakeGenericMethod( types );
    }

    private static MethodCallExpression Nothing => Call( Method( nameof( LogNothing ) ) );
    private static MethodCallExpression Logs( Expression value ) => Call( Method( nameof( Logged ), value.Type ), value );
    private static ConstantExpression Null( Type type ) => Constant( null, type );
    private static string NewText( string text ) => new( text.ToCharArray() );

    // The tree, and what it gives. A type stands for the exception that it throws.

    private static readonly Dictionary<string, (Func<Expression> Tree, object Expected)> Cases = Build();

    private static Dictionary<string, (Func<Expression>, object)> Build()
    {
        var cases = new Dictionary<string, (Func<Expression>, object)>();

        void Add( string name, Func<Expression> tree, object expected ) => cases.Add( name, (tree, expected) );

        // decimal ?? enum

        foreach ( var type in new[] { typeof( Size ), typeof( Size? ) } )
        {
            Add( $"decimal? ?? {type.Name}, null", () => Coalesce( Null( typeof( decimal? ) ), Constant( Size.Large, type ) ), 2m );
            Add( $"decimal? ?? {type.Name}, a value", () => Coalesce( Constant( 1.5m, typeof( decimal? ) ), Constant( Size.Large, type ) ), 1.5m );
        }

        foreach ( var type in new[] { typeof( decimal ), typeof( decimal? ) } )
        {
            Add( $"Size? ?? {type.Name}, null", () => Coalesce( Null( typeof( Size? ) ), Constant( 1.5m, type ) ), 1.5m );
            Add( $"Size? ?? {type.Name}, a value", () => Coalesce( Constant( Size.Large, typeof( Size? ) ), Constant( 1.5m, type ) ), 2m );
        }

        Add( "decimal? ?? Size?, both null", () => Coalesce( Null( typeof( decimal? ) ), Null( typeof( Size? ) ) ), null );
        Add( "Size? ?? decimal?, both null", () => Coalesce( Null( typeof( Size? ) ), Null( typeof( decimal? ) ) ), null );

        // the exact type of a value, of null, and of nothing

        foreach ( var type in new[] { typeof( object ), typeof( string ), typeof( IComparable ), typeof( ValueType ), typeof( int? ) } )
            Add( $"null {type} has exactly the type {type}", () => TypeEqual( Logs( Null( type ) ), type ), false );

        Add( "null int? has exactly the type int", () => TypeEqual( Null( typeof( int? ) ), typeof( int ) ), false );
        Add( "int has exactly the type int?", () => TypeEqual( Logs( Constant( 1 ) ), typeof( int? ) ), true );
        Add( "int? has exactly the type int", () => TypeEqual( Constant( 1, typeof( int? ) ), typeof( int ) ), true );
        Add( "int? has exactly the type int?", () => TypeEqual( Constant( 1, typeof( int? ) ), typeof( int? ) ), true );
        Add( "int? has exactly the type long", () => TypeEqual( Constant( 1, typeof( int? ) ), typeof( long ) ), false );
        Add( "a boxed int has exactly the type int?", () => TypeEqual( Logs( Constant( 1, typeof( object ) ) ), typeof( int? ) ), true );
        Add( "int has exactly the type object", () => TypeEqual( Constant( 1 ), typeof( object ) ), false );
        Add( "a string has exactly the type string", () => TypeEqual( Constant( "a", typeof( object ) ), typeof( string ) ), true );
        Add( "a string has exactly the type IComparable", () => TypeEqual( Constant( "a", typeof( IComparable ) ), typeof( IComparable ) ), false );

        Add( "nothing has exactly the type void", () => TypeEqual( Nothing, typeof( void ) ), true );
        Add( "nothing has exactly the type int", () => TypeEqual( Nothing, typeof( int ) ), false );
        Add( "int has exactly the type void", () => TypeEqual( Logs( Constant( 1 ) ), typeof( void ) ), false );
        Add( "nothing is void", () => TypeIs( Nothing, typeof( void ) ), true );
        Add( "nothing is an object", () => TypeIs( Nothing, typeof( object ) ), false );
        Add( "int is void", () => TypeIs( Logs( Constant( 1 ) ), typeof( void ) ), false );
        Add( "string is void", () => TypeIs( Logs( Constant( "a" ) ), typeof( void ) ), false );

        // a struct as an interface

        foreach ( var type in new[] { typeof( Counter ), typeof( Counter? ) } )
        {
            Add( $"{type} to an interface that it lacks", () => Convert( Constant( new Counter(), type ), typeof( IDisposable ) ), typeof( InvalidCastException ) );
            Add( $"{type} to an interface that it lacks, checked", () => ConvertChecked( Constant( new Counter(), type ), typeof( IDisposable ) ), typeof( InvalidCastException ) );
        }

        Add( "null Counter? to an interface that it lacks", () => Convert( Null( typeof( Counter? ) ), typeof( IDisposable ) ), null );
        Add( "int to an interface that it has", () => Convert( Constant( 5 ), typeof( IComparable ) ), 5 );
        Add( "enum to Enum", () => Convert( Constant( Size.Small ), typeof( Enum ) ), Size.Small );
        Add( "int? to ValueType", () => Convert( Constant( 5, typeof( int? ) ), typeof( ValueType ) ), 5 );

        // a lifted operator that gives another type

        var toInt = Method( nameof( ToInt ) );

        foreach ( var (value, isTrue) in new (int?, bool?)[] { (null, null), (0, false), (3, true) } )
        {
            var meters = Constant( value is { } number ? new Meters( number ) : null, typeof( Meters? ) );
            var name = value?.ToString() ?? "null";

            Add( $"lifted true of {name}", () => IsTrue( meters ), isTrue );
            Add( $"lifted false of {name}", () => IsFalse( meters ), !isTrue );
            Add( $"lifted negate to int of {name}", () => Negate( meters, toInt ), value + 7 );
            Add( $"lifted not to int of {name}", () => Not( meters, toInt ), value + 7 );
            Add( $"lifted increment to int of {name}", () => Increment( meters, toInt ), value + 7 );
            Add( $"lifted convert to the same type of {name}", () => Convert( meters, typeof( Meters? ), Method( nameof( Longer ) ) ), value is { } length ? new Meters( length + 7 ) : null );
            Add( $"lifted convert to int? of {name}", () => Convert( meters, typeof( int? ), toInt ), value + 7 );
        }

        // the conversion itself gives null

        foreach ( var (value, expected) in new (int?, decimal?)[] { (null, null), (1, null), (3, 3m) } )
        {
            var name = value?.ToString() ?? "null";
            var meters = Constant( value is { } number ? new Meters( number ) : null, typeof( Meters? ) );

            Add( $"Meters? to decimal? of {name}", () => Convert( meters, typeof( decimal? ) ), expected );

            if ( value is { } plain )
                Add( $"Meters to decimal? of {name}", () => Convert( Constant( new Meters( plain ) ), typeof( decimal? ) ), expected );
        }

        // a constant object is that object

        var text = NewText( "text" );

        foreach ( var type in new[] { typeof( object ), typeof( IComparable ) } )
        {
            Add( $"equal strings as {type}", () => Equal( Constant( NewText( "ab" ), type ), Constant( NewText( "ab" ), type ) ), false );
            Add( $"unequal strings as {type}", () => NotEqual( Constant( NewText( "ab" ), type ), Constant( NewText( "ab" ), type ) ), true );
            Add( $"the same string as {type}", () => Equal( Constant( text, type ), Constant( text, type ) ), true );
            Add( $"switch on strings as {type}", () => Switch( Logs( Constant( NewText( "ab" ), type ) ), Constant( 1 ), SwitchCase( Constant( 2 ), Constant( NewText( "ab" ), type ) ) ), 1 );
            Add( $"switch on constant strings as {type}", () => Switch( Constant( NewText( "ab" ), type ), Constant( 1 ), SwitchCase( Constant( 2 ), Constant( NewText( "ab" ), type ) ) ), 1 );
        }

        foreach ( var constant in new[] { Constant( 5, typeof( object ) ), Constant( true, typeof( ValueType ) ), Constant( 1.5, typeof( IComparable ) ), Constant( Size.Small, typeof( Enum ) ) } )
            Add( $"the same box as {constant.Type}", () => ReferenceEqual( constant, constant ), true );

        Add( "equal numbers as object", () => Equal( Constant( 5, typeof( object ) ), Constant( 5, typeof( object ) ) ), false );
        Add( "equal strings", () => Equal( Constant( NewText( "ab" ) ), Constant( NewText( "ab" ) ) ), true );
        Add( "switch on constant strings", () => Switch( Constant( NewText( "ab" ) ), Constant( 1 ), SwitchCase( Constant( 2 ), Constant( NewText( "ab" ) ) ) ), 2 );
        Add( "switch on constant boxed numbers", () => Switch( Constant( 5, typeof( object ) ), Constant( 1 ), SwitchCase( Constant( 2 ), Constant( 5, typeof( object ) ) ) ), 1 );
        Add( "switch on a constant null", () => Switch( Null( typeof( object ) ), Constant( 1 ), SwitchCase( Constant( 2 ), Null( typeof( object ) ) ) ), 2 );

        // NaN is not equal to itself, and 0 is equal to -0

        Add( "switch on a constant NaN", () => Switch( Constant( double.NaN ), Constant( 1 ), SwitchCase( Constant( 2 ), Constant( double.NaN ) ) ), 1 );
        Add( "switch on a constant float NaN", () => Switch( Constant( float.NaN ), Constant( 1 ), SwitchCase( Constant( 2 ), Constant( float.NaN ) ) ), 1 );
        Add( "switch on a constant double? NaN", () => Switch( Constant( double.NaN, typeof( double? ) ), Constant( 1 ), SwitchCase( Constant( 2 ), Constant( double.NaN, typeof( double? ) ) ) ), 1 );
        Add( "switch on a constant -0", () => Switch( Constant( -0d ), Constant( 1 ), SwitchCase( Constant( 2 ), Constant( 0d ) ) ), 2 );

        // anything can be thrown

        Add( "throw a string", () => TryCatch( Block( Throw( Constant( "a" ) ), Constant( 1 ) ), Catch( typeof( string ), Constant( 2 ) ) ), 2 );
        Add( "throw a string, and read it", () => { var caught = Variable( typeof( string ) ); return TryCatch( Block( Throw( Constant( "a" ) ), Constant( "b" ) ), Catch( caught, caught ) ); }, "a" );
        Add( "throw a boxed int", () => TryCatch( Block( Throw( Constant( 5, typeof( object ) ) ), Constant( 1 ) ), Catch( typeof( int ), Constant( 2 ) ) ), 2 );
        Add( "throw a string, catch an exception", () => TryCatch( TryCatch( Block( Throw( Constant( "a" ) ), Constant( 1 ) ), Catch( typeof( Exception ), Constant( 2 ) ) ), Catch( typeof( object ), Constant( 3 ) ) ), 3 );

        // a conditional gives a value, not the variable that it reads, also when its test is constant

        foreach ( var test in new[] { true, false } )
        {
            Expression Copy( Expression value ) => Condition( Constant( test ), value, value );
            Expression CopyBySwitch( Expression value ) => Switch( Constant( test ), value, SwitchCase( value, Constant( true ) ) );

            foreach ( var (kind, copy) in new (string, Func<Expression, Expression>)[] { ("conditional", Copy), ("switch", CopyBySwitch) } )
            {
                Add( $"change the copy from a {kind}, {test}", () => With( typeof( Counter ), x => Call( copy( x ), nameof( Counter.Next ), null ) ), new Counter() );
                Add( $"change a field of the copy from a {kind}, {test}", () => With( typeof( Counter ), x => Call( Method( nameof( Set ), typeof( int ) ), Field( copy( x ), "Count" ), Constant( 5 ) ) ), new Counter() );
                Add( $"pass the copy from a {kind} by reference, {test}", () => With( typeof( int ), x => Call( Method( nameof( Set ), typeof( int ) ), copy( x ), Constant( 5 ) ) ), 0 );
                Add( $"change the copy of an element from a {kind}, {test}", () => With( typeof( Counter[] ), x => Block(
                    Assign( x, NewArrayBounds( typeof( Counter ), Constant( 1 ) ) ),
                    Call( copy( ArrayAccess( x, Constant( 0 ) ) ), nameof( Counter.Next ), null ),
                    Call( copy( ArrayIndex( x, Constant( 0 ) ) ), nameof( Counter.Next ), null ) ), x => ArrayIndex( x, Constant( 0 ) ) ), new Counter() );
            }
        }

        // the DLR

        CSharpArgumentInfo[] Arguments( int count ) => [.. Enumerable.Repeat( CSharpArgumentInfo.Create( CSharpArgumentInfoFlags.None, null ), count )];
        var context = typeof( SystemParityTests );

        Expression DynamicAdd( Expression left, Expression right ) =>
            Dynamic( Binder.BinaryOperation( CSharpBinderFlags.None, ExpressionType.Add, context, Arguments( 2 ) ), typeof( object ), left, right );

        Add( "dynamic add of numbers", () => DynamicAdd( Constant( 1 ), Logs( Constant( 2.5 ) ) ), 3.5 );
        Add( "dynamic add of strings", () => DynamicAdd( Constant( "a", typeof( object ) ), Constant( 2, typeof( object ) ) ), "a2" );
        Add( "dynamic add of null", () => DynamicAdd( Constant( 1, typeof( object ) ), Null( typeof( object ) ) ), null );
        Add( "dynamic add of an object", () => DynamicAdd( Constant( 1, typeof( object ) ), Constant( new object() ) ), typeof( RuntimeBinderException ) );
        Add( "dynamic member", () => Dynamic( Binder.GetMember( CSharpBinderFlags.None, "Length", context, Arguments( 1 ) ), typeof( object ), Constant( "abc", typeof( object ) ) ), 3 );
        Add( "dynamic call", () => Dynamic( Binder.InvokeMember( CSharpBinderFlags.None, "ToUpperInvariant", null, context, Arguments( 1 ) ), typeof( object ), Constant( "abc", typeof( object ) ) ), "ABC" );
        Add( "dynamic convert", () => Dynamic( Binder.Convert( CSharpBinderFlags.ConvertExplicit, typeof( int ), context ), typeof( int ), Constant( 2.9, typeof( object ) ) ), 2 );
        Add( "dynamic variable", () => With( typeof( int ), x => Assign( x, Constant( 4 ) ), x => DynamicAdd( x, x ) ), 8 );

        // The size of an array, which can have any whole number type

        foreach ( var type in new[] { typeof( sbyte ), typeof( byte ), typeof( short ), typeof( ushort ), typeof( int ), typeof( uint ), typeof( long ), typeof( ulong ) } )
        {
            foreach ( var size in new[] { type, typeof( Nullable<> ).MakeGenericType( type ) } )
            {
                Expression Size( object value ) => Constant( System.Convert.ChangeType( value, type ), size );

                Add( $"array of 3, {size}", () => ArrayLength( NewArrayBounds( typeof( int ), Size( 3 ) ) ), 3 );
                Add( $"array of 2 by 3, {size}", () => Property( NewArrayBounds( typeof( int ), Constant( 2 ), Size( 3 ) ), "Length" ), 6 );

                if ( type.Name[0] is 'S' or 'I' )
                {
                    Add( $"array of -1, {size}", () => NewArrayBounds( typeof( int ), Size( -1 ) ), typeof( OverflowException ) );
                    Add( $"array of 2 by -1, {size}", () => NewArrayBounds( typeof( int ), Constant( 2 ), Size( -1 ) ), typeof( OverflowException ) );
                }

                if ( type == typeof( long ) || type == typeof( ulong ) )
                {
                    Add( $"array that is too long, {size}", () => NewArrayBounds( typeof( int ), Size( 1L << 32 ) ), typeof( OverflowException ) );
                    Add( $"array that is too wide, {size}", () => NewArrayBounds( typeof( int ), Constant( 2 ), Size( 1L << 32 ) ), typeof( OverflowException ) );
                }

                if ( size != type )
                {
                    Add( $"array of null, {size}", () => NewArrayBounds( typeof( int ), Null( size ) ), typeof( InvalidOperationException ) );
                    Add( $"array of 2 by null, {size}", () => NewArrayBounds( typeof( int ), Constant( 2 ), Null( size ) ), typeof( InvalidOperationException ) );
                }
            }
        }

        // An array of one dimension that does not start at 0

        static Expression FromOne()
        {
            var array = Array.CreateInstance( typeof( int ), [2], [1] );
            array.SetValue( 42, 1 );
            array.SetValue( 43, 2 );
            return Constant( array );
        }

        Add( "array from 1, access", () => ArrayAccess( FromOne(), Constant( 2 ) ), 43 );
        Add( "array from 1, index", () => ArrayIndex( FromOne(), Constant( 1 ) ), 42 );
        Add( "array from 1, below", () => ArrayIndex( FromOne(), Constant( 0 ) ), typeof( IndexOutOfRangeException ) );
        Add( "array from 1, assign", () => With( FromOne().Type, a => Assign( a, FromOne() ), a => Expression.Add( Assign( ArrayAccess( a, Constant( 2 ) ), Constant( 7 ) ), ArrayAccess( a, Constant( 2 ) ) ) ), 14 );
        Add( "array from 1, by reference", () => With( FromOne().Type, a => Assign( a, FromOne() ), a => Block( Call( Method( nameof( Set ), typeof( int ) ), ArrayAccess( a, Constant( 1 ) ), Constant( 8 ) ), ArrayIndex( a, Constant( 1 ) ) ) ), 8 );
        Add( "array from 1, index by reference", () => With( FromOne().Type, a => Assign( a, FromOne() ), a => Block( Call( Method( nameof( Set ), typeof( int ) ), ArrayIndex( a, Constant( 1 ) ), Constant( 8 ) ), ArrayIndex( a, Constant( 1 ) ) ) ), 8 );

        // An invoked expression, which has to be compiled first

        Expression<Func<int, int>> next = x => x + 1;

        Add( "invoke a quoted lambda", () => Invoke( Quote( next ), Constant( 5 ) ), 6 );
        Add( "invoke a constant lambda", () => Invoke( Constant( next ), Constant( 5 ) ), 6 );
        Add( "invoke a lambda that a method gives", () => Invoke( Call( Method( nameof( MakeLambda ) ) ), Logs( Constant( 5 ) ) ), 6 );

        // One label in two places, neither of which can see the other

        Add( "a label in two blocks", () =>
        {
            var end = Label( typeof( int ), "end" );
            Expression Part( int value ) => Block( Break( end, Constant( value ) ), Label( end, Constant( 0 ) ) );
            return Expression.Add( Part( 6 ), Part( 4 ) );
        }, 10 );

        Add( "a label in two loops", () =>
        {
            var end = Label( "end" );
            var next = Label( "next" );
            Expression Count( Expression i, int limit ) => Loop( IfThenElse( LessThan( i, Constant( limit ) ), Block( PreIncrementAssign( i ), Continue( next ) ), Break( end ) ), end, next );
            return With( typeof( int ), i => Block( Count( i, 3 ), Count( i, 5 ) ) );
        }, 5 );

        Add( "a label in two loops of a loop", () =>
        {
            var end = Label( typeof( int ), "end" );
            var outer = Label( typeof( int ), "outer" );
            var i = Variable( typeof( int ), "i" );
            Expression Once( int value ) => Loop( Break( end, Constant( value ) ), end );
            return Block( [i], Loop( IfThenElse( LessThan( i, Constant( 30 ) ), AddAssign( i, Expression.Add( Once( 3 ), Once( 4 ) ) ), Break( outer, i ) ), outer ) );
        }, 35 );

        Add( "an invoked lambda with a label, twice", () =>
        {
            var end = Label( typeof( int ), "end" );
            var x = Parameter( typeof( int ), "x" );
            var early = Lambda<Func<int, int>>( Block( IfThen( GreaterThan( x, Constant( 3 ) ), Return( end, Constant( 100 ) ) ), Label( end, x ) ), x );
            return Expression.Add( Invoke( early, Constant( 2 ) ), Invoke( early, Constant( 4 ) ) );
        }, 102 );

        Add( "a label in two cases of a switch", () =>
        {
            var end = Label( "end" );
            Expression Case( int value ) => Block( Block( Goto( end ), Label( end ) ), Constant( value ) );
            return Switch( Logs( Constant( 2 ) ), Case( 0 ), SwitchCase( Case( 10 ), Constant( 1 ) ), SwitchCase( Case( 20 ), Constant( 2 ) ) );
        }, 20 );

        // An operator whose method takes its operands by reference

        Add( "convert by reference", () => With( typeof( int ), x => Assign( x, Constant( 5 ) ), x => Block(
            Logs( Convert( x, typeof( Meters ), Method( nameof( FromRef ) ) ) ), x ) ), 6 );
        Add( "convert a constant by reference", () => Convert( Constant( 5 ), typeof( Meters ), Method( nameof( FromRef ) ) ), new Meters( 5 ) );
        Add( "lifted convert by reference", () => Convert( Constant( 5, typeof( int? ) ), typeof( Meters? ), Method( nameof( FromRef ) ) ), new Meters( 5 ) );
        Add( "lifted convert by reference, null", () => Convert( Null( typeof( int? ) ), typeof( Meters? ), Method( nameof( FromRef ) ) ), null );
        Add( "unwrapping convert by reference", () => Convert( Constant( 5, typeof( int? ) ), typeof( Meters ), Method( nameof( FromRef ) ) ), new Meters( 5 ) );
        Add( "negate by reference", () => With( typeof( int ), x => Assign( x, Constant( 5 ) ), x => Expression.Add( Multiply( Negate( x, Method( nameof( NegateRef ) ) ), Constant( 10 ) ), x ) ), -44 );
        Add( "lifted negate by reference", () => Negate( Constant( 5, typeof( int? ) ), Method( nameof( NegateRef ) ) ), -5 );
        Add( "add by reference", () => With( typeof( int ), x => Assign( x, Constant( 5 ) ), x => Block( Logs( Expression.Add( x, Constant( 2 ), Method( nameof( AddRef ) ) ) ), x ) ), 6 );
        Add( "lifted add by reference", () => Expression.Add( Constant( 5, typeof( int? ) ), Constant( 2, typeof( int? ) ), Method( nameof( AddRef ) ) ), 52 );

        // A static property in the place of an indexer

        Add( "static property as an index", () => Block( Assign( MakeIndex( null, typeof( SystemParityTests ).GetProperty( nameof( Shared ) ), [] ), Constant( 6 ) ), MakeIndex( null, typeof( SystemParityTests ).GetProperty( nameof( Shared ) ), [] ) ), 6 );

        return cases;
    }

    private static BlockExpression With( Type type, Func<ParameterExpression, Expression> change, Func<ParameterExpression, Expression> read = null )
    {
        var x = Variable( type, "x" );
        return Block( [x], change( x ), read?.Invoke( x ) ?? x );
    }

    // Where the tree stands: alone, with a value waiting on the stack, in a try, in a closure, and
    // next to a node of our own

    public static string Combine( int first, object value, string last ) => $"{first} {value ?? "null"} {last}";

    private static readonly Dictionary<string, Func<Expression, Expression>> Places = new()
    {
        ["alone"] = tree => tree,
        ["waiting value"] = tree => Call( Method( nameof( Combine ) ), Logs( Constant( 1 ) ), tree, Constant( "z" ) ),
        ["try"] = tree => TryFinally( tree, Nothing ),
        ["closure"] = tree => Invoke( Condition( Logs( Constant( true ) ), Lambda( tree ), Lambda( Null( typeof( object ) ) ) ) ),
        ["custom node"] = tree => Block( new Custom( Nothing ), tree ),
        ["custom node, waiting value"] = tree => Call( Method( nameof( Combine ) ), new Custom( Constant( 1 ) ), tree, Constant( "z" ) )
    };

    // .NET's compiler takes the address in an array as if every array started at 0, and its interpreter
    // does not write back what an operator changes through a reference.

    private static readonly HashSet<(string, CompilerType)> DotNetIsWrong =
    [
        ("array from 1, by reference", CompilerType.System),
        ("array from 1, index by reference", CompilerType.System),
        ("negate by reference", CompilerType.Interpret),
        ("add by reference", CompilerType.Interpret)
    ];

    public static IEnumerable<object[]> Data() =>
        from name in Cases.Keys
        from compiler in new[] { CompilerType.System, CompilerType.Interpret, CompilerType.Hyperbee }
        where !DotNetIsWrong.Contains( (name, compiler) )
        select new object[] { name, compiler };

    // .NET's compiler takes this tree in some places and not in others, and its interpreter never does.
    // The label is in the block around the jump, so there is nothing wrong with it.

    [TestMethod]
    public void JumpWithAValue_InWhatASwitchTests_ShouldReachItsLabel()
    {
        var found = Label( typeof( int ), "found" );

        var lambda = Lambda<Func<string>>(
            Switch(
                Block( IfThen( Constant( true ), Return( found, Constant( 2 ) ) ), Label( found, Constant( 1 ) ) ),
                Constant( "other" ),
                SwitchCase( Constant( "two" ), Constant( 2 ) ) ) );

        Assert.AreEqual( "two", lambda.Compile( CompilerType.Hyperbee )() );
    }

    [TestMethod]
    [DynamicData( nameof( Data ) )]
    public void Tree_ShouldGiveTheExpectedResult( string name, CompilerType compilerType )
    {
        var (tree, expected) = Cases[name];

        foreach ( var (place, put) in Places )
        {
            var lambda = Lambda<Func<object>>( Convert( put( Convert( tree(), typeof( object ) ) ), typeof( object ) ) );
            var log = Run( lambda, compilerType, out var actual );
            var wanted = expected is Type || !place.Contains( "waiting" ) ? expected : Combine( 1, expected, "z" );

            Assert.AreEqual( wanted, actual, place );

            // The operand runs once, also when the answer is known without it

            Assert.AreEqual( string.Join( ",", Run( lambda, CompilerType.Interpret, out _ ) ), string.Join( ",", log ), $"{place}: what ran" );
        }
    }

    private static object[] Run( Expression<Func<object>> lambda, CompilerType compilerType, out object result )
    {
        var compiled = lambda.Compile( compilerType );

        lock ( Log )
        {
            Log.Clear();

            try
            {
                result = compiled();
            }
            catch ( Exception ex )
            {
                result = ex.GetType();
            }

            return [.. Log.Select( value => value ?? "null" )];
        }
    }
}
