using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

[TestClass]
public class QuotedClosureTests
{
    /// <summary>
    /// A quoted lambda holds the box of each variable that it shares, however deep the lambdas are.
    /// </summary>
    [TestMethod]
    [DataRow( CompilerType.System )]
    [DataRow( CompilerType.Hyperbee )]
    public void Quote_ShouldHoldTheBoxOfEachVariable( CompilerType compilerType )
    {
        var own = Variable( typeof( StrongBox<int> ), "own" );
        var (x, y, z) = (Parameter( typeof( int ), "x" ), Parameter( typeof( int ), "y" ), Parameter( typeof( int ), "z" ));

        var sum = Lambda<Func<int>>( Add( Add( x, y ), Add( z, Field( own, "Value" ) ) ) );

        var tree = Lambda<Func<int, Func<int, Func<int, Expression<Func<int>>>>>>(
            Block( [own], Assign( own, Constant( new StrongBox<int>( 1000 ) ) ), Lambda<Func<int, Func<int, Expression<Func<int>>>>>(
                Lambda<Func<int, Expression<Func<int>>>>( Quote( sum ), z ), y ) ), x );

        var quoted = tree.Compile( compilerType )( 1 )( 20 )( 300 );
        var left = (BinaryExpression) ( (BinaryExpression) quoted.Body ).Left;
        var right = (BinaryExpression) ( (BinaryExpression) quoted.Body ).Right;

        AssertBox( left.Left, 1 );
        AssertBox( left.Right, 20 );
        AssertBox( right.Left, 300 );

        // The code around the lambdas could still change this variable, so its box stays in the tree
        Assert.IsInstanceOfType<MemberExpression>( ( (MemberExpression) right.Right ).Expression );

        Assert.AreEqual( 1321, quoted.Compile()() );
        return;

        static void AssertBox( Expression node, int value )
        {
            var held = (ConstantExpression) ( (MemberExpression) node ).Expression!;
            Assert.AreEqual( value, ( (StrongBox<int>) held.Value! ).Value );
        }
    }
}
