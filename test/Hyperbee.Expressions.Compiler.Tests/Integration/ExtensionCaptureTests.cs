using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;
using static Hyperbee.Expressions.ExpressionExtensions;

namespace Hyperbee.Expressions.Compiler.Tests.Integration;

/// <summary>
/// Closures over a variable that a custom expression declares.
/// </summary>
/// <remarks>
/// For, ForEach and Using declare their variables in the block they reduce to. A capture that
/// is missed there fails silently: the lambda gets a variable of its own, which reads as the
/// default value.
/// </remarks>
[TestClass]
public class ExtensionCaptureTests
{
    public sealed class Resource( int value ) : IDisposable
    {
        public int Value => value;
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    // Declares a variable that only its reduced form knows, and captures it. Each reduction
    // makes a new variable.

    private sealed class HiddenVariableExpression( Expression value ) : Expression
    {
        public override Type Type => typeof( int );
        public override ExpressionType NodeType => ExpressionType.Extension;
        public override bool CanReduce => true;

        public override Expression Reduce()
        {
            var hidden = Variable( typeof( int ), "hidden" );
            return Block( [hidden], Assign( hidden, value ), Run( hidden ) );
        }

        protected override Expression VisitChildren( ExpressionVisitor visitor )
        {
            var visited = visitor.Visit( value );
            return visited == value ? this : new HiddenVariableExpression( visited );
        }
    }

    public static int Apply( Func<int> function ) => function();
    public static void Execute( Action action ) => action();

    public static async Task<int> EchoAsync( int value )
    {
        await Task.Yield();
        return value;
    }

    // The lambda is an argument, not the target of an Invoke, which would be inlined

    private static Expression Run( Expression body ) =>
        Call( typeof( ExtensionCaptureTests ), nameof( Apply ), null, Lambda<Func<int>>( body ) );

    private static Expression RunVoid( Expression body ) =>
        Call( typeof( ExtensionCaptureTests ), nameof( Execute ), null, Lambda<Action>( body ) );

    private static Expression Echo( Expression value ) =>
        Call( typeof( ExtensionCaptureTests ), nameof( EchoAsync ), null, value );

    private static Expression WaitFor( Expression task ) =>
        Property( task, nameof( Task<int>.Result ) );

    private static ForExpression CountTo( int limit, ParameterExpression index, Expression body ) =>
        For( [index], Assign( index, Constant( 0 ) ), LessThan( index, Constant( limit ) ), PostIncrementAssign( index ), body );

    private static ParameterExpression Int( string name ) => Variable( typeof( int ), name );

    private static Expression Numbers( params int[] values ) => Constant( values );

    private static Expression NewResource( int value ) =>
        New( typeof( Resource ).GetConstructor( [typeof( int )] )!, Constant( value ) );

    // Every case builds a new tree, because a coroutine block keeps what it reduced to

    private static readonly Dictionary<string, (Func<Expression> Build, int Expected)> Cases = new()
    {
        ["For_PassesLambda"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return Block( [s], CountTo( 3, i, AddAssign( s, Run( Multiply( i, Constant( 10 ) ) ) ) ), s );
        }, 30 ),

        ["For_StoresLambda"] = ( () =>
        {
            var (i, s, f) = (Int( "i" ), Int( "s" ), Variable( typeof( Func<int> ), "f" ));
            return Block( [s],
                CountTo( 3, i, Block( [f],
                    Assign( f, Lambda<Func<int>>( Multiply( i, Constant( 10 ) ) ) ),
                    AddAssign( s, Invoke( f ) ) ) ),
                s );
        }, 30 ),

        ["For_LambdaWritesVariable"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return Block( [s],
                CountTo( 10, i, Block( RunVoid( AddAssign( i, Constant( 1 ) ) ), AddAssign( s, Constant( 1 ) ) ) ),
                s );
        }, 5 ),

        ["For_LambdaInTestAndIteration"] = ( () =>
        {
            // The second half of the test ends the loop if the variable is not shared
            var (i, s) = (Int( "i" ), Int( "s" ));
            return Block( [s],
                For( [i],
                    Assign( i, Constant( 0 ) ),
                    AndAlso( LessThan( Run( i ), Constant( 3 ) ), LessThan( s, Constant( 100 ) ) ),
                    RunVoid( AddAssign( i, Constant( 1 ) ) ),
                    AddAssign( s, Add( i, Constant( 1 ) ) ) ),
                s );
        }, 6 ),

        ["For_LambdaInLambda"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return Block( [s], CountTo( 3, i, AddAssign( s, Run( Run( i ) ) ) ), s );
        }, 3 ),

        ["For_InsideLambda"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return Run( Block( [s], CountTo( 3, i, AddAssign( s, Run( i ) ) ), s ) );
        }, 3 ),

        ["For_InsideLambda_WithOuterCapture"] = ( () =>
        {
            var (i, s, o) = (Int( "i" ), Int( "s" ), Int( "o" ));
            return Block( [o, s],
                Assign( o, Constant( 5 ) ),
                RunVoid( CountTo( 3, i, AddAssign( s, Run( Add( i, o ) ) ) ) ),
                s );
        }, 18 ),

        ["For_InsideInlinedLambda"] = ( () =>
        {
            var (i, s, p) = (Int( "i" ), Int( "s" ), Parameter( typeof( int ), "p" ));
            return Invoke(
                Lambda<Func<int, int>>( Block( [s], CountTo( 3, i, AddAssign( s, Run( Add( i, p ) ) ) ), s ), p ),
                Constant( 5 ) );
        }, 18 ),

        ["ForEach_PassesLambda"] = ( () =>
        {
            var (e, s) = (Int( "e" ), Int( "s" ));
            return Block( [s], ForEach( Numbers( 1, 2, 3 ), e, AddAssign( s, Run( e ) ) ), s );
        }, 6 ),

        ["ForEach_InsideFor"] = ( () =>
        {
            var (i, e, s) = (Int( "i" ), Int( "e" ), Int( "s" ));
            return Block( [s],
                CountTo( 3, i, ForEach( Numbers( 1, 2 ), e, AddAssign( s, Run( Multiply( i, e ) ) ) ) ),
                s );
        }, 9 ),

        ["While_InnerVariable"] = ( () =>
        {
            var (i, k, s) = (Int( "i" ), Int( "k" ), Int( "s" ));
            return Block( [i, s],
                While( LessThan( i, Constant( 3 ) ), Block( [k],
                    Assign( k, i ),
                    AddAssign( s, Run( k ) ),
                    PostIncrementAssign( i ) ) ),
                s );
        }, 3 ),

        ["Using_PassesLambda"] = ( () =>
        {
            var r = Variable( typeof( Resource ), "r" );
            return Using( r, NewResource( 7 ), Run( Property( r, nameof( Resource.Value ) ) ) );
        }, 7 ),

        ["Using_InsideFor"] = ( () =>
        {
            var (i, s, r) = (Int( "i" ), Int( "s" ), Variable( typeof( Resource ), "r" ));
            return Block( [s],
                CountTo( 3, i, Using( r, NewResource( 7 ),
                    AddAssign( s, Run( Add( i, Property( r, nameof( Resource.Value ) ) ) ) ) ) ),
                s );
        }, 24 ),

        ["StringFormat_LambdaInArgument"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return Block( [s],
                CountTo( 3, i, AddAssign( s, Property(
                    StringFormat( Constant( "{0:D5}" ), [Convert( Run( i ), typeof( object ) )] ), "Length" ) ) ),
                s );
        }, 15 ),

        ["HiddenVariable"] = ( () => new HiddenVariableExpression( Constant( 7 ) ), 7 ),

        ["HiddenVariable_InsideFor"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return Block( [s], CountTo( 3, i, AddAssign( s, new HiddenVariableExpression( Run( i ) ) ) ), s );
        }, 3 ),

        ["RuntimeVariables_OfLoopVariable"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return Block( [s],
                CountTo( 3, i, AddAssign( s, Convert( Property( RuntimeVariables( i ), "Item", Constant( 0 ) ), typeof( int ) ) ) ),
                s );
        }, 3 ),

        ["RuntimeVariables_InsideLambda"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return Block( [s],
                CountTo( 3, i, AddAssign( s, Run( Convert( Property( RuntimeVariables( i ), "Item", Constant( 0 ) ), typeof( int ) ) ) ) ),
                s );
        }, 3 ),

        ["RuntimeVariables_InsideLambda_WithItsOwn"] = ( () =>
        {
            // Reads the captured i and the lambda's own k, then writes both
            var (i, k, r) = (Int( "i" ), Int( "k" ), Variable( typeof( IRuntimeVariables ), "r" ));
            Expression Item( int index ) => Property( r, "Item", Constant( index ) );
            Expression Set( int index, int value ) => Assign( Item( index ), Convert( Constant( value ), typeof( object ) ) );
            return Block( [i],
                Assign( i, Constant( 1 ) ),
                Add( Run( Block( [k, r],
                    Assign( k, Constant( 20 ) ),
                    Assign( r, RuntimeVariables( k, i, k ) ),
                    Assign( k, Add( Convert( Item( 0 ), typeof( int ) ), Convert( Item( 1 ), typeof( int ) ) ) ),
                    Set( 1, 300 ),
                    Set( 2, 4000 ),
                    k ) ), i ) );
        }, 4300 ),

        ["InlinedLambda_ParameterIsCaptured"] = ( () =>
        {
            var p = Parameter( typeof( int ), "p" );
            return Invoke( Lambda<Func<int, int>>( Run( p ), p ), Constant( 5 ) );
        }, 5 ),

        // One variable object declared twice: the inner declaration hides the outer one

        ["Shadow_ForInsideBlock"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return Block( [i, s],
                Assign( i, Constant( 100 ) ),
                CountTo( 3, i, AddAssign( s, Run( i ) ) ),
                Add( s, Run( i ) ) );
        }, 103 ),

        ["Shadow_ForInsideLambda"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return Block( [i, s],
                Assign( i, Constant( 100 ) ),
                Assign( s, Run( i ) ),
                RunVoid( CountTo( 3, i, AddAssign( s, i ) ) ),
                Add( s, i ) );
        }, 203 ),

        ["Shadow_ForInsideLambdaThatReadsOuter"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return Block( [i, s],
                Assign( i, Constant( 100 ) ),
                RunVoid( Block( AddAssign( s, i ), CountTo( 3, i, AddAssign( s, i ) ) ) ),
                s );
        }, 103 ),

        ["Shadow_ForEachInsideLambdaThatReadsOuter"] = ( () =>
        {
            var (e, s) = (Int( "e" ), Int( "s" ));
            return Block( [e, s],
                Assign( e, Constant( 100 ) ),
                RunVoid( Block( AddAssign( s, e ), ForEach( Numbers( 1, 2 ), e, AddAssign( s, e ) ) ) ),
                Add( s, e ) );
        }, 203 ),

        ["Shadow_BlockInsideLambdaThatReadsOuter"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return Block( [i, s],
                Assign( i, Constant( 100 ) ),
                RunVoid( Block( AddAssign( s, i ), Block( [i], Assign( i, Constant( 1 ) ), AddAssign( s, i ) ) ) ),
                Add( s, i ) );
        }, 201 ),

        ["Shadow_LambdaParameterInsideLambdaThatReadsOuter"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            var f = Variable( typeof( Func<int, int> ), "f" );
            return Block( [i, s],
                Assign( i, Constant( 100 ) ),
                RunVoid( Block( [f],
                    AddAssign( s, i ),
                    Assign( f, Lambda<Func<int, int>>( i, i ) ),
                    AddAssign( s, Invoke( f, Constant( 1 ) ) ) ) ),
                Add( s, i ) );
        }, 201 ),

        ["Shadow_CatchInsideLambdaThatReadsOuter"] = ( () =>
        {
            var (x, s) = (Variable( typeof( Exception ), "x" ), Int( "s" ));
            Expression length = Property( Property( x, "Message" ), "Length" );
            var ctor = typeof( Exception ).GetConstructor( [typeof( string )] )!;
            return Block( [x, s],
                Assign( x, New( ctor, Constant( "12345" ) ) ),
                RunVoid( Block(
                    AddAssign( s, length ),
                    TryCatch(
                        Block( typeof( void ), Throw( New( ctor, Constant( "1" ) ) ) ),
                        Catch( x, Block( typeof( void ), AddAssign( s, length ) ) ) ) ) ),
                Add( s, length ) );
        }, 11 ),

        // Coroutine blocks

        ["For_AsyncBlockReadsVariable"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return Block( [s], CountTo( 3, i, AddAssign( s, WaitFor( BlockAsync( Await( Echo( i ) ) ) ) ) ), s );
        }, 3 ),

        ["ForEach_AsyncBlockReadsVariable"] = ( () =>
        {
            var (e, s) = (Int( "e" ), Int( "s" ));
            return Block( [s], ForEach( Numbers( 1, 2, 3 ), e, AddAssign( s, WaitFor( BlockAsync( Await( Echo( e ) ) ) ) ) ), s );
        }, 6 ),

        ["Using_AsyncBlockReadsVariable"] = ( () =>
        {
            var r = Variable( typeof( Resource ), "r" );
            return Using( r, NewResource( 7 ), WaitFor( BlockAsync( Await( Echo( Property( r, nameof( Resource.Value ) ) ) ) ) ) );
        }, 7 ),

        ["For_AsyncBlockWritesVariable"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return Block( [s],
                CountTo( 10, i, Block(
                    WaitFor( BlockAsync( Assign( i, Await( Echo( Add( i, Constant( 1 ) ) ) ) ) ) ),
                    AddAssign( s, Constant( 1 ) ) ) ),
                s );
        }, 5 ),

        ["For_EnumerableBlockReadsVariable"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return Block( [s],
                CountTo( 3, i, AddAssign( s,
                    Call( typeof( Enumerable ), nameof( Enumerable.Sum ), null, BlockEnumerable( YieldReturn( i ), YieldReturn( i ) ) ) ) ),
                s );
        }, 6 ),

        ["AsyncBlock_ForWithoutAwait"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return WaitFor( BlockAsync( [s],
                Assign( s, Await( Echo( Constant( 1 ) ) ) ),
                CountTo( 3, i, AddAssign( s, Run( i ) ) ),
                s ) );
        }, 4 ),

        ["AsyncBlock_ForWithAwait"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return WaitFor( BlockAsync( [s],
                CountTo( 3, i, AddAssign( s, Add( Await( Echo( Constant( 1 ) ) ), Run( i ) ) ) ),
                s ) );
        }, 6 ),

        ["AsyncBlock_ForEachWithoutAwait"] = ( () =>
        {
            var (e, s) = (Int( "e" ), Int( "s" ));
            return WaitFor( BlockAsync( [s],
                Assign( s, Await( Echo( Constant( 1 ) ) ) ),
                ForEach( Numbers( 1, 2, 3 ), e, AddAssign( s, Run( e ) ) ),
                s ) );
        }, 7 ),

        ["AsyncBlock_UsingWithoutAwait"] = ( () =>
        {
            var (r, s) = (Variable( typeof( Resource ), "r" ), Int( "s" ));
            return WaitFor( BlockAsync( [s],
                Assign( s, Await( Echo( Constant( 1 ) ) ) ),
                Using( r, NewResource( 7 ), AddAssign( s, Run( Property( r, nameof( Resource.Value ) ) ) ) ),
                s ) );
        }, 8 ),

        ["AsyncBlock_HiddenVariable"] = ( () =>
            WaitFor( BlockAsync( Add( Await( Echo( Constant( 1 ) ) ), new HiddenVariableExpression( Constant( 7 ) ) ) ) ), 8 ),

        ["AsyncBlock_HiddenVariableApartFromAwait"] = ( () =>
        {
            var s = Int( "s" );
            return WaitFor( BlockAsync( [s],
                Assign( s, Await( Echo( Constant( 1 ) ) ) ),
                AddAssign( s, new HiddenVariableExpression( Constant( 7 ) ) ),
                s ) );
        }, 8 ),

        ["AsyncBlock_ForWithoutLambda"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return WaitFor( BlockAsync( [s],
                Assign( s, Await( Echo( Constant( 1 ) ) ) ),
                CountTo( 3, i, AddAssign( s, i ) ),
                s ) );
        }, 4 ),

        ["AsyncBlock_InsideForInsideAsyncBlock"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return WaitFor( BlockAsync( [s],
                CountTo( 3, i, AddAssign( s, Await( BlockAsync( Add( i, Await( Echo( i ) ) ) ) ) ) ),
                s ) );
        }, 6 ),

        ["EnumerableBlock_ForWithoutYield"] = ( () =>
        {
            var (i, s) = (Int( "i" ), Int( "s" ));
            return Call( typeof( Enumerable ), nameof( Enumerable.Sum ), null, BlockEnumerable( [s],
                YieldReturn( Constant( 1 ) ),
                CountTo( 3, i, AddAssign( s, Run( i ) ) ),
                YieldReturn( s ) ) );
        }, 4 ),

        ["EnumerableBlock_ForWithYield"] = ( () =>
        {
            var i = Int( "i" );
            return Call( typeof( Enumerable ), nameof( Enumerable.Sum ), null, BlockEnumerable(
                CountTo( 3, i, YieldReturn( Run( i ) ) ) ) );
        }, 3 ),
    };

    public static IEnumerable<object[]> CaseNames => Cases.Keys.Select( name => new object[] { name } );

    [TestMethod]
    [Timeout( 30_000 )]
    [DynamicData( nameof( CaseNames ) )]
    public void Capture_IsShared_System( string name ) => AssertCase( name, CompilerType.System );

    [TestMethod]
    [Timeout( 30_000 )]
    [DynamicData( nameof( CaseNames ) )]
    public void Capture_IsShared_Hyperbee( string name ) => AssertCase( name, CompilerType.Hyperbee );

    [TestMethod]
    [Timeout( 30_000 )]
    [DynamicData( nameof( CaseNames ) )]
    public void Capture_IsShared_CompileToMethod( string name )
    {
        // A saved method can't hold an object, so the arrays are made in the tree
        var (build, expected) = Cases[name];
        var lambda = Lambda<Func<int>>( new ArrayConstants().Visit( build() )! );

        var assembly = AssemblyBuilder.DefineDynamicAssembly( new AssemblyName( "Capture_" + name ), AssemblyBuilderAccess.Run );
        var type = assembly.DefineDynamicModule( "Main" ).DefineType( "Host", TypeAttributes.Public );
        var method = type.DefineMethod( "Run", MethodAttributes.Public | MethodAttributes.Static, typeof( int ), Type.EmptyTypes );

        HyperbeeCompiler.CompileToMethod( lambda, method );

        Assert.AreEqual( expected, type.CreateType().GetMethod( "Run" )!.Invoke( null, null ) );
    }

    private static void AssertCase( string name, CompilerType compiler )
    {
        var (build, expected) = Cases[name];
        var compiled = Lambda<Func<int>>( build() ).Compile( compiler );

        Assert.AreEqual( expected, compiled() );
    }

    private sealed class ArrayConstants : ExpressionVisitor
    {
        protected override Expression VisitConstant( ConstantExpression node ) =>
            node.Value is int[] values
                ? NewArrayInit( typeof( int ), values.Select( value => Constant( value ) ) )
                : node;
    }
}
