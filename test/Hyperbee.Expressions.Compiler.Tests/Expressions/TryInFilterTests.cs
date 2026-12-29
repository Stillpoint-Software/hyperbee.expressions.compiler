using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;
using static Hyperbee.Expressions.ExpressionExtensions;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

// The runtime allows no exception block inside a filter, so a filter that has one becomes a method
// of its own. .NET's compiler refuses these trees (dotnet/runtime issue 20083), so it gives the
// expected answer for the same tree with each filter moved into a lambda by hand. Its interpreter is
// no help: it skips some filters that it should run.

[TestClass]
public class TryInFilterTests
{
    private static readonly ParameterExpression Error = Parameter( typeof( Exception ), "error" );
    private static readonly ParameterExpression Inner = Parameter( typeof( Exception ), "inner" );
    private static readonly ParameterExpression X = Variable( typeof( int ), "x" );
    private static readonly ParameterExpression Y = Variable( typeof( int ), "y" );

    private const string ClauseInACustomExpression = "a clause in a custom expression";

    private static readonly Dictionary<string, (string Expected, Func<Expression> Body)> Cases = new()
    {
        ["a finally that accepts"] = ("caught", () => Filtered( TryFinally( Constant( true ), Empty() ) )),
        ["a finally that declines"] = ("next", () => Filtered( TryFinally( Constant( false ), Empty() ) )),
        ["a catch that accepts"] = ("caught", () => Filtered( TryCatch( Fail<bool>( "inner" ), Catch( typeof( Exception ), Constant( true ) ) ) )),
        ["a catch that declines"] = ("next", () => Filtered( TryCatch( Fail<bool>( "inner" ), Catch( typeof( Exception ), Constant( false ) ) ) )),
        ["a fault"] = ("next", () => Filtered( TryFault( Fail<bool>( "inner" ), Empty() ) )),
        ["a try that throws"] = ("next", () => Filtered( TryFinally( Fail<bool>( "inner" ), Empty() ) )),
        ["a rethrow in the filter's own catch"] = ("next", () => Filtered( TryCatch( Fail<bool>( "inner" ), Catch( typeof( Exception ), Rethrow( typeof( bool ) ) ) ) )),
        ["a try inside a larger expression"] = ("caught", () => Filtered( Equal( Constant( 3 ), Add( Constant( 1 ), Safe( Constant( 2 ) ) ) ) )),
        ["a try after a short circuit"] = ("caught", () => Filtered( AndAlso( Constant( true ), Safe( Constant( true ) ) ) )),
        ["the exception"] = ("caught", () => Filtered( Safe( Equal( Message( Error ), Constant( "outer" ) ) ) )),
        ["both exceptions"] = ("caught", () => Filtered( TryCatch( Fail<bool>( "inner" ), Catch( Inner, Equal( Concat( Message( Error ), Message( Inner ) ), Constant( "outerinner" ) ) ) ) )),
        ["another type"] = ("next", () => TryCatch( Fail<string>( "outer" ),
            Catch( Parameter( typeof( FormatException ) ), Constant( "wrong" ), Safe( Constant( true ) ) ),
            Catch( typeof( Exception ), Constant( "next" ) ) )),
        ["changes a variable"] = ("5 7", () => Block( [X, Y],
            Assign( X, Constant( 5 ) ),
            TryCatch( Fail<string>( "outer" ), Catch( Error, Constant( "" ), Safe( Block( Assign( Y, Add( X, Constant( 2 ) ) ), Constant( true ) ) ) ) ),
            Concat( Concat( Text( X ), Constant( " " ) ), Text( Y ) ) )),
        ["changes the exception variable"] = ("changed", () => TryCatch( Fail<string>( "outer" ),
            Catch( Error, Message( Error ), Safe( Block( Assign( Error, NewError( "changed" ) ), Constant( true ) ) ) ) )),
        ["a variable of the filter"] = ("caught", () => Filtered( Block( [X], Assign( X, Safe( Constant( 4 ) ) ), Equal( X, Constant( 4 ) ) ) )),
        ["a variable of a loop"] = ("0123", InALoop),
        ["a jump inside the filter"] = ("caught", JumpInside),
        ["an object as a constant"] = ("caught", () => Filtered( Safe( Equal( Property( Constant( new List<int> { 1, 2 } ), "Count" ), Constant( 2 ) ) ) )),
        ["a lambda in the filter"] = ("caught", () => Filtered( Safe( Equal( Run( Lambda<Func<string>>( Message( Error ) ) ), Constant( "outer" ) ) ) )),
        ["a try in an invoked lambda"] = ("caught", () => Filtered( Invoke( Lambda<Func<string, bool>>( Safe( Equal( Message( Error ), Constant( "outer" ) ) ), Parameter( typeof( string ) ) ), Constant( "" ) ) )),
        ["a try in a conversion"] = ("caught", TryInAConversion),
        ["a try in a lambda that is called"] = ("caught", () => Filtered( Equal( Run( Lambda<Func<string>>( Safe( Message( Error ) ) ) ), Constant( "outer" ) ) )),
        ["a try in a custom expression"] = ("caught", () => Filtered( new SafeExpression( Equal( Message( Error ), Constant( "outer" ) ) ) )),
        [ClauseInACustomExpression] = ("caught", () => new ReducibleExpression( () => Filtered( Safe( Equal( Message( Error ), Constant( "outer" ) ) ) ) )),
        ["a filter in the filter"] = ("caught", () => Filtered( TryCatch( Fail<bool>( "inner" ),
            Catch( Inner, Constant( true ), Safe( Equal( Concat( Message( Error ), Message( Inner ) ), Constant( "outerinner" ) ) ) ) ) )),
        ["a clause inside a lambda"] = ("caught", () => Run( Lambda<Func<string>>( Filtered( Safe( Equal( Message( Error ), Constant( "outer" ) ) ) ) ) )),
        ["a try around other values"] = ("a caught", () => Concat( Constant( "a " ), Filtered( Safe( Constant( true ) ) ) )),
        ["two clauses and a finally"] = ("second 3", () => Block( [X],
            Concat( TryCatchFinally( Fail<string>( "outer" ), PreIncrementAssign( X ),
                Catch( Error, Constant( "first " ), Safe( Block( PreIncrementAssign( X ), Constant( false ) ) ) ),
                Catch( Error, Constant( "second " ), Safe( Block( PreIncrementAssign( X ), Constant( true ) ) ) ) ), Text( X ) ) ))
    };

    public static IEnumerable<object[]> CaseNames => Cases.Keys.Select( name => new object[] { name } );

    [TestMethod]
    [DynamicData( nameof( CaseNames ) )]
    public void Compile_ShouldRunTheFilter( string name )
    {
        var (expected, body) = Cases[name];

        var moved = (Expression<Func<string>>) new FilterMover().Visit( Lambda<Func<string>>( body() ) );

        Assert.AreEqual( expected, moved.Compile()(), "The system compiler gives something else, so the test is wrong." );
        Assert.AreEqual( expected, HyperbeeCompiler.Compile( Lambda<Func<string>>( body() ) )() );
    }

    [TestMethod]
    [DynamicData( nameof( CaseNames ) )]
    public void CompileToMethod_ShouldRunTheFilter( string name )
    {
        if ( name == "an object as a constant" )
            return; // a saved method can't hold one

        var module = AssemblyBuilder.DefineDynamicAssembly( new AssemblyName( "TryInFilter" ), AssemblyBuilderAccess.Run ).DefineDynamicModule( "TryInFilter" );
        var type = module.DefineType( "Holder", TypeAttributes.Public );
        var method = type.DefineMethod( "Run", MethodAttributes.Public | MethodAttributes.Static, typeof( string ), Type.EmptyTypes );

        HyperbeeCompiler.CompileToMethod( Lambda<Func<string>>( Cases[name].Body() ), method );

        Assert.AreEqual( Cases[name].Expected, type.CreateType().GetMethod( "Run" )!.Invoke( null, null ) );
    }

    [TestMethod]
    [DynamicData( nameof( CaseNames ) )]
    public async Task BlockAsync_ShouldRunTheFilter( string name )
    {
        if ( name == ClauseInACustomExpression )
            return; // see BlockAsync_ShouldRefuse_AClauseInACustomExpression

        // The filter reads a field of the state machine

        var before = Variable( typeof( string ), "before" );
        var block = BlockAsync( [before],
            Assign( before, Await( Constant( Task.FromResult( "<" ) ) ) ),
            Concat( before, Cases[name].Body() ) );

        Assert.AreEqual( "<" + Cases[name].Expected, await HyperbeeCompiler.Compile( Lambda<Func<Task<string>>>( block ) )() );
    }

    [TestMethod]
    [DataRow( false )]
    [DataRow( true )]
    public async Task BlockAsync_ShouldShareItsVariables( bool isCustom )
    {
        var state = Variable( typeof( string ), "state" );
        var changes = Block( Assign( state, Concat( state, Message( Error ) ) ), Constant( true ) );

        var block = BlockAsync( [state],
            Assign( state, Await( Constant( Task.FromResult( "a " ) ) ) ),
            TryCatch(
                Block( Await( Constant( Task.CompletedTask, typeof( Task ) ) ), Fail<string>( "outer" ) ),
                Catch( Error, Assign( state, Concat( state, Constant( " caught" ) ) ), isCustom ? new SafeExpression( changes ) : Safe( changes ) ) ),
            state );

        Assert.AreEqual( "a outer caught", await HyperbeeCompiler.Compile( Lambda<Func<Task<string>>>( block ) )() );
    }

    [TestMethod]
    public void BlockEnumerable_ShouldShareItsVariables()
    {
        var block = BlockEnumerable( [X],
            Assign( X, Constant( 1 ) ),
            YieldReturn( X ),
            TryCatch( Fail<string>( "outer" ), Catch( Error, Constant( "" ), Safe( Block( Assign( X, Add( X, Constant( 4 ) ) ), Constant( true ) ) ) ) ),
            YieldReturn( X ) );

        CollectionAssert.AreEqual( new[] { 1, 5 }, HyperbeeCompiler.Compile( Lambda<Func<IEnumerable<int>>>( block ) )().ToArray() );
    }

    [TestMethod]
    public void Filter_ShouldRunBeforeTheInnerFinally()
    {
        // The filter runs in the first pass over the stack, before the finally of the code that threw

        var log = Variable( typeof( string ), "log" );
        Expression Add( string text ) => Assign( log, Concat( log, Constant( text ) ) );

        var body = Block( [log], Assign( log, Constant( "" ) ),
            TryCatch( TryFinally( Fail<string>( "outer" ), Add( "finally " ) ), Catch( Error, Add( "body" ), Safe( Block( Add( "filter " ), Constant( true ) ) ) ) ),
            log );

        Assert.AreEqual( "filter finally body", HyperbeeCompiler.Compile( Lambda<Func<string>>( body ) )() );
    }

    [TestMethod]
    public void Filter_ShouldReadAParameter()
    {
        var match = Parameter( typeof( string ), "match" );
        var compiled = HyperbeeCompiler.Compile( Lambda<Func<string, string>>( Filtered( Safe( Equal( Message( Error ), match ) ) ), match ) );

        Assert.AreEqual( "caught", compiled( "outer" ) );
        Assert.AreEqual( "next", compiled( "other" ) );
    }

    [TestMethod]
    public void Quote_ShouldKeepTheFilter()
    {
        var quoted = Lambda<Func<string>>( Filtered( Safe( Constant( true ) ) ) );
        var kept = HyperbeeCompiler.Compile( Lambda<Func<Expression<Func<string>>>>( Quote( quoted ) ) )();

        Assert.AreEqual( ExpressionType.Try, ( (TryExpression) kept.Body ).Handlers[0].Filter!.NodeType );
        Assert.AreEqual( "caught", HyperbeeCompiler.Compile( kept )() );
    }

    // --- What a method of its own can't have ---

    [TestMethod]
    public void BlockAsync_ShouldRefuse_AClauseInACustomExpression()
    {
        // The block has decided how to compile before anything can see that the filter needs a method

        var block = BlockAsync( Await( Constant( Task.CompletedTask, typeof( Task ) ) ), Cases[ClauseInACustomExpression].Body() );

        var error = Assert.ThrowsExactly<InvalidOperationException>( () => HyperbeeCompiler.Compile( Lambda<Func<Task<string>>>( block ) ) );
        StringAssert.Contains( error.Message, "exception filter" );
    }

    private delegate string TakesReference( ref int value );

    [TestMethod]
    public void Filter_ShouldBeRefused_WhenItReadsAReference()
    {
        var value = Parameter( typeof( int ).MakeByRefType(), "value" );
        var lambda = Lambda<TakesReference>( Filtered( Safe( Equal( value, Constant( 1 ) ) ) ), value );

        var error = Assert.ThrowsExactly<InvalidOperationException>( () => HyperbeeCompiler.Compile( lambda ) );
        StringAssert.Contains( error.Message, "exception filter" );
    }

    [TestMethod]
    public void Filter_ShouldBeRefused_WhenItJumpsOut()
    {
        var end = Label( typeof( string ) );
        var body = Label( end, Filtered( Block( Safe( Constant( true ) ), Return( end, Constant( "out" ) ), Constant( true ) ) ) );

        Assert.ThrowsExactly<InvalidOperationException>( () => HyperbeeCompiler.Compile( Lambda<Func<string>>( body ) ) );
    }

    // --- Support ---

    private static Expression Filtered( Expression filter ) => TryCatch( Fail<string>( "outer" ),
        Catch( Error, Constant( "caught" ), filter ),
        Catch( typeof( Exception ), Constant( "next" ) ) );

    private static Expression Safe( Expression value ) => TryCatch( value, Catch( typeof( InvalidCastException ), Default( value.Type ) ) );

    private static Expression InALoop()
    {
        // Each round has a variable of its own, which a lambda keeps

        var all = Variable( typeof( string ), "all" );
        var end = Label();

        return Block( [all, X],
            Assign( all, Constant( "" ) ),
            Loop( Block(
                IfThen( Equal( X, Constant( 4 ) ), Break( end ) ),
                Block( [Y],
                    Assign( Y, X ),
                    TryCatch( Fail<string>( "outer" ), Catch( Error, Constant( "" ), Safe( Block( Assign( all, Concat( all, Text( Y ) ) ), Constant( true ) ) ) ) ) ),
                PreIncrementAssign( X ) ), end ),
            all );
    }

    private static Expression JumpInside()
    {
        var end = Label( typeof( bool ) );
        return Filtered( Block( TryFinally( Return( end, Constant( true ) ), Empty() ), Label( end, Constant( false ) ) ) );
    }

    private static Expression TryInAConversion()
    {
        var text = Parameter( typeof( string ) );
        return Filtered( Coalesce( Message( Error ), Constant( false ), Lambda( Safe( Equal( text, Constant( "outer" ) ) ), text ) ) );
    }

    private static Expression NewError( string message ) => New( typeof( Exception ).GetConstructor( [typeof( string )] )!, Constant( message ) );
    private static Expression Fail<T>( string message ) => Throw( NewError( message ), typeof( T ) );
    private static Expression Message( Expression exception ) => Property( exception, nameof( Exception.Message ) );
    private static Expression Concat( Expression a, Expression b ) => Add( a, b, ( (Func<string, string, string>) string.Concat ).Method );
    private static Expression Text( Expression value ) => Call( value, "ToString", null );
    private static Expression Run( Expression function ) => Call( typeof( TryInFilterTests ), nameof( RunFunction ), null, function );

    public static string RunFunction( Func<string> function ) => function();

    // The try is only in what this reduces to

    private sealed class SafeExpression( Expression value ) : Expression
    {
        public override Type Type => value.Type;
        public override ExpressionType NodeType => ExpressionType.Extension;
        public override bool CanReduce => true;
        public override Expression Reduce() => Safe( value );

        protected override Expression VisitChildren( ExpressionVisitor visitor )
        {
            var visited = visitor.Visit( value );
            return visited == value ? this : new SafeExpression( visited );
        }
    }

    private sealed class ReducibleExpression( Func<Expression> reduce ) : Expression
    {
        public override Type Type => typeof( string );
        public override ExpressionType NodeType => ExpressionType.Extension;
        public override bool CanReduce => true;
        public override Expression Reduce() => reduce();
        protected override Expression VisitChildren( ExpressionVisitor visitor ) => visitor is FilterMover ? visitor.Visit( reduce() ) : this;
    }
}
