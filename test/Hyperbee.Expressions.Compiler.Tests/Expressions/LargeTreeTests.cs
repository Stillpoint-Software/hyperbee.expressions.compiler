using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

/// <summary>
/// Bodies with a very large number of expressions. The time to compile one has to grow with its size,
/// and not with the square of it: these took minutes.
/// </summary>
[TestClass]
public class LargeTreeTests
{
    private const int Count = 300_000;

    [TestMethod]
    [Timeout( 30_000 )]
    public void Compile_ShouldTakeLinearTime_WhenValuesAreUnused()
    {
        var body = Block( Enumerable.Repeat<Expression>( Constant( 1 ), Count ).Append( Constant( 7 ) ) );

        Assert.AreEqual( 7, Lambda<Func<int>>( body ).Compile( CompilerType.Hyperbee )() );
    }

    [TestMethod]
    [Timeout( 30_000 )]
    public void Compile_ShouldTakeLinearTime_WhenCodeIsUnreachable()
    {
        var end = Label( typeof( int ) );
        var number = Parameter( typeof( int ), "number" );

        var body = Block( Enumerable.Repeat<Expression>( PreIncrementAssign( number ), Count )
            .Prepend( Return( end, Constant( 7 ) ) )
            .Append( Label( end, Constant( 0 ) ) ) );

        Assert.AreEqual( 7, Lambda<Func<int, int>>( body, number ).Compile( CompilerType.Hyperbee )( 1 ) );
    }
}
