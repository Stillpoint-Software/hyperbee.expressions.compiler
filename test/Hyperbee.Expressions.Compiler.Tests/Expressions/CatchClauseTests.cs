using System.Linq.Expressions;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

// The type and the variable of a catch clause. Each expects what the system compiler gives.

[TestClass]
public class CatchClauseTests
{
    private static readonly ParameterExpression Any = Parameter( typeof( Exception ), "any" );
    private static readonly ParameterExpression Format = Parameter( typeof( FormatException ), "format" );

    // --- A filter decides only for exceptions of the clause's type ---

    [TestMethod]
    public void Filter_ShouldNotCatchAnotherType()
        => AssertSame( "right", TryCatch( Fail<ArgumentException>(),
            Catch( typeof( FormatException ), Constant( "wrong" ), Constant( true ) ),
            Catch( typeof( ArgumentException ), Constant( "right" ) ) ) );

    [TestMethod]
    public void Filter_ShouldLetAnotherTypeLeaveTheTry()
        => AssertSame( "ArgumentException", TryCatch( Fail<ArgumentException>(), Catch( typeof( FormatException ), Constant( "wrong" ), Constant( true ) ) ) );

    [TestMethod]
    public void FilterWithAVariable_ShouldNotCatchAnotherType()
        => AssertSame( "message", TryCatch( Fail<InvalidOperationException>(),
            Catch( Format, Constant( "wrong" ), Constant( true ) ),
            Catch( Any, Message( Any ) ) ) );

    [TestMethod]
    public void Filter_ShouldNotBeEvaluatedForAnotherType()
    {
        var evaluated = Variable( typeof( string ), "evaluated" );

        AssertSame( "no", Block( [evaluated], Assign( evaluated, Constant( "no" ) ),
            TryCatch( Fail<ArgumentException>(),
                Catch( typeof( FormatException ), Constant( "" ), Block( Assign( evaluated, Constant( "yes" ) ), Constant( true ) ) ),
                Catch( typeof( ArgumentException ), Constant( "" ) ) ),
            evaluated ) );
    }

    [TestMethod]
    public void Filter_ShouldCatchADerivedType()
        => AssertSame( "message", TryCatch( Fail<ArgumentNullException>( "message" ), Catch( typeof( ArgumentException ), Constant( "message" ), Constant( true ) ) ) );

    [TestMethod]
    [DataRow( "message", "message" )]
    [DataRow( "other", "next" )]
    public void Filter_ShouldDecideFromTheVariable( string match, string expected )
        => AssertSame( expected, TryCatch( Fail<FormatException>(),
            Catch( Format, Message( Format ), AndAlso( NotEqual( Format, Constant( null ) ), Equal( Message( Format ), Constant( match ) ) ) ),
            Catch( Any, Constant( "next" ) ) ) );

    [TestMethod]
    public void FilterThatThrows_ShouldDecline()
        => AssertSame( "next", TryCatch( Fail<FormatException>(),
            Catch( Any, Constant( "wrong" ), Equal( Divide( Constant( 1 ), Property( Constant( "" ), "Length" ) ), Constant( 1 ) ) ),
            Catch( Any, Constant( "next" ) ) ) );

    // --- A lambda can use the variable ---

    [TestMethod]
    public void CatchVariable_ShouldReachALambda()
        => AssertSame( "message", TryCatch( Fail<FormatException>(), Catch( Any, Run( Lambda<Func<string>>( Message( Any ) ) ) ) ) );

    [TestMethod]
    public void CatchVariable_ShouldReachALambda_WithAnOuterVariable()
    {
        var x = Variable( typeof( string ), "x" );

        AssertSame( "outer message", Block( [x], Assign( x, Constant( "outer " ) ),
            TryCatch( Fail<FormatException>(), Catch( Any, Run( Lambda<Func<string>>( Concat( x, Message( Any ) ) ) ) ) ) ) );
    }

    [TestMethod]
    public void FilteredCatchVariable_ShouldReachALambda_InTheBodyAndTheFilter()
        => AssertSame( "message", TryCatch( Fail<FormatException>(),
            Catch( Any, Run( Lambda<Func<string>>( Message( Any ) ) ), Equal( Run( Lambda<Func<string>>( Message( Any ) ) ), Constant( "message" ) ) ) ) );

    [TestMethod]
    public void CatchVariable_AssignedAfterTheLambdaIsMade_ShouldBeSeenByIt()
    {
        var read = Variable( typeof( Func<string> ), "read" );

        AssertSame( "new", TryCatch( Fail<FormatException>(), Catch( Any, Block( [read],
            Assign( read, Lambda<Func<string>>( Message( Any ) ) ),
            Assign( Any, New( typeof( Exception ).GetConstructor( [typeof( string )] )!, Constant( "new" ) ) ),
            Run( read ) ) ) ) );
    }

    [TestMethod]
    public void CatchVariables_OfNestedTries_ShouldEachReachTheirLambda()
        => AssertSame( "innermessage", TryCatch( Fail<FormatException>(), Catch( Any, Concat(
            TryCatch( Fail<FormatException>( "inner" ), Catch( Any, Run( Lambda<Func<string>>( Message( Any ) ) ) ) ),
            Run( Lambda<Func<string>>( Message( Any ) ) ) ) ) ) );

    // --- Support ---

    private static void AssertSame( string expected, Expression body )
    {
        var lambda = Lambda<Func<string>>( body );

        Assert.AreEqual( expected, Result( lambda.Compile() ), "The system compiler gives something else, so the test is wrong." );
        Assert.AreEqual( expected, Result( HyperbeeCompiler.Compile( lambda ) ) );
        return;

        static string Result( Func<string> compiled )
        {
            try
            {
                return compiled();
            }
            catch ( ArgumentException ex )
            {
                return ex.GetType().Name;
            }
        }
    }

    private static Expression Fail<T>( string message = "message" ) where T : Exception
        => Throw( New( typeof( T ).GetConstructor( [typeof( string )] )!, Constant( message ) ), typeof( string ) );

    private static Expression Message( Expression exception ) => Property( exception, nameof( Exception.Message ) );
    private static Expression Concat( Expression a, Expression b ) => Add( a, b, ( (Func<string, string, string>) string.Concat ).Method );
    private static Expression Run( Expression function ) => Call( typeof( CatchClauseTests ), nameof( RunFunction ), null, function );

    public static string RunFunction( Func<string> function ) => function();
}
