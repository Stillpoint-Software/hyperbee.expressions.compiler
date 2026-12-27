using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;
using static Hyperbee.Expressions.ExpressionExtensions;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

/// <summary>
/// A quoted lambda is data, but it shares the variables around it as a compiled lambda does.
/// </summary>
/// <remarks>
/// Each case gives a value that depends on the sharing, and is run by the System compiler too, so
/// that the expected value is .NET's own. The interpreter is left out: a quoted lambda can't write
/// a variable there.
/// </remarks>
[TestClass]
public class QuotedVariableTests
{
    private static readonly Dictionary<string, (Func<Expression> Build, object Expected)> Cases = new()
    {
        ["reads a variable"] = (() => WithX( x => Run( x ) ), 5),
        ["reads a value that is assigned later"] = (() => WithX( x =>
        {
            var f = Variable( typeof( Func<int> ), "f" );
            return Block( [f], Assign( f, Compiled( x ) ), Assign( x, Constant( 9 ) ), Invoke( f ) );
        } ), 9),
        ["writes a variable"] = (() => WithX( x => Block( Run( AddAssign( x, Constant( 2 ) ) ), x ) ), 7),
        ["shares with a compiled lambda"] = (() => WithX( x =>
        {
            var f = Variable( typeof( Func<int> ), "f" );
            return Block( [f], Assign( f, Lambda<Func<int>>( PreIncrementAssign( x ) ) ), Invoke( f ), Run( PreIncrementAssign( x ) ), Invoke( f ), x );
        } ), 8),
        ["reads two variables"] = (() => WithX( x =>
        {
            var text = Variable( typeof( string ), "text" );
            return Block( [text], Assign( text, Constant( "abc" ) ), Run( Add( x, Property( text, "Length" ) ) ) );
        } ), 8),
        ["reads a parameter of its own too"] = (() => WithX( x =>
        {
            var y = Parameter( typeof( int ), "y" );
            return Call( typeof( QuotedVariableTests ), nameof( ApplyTo3 ), null, Quote( Lambda<Func<int, int>>( Multiply( x, y ), y ) ) );
        } ), 15),
        ["parameter hides the variable"] = (() => WithX( x => Block(
            Run( x ),
            Add( x, Call( typeof( QuotedVariableTests ), nameof( ApplyTo3 ), null, Quote( Lambda<Func<int, int>>( x, x ) ) ) ) ) ), 8),
        ["block hides the variable"] = (() => WithX( x => Add( Run( Add( x, Block( [x], Assign( x, Constant( 1 ) ), x ) ) ), x ) ), 11),
        ["lambda in the quoted lambda"] = (() => WithX( x => Run( Call( typeof( QuotedVariableTests ), nameof( Apply ), null, Lambda<Func<int>>( Add( x, Constant( 1 ) ) ) ) ) ), 6),
        ["quoted lambda in the quoted lambda"] = (() => WithX( x => Run( Run( Add( x, Constant( 1 ) ) ) ) ), 6),
        ["quoted lambda in a lambda"] = (() => WithX( x =>
        {
            var f = Variable( typeof( Func<int> ), "f" );
            return Block( [f], Assign( f, Lambda<Func<int>>( Run( PreIncrementAssign( x ) ) ) ), Invoke( f ), Invoke( f ), x );
        } ), 7),
        ["quoted lambda in a lambda, reads the lambda's parameter"] = (() => WithX( x =>
        {
            var y = Parameter( typeof( int ), "y" );
            return Call( typeof( QuotedVariableTests ), nameof( DelegateTo3 ), null, Lambda<Func<int, int>>( Run( Subtract( x, y ) ), y ) );
        } ), 2),
        ["quoted lambda in an invoked lambda"] = (() => WithX( x =>
        {
            var y = Parameter( typeof( int ), "y" );
            return Invoke( Lambda<Func<int, int>>( Run( Subtract( x, y ) ), y ), Constant( 1 ) );
        } ), 4),
        ["runtime variables"] = (() => WithX( x => Block(
            Run( Call( typeof( QuotedVariableTests ), nameof( AddOne ), null, RuntimeVariables( x ) ) ), x ) ), 6),
        ["caught exception"] = (() =>
        {
            var e = Parameter( typeof( Exception ), "e" );
            return TryCatch(
                Throw( New( typeof( Exception ).GetConstructor( [typeof( string )] )!, Constant( "text" ) ), typeof( int ) ),
                Catch( e, Run( Property( Property( e, "Message" ), "Length" ) ) ) );
        }, 4),
        ["each pass of a loop"] = (() => EachPass( Compiled ), "1,2,3"),
        ["foreach"] = (() =>
        {
            var x = Variable( typeof( int ), "x" );
            var sum = Variable( typeof( int ), "sum" );
            return Block( [sum], ForEach( Constant( new[] { 1, 2, 3 } ), x, AddAssign( sum, Run( Multiply( x, x ) ) ) ), sum );
        }, 14),
        ["loop in the quoted lambda"] = (() => LoopInQuote( loop => loop.Reduce() ), 8),
        ["async"] = (() => WithX( x => Await( BlockAsync( Pause(), Add( Run( x ), Constant( 1 ) ) ) ) ), 6),
        ["async, variable of the block"] = (() =>
        {
            var x = Variable( typeof( int ), "x" );
            return Await( BlockAsync( [x], Assign( x, Constant( 5 ) ), Pause(), Run( AddAssign( x, Constant( 1 ) ) ), Pause(), x ) );
        }, 6),
        ["conversion of a coalesce in the quoted lambda"] = (() => WithX( x => Run( Coalesce(
            Constant( "abc" ), Constant( 0 ), Lambda<Func<string, int>>( x, Parameter( typeof( string ) ) ) ) ) ), 5)
    };

    public static IEnumerable<object[]> Data =>
        from name in Cases.Keys
        from compiler in new[] { CompilerType.System, CompilerType.Hyperbee }
        select new object[] { name, compiler };

    // The System compiler can't find the variable of a loop in a quoted lambda unless the loop is reduced

    [TestMethod]
    public void Quote_ShouldShareVariables_WithALoopThatIsNotReduced()
        => Assert.AreEqual( 8, Lambda<Func<int>>( LoopInQuote( loop => loop ) ).Compile( CompilerType.Hyperbee )() );

    private static Expression LoopInQuote( Func<Expression, Expression> prepare ) => WithX( x =>
    {
        var y = Variable( typeof( int ), "y" );
        return Run( Block( prepare( ForEach( Constant( new[] { 1, 2 } ), y, AddAssign( x, y ) ) ), x ) );
    } );

    [TestMethod]
    [DynamicData( nameof( Data ) )]
    public void Quote_ShouldShareVariables( string name, CompilerType compiler )
    {
        var (build, expected) = Cases[name];
        var run = Lambda<Func<object>>( Convert( build(), typeof( object ) ) ).Compile( compiler );

        Assert.AreEqual( expected, run() );
        Assert.AreEqual( expected, run() ); // each run has variables of its own
    }

    [TestMethod]
    [DataRow( CompilerType.System )]
    [DataRow( CompilerType.Hyperbee )]
    public void Quote_ShouldShareAParameter( CompilerType compiler )
    {
        var x = Parameter( typeof( int ), "x" );
        var make = Lambda<Func<int, Expression<Func<int>>>>( Quote( Lambda<Func<int>>( x ) ), x ).Compile( compiler );

        var first = make( 1 );
        var second = make( 2 );

        Assert.AreEqual( 1, first.Compile()() );
        Assert.AreEqual( 2, second.Compile()() );
    }

    // A query provider reads the tree, and knows a variable by this shape

    [TestMethod]
    [DataRow( CompilerType.System )]
    [DataRow( CompilerType.Hyperbee )]
    public void Quote_ShouldHoldTheVariable_AsAFieldOfAConstant( CompilerType compiler )
    {
        var x = Parameter( typeof( int ), "x" );
        var tree = Lambda<Func<int, Expression<Func<int>>>>( Quote( Lambda<Func<int>>( x ) ), x ).Compile( compiler )( 5 );

        var member = (MemberExpression) tree.Body;
        var box = (StrongBox<int>) ( (ConstantExpression) member.Expression! ).Value!;

        Assert.AreEqual( "Value", member.Member.Name );
        Assert.AreEqual( 5, box.Value );
    }

    [TestMethod]
    [DataRow( CompilerType.System )]
    [DataRow( CompilerType.Hyperbee )]
    public void Quote_ShouldGiveTheSameTree_WhenItReadsNoVariable( CompilerType compiler )
    {
        // The branch that never runs is part of the data

        var quoted = Lambda<Func<int>>( Condition( Constant( false ), Constant( 1 ), Constant( 2 ) ) );

        Assert.AreSame( quoted, Lambda<Func<Expression<Func<int>>>>( Quote( quoted ) ).Compile( compiler )() );
    }

    // --- Parts of the trees ---

    public static Func<int> CompileQuoted( Expression<Func<int>> expression ) => expression.Compile();
    public static int RunQuoted( Expression<Func<int>> expression ) => expression.Compile()();
    public static int ApplyTo3( Expression<Func<int, int>> expression ) => expression.Compile()( 3 );
    public static int DelegateTo3( Func<int, int> function ) => function( 3 );
    public static int Apply( Func<int> function ) => function();
    public static int AddOne( IRuntimeVariables variables ) => (int) ( variables[0] = (int) variables[0]! + 1 );
    public static string RunAll( List<Func<int>> functions ) => string.Join( ",", functions.Select( function => function() ) );

    private static Expression Run( Expression body ) => Call( typeof( QuotedVariableTests ), nameof( RunQuoted ), null, Quote( Lambda<Func<int>>( body ) ) );
    private static Expression Compiled( Expression body ) => Call( typeof( QuotedVariableTests ), nameof( CompileQuoted ), null, Quote( Lambda<Func<int>>( body ) ) );
    private static Expression Pause() => Await( Call( typeof( Task ), "Delay", null, Constant( 1 ) ) );

    private static Expression WithX( Func<ParameterExpression, Expression> body )
    {
        var x = Variable( typeof( int ), "x" );
        return Block( [x], Assign( x, Constant( 5 ) ), body( x ) );
    }

    // Keeps a function from each pass of a loop, and runs them after it

    private static Expression EachPass( Func<Expression, Expression> function )
    {
        var i = Variable( typeof( int ), "i" );
        var x = Variable( typeof( int ), "x" );
        var kept = Variable( typeof( List<Func<int>> ), "kept" );
        var done = Label();

        return Block( [i, kept],
            Assign( i, Constant( 0 ) ),
            Assign( kept, New( kept.Type ) ),
            Loop( Block( [x],
                IfThen( Equal( i, Constant( 3 ) ), Break( done ) ),
                Assign( x, PreIncrementAssign( i ) ),
                Call( kept, "Add", null, function( x ) ) ), done ),
            Call( typeof( QuotedVariableTests ), nameof( RunAll ), null, kept ) );
    }
}
