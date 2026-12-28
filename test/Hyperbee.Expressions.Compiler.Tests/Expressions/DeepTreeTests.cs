using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

/// <summary>
/// Trees that nest deeper than the stack of one thread can follow. A program that builds its trees,
/// such as a long sum or a filter with many terms, makes them easily.
/// </summary>
[TestClass]
public class DeepTreeTests
{
    private const int Depth = 10_000;

    public static int Next( int value ) => value + 1;

    private static Expression Nest( Expression start, Func<Expression, Expression> step, int depth = Depth )
    {
        var tree = start;

        for ( var i = 0; i < depth; i++ )
            tree = step( tree );

        return tree;
    }

    private static readonly Dictionary<string, Func<Expression>> Trees = new()
    {
        ["add"] = () => Nest( Constant( 0 ), tree => Add( tree, Constant( 1 ) ) ),
        ["add on the right"] = () => Nest( Constant( 0 ), tree => Add( Constant( 1 ), tree ) ),
        ["call"] = () => Nest( Constant( 0 ), tree => Call( typeof( DeepTreeTests ).GetMethod( nameof( Next ) )!, tree ) ),
        ["coalesce"] = () => Coalesce( Nest( Constant( null, typeof( int? ) ), tree => Coalesce( tree, Constant( null, typeof( int? ) ) ) ), Constant( Depth ) ),
        ["coalesce on the right"] = () => Coalesce( Nest( Constant( Depth, typeof( int? ) ), tree => Coalesce( Constant( null, typeof( int? ) ), tree ) ), Constant( 3 ) ),
        ["conditional"] = () => Nest( Constant( Depth ), tree => Condition( Equal( Constant( 1 ), Constant( 2 ) ), Constant( 1 ), tree ) ),
        ["convert"] = () => Add( Nest( Constant( 0 ), tree => Convert( Convert( tree, typeof( long ) ), typeof( int ) ) ), Constant( Depth ) ),
        ["block"] = () => Add( Nest( Constant( 0 ), tree => Block( Empty(), tree ) ), Constant( Depth ) ),
        ["label"] = () =>
        {
            var end = Label( typeof( int ) );
            return Block( Nest( Empty(), tree => Block( tree, Empty() ) ), Return( end, Constant( Depth ) ), Label( end, Constant( 0 ) ) );
        },
        ["object constant"] = () => Block( Constant( new object() ), Nest( Constant( 0 ), tree => Add( tree, Constant( 1 ) ) ) ),
        ["object constant at the bottom"] = () => Nest( Block( Constant( new object() ), Constant( 0 ) ), tree => Add( tree, Constant( 1 ) ) ),
        ["closure"] = () =>
        {
            var x = Variable( typeof( int ), "x" );
            var read = Lambda<Func<int>>( Nest( x, tree => Add( tree, Constant( 1 ) ) ) );
            return Block( [x], Assign( x, Constant( 0 ) ), Invoke( Condition( Constant( true ), read, read ) ) );
        }
    };

    // The compiler doesn't check the stack at each expression, so how many of them a level has, before
    // and after the next level, must not matter

    public static IEnumerable<object[]> Widths() =>
        from before in Enumerable.Range( 0, 16 )
        from after in new[] { 0, 1 }
        select new object[] { before, after };

    [TestMethod]
    [DynamicData( nameof( Widths ) )]
    public void Compile_ShouldFollowADeepTree_OfAnyWidth( int before, int after )
    {
        Expression[] Leaves( int count ) => [.. Enumerable.Repeat( Constant( 1 ), count )];

        var tree = Nest( Constant( 7 ), inner => Block( typeof( int ), [.. Leaves( before ), after == 0 ? inner : Add( inner, Constant( 0 ) ), .. Leaves( after )] ), depth: 2000 );

        Assert.AreEqual( after == 0 ? 7 : 1, Lambda<Func<int>>( tree ).Compile( CompilerType.Hyperbee )() );
    }

    public static IEnumerable<object[]> Data() =>
        from name in Trees.Keys
        from compiler in new[] { CompilerType.System, CompilerType.Hyperbee }
        where compiler != CompilerType.System || name != "label" // .NET's compiler overflows the stack
        select new object[] { name, compiler };

    [TestMethod]
    [DynamicData( nameof( Data ) )]
    public void Compile_ShouldFollowADeepTree( string name, CompilerType compilerType )
    {
        var compiled = Lambda<Func<int>>( Trees[name]() ).Compile( compilerType );

        Assert.AreEqual( Depth, compiled() );
    }

    // .NET compiles a method when it first runs. It inlines the short methods that it calls, and overflows
    // the stack when such calls nest too deep. That happens from about 1,000 levels on, up to a size where
    // it no longer inlines. An overflow ends the test run.

    private const int CallDepth = 4000;

    // Not a constant, which .NET would fold the calls into

    public static int Zero = 0;

    private static readonly Expression Start = Field( null, typeof( DeepTreeTests ), nameof( Zero ) );

    public static int AddTwo( int left, int right ) => left + right;

    public static T Same<T>( T value ) => value;

    public class Counter( int value )
    {
        public int Value { get; } = value;

        public Counter Following { get => new( Value + 1 ); }

        public Counter this[int step] { get => new( Value + step ); }

        public Counter Next() => new( Value + 1 );

        public static Counter operator +( Counter counter, int step ) => new( counter.Value + step );

        public static Counter operator ++( Counter counter ) => new( counter.Value + 1 );
    }

    public struct Number( int value )
    {
        public int Value { get; } = value;

        public readonly Number Next() => new( Value + 1 );
    }

    private static Expression NestCounter( Func<Expression, Expression> step ) =>
        Property( Nest( New( typeof( Counter ).GetConstructors()[0], Start ), step, CallDepth ), nameof( Counter.Value ) );

    private static MethodInfo Method( string name, params Type[] types )
    {
        var method = typeof( DeepTreeTests ).GetMethod( name )!;
        return types.Length == 0 ? method : method.MakeGenericMethod( types );
    }

    private static readonly Dictionary<string, Func<Expression>> Calls = new()
    {
        ["static method"] = () => Nest( Start, tree => Call( Method( nameof( Next ) ), tree ), CallDepth ),
        ["last argument"] = () => Nest( Start, tree => Call( Method( nameof( AddTwo ) ), Constant( 1 ), tree ), CallDepth ),
        ["instance method"] = () => NestCounter( tree => Call( tree, nameof( Counter.Next ), null ) ),
        ["string method"] = () => Property( Nest( Constant( new string( 'x', CallDepth ) ), tree => Call( tree, nameof( string.Trim ), null ), CallDepth ), nameof( string.Length ) ),
        ["property"] = () => NestCounter( tree => Property( tree, nameof( Counter.Following ) ) ),
        ["indexer"] = () => NestCounter( tree => Property( tree, "Item", Constant( 1 ) ) ),
        ["binary operator"] = () => NestCounter( tree => Add( tree, Constant( 1 ) ) ),
        ["unary operator"] = () => NestCounter( tree => Increment( tree ) ),
        ["decimal"] = () => Convert( Nest( Convert( Start, typeof( decimal ) ), tree => Add( tree, Constant( 1m ) ), CallDepth ), typeof( int ) ),
        ["method of a struct"] = () => Property( Nest( New( typeof( Number ) ), tree => Call( tree, nameof( Number.Next ), null ), CallDepth ), nameof( Number.Value ) ),
        ["constructor"] = () => Property( Nest( New( typeof( Counter ).GetConstructors()[0], Constant( CallDepth ) ), tree => New( typeof( Counter ).GetConstructors()[0], Property( tree, nameof( Counter.Value ) ) ), CallDepth ), nameof( Counter.Value ) ),
        ["delegate"] = () => Nest( Start, tree => Invoke( Constant( (Func<int, int>) Next ), tree ), CallDepth ),
        ["cast"] = () => Convert( Nest( Constant( CallDepth, typeof( object ) ), tree => Call( Method( nameof( Same ), typeof( object ) ), Convert( Convert( tree, typeof( IComparable ) ), typeof( object ) ) ), CallDepth ), typeof( int ) ),

        // What lies between the calls, and how many levels it takes, must not matter

        ["block"] = () => Nest( Start, tree => Call( Method( nameof( Next ) ), Block( Empty(), tree ) ), CallDepth ),
        ["blocks"] = () => Nest( Start, tree => Call( Method( nameof( Next ) ), Block( Empty(), Block( Empty(), Block( Empty(), tree ) ) ) ), CallDepth ),
        ["condition"] = () => Nest( Start, tree => Call( Method( nameof( Next ) ), Condition( Equal( Constant( 1 ), Constant( 2 ) ), Constant( 1 ), tree ) ), CallDepth ),
        ["assignment"] = () =>
        {
            var x = Variable( typeof( int ), "x" );
            return Block( [x], Nest( Start, tree => Call( Method( nameof( Next ) ), Assign( x, tree ) ), CallDepth ) );
        },
        ["try"] = () => Nest( Start, tree => Call( Method( nameof( AddTwo ) ), Constant( 1 ), tree ), CallDepth / 2 ) is var inner
            ? Nest( TryFinally( inner, Empty() ), tree => Call( Method( nameof( AddTwo ) ), Constant( 1 ), tree ), CallDepth / 2 )
            : null!,
        ["closure"] = () =>
        {
            var x = Variable( typeof( int ), "x" );
            var read = Lambda<Func<int>>( Nest( x, tree => Call( Method( nameof( Next ) ), tree ), CallDepth ) );
            return Block( [x], Assign( x, Constant( 0 ) ), Invoke( Condition( Constant( true ), read, read ) ) );
        }
    };

    public static IEnumerable<object[]> CallNames() => Calls.Keys.Select( name => new object[] { name } );

    [TestMethod]
    [DynamicData( nameof( CallNames ) )]
    public void Run_ShouldNotOverflow_OnDeepCalls( string name )
    {
        // Not with the System compiler, which overflows too

        var compiled = Lambda<Func<int>>( Calls[name]() ).Compile( CompilerType.Hyperbee );

        Assert.AreEqual( CallDepth, RunOnSmallStack( compiled ) );
    }

    [TestMethod]
    [DataRow( 126 )]
    [DataRow( 127 )]
    [DataRow( 128 )]
    [DataRow( 129 )]
    [DataRow( 130 )]
    [DataRow( 257 )]
    [DataRow( 1000 )]
    [DataRow( 1500 )]
    [DataRow( 2000 )]
    [DataRow( 6000 )]
    [DataRow( 8000 )]
    [DataRow( 12000 )]
    [DataRow( 40000 )]
    public void Run_ShouldGiveTheSameResult_AtEachDepth( int depth )
    {
        // The order counts: each call takes the depth it was made at

        var x = Parameter( typeof( long ), "x" );
        var level = 0;
        var tree = Nest( x, inner => Call( Method( nameof( Mix ) ), Constant( level++ ), inner ), depth );
        var compiled = Lambda<Func<long, long>>( tree, x ).Compile( CompilerType.Hyperbee );

        var expected = 5L;

        for ( var i = 0; i < depth; i++ )
            expected = Mix( i, expected );

        Assert.AreEqual( expected, RunOnSmallStack( () => compiled( 5L ) ) );
    }

    [TestMethod]
    public void Compile_ShouldNotRunOutOfLocals_InALargeBodyThatIsDeep()
    {
        // .NET allows 65,535 locals

        var x = Parameter( typeof( int ), "x" );
        var body = Block( Enumerable.Repeat<Expression>( PreIncrementAssign( x ), 70_000 ).Append( x ) );
        var tree = Nest( body, inner => Block( Empty(), inner ), depth: 200 );

        Assert.AreEqual( 70_001, Lambda<Func<int, int>>( tree, x ).Compile( CompilerType.Hyperbee )( 1 ) );
    }

    public static long Mix( int level, long value ) => unchecked(value * 31 + level);

    private static T RunOnSmallStack<T>( Func<T> function )
    {
        T result = default!;
        ExceptionDispatchInfo? failure = null;

        var thread = new Thread( () =>
        {
            try
            {
                result = function();
            }
            catch ( Exception ex )
            {
                failure = ExceptionDispatchInfo.Capture( ex );
            }
        }, 1024 * 1024 );

        thread.Start();
        thread.Join();
        failure?.Throw();

        return result;
    }
}
