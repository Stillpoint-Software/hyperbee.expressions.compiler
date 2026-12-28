using System.Linq.Expressions;
using Hyperbee.Expressions.Compiler.Tests.TestSupport;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Expressions;

/// <summary>
/// An if with nothing to do is a jump to the next instruction. Before a try with a filter and a finally,
/// that crashes the .NET runtime (10 and 11), and the whole process with it. .NET's compiler makes the
/// jump, so it can't run here. This one leaves it out.
/// </summary>
[TestClass]
public class EmptyJumpTests
{
    private static readonly ParameterExpression Flag = Parameter( typeof( bool ), "flag" );
    private static readonly ParameterExpression Number = Parameter( typeof( int ), "number" );

    private static readonly Dictionary<string, Expression> Jumps = new()
    {
        ["if"] = IfThen( Flag, Constant( "a" ) ),
        ["if, by a comparison"] = IfThen( LessThan( Number, Constant( 3 ) ), Number ),
        ["if, by two conditions"] = IfThen( AndAlso( Flag, Equal( Number, Constant( 3 ) ) ), Empty() ),
        ["if and else"] = IfThenElse( Flag, Constant( "a" ), Constant( 1 ) ),
        ["if in an if"] = IfThen( Flag, IfThenElse( Flag, Empty(), IfThen( Flag, Default( typeof( int ) ) ) ) ),
        ["switch"] = Switch( Number, Empty(), SwitchCase( Empty(), Constant( 1 ) ), SwitchCase( Empty(), Constant( 2 ) ) )
    };

    public static IEnumerable<object[]> Cases =>
        from name in Jumps.Keys
        from compiler in new[] { CompilerType.Interpret, CompilerType.Hyperbee }
        select new object[] { name, compiler };

    [TestMethod]
    [DynamicData( nameof( Cases ) )]
    public void EmptyJump_BeforeTryWithFilterAndFinally_ShouldRun( string name, CompilerType compilerType )
    {
        var error = Variable( typeof( Exception ), "error" );

        var lambda = Lambda<Func<bool, int, int>>(
            Block(
                Jumps[name],
                TryCatchFinally(
                    Constant( 5 ),
                    Empty(),
                    Catch( error, Constant( 6 ), Equal( Property( error, "Message" ), Constant( "b" ) ) ) ) ),
            Flag, Number );

        var compiled = lambda.Compile( compilerType );

        Assert.AreEqual( 5, compiled( true, 1 ) );
        Assert.AreEqual( 5, compiled( false, 3 ) );
    }
}
